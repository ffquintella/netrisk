using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Threading.Tasks;
using API.Controllers;
using API.Security;
using API.Tests.Mock;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.EntityFrameworkCore;
using Model.Entities;
using Model.Findings;
using NSubstitute;
using ServerServices.Interfaces;
using ServerServices.Security;
using ServerServices.Services;
using Xunit;

namespace API.Tests.Security;

/// <summary>
/// The principal an API token signs in as must resolve, everywhere downstream, to the user the token belongs to.
///
/// Downstream code resolves "the current user" by <em>login</em> from the name claim — <see cref="ApiBaseController"/>
/// through <c>UserHelper.GetUserName</c> and <c>IUsersService.GetUserAsync</c>, and <see cref="ValidUserRequirementHandler"/>
/// on every policy — which is what the Basic and JWT handlers put there. The token handler used to put the owner's
/// <em>display name</em> there instead, so a token only worked when the two happened to be equal, and a token whose owner's
/// display name was another user's login acted as that other user (THREAT_MODEL "Open", S53 §11 defect 1).
///
/// These tests run the real handler and resolve its principal through the real downstream code over an in-memory store,
/// rather than asserting on the claim alone: the defect was a disagreement between the two ends.
/// </summary>
[TestSubject(typeof(ApiTokenAuthenticationHandler))]
public class ApiTokenAuthenticationHandlerTest
{
    private const string PresentedToken = ApiToken.SecretPrefix + "k1_secret";

    private const int OwnerId = 10;
    private const int OtherUserId = 20;

    private readonly InMemoryDalService _dal = new(Guid.NewGuid().ToString());
    private readonly IUsersService _usersService;
    private readonly IApiTokensService _tokensService = Substitute.For<IApiTokensService>();

    /// <summary>The handler reads the owner's permissions from the store, through the principal cache.</summary>
    private const int RiskManagementId = 1;

    private readonly PrincipalCache _principalCache = new(TimeSpan.FromSeconds(30));

    public ApiTokenAuthenticationHandlerTest()
    {
        var permissions = Substitute.For<IPermissionsService>();
        permissions.GetUserPermissionsAsync(Arg.Any<User>()).Returns(new List<string> { "riskmanagement" });

        _usersService = new UsersService(_dal, NullLoggerFactory.Instance, Substitute.For<IRolesService>(), permissions);

        using var db = _dal.GetContext();
        db.Permissions.Add(new Permission
            { Id = RiskManagementId, Key = "riskmanagement", Name = "Risks", Description = "Risks", Order = 1 });
        db.SaveChanges();

        _tokensService.AuthenticateAsync(PresentedToken).Returns(new ApiToken
        {
            Id = 5, KeyId = "k1", Name = "ci", SecretHash = "h", UserId = OwnerId,
            Scopes = ApiTokenScopes.VulnerabilitiesRead
        });
    }

    private void Seed(params User[] users)
    {
        using var db = _dal.GetContext();
        var riskManagement = db.Permissions.Single(p => p.Id == RiskManagementId);
        foreach (var user in users) user.Permissions.Add(riskManagement);
        db.Users.AddRange(users);
        db.SaveChanges();
    }

    private static User NewUser(int id, string login, string displayName) => new()
    {
        Value = id, Enabled = true, Lockout = 0, Login = login, Name = displayName, Email = $"{login}@x.test",
        Type = "local", Password = "secret"u8.ToArray()
    };

    private async Task<AuthenticateResult> AuthenticateResultAsync()
    {
        var options = Substitute.For<IOptionsMonitor<AuthenticationSchemeOptions>>();
        options.Get(Arg.Any<string>()).Returns(new AuthenticationSchemeOptions());

        var handler = new ApiTokenAuthenticationHandler(options, NullLoggerFactory.Instance, UrlEncoder.Default,
            _tokensService, _usersService, new PrincipalResolver(_dal, _principalCache), Serilog.Core.Logger.None);

        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = "Bearer " + PresentedToken;

        await handler.InitializeAsync(
            new AuthenticationScheme(ApiTokenAuthenticationHandler.SchemeName, null, typeof(ApiTokenAuthenticationHandler)),
            context);

        return await handler.AuthenticateAsync();
    }

    private async Task<ClaimsPrincipal> AuthenticateAsync()
    {
        var result = await AuthenticateResultAsync();

        Assert.True(result.Succeeded, result.Failure?.Message);
        return result.Principal!;
    }

    [Fact]
    public async Task TestTokenOwnedByDisabledUserIsRejected()
    {
        var owner = NewUser(OwnerId, "departed", "Departed User");
        owner.Enabled = false;
        Seed(owner);

        var result = await AuthenticateResultAsync();

        Assert.False(result.Succeeded);
        Assert.Equal("Invalid API token", result.Failure?.Message);
        await _tokensService.DidNotReceiveWithAnyArgs().TouchAsync(default, default);
    }

    [Fact]
    public async Task TestTokenOwnedByLockedUserIsRejected()
    {
        var owner = NewUser(OwnerId, "locked", "Locked User");
        owner.Lockout = 1;
        Seed(owner);

        var result = await AuthenticateResultAsync();

        Assert.False(result.Succeeded);
        Assert.Equal("Invalid API token", result.Failure?.Message);
        await _tokensService.DidNotReceiveWithAnyArgs().TouchAsync(default, default);
    }

    /// <summary>
    /// The owner's permissions come from the principal cache, the owner row never does: a token whose owner is disabled
    /// after the first request is refused on the next one, with no invalidation reaching the cache.
    /// </summary>
    [Fact]
    public async Task TestTokenOwnedByAUserDisabledAfterTheFirstRequestIsRejected()
    {
        Seed(NewUser(OwnerId, "analyst", "An Analyst"));
        await AuthenticateAsync();

        await using (var db = _dal.GetContext())
        {
            db.Users.Single(u => u.Value == OwnerId).Enabled = false;
            await db.SaveChangesAsync();
        }

        Assert.True(_principalCache.TryGet(OwnerId, 0, out _));
        var result = await AuthenticateResultAsync();
        Assert.False(result.Succeeded);
        Assert.Equal("Invalid API token", result.Failure?.Message);
    }

    /// <summary>The user <see cref="ApiBaseController.GetUserAsync"/> resolves for this principal — what controllers act as.</summary>
    private async Task<User> ResolveAsControllerAsync(ClaimsPrincipal principal)
    {
        var accessor = new HttpContextAccessor { HttpContext = new DefaultHttpContext { User = principal } };
        return await new ProbeController(accessor, _usersService).ResolveAsync();
    }

    private async Task<bool> PassesValidUserAsync(ClaimsPrincipal principal)
    {
        var requirement = new ValidUserRequirement();
        var context = new AuthorizationHandlerContext(new[] { requirement }, principal, null);
        await new ValidUserRequirementHandler(_dal).HandleAsync(context);
        return context.HasSucceeded;
    }

    private static int Sid(ClaimsPrincipal principal) => int.Parse(principal.FindFirst(ClaimTypes.Sid)!.Value);

    /// <summary>(a) The owner's display name is not their login: the token authenticates and acts as its owner.</summary>
    [Fact]
    public async Task TestTokenWhoseOwnerDisplayNameDiffersFromLoginResolvesToOwner()
    {
        Seed(NewUser(OwnerId, "msilva", "Maria Silva"));

        var principal = await AuthenticateAsync();

        Assert.True(await PassesValidUserAsync(principal));
        var resolved = await ResolveAsControllerAsync(principal);
        Assert.Equal(OwnerId, resolved.Value);

        Assert.Equal("msilva", principal.Identity!.Name);
        Assert.Equal(OwnerId, Sid(principal));
    }

    /// <summary>
    /// (b) The owner's display name is another user's login: the token still acts as its owner and never as that other
    /// user — the name claim and the Sid claim name the same person.
    /// </summary>
    [Fact]
    public async Task TestTokenWhoseOwnerDisplayNameIsAnotherUsersLoginNeverActsAsThatUser()
    {
        Seed(NewUser(OwnerId, "cibot", "victim"), NewUser(OtherUserId, "victim", "Victim Person"));

        var principal = await AuthenticateAsync();

        var resolved = await ResolveAsControllerAsync(principal);
        Assert.NotEqual(OtherUserId, resolved.Value);
        Assert.Equal(OwnerId, resolved.Value);
        Assert.Equal(Sid(principal), resolved.Value);

        Assert.Equal("cibot", principal.Identity!.Name);
    }

    /// <summary>
    /// The token identity keeps what makes it a token: its scheme (which <see cref="RequireApiScopeAttribute"/> keys on), its
    /// scopes and its id — and still never the Admin role, even for an administrator.
    /// </summary>
    [Fact]
    public async Task TestTokenIdentityKeepsSchemeScopesAndWithholdsAdmin()
    {
        var owner = NewUser(OwnerId, "root", "The Administrator");
        owner.Admin = true;
        Seed(owner);

        var principal = await AuthenticateAsync();

        Assert.Equal(ApiTokenAuthenticationHandler.SchemeName, principal.Identity!.AuthenticationType);
        Assert.Equal(new[] { ApiTokenScopes.VulnerabilitiesRead },
            principal.FindAll(ApiTokenAuthenticationHandler.ScopeClaimType).Select(c => c.Value));
        Assert.Equal("5", principal.FindFirst(ApiTokenAuthenticationHandler.TokenIdClaimType)!.Value);
        Assert.False(principal.IsInRole("Admin"));
        Assert.Contains(principal.FindAll("Permission"), c => c.Value == "riskmanagement");
    }

    /// <summary>
    /// T582 (S77 G2): a token carries no role claim at all. The seeded role 1 is named <c>Administrator</c>, which
    /// <see cref="AdminClaims.IsAdministrator"/> — the <c>RequireAdminOnly</c> rule — accepts, so a role-name claim made a
    /// token of any member of that role an administrator although the Admin claim itself was withheld. The owner's
    /// permission keys still come through the role.
    /// </summary>
    [Fact]
    public async Task TestATokenOfAUserInTheAdministratorRoleCarriesNoRoleClaim()
    {
        await using (var db = _dal.GetContext())
        {
            db.Roles.Add(new Role { Value = 1, Name = "Administrator", Admin = true });
            await db.SaveChangesAsync();
        }

        var owner = NewUser(OwnerId, "roleadmin", "A Role Administrator");
        owner.RoleId = 1;
        Seed(owner);

        var principal = await AuthenticateAsync();

        Assert.Empty(principal.FindAll(ClaimTypes.Role));
        Assert.False(AdminClaims.IsAdministrator(principal));
        Assert.Contains(principal.FindAll("Permission"), c => c.Value == "riskmanagement");
        Assert.Equal(OwnerId, Sid(principal));
    }

    /// <summary>
    /// T237 (S39): <c>scope=global</c> is now also what the job host's principal carries, so the request path must not
    /// hand it to a user who is neither an administrator nor a holder of <c>global_scope</c> (T410). Such a user's token
    /// carries its user's entity assignments and no global scope.
    /// </summary>
    [Fact]
    public async Task TestTokenOfANonAdministratorCarriesNoGlobalScope()
    {
        Seed(NewUser(OwnerId, "analyst", "An Analyst"));

        await using (var db = _dal.GetContext())
        {
            db.UserEntityRoles.Add(new UserEntityRole
                { Id = 1, UserId = OwnerId, EntityId = 7, RoleId = 1, CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }

        var principal = await AuthenticateAsync();

        Assert.False(principal.HasClaim(BackgroundServiceHttpContextAccessor.ScopeClaimType,
            BackgroundServiceHttpContextAccessor.GlobalScope));
        Assert.Contains(principal.FindAll("entity_id"), c => c.Value == "7");
    }

    /// <summary>Gives the token's owner the <c>global_scope</c> permission directly (T410, S58).</summary>
    private void GrantGlobalScopeToOwner()
    {
        using var db = _dal.GetContext();
        var global = new Permission
            { Id = 2, Key = GlobalScopePermission.PermissionKey, Name = "Global scope", Description = "g", Order = 2 };
        db.Permissions.Add(global);
        db.Users.Include(u => u.Permissions).Single(u => u.Value == OwnerId).Permissions.Add(global);
        db.SaveChanges();
    }

    /// <summary>
    /// T410 (S58): a token carries no more than its user. An unbound token of a non-administrator holding
    /// <c>global_scope</c> carries the user's global scope — what an administrator's unbound token carries — and still
    /// never the Admin role.
    /// </summary>
    [Fact]
    public async Task TestAnUnboundTokenOfAGlobalScopeHolderCarriesGlobalScopeButNotAdmin()
    {
        Seed(NewUser(OwnerId, "analyst", "An Analyst"));
        GrantGlobalScopeToOwner();

        var principal = await AuthenticateAsync();

        Assert.True(principal.HasClaim(BackgroundServiceHttpContextAccessor.ScopeClaimType,
            BackgroundServiceHttpContextAccessor.GlobalScope));
        Assert.False(principal.IsInRole("Admin"));
        Assert.Equal(new[] { ApiTokenScopes.VulnerabilitiesRead },
            principal.FindAll(ApiTokenAuthenticationHandler.ScopeClaimType).Select(c => c.Value));
    }

    /// <summary>A token bound to an entity stays bound to it, whatever its user's scope: global_scope does not widen it.</summary>
    [Fact]
    public async Task TestATokenBoundToAnEntityNeverCarriesGlobalScope()
    {
        Seed(NewUser(OwnerId, "analyst", "An Analyst"));
        GrantGlobalScopeToOwner();
        _tokensService.AuthenticateAsync(PresentedToken).Returns(new ApiToken
        {
            Id = 6, KeyId = "k1", Name = "pipeline", SecretHash = "h", UserId = OwnerId, EntityId = 7,
            Scopes = ApiTokenScopes.VulnerabilitiesRead
        });

        var principal = await AuthenticateAsync();

        Assert.False(principal.HasClaim(BackgroundServiceHttpContextAccessor.ScopeClaimType,
            BackgroundServiceHttpContextAccessor.GlobalScope));
        Assert.Equal(new[] { "7" }, principal.FindAll("entity_id").Select(c => c.Value));
    }

    /// <summary>Exposes the protected resolution every API controller uses, without picking any one controller.</summary>
    private sealed class ProbeController(IHttpContextAccessor accessor, IUsersService usersService)
        : ApiBaseController(Serilog.Core.Logger.None, accessor, usersService)
    {
        public Task<User> ResolveAsync() => GetUserAsync();
    }
}
