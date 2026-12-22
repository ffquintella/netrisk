using System;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DAL.Entities;
using JetBrains.Annotations;
using Model.Entities;
using Model.Exceptions;
using Model.Findings;
using ServerServices.Findings;
using ServerServices.Interfaces;
using ServerServices.Services;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Track3;

/// <summary>
/// T583's on-behalf part (S77 G3): who may issue an API token acting as whom. Each refusal branch, each allowed branch,
/// and the service path that throws before anything is written.
/// </summary>
[TestSubject(typeof(ApiTokenOnBehalfPolicy))]
public class ApiTokenOnBehalfPolicyTest : InMemoryServiceTestBase
{
    // Issuers.
    private const int Issuer = 1;              // configuration + riskmanagement, assigned to entity 100
    private const int AdminIssuer = 2;         // admin flag
    private const int RoleAdminIssuer = 3;     // role "Administrator", no flag
    private const int FlaggedRoleIssuer = 4;   // a role flagged admin under another name: not an administrator issuer
    private const int GlobalIssuer = 5;        // configuration + riskmanagement + global_scope

    // Owners.
    private const int Analyst = 10;            // riskmanagement, assigned to 101 (child of 100)
    private const int AdminOwner = 11;         // admin flag
    private const int RoleAdminOwner = 12;     // role "Administrator"
    private const int FlaggedRoleOwner = 13;   // role flagged admin under another name
    private const int Deleter = 14;            // riskmanagement + delete_risk
    private const int RoleDeleter = 15;        // delete_risk through a role
    private const int GlobalOwner = 16;        // global_scope key
    private const int Outsider = 17;           // riskmanagement, assigned to 200 (another root)
    private const int RevokedOutsider = 18;    // assignment on 200 revoked
    private const int Disabled = 19;
    private const int Unassigned = 21;         // riskmanagement, no assignment
    private const int Unknown = 999;

    public ApiTokenOnBehalfPolicyTest()
    {
        Seed(db =>
        {
            var configuration = Permission(1, "configuration");
            var riskManagement = Permission(2, "riskmanagement");
            var deleteRisk = Permission(3, "delete_risk");
            var globalScope = Permission(4, GlobalScopePermission.PermissionKey);
            // Held by everyone, so the subset relations below are unchanged: vulnerabilities:read requires it, and since
            // T587 a request naming no permissions is delegated its scopes' required keys.
            var vulnerabilities = Permission(5, "vulnerabilities");
            db.Permissions.AddRange(configuration, riskManagement, deleteRisk, globalScope, vulnerabilities);

            db.Roles.Add(new Role { Value = 1, Name = "Administrator", Admin = true });
            db.Roles.Add(new Role { Value = 2, Name = "Superusers", Admin = true });
            var deleters = new Role { Value = 3, Name = "Deleters" };
            deleters.Permissions.Add(deleteRisk);
            db.Roles.Add(deleters);

            db.Users.AddRange(
                NewUser(Issuer, vulnerabilities, configuration, riskManagement),
                NewUser(AdminIssuer, vulnerabilities, configuration).With(u => u.Admin = true),
                NewUser(RoleAdminIssuer, vulnerabilities, configuration).With(u => u.RoleId = 1),
                NewUser(FlaggedRoleIssuer, vulnerabilities, configuration, riskManagement).With(u => u.RoleId = 2),
                NewUser(GlobalIssuer, vulnerabilities, configuration, riskManagement, globalScope),
                NewUser(Analyst, vulnerabilities, riskManagement),
                NewUser(AdminOwner, vulnerabilities).With(u => u.Admin = true),
                NewUser(RoleAdminOwner, vulnerabilities).With(u => u.RoleId = 1),
                NewUser(FlaggedRoleOwner, vulnerabilities).With(u => u.RoleId = 2),
                NewUser(Deleter, vulnerabilities, riskManagement, deleteRisk),
                NewUser(RoleDeleter, vulnerabilities, riskManagement).With(u => u.RoleId = 3),
                NewUser(GlobalOwner, vulnerabilities, globalScope),
                NewUser(Outsider, vulnerabilities, riskManagement),
                NewUser(RevokedOutsider, vulnerabilities, riskManagement),
                NewUser(Disabled, vulnerabilities, riskManagement).With(u => u.Enabled = false),
                NewUser(Unassigned, vulnerabilities, riskManagement));

            db.Entities.AddRange(Entity(100, null), Entity(101, 100), Entity(200, null));
            db.UserEntityRoles.AddRange(
                Assignment(1, Issuer, 100), Assignment(2, Analyst, 101), Assignment(3, Outsider, 200),
                Assignment(4, RevokedOutsider, 200, revoked: true), Assignment(5, FlaggedRoleIssuer, 100));
        });
    }

    private static Permission Permission(int id, string key) =>
        new() { Id = id, Key = key, Name = key, Description = key, Order = id };

    private static User NewUser(int id, params Permission[] permissions)
    {
        var user = new User
        {
            Value = id, Enabled = true, Login = $"user{id}", Name = $"User {id}", Email = $"user{id}@example.invalid",
            Type = "local", Salt = "s", Password = Encoding.UTF8.GetBytes("p")
        };
        foreach (var permission in permissions) user.Permissions.Add(permission);
        return user;
    }

    private static Entity Entity(int id, int? parent) => new()
    {
        Id = id, DefinitionName = "unit", DefinitionVersion = "1", Status = "active", Parent = parent,
        Created = DateTime.UtcNow, Updated = DateTime.UtcNow
    };

    private static UserEntityRole Assignment(int id, int userId, int entityId, bool revoked = false) => new()
    {
        Id = id, UserId = userId, EntityId = entityId, RoleId = 1, CreatedAt = DateTime.UtcNow,
        RevokedAt = revoked ? DateTime.UtcNow : null
    };

    private Task<ApiTokenOnBehalfDecision> Evaluate(int issuer, int owner) =>
        ApiTokenOnBehalfPolicy.EvaluateAsync(GetService<IDalService>(), issuer, owner);

    // --- refusals ----------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(Issuer, Unknown)]
    [InlineData(Issuer, Disabled)]
    [InlineData(AdminIssuer, Unknown)]
    [InlineData(AdminIssuer, Disabled)]
    public async Task TestAnUnknownOrDisabledOwnerIsUnavailableEvenToAnAdministrator(int issuer, int owner)
    {
        Assert.Equal(ApiTokenOnBehalfDecision.OwnerUnavailable, await Evaluate(issuer, owner));
    }

    [Theory]
    [InlineData(AdminOwner)]
    [InlineData(RoleAdminOwner)]
    [InlineData(FlaggedRoleOwner)]
    public async Task TestANonAdministratorMayNotIssueForAnAdministrator(int owner)
    {
        Assert.Equal(ApiTokenOnBehalfDecision.OwnerIsAdministrator, await Evaluate(Issuer, owner));
    }

    /// <summary>A role flagged admin under another name gives its members no admin-only action, so no issuer rights.</summary>
    [Fact]
    public async Task TestARoleFlaggedAdminUnderAnotherNameDoesNotMakeAnAdministratorIssuer()
    {
        Assert.Equal(ApiTokenOnBehalfDecision.OwnerIsAdministrator, await Evaluate(FlaggedRoleIssuer, AdminOwner));
    }

    [Theory]
    [InlineData(Deleter)]
    [InlineData(RoleDeleter)]
    [InlineData(GlobalOwner)]
    public async Task TestAnOwnerHoldingAPermissionTheIssuerLacksIsRefused(int owner)
    {
        Assert.Equal(ApiTokenOnBehalfDecision.OwnerHoldsPermissionIssuerLacks, await Evaluate(Issuer, owner));
    }

    [Fact]
    public async Task TestAnOwnerAssignedOutsideTheIssuersSubtreeIsRefused()
    {
        Assert.Equal(ApiTokenOnBehalfDecision.OwnerScopeWiderThanIssuer, await Evaluate(Issuer, Outsider));
    }

    /// <summary>The issuer's own scope must not hide the owner's assignment and so make the owner look narrower.</summary>
    [Fact]
    public async Task TestTheOwnersScopeIsReadOutsideTheCallersEntityScope()
    {
        ScopeTo(100, 101);

        Assert.Equal(ApiTokenOnBehalfDecision.OwnerScopeWiderThanIssuer, await Evaluate(Issuer, Outsider));
    }

    // --- allowed -----------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(Issuer)]
    [InlineData(Unknown)]
    public async Task TestIssuingForOneselfIsAlwaysAllowed(int self)
    {
        Assert.Equal(ApiTokenOnBehalfDecision.Allowed, await Evaluate(self, self));
    }

    [Theory]
    [InlineData(Analyst)]          // a descendant of the issuer's entity
    [InlineData(RevokedOutsider)]  // a revoked assignment grants nothing
    [InlineData(Unassigned)]       // no assignment: sees nothing
    public async Task TestALesserOwnerInsideTheIssuersScopeIsAllowed(int owner)
    {
        Assert.Equal(ApiTokenOnBehalfDecision.Allowed, await Evaluate(Issuer, owner));
    }

    [Fact]
    public async Task TestAGlobalScopeIssuerMayIssueForAnOwnerAnywhere()
    {
        Assert.Equal(ApiTokenOnBehalfDecision.Allowed, await Evaluate(GlobalIssuer, Outsider));
        Assert.Equal(ApiTokenOnBehalfDecision.Allowed, await Evaluate(GlobalIssuer, GlobalOwner));
    }

    [Theory]
    [InlineData(AdminIssuer, AdminOwner)]
    [InlineData(AdminIssuer, RoleAdminOwner)]
    [InlineData(AdminIssuer, Deleter)]
    [InlineData(AdminIssuer, Outsider)]
    [InlineData(RoleAdminIssuer, AdminOwner)]
    [InlineData(RoleAdminIssuer, Deleter)]
    public async Task TestAnAdministratorMayIssueForAnyEnabledUser(int issuer, int owner)
    {
        Assert.Equal(ApiTokenOnBehalfDecision.Allowed, await Evaluate(issuer, owner));
    }

    // --- through the service -----------------------------------------------------------------------------------------

    private int TokenCount()
    {
        using var db = OpenContext();
        return db.ApiTokens.Count();
    }

    [Theory]
    [InlineData(AdminOwner, ApiTokenOnBehalfDecision.OwnerIsAdministrator, 403,
        ApiTokenIssuanceRefusedException.OwnerMorePrivilegedError)]
    [InlineData(Deleter, ApiTokenOnBehalfDecision.OwnerHoldsPermissionIssuerLacks, 403,
        ApiTokenIssuanceRefusedException.OwnerMorePrivilegedError)]
    [InlineData(Outsider, ApiTokenOnBehalfDecision.OwnerScopeWiderThanIssuer, 403,
        ApiTokenIssuanceRefusedException.OwnerMorePrivilegedError)]
    [InlineData(Unknown, ApiTokenOnBehalfDecision.OwnerUnavailable, 400,
        ApiTokenIssuanceRefusedException.OwnerUnavailableError)]
    public async Task TestARefusedRequestThrowsAndWritesNothing(int owner, ApiTokenOnBehalfDecision decision, int status,
        string error)
    {
        var refused = await Assert.ThrowsAsync<ApiTokenIssuanceRefusedException>(() =>
            GetService<IApiTokensService>().IssueRequestedAsync(Issuer, owner, "pipeline",
                ApiTokenScopes.VulnerabilitiesRead));

        Assert.Equal(decision, refused.Decision);
        Assert.Equal(status, refused.StatusCode);
        Assert.Equal(error, refused.Error);
        Assert.Equal(0, TokenCount());
    }

    /// <summary>The three "more privileged" refusals read the same, so the answer does not say what the owner holds.</summary>
    [Fact]
    public void TestTheMorePrivilegedRefusalsAreIndistinguishable()
    {
        var messages = new[]
        {
            ApiTokenOnBehalfDecision.OwnerIsAdministrator, ApiTokenOnBehalfDecision.OwnerHoldsPermissionIssuerLacks,
            ApiTokenOnBehalfDecision.OwnerScopeWiderThanIssuer
        }.Select(d => new ApiTokenIssuanceRefusedException(d)).Select(e => (e.Error, e.StatusCode, e.Message)).Distinct();

        Assert.Single(messages);
    }

    [Fact]
    public async Task TestAnAllowedRequestIssuesATokenActingAsTheOwner()
    {
        var issued = await GetService<IApiTokensService>().IssueRequestedAsync(Issuer, Analyst, "pipeline",
            ApiTokenScopes.VulnerabilitiesRead);

        await using var db = OpenContext();
        var token = db.ApiTokens.Single(t => t.Id == issued.Id);
        Assert.Equal(Analyst, token.UserId);
        Assert.Equal(Issuer, token.CreatedById);
    }

    [Fact]
    public async Task TestARequestNamingNoOwnerIssuesForTheIssuer()
    {
        var issued = await GetService<IApiTokensService>().IssueRequestedAsync(Issuer, null, "pipeline",
            ApiTokenScopes.VulnerabilitiesRead);

        await using var db = OpenContext();
        Assert.Equal(Issuer, db.ApiTokens.Single(t => t.Id == issued.Id).UserId);
    }

    /// <summary>The request's own validation is unchanged: still invalid_parameter, still nothing written.</summary>
    [Fact]
    public async Task TestTheRequestIsStillValidatedAfterTheOwnerIsAllowed()
    {
        await Assert.ThrowsAsync<InvalidParameterException>(() =>
            GetService<IApiTokensService>().IssueRequestedAsync(Issuer, Analyst, "pipeline", ""));
        Assert.Equal(0, TokenCount());
    }
}

internal static class OnBehalfUserExtensions
{
    public static User With(this User user, Action<User> change)
    {
        change(user);
        return user;
    }
}
