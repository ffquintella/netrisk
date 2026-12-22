using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using API.Controllers;
using API.Tests.Mock;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Model.Exceptions;
using Model.Findings;
using NSubstitute;
using ServerServices.Findings;
using ServerServices.Interfaces;
using ServerServices.Services;
using Xunit;

namespace API.Tests.APITests;

/// <summary>
/// T583's on-behalf part (S77 G3): <c>POST /ApiTokens</c> with <c>ActsAsUserId</c>, over the real token service and an
/// in-memory store. The controller only maps the rule's outcome; the rule itself is covered in ServerServices.Tests.
/// </summary>
[TestSubject(typeof(ApiTokensController))]
public class ApiTokensControllerTest : BaseControllerTest
{
    private const int IssuerId = 1;
    private const int AdministratorId = 2;
    private const int RoleAdministratorId = 3;
    private const int AnalystId = 4;
    private const int DeleterId = 5;
    private const int DisabledId = 6;
    private const int OutsiderId = 7;
    private const int UnknownId = 999;

    private readonly InMemoryDalService _dal = new($"{nameof(ApiTokensControllerTest)}-{Guid.NewGuid()}");

    public ApiTokensControllerTest()
    {
        using var db = _dal.GetContext();

        var configuration = Permission(1, "configuration");
        var riskManagement = Permission(2, "riskmanagement");
        var deleteRisk = Permission(3, "delete_risk");
        // Held by everyone, so the on-behalf relations are unchanged: vulnerabilities:read requires it, and since T587 a
        // request naming no permissions is delegated its scopes' required keys.
        var vulnerabilities = Permission(4, "vulnerabilities");
        db.Permissions.AddRange(configuration, riskManagement, deleteRisk, vulnerabilities);

        var administrators = new Role { Value = 1, Name = "Administrator", Admin = true };
        db.Roles.Add(administrators);

        db.Users.AddRange(
            NewUser(IssuerId, "issuer", vulnerabilities, configuration, riskManagement),
            NewUser(AdministratorId, "admin", vulnerabilities, configuration).With(u => u.Admin = true),
            NewUser(RoleAdministratorId, "roleadmin", vulnerabilities).With(u => u.RoleId = 1),
            NewUser(AnalystId, "analyst", vulnerabilities, riskManagement),
            NewUser(DeleterId, "deleter", vulnerabilities, riskManagement, deleteRisk),
            NewUser(DisabledId, "departed", vulnerabilities, riskManagement).With(u => u.Enabled = false),
            NewUser(OutsiderId, "outsider", vulnerabilities, riskManagement));

        // The issuer sees entity 100 and its child 101; 200 is another root.
        db.Entities.AddRange(Entity(100, null), Entity(101, 100), Entity(200, null));
        db.UserEntityRoles.AddRange(
            Assignment(1, IssuerId, 100), Assignment(2, AnalystId, 101), Assignment(3, OutsiderId, 200));

        db.SaveChanges();
    }

    private static Permission Permission(int id, string key) =>
        new() { Id = id, Key = key, Name = key, Description = key, Order = id };

    private static User NewUser(int id, string login, params Permission[] permissions)
    {
        var user = new User
        {
            Value = id, Enabled = true, Lockout = 0, Login = login, Name = login, Email = $"{login}@example.invalid",
            Type = "local", Password = "secret"u8.ToArray()
        };
        foreach (var permission in permissions) user.Permissions.Add(permission);
        return user;
    }

    private static Entity Entity(int id, int? parent) => new()
    {
        Id = id, DefinitionName = "unit", DefinitionVersion = "1", Status = "active", Parent = parent,
        Created = DateTime.UtcNow, Updated = DateTime.UtcNow
    };

    private static UserEntityRole Assignment(int id, int userId, int entityId) =>
        new() { Id = id, UserId = userId, EntityId = entityId, RoleId = 1, CreatedAt = DateTime.UtcNow };

    /// <summary>The controller as <paramref name="callerLogin"/> calls it, over the real token service.</summary>
    private ApiTokensController ControllerAs(string callerLogin)
    {
        var accessor = new HttpContextAccessor
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, callerLogin)], "Bearer"))
            }
        };
        var users = new UsersService(_dal, NullLoggerFactory.Instance, Substitute.For<IRolesService>(),
            Substitute.For<IPermissionsService>());

        return ResolveController<ApiTokensController>(services =>
        {
            services.AddSingleton<IHttpContextAccessor>(accessor);
            services.AddSingleton<IUsersService>(users);
            services.AddSingleton<IApiTokensService>(new ApiTokensService(Serilog.Core.Logger.None, _dal));
        });
    }

    private static ApiTokenIssueRequest Request(int? actsAs) =>
        new() { Name = "pipeline", Scopes = ApiTokenScopes.VulnerabilitiesRead, ActsAsUserId = actsAs };

    private int TokenCount()
    {
        using var db = _dal.GetContext();
        return db.ApiTokens.Count();
    }

    private static void AssertRefused<T>(ActionResult<T> result, int status, string error)
    {
        var refused = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(status, refused.StatusCode);
        Assert.Contains(error, refused.Value!.ToString());
    }

    /// <summary>[R] G3: a non-administrator holder of <c>configuration</c> may not mint a token acting as an administrator.</summary>
    [Fact]
    public async Task TestOnBehalfOfAnAdministratorIsRefusedToANonAdministrator()
    {
        var result = await ControllerAs("issuer").Issue(Request(AdministratorId));

        AssertRefused(result, StatusCodes.Status403Forbidden, ApiTokenIssuanceRefusedException.OwnerMorePrivilegedError);
        Assert.Equal(0, TokenCount());
    }

    /// <summary>[R] A member of the seeded <c>Administrator</c> role is an administrator owner too (G2's other half).</summary>
    [Fact]
    public async Task TestOnBehalfOfAnAdministratorRoleMemberIsRefusedToANonAdministrator()
    {
        var result = await ControllerAs("issuer").Issue(Request(RoleAdministratorId));

        AssertRefused(result, StatusCodes.Status403Forbidden, ApiTokenIssuanceRefusedException.OwnerMorePrivilegedError);
        Assert.Equal(0, TokenCount());
    }

    /// <summary>[R] An unknown owner was a foreign-key failure answered 500 (in this store, a token for nobody); now 400.</summary>
    [Fact]
    public async Task TestOnBehalfOfAnUnknownUserIs400()
    {
        var result = await ControllerAs("issuer").Issue(Request(UnknownId));

        AssertRefused(result, StatusCodes.Status400BadRequest, ApiTokenIssuanceRefusedException.OwnerUnavailableError);
        Assert.Equal(0, TokenCount());
    }

    /// <summary>[R] A disabled owner gets the unknown owner's answer, word for word.</summary>
    [Fact]
    public async Task TestOnBehalfOfADisabledUserIs400LikeAnUnknownOne()
    {
        var disabled = await ControllerAs("issuer").Issue(Request(DisabledId));
        var unknown = await ControllerAs("issuer").Issue(Request(UnknownId));

        AssertRefused(disabled, StatusCodes.Status400BadRequest, ApiTokenIssuanceRefusedException.OwnerUnavailableError);
        Assert.Equal(((ObjectResult)unknown.Result!).Value!.ToString(), ((ObjectResult)disabled.Result!).Value!.ToString());
        Assert.Equal(0, TokenCount());
    }

    /// <summary>[R] An owner holding a permission the issuer lacks, or an entity outside the issuer's scope: 403.</summary>
    [Theory]
    [InlineData(DeleterId)]
    [InlineData(OutsiderId)]
    public async Task TestOnBehalfOfAMorePrivilegedUserIsRefused(int ownerId)
    {
        var result = await ControllerAs("issuer").Issue(Request(ownerId));

        AssertRefused(result, StatusCodes.Status403Forbidden, ApiTokenIssuanceRefusedException.OwnerMorePrivilegedError);
        Assert.Equal(0, TokenCount());
    }

    /// <summary>An owner within the issuer's permissions and scope is issued, and the token acts as that owner.</summary>
    [Fact]
    public async Task TestOnBehalfOfALesserUserIsIssued()
    {
        var result = await ControllerAs("issuer").Issue(Request(AnalystId));

        Assert.IsType<CreatedResult>(result.Result);
        await using var db = _dal.GetContext();
        var token = Assert.Single(db.ApiTokens);
        Assert.Equal(AnalystId, token.UserId);
        Assert.Equal(IssuerId, token.CreatedById);
    }

    /// <summary>An administrator may issue for any enabled user, an administrator included.</summary>
    [Theory]
    [InlineData(RoleAdministratorId)]
    [InlineData(DeleterId)]
    [InlineData(OutsiderId)]
    public async Task TestAnAdministratorMayIssueForAnyEnabledUser(int ownerId)
    {
        Assert.IsType<CreatedResult>((await ControllerAs("admin").Issue(Request(ownerId))).Result);
    }

    /// <summary>...but not for an unknown one, which is still 400, not 500.</summary>
    [Fact]
    public async Task TestAnAdministratorIssuingForAnUnknownUserIs400()
    {
        AssertRefused(await ControllerAs("admin").Issue(Request(UnknownId)), StatusCodes.Status400BadRequest,
            ApiTokenIssuanceRefusedException.OwnerUnavailableError);
    }

    /// <summary>Issuing for oneself is unchanged, whether the id is omitted or names the caller.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData(IssuerId)]
    public async Task TestIssuingForOneselfIsUnchanged(int? actsAs)
    {
        var result = await ControllerAs("issuer").Issue(Request(actsAs));

        Assert.IsType<CreatedResult>(result.Result);
        await using var db = _dal.GetContext();
        Assert.Equal(IssuerId, Assert.Single(db.ApiTokens).UserId);
    }

    /// <summary>The request's own validation still answers 400 invalid_parameter for oneself.</summary>
    [Fact]
    public async Task TestAnInvalidRequestIsStillABadRequest()
    {
        var result = await ControllerAs("issuer").Issue(new ApiTokenIssueRequest { Name = "x", Scopes = "" });

        Assert.IsType<BadRequestObjectResult>(result.Result);
    }

    // --- binding (G4) and delegation (D3), as the endpoint answers them -------------------------------------------

    private static ApiTokenIssueRequest Bound(int? actsAs, int entityId) =>
        new() { Name = "pipeline", Scopes = ApiTokenScopes.VulnerabilitiesRead, ActsAsUserId = actsAs, EntityId = entityId };

    /// <summary>
    /// [R] G4: a binding outside the issuer's scope is 403 <c>entity_outside_scope</c>, and a missing id answers word for
    /// word the same, so the endpoint cannot be used to probe which entity ids exist.
    /// </summary>
    [Fact]
    public async Task TestABindingOutsideTheIssuersScopeIs403LikeAMissingEntity()
    {
        var foreign = await ControllerAs("issuer").Issue(Bound(null, 200));
        var missing = await ControllerAs("issuer").Issue(Bound(null, 999));

        AssertRefused(foreign, StatusCodes.Status403Forbidden, ApiTokenIssuanceRefusedException.EntityOutsideScopeError);
        Assert.Equal(((ObjectResult)foreign.Result!).Value!.ToString(), ((ObjectResult)missing.Result!).Value!.ToString());
        Assert.Equal(0, TokenCount());
    }

    /// <summary>[R] G4: inside the issuer's scope but outside the owner's is refused too.</summary>
    [Fact]
    public async Task TestABindingOutsideTheOwnersScopeIs403()
    {
        AssertRefused(await ControllerAs("issuer").Issue(Bound(AnalystId, 100)), StatusCodes.Status403Forbidden,
            ApiTokenIssuanceRefusedException.EntityOutsideScopeError);
        Assert.Equal(0, TokenCount());
    }

    /// <summary>A binding inside both scopes is created and marked bound.</summary>
    [Fact]
    public async Task TestABindingInsideBothScopesIsCreated()
    {
        Assert.IsType<CreatedResult>((await ControllerAs("issuer").Issue(Bound(AnalystId, 101))).Result);

        await using var db = _dal.GetContext();
        var token = Assert.Single(db.ApiTokens);
        Assert.Equal(101, token.EntityId);
        Assert.True(token.IsEntityBound);
    }

    /// <summary>[R] D3 rule 1: a delegated key the owner does not hold is 403 <c>permission_not_delegable</c>.</summary>
    [Fact]
    public async Task TestADelegatedPermissionTheOwnerLacksIs403()
    {
        var request = Request(AnalystId);
        request.Permissions = ["configuration"];

        AssertRefused(await ControllerAs("issuer").Issue(request), StatusCodes.Status403Forbidden,
            ApiTokenIssuanceRefusedException.PermissionNotDelegableError);
        Assert.Equal(0, TokenCount());
    }

    /// <summary>A delegation both hold is created as a delegated token.</summary>
    [Fact]
    public async Task TestADelegationBothHoldIsCreatedDelegated()
    {
        var request = Request(AnalystId);
        request.Permissions = ["vulnerabilities"];

        Assert.IsType<CreatedResult>((await ControllerAs("issuer").Issue(request)).Result);

        await using var db = _dal.GetContext();
        Assert.False(Assert.Single(db.ApiTokens).InheritsUserPermissions);
        Assert.Single(db.ApiTokenPermissions);
    }

    /// <summary>
    /// [R] T587 (S77 D8): an older desktop's body names no permissions; the token is still issued, delegated its scopes'
    /// required keys rather than every permission of its owner.
    /// </summary>
    [Fact]
    public async Task TestAnOlderDesktopsRequestIsIssuedDelegatedWithItsScopesRequiredKeys()
    {
        Assert.IsType<CreatedResult>((await ControllerAs("issuer").Issue(Request(AnalystId))).Result);

        await using var db = _dal.GetContext();
        var token = Assert.Single(db.ApiTokens);
        Assert.False(token.InheritsUserPermissions);
        Assert.Equal(4, Assert.Single(db.ApiTokenPermissions).PermissionId);
    }

    /// <summary>[R] T587, D3 rule 2: a permission no chosen scope uses is a 400 naming it, and nothing is written.</summary>
    [Fact]
    public async Task TestAPermissionNoChosenScopeUsesIs400()
    {
        var request = Request(AnalystId);
        request.Permissions = ["vulnerabilities", "riskmanagement"];

        AssertRefused(await ControllerAs("issuer").Issue(request), StatusCodes.Status400BadRequest,
            ApiTokenIssuanceRefusedException.PermissionNotUsedByScopeError);
        Assert.Equal(0, TokenCount());
    }

    // --- T590 (S77 D7, D8): lifetime, lists, rotation, revocation reason, catalogue, delegable -------------------------

    private static T OkValue<T>(ActionResult<T> result) => Assert.IsType<T>(Assert.IsType<OkObjectResult>(result.Result).Value);

    private ApiTokensService Service() => new(Serilog.Core.Logger.None, _dal);

    /// <summary>[R] D8: an older desktop's body names no expiry; the token gets the default lifetime and the answer says so.</summary>
    [Fact]
    public async Task TestAnOlderDesktopsRequestGetsTheDefaultLifetime()
    {
        var issued = Assert.IsType<IssuedApiToken>(
            Assert.IsType<CreatedResult>((await ControllerAs("issuer").Issue(Request(null))).Result).Value);

        Assert.True(issued.ExpiryDefaulted);
        Assert.InRange(issued.ExpiresAt!.Value, DateTime.UtcNow.AddDays(89), DateTime.UtcNow.AddDays(91));
    }

    /// <summary>[R] D8: the list filters by owner and by state, and each view carries its state, owner and issuer.</summary>
    [Fact]
    public async Task TestTheListFiltersByOwnerAndState()
    {
        var analysts = await Service().IssueRequestedAsync(IssuerId, AnalystId, "analysts", ApiTokenScopes.VulnerabilitiesRead);
        var soon = await Service().IssueRequestedAsync(IssuerId, null, "soon", ApiTokenScopes.VulnerabilitiesRead,
            DateTime.UtcNow.AddDays(3));
        var revoked = await Service().IssueRequestedAsync(IssuerId, null, "revoked", ApiTokenScopes.VulnerabilitiesRead);
        await Service().RevokeAsync(revoked.Id, IssuerId);
        var controller = ControllerAs("issuer");

        var byOwner = Assert.Single(OkValue(await controller.GetAll(userId: AnalystId)));
        Assert.Equal(analysts.Id, byOwner.Id);
        Assert.Equal(("analyst", "issuer", ApiTokenState.Active), (byOwner.UserLogin, byOwner.CreatedByLogin, byOwner.State));

        Assert.Equal([soon.Id], OkValue(await controller.GetAll(state: ApiTokenState.ExpiringSoon)).Select(v => v.Id));
        Assert.Equal([revoked.Id], OkValue(await controller.GetAll(state: ApiTokenState.Revoked)).Select(v => v.Id));
        Assert.DoesNotContain(OkValue(await controller.GetAll()), v => v.Id == revoked.Id);
    }

    /// <summary>[R] D8: one token, with the keys it carries now; an unknown id is 404.</summary>
    [Fact]
    public async Task TestOneTokenCarriesItsEffectivePermissions()
    {
        var issued = await Service().IssueRequestedAsync(IssuerId, AnalystId, "analysts", ApiTokenScopes.VulnerabilitiesRead);
        var controller = ControllerAs("issuer");

        var view = OkValue(await controller.GetOne(issued.Id));
        Assert.Equal(["vulnerabilities"], view.DelegatedPermissions);
        Assert.Equal(["vulnerabilities"], view.EffectivePermissions);
        Assert.Empty(view.DormantPermissions!);
        Assert.False(view.InheritsUserPermissions);

        Assert.IsType<NotFoundResult>((await controller.GetOne(9999)).Result);
    }

    /// <summary>[R] D7: rotation through the administration answers the new secret, the link and the overlap; 404 for an unknown id.</summary>
    [Fact]
    public async Task TestRotationIsLinkedAndOverlapped()
    {
        var issued = await Service().IssueRequestedAsync(IssuerId, AnalystId, "analysts", ApiTokenScopes.VulnerabilitiesRead);
        var controller = ControllerAs("issuer");

        var rotated = OkValue(await controller.Rotate(issued.Id));

        Assert.Equal(issued.Id, rotated.ReplacesTokenId);
        Assert.InRange(rotated.ReplacedTokenExpiresAt!.Value, DateTime.UtcNow.AddHours(23), DateTime.UtcNow.AddHours(25));
        await using (var db = _dal.GetContext())
            Assert.Equal(AnalystId, db.ApiTokens.Single(t => t.Id == rotated.Id).UserId);

        Assert.IsType<NotFoundResult>((await controller.Rotate(9999)).Result);
        AssertRefused(await controller.Rotate(issued.Id), StatusCodes.Status409Conflict,
            ApiTokenIssuanceRefusedException.TokenNotRotatableError);
    }

    /// <summary>[R] G3 at rotation: a non-administrator may not rotate a token acting as an administrator.</summary>
    [Fact]
    public async Task TestRotatingATokenOfAMorePrivilegedOwnerIsRefused()
    {
        // An explicit list: derived, an unbound administrator's token would also ask for global_scope, not seeded here.
        var admins = await Service().IssueRequestedAsync(AdministratorId, null, "admins", ApiTokenScopes.VulnerabilitiesRead,
            permissions: ["vulnerabilities"]);

        AssertRefused(await ControllerAs("issuer").Rotate(admins.Id), StatusCodes.Status403Forbidden,
            ApiTokenIssuanceRefusedException.OwnerMorePrivilegedError);
        Assert.Equal(1, TokenCount());
    }

    /// <summary>[R] D8: the revocation records the reason given, by hand without one; <c>Rotated</c> is refused 400.</summary>
    [Fact]
    public async Task TestRevocationRecordsTheGivenReason()
    {
        var byPolicy = await Service().IssueRequestedAsync(IssuerId, null, "a", ApiTokenScopes.VulnerabilitiesRead);
        var byHand = await Service().IssueRequestedAsync(IssuerId, null, "b", ApiTokenScopes.VulnerabilitiesRead);
        var controller = ControllerAs("issuer");

        var policy = OkValue(await controller.Revoke(byPolicy.Id,
            new ApiTokenRevokeRequest { Reason = DAL.Enums.ApiTokenRevocationReason.Policy }));
        var manual = OkValue(await controller.Revoke(byHand.Id));

        Assert.Equal(DAL.Enums.ApiTokenRevocationReason.Policy, policy.RevocationReason);
        Assert.Equal(DAL.Enums.ApiTokenRevocationReason.Manual, manual.RevocationReason);

        var third = await Service().IssueRequestedAsync(IssuerId, null, "c", ApiTokenScopes.VulnerabilitiesRead);
        Assert.IsType<BadRequestObjectResult>((await controller.Revoke(third.Id,
            new ApiTokenRevokeRequest { Reason = DAL.Enums.ApiTokenRevocationReason.Rotated })).Result);
    }

    /// <summary>[R] D8: the scope catalogue, without the system scope, <c>risks:read</c> flagged as declared by no action.</summary>
    [Fact]
    public void TestTheScopeCatalogueOmitsTheSystemScope()
    {
        var catalogue = OkValue(ControllerAs("issuer").GetScopeCatalog());

        Assert.DoesNotContain(catalogue, s => s.Name == ApiTokenScopes.PluginsSync);
        Assert.Contains(catalogue, s => s.Name == ApiTokenScopes.HostsWrite && s.Required.Contains("hosts_create"));
        Assert.True(catalogue.Single(s => s.Name == ApiTokenScopes.RisksRead).DeclaredByNoAction);
    }

    /// <summary>[R] D8: what the caller may delegate to another user's token; refused as issuing would be.</summary>
    [Fact]
    public async Task TestDelegableForAnotherUser()
    {
        var controller = ControllerAs("issuer");

        var analyst = OkValue(await controller.GetDelegable(AnalystId));
        Assert.Equal(AnalystId, analyst.UserId);
        Assert.Equal(["vulnerabilities"], analyst.Permissions.Select(p => p.Key));

        var refused = Assert.IsType<ObjectResult>((await controller.GetDelegable(AdministratorId)).Result);
        Assert.Equal(StatusCodes.Status403Forbidden, refused.StatusCode);
    }
}

internal static class UserTestExtensions
{
    public static User With(this User user, Action<User> change)
    {
        change(user);
        return user;
    }
}
