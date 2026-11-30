using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Threading.Tasks;
using DAL.Context;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.EntityFrameworkCore;
using Model.Entities;
using Model.Exceptions;
using ServerServices.Interfaces;
using ServerServices.Security;
using ServerServices.Services;
using ServerServices.Tests.Mock;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Security;

/// <summary>
/// T410 (S58): a non-administrator holding <c>global_scope</c> — through the role or directly — reads every entity and
/// the records with no entity, and may make the writes that need unrestricted scope; without it nothing changes. Each
/// test resolves the user's snapshot with the production <see cref="PrincipalResolver"/>, builds the scope claims with
/// <see cref="EntityScopeClaims.ForUser"/> (what the handlers call) and reads through the production
/// <see cref="DalService"/> scope derivation (<see cref="PrincipalDalService"/>).
/// </summary>
[TestSubject(typeof(EntityScopeClaims))]
public class GlobalScopePermissionTest : InMemoryServiceTestBase
{
    private const int UnitA = 10, UnitB = 20;
    private const int AnalystRole = 3, GlobalRole = 4;
    private const int Scoped = 100, Unassigned = 101, GlobalByRole = 102, GlobalDirect = 103, Administrator = 104;
    private const int RiskInA = 1, RiskInB = 2, RiskWithNoEntity = 3;

    [ThreadStatic] private static PrincipalDalService? _building;

    private readonly PrincipalDalService _dal;

    public GlobalScopePermissionTest() : base(name => _building = new PrincipalDalService(name, new FixedHttpContextAccessor()))
    {
        _dal = _building!;
        _dal.ActAs(new Claim("scope", "global"));

        using var db = _dal.GetContext();
        var riskManagement = Permission(1, "riskmanagement");
        var global = Permission(2, GlobalScopePermission.PermissionKey);
        db.Permissions.AddRange(riskManagement, global);
        db.Roles.AddRange(new Role { Value = AnalystRole, Name = "analyst", Permissions = { riskManagement } },
            new Role { Value = GlobalRole, Name = "global analyst", Permissions = { riskManagement, global } });
        db.Entities.AddRange(NewEntity(UnitA), NewEntity(UnitB));
        db.Users.AddRange(
            NewUser(Scoped, AnalystRole), NewUser(Unassigned, AnalystRole), NewUser(GlobalByRole, GlobalRole),
            NewUser(GlobalDirect, AnalystRole, global), NewUser(Administrator, 0, admin: true));
        db.UserEntityRoles.Add(new UserEntityRole
            { Id = 1, UserId = Scoped, EntityId = UnitA, RoleId = AnalystRole, CreatedAt = DateTime.UtcNow });
        db.Risks.AddRange(NewRisk(RiskInA, UnitA), NewRisk(RiskInB, UnitB), NewRisk(RiskWithNoEntity, null));
        db.SaveChanges();
    }

    private static Permission Permission(int id, string key) =>
        new() { Id = id, Key = key, Name = key, Description = key, Order = id };

    private static Entity NewEntity(int id) => new()
    {
        Id = id, DefinitionName = "organizationUnit", DefinitionVersion = "2.6", Status = "active",
        Created = DateTime.UtcNow, Updated = DateTime.UtcNow
    };

    private static User NewUser(int id, int roleId, params Permission[] own) => NewUser(id, roleId, false, own);

    private static User NewUser(int id, int roleId, bool admin, params Permission[] own)
    {
        var user = new User
        {
            Value = id, Login = $"u{id}", Name = $"User {id}", Email = $"u{id}@x.test", Type = "local", Enabled = true,
            RoleId = roleId, Admin = admin, Lang = "en", Salt = "s", Password = Encoding.UTF8.GetBytes("p")
        };
        foreach (var p in own) user.Permissions.Add(p);
        return user;
    }

    private static Risk NewRisk(int id, int? entityId) => new()
    {
        Id = id, Status = "New", Subject = $"Risk {id}", ReferenceId = $"R-{id}", Assessment = string.Empty,
        Notes = string.Empty, RiskCatalogMapping = string.Empty, ThreatCatalogMapping = string.Empty,
        EntityId = entityId, SubmissionDate = DateTime.UtcNow, LastUpdate = DateTime.UtcNow
    };

    /// <summary>Acts as <paramref name="userId"/> with the permission and scope claims the handlers build for them.</summary>
    private async Task ActAsUserAsync(int userId)
    {
        User row;
        await using (var db = _dal.GetContext(withIdentity: false, bypassEntityScope: true))
            row = await db.Users.AsNoTracking().SingleAsync(u => u.Value == userId);

        var snapshot = await new PrincipalResolver(_dal, new PrincipalCache(TimeSpan.Zero)).LoadAsync(row);

        var claims = snapshot.PermissionKeys.Select(p => new Claim("Permission", p)).ToList();
        if (row.Admin) claims.Add(new Claim(ClaimTypes.Role, "Admin"));
        claims.AddRange(EntityScopeClaims.ForUser(row.Admin, snapshot.PermissionKeys, snapshot.EntityIds));
        _dal.ActAs(claims.ToArray());
    }

    private int[] VisibleRisks()
    {
        using var db = _dal.GetContext();
        return db.Risks.AsNoTracking().Select(r => r.Id).OrderBy(id => id).ToArray();
    }

    private void CreateRootEntity() =>
        GetService<IEntitiesService>().AuthorizeEntityWrite(EntityWriteKind.Create, null,
            new EntityDto { DefinitionName = "organization", Status = "active", EntitiesProperties = [], Parent = null },
            holdsRiskContextPermission: false);

    // --- the rule ------------------------------------------------------------------------------------------------

    [Fact]
    public void TestTheRuleIsTheAdminFlagOrThePermission()
    {
        Assert.True(EntityScopeClaims.GrantsGlobalScope(true, []));
        Assert.True(EntityScopeClaims.GrantsGlobalScope(false, ["riskmanagement", GlobalScopePermission.PermissionKey]));
        Assert.False(EntityScopeClaims.GrantsGlobalScope(false, ["riskmanagement", null]));
        // Keys are compared ordinally, as PermissionAuthorizationHandler compares them.
        Assert.False(EntityScopeClaims.GrantsGlobalScope(false, ["GLOBAL_SCOPE", "global"]));
    }

    [Fact]
    public void TestTheClaimsCarryTheEntitiesThenGlobalScopeAndNeverTheAdminRole()
    {
        var claims = EntityScopeClaims.ForUser(false, [GlobalScopePermission.PermissionKey], [7, 9])
            .Select(c => (c.Type, c.Value)).ToArray();

        Assert.Equal(new[] { ("entity_id", "7"), ("entity_id", "9"), ("scope", "global") }, claims);
        Assert.Equal(new[] { ("entity_id", "7") },
            EntityScopeClaims.ForUser(false, ["riskmanagement"], [7]).Select(c => (c.Type, c.Value)));
    }

    // --- reads ---------------------------------------------------------------------------------------------------

    /// <summary>Regression: a non-administrator with no entity row read DenyAll, so every risk with no entity was hidden.</summary>
    [Theory]
    [InlineData(GlobalByRole)]
    [InlineData(GlobalDirect)]
    public async Task TestANonAdministratorHoldingGlobalScopeReadsEveryEntityAndTheRowsWithNoEntity(int userId)
    {
        await ActAsUserAsync(userId);

        Assert.True(_dal.GetCurrentEntityScope().IsUnrestricted);
        Assert.Equal(new[] { RiskInA, RiskInB, RiskWithNoEntity }, VisibleRisks());
    }

    [Fact]
    public async Task TestANonAdministratorWithoutItAndWithNoEntityStillReadsNothing()
    {
        await ActAsUserAsync(Unassigned);

        Assert.Same(EntityScope.DenyAll, _dal.GetCurrentEntityScope());
        Assert.Empty(VisibleRisks());
    }

    [Fact]
    public async Task TestAScopedNonAdministratorStillReadsOnlyTheirEntity()
    {
        await ActAsUserAsync(Scoped);

        Assert.False(_dal.GetCurrentEntityScope().IsUnrestricted);
        Assert.Equal(new[] { RiskInA }, VisibleRisks());
    }

    [Fact]
    public async Task TestAnAdministratorIsUnchanged()
    {
        await ActAsUserAsync(Administrator);

        Assert.Equal(new[] { RiskInA, RiskInB, RiskWithNoEntity }, VisibleRisks());
    }

    // --- writes that need unrestricted scope ----------------------------------------------------------------------

    /// <summary>A root entity needs global scope (T292): refused to a scoped user, allowed to a holder of the permission.</summary>
    [Fact]
    public async Task TestAGlobalWriteRefusedToAScopedUserIsAllowedToAHolderOfGlobalScope()
    {
        await ActAsUserAsync(Scoped);
        var refused = Assert.Throws<EntityWriteRefusedException>(CreateRootEntity);
        Assert.Equal(EntityWriteErrors.RootRequiresGlobalScope, refused.Error);

        await ActAsUserAsync(GlobalByRole);
        CreateRootEntity();
    }

    [Fact]
    public async Task TestTheRiskContextPolicyAdmitsAHolderOfGlobalScope()
    {
        await ActAsUserAsync(Unassigned);
        Assert.Equal(EntityWriteErrors.RiskContextRequiresGlobalScope, Assert.Throws<EntityWriteRefusedException>(() =>
            RiskContextWritePolicy.Enforce(true, _dal.GetCurrentEntityScope(), [UnitA], "criticality")).Error);

        await ActAsUserAsync(GlobalDirect);
        RiskContextWritePolicy.Enforce(true, _dal.GetCurrentEntityScope(), [UnitA], "criticality");
    }

    // --- work run later on a user's behalf (UserEntityScopeResolver) ---------------------------------------------

    [Fact]
    public async Task TestTheResolverGivesAHolderOfGlobalScopeTheUnrestrictedScope()
    {
        var resolver = new UserEntityScopeResolver(_dal, GetService<IPermissionsService>());

        Assert.Same(EntityScope.Unrestricted, await resolver.ResolveAsync(GlobalByRole));
        Assert.Same(EntityScope.Unrestricted, await resolver.ResolveAsync(GlobalDirect, "riskmanagement"));
        Assert.Same(EntityScope.DenyAll, await resolver.ResolveAsync(Unassigned));
        // Global scope is not a permission: the job's own permission is still required.
        Assert.Null(await resolver.ResolveAsync(GlobalByRole, "reports"));
    }
}
