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
using ServerServices.Findings;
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

    /// <summary>The address the request comes from (TEST-NET-1, RFC 5737).</summary>
    private const string CallerAddress = "192.0.2.10";
    private const int OtherUserId = 20;

    private readonly InMemoryDalService _dal = new(Guid.NewGuid().ToString());
    private readonly IUsersService _usersService;
    private readonly IApiTokensService _tokensService = Substitute.For<IApiTokensService>();

    /// <summary>The handler reads the owner's permissions from the store, through the principal cache.</summary>
    private const int RiskManagementId = 1;

    private readonly PrincipalCache _principalCache = new(TimeSpan.FromSeconds(30));

    /// <summary>The token policy the handler reads; the defaults unless a test sets another.</summary>
    private readonly IApiTokenPolicySettings _policy = Substitute.For<IApiTokenPolicySettings>();

    public ApiTokenAuthenticationHandlerTest()
    {
        var permissions = Substitute.For<IPermissionsService>();
        permissions.GetUserPermissionsAsync(Arg.Any<User>()).Returns(new List<string> { "riskmanagement" });

        _usersService = new UsersService(_dal, NullLoggerFactory.Instance, Substitute.For<IRolesService>(), permissions);
        _policy.GetAsync(Arg.Any<System.Threading.CancellationToken>()).Returns(ApiTokenPolicy.Default);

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
            _tokensService, _usersService, new PrincipalResolver(_dal, _principalCache), _dal, _policy,
            Serilog.Core.Logger.None);

        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = "Bearer " + PresentedToken;
        context.Connection.RemoteIpAddress = System.Net.IPAddress.Parse(CallerAddress);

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

    // --- the binding at every request (G4, G5 — T583) ---------------------------------------------------------------

    /// <summary>Entities 7 (child 8) and 9, another root; the owner is assigned to 7.</summary>
    private void SeedOwnerAssignedTo7()
    {
        Seed(NewUser(OwnerId, "analyst", "An Analyst"));

        using var db = _dal.GetContext();
        db.Entities.AddRange(TestEntity(7, null), TestEntity(8, 7), TestEntity(9, null));
        db.UserEntityRoles.Add(new UserEntityRole
            { Id = 1, UserId = OwnerId, EntityId = 7, RoleId = 1, CreatedAt = DateTime.UtcNow });
        db.SaveChanges();
    }

    private static Entity TestEntity(int id, int? parent) => new()
    {
        Id = id, DefinitionName = "unit", DefinitionVersion = "1", Status = "active", Parent = parent,
        Created = DateTime.UtcNow, Updated = DateTime.UtcNow
    };

    private void TokenIs(ApiToken token) => _tokensService.AuthenticateAsync(PresentedToken).Returns(token);

    private static ApiToken Token(int? entityId = null, bool bound = false, bool delegated = false,
        params string[] delegatedKeys)
    {
        var token = new ApiToken
        {
            Id = 5, KeyId = "k1", Name = "ci", SecretHash = "h", UserId = OwnerId, EntityId = entityId,
            IsEntityBound = bound, InheritsUserPermissions = !delegated, Scopes = ApiTokenScopes.VulnerabilitiesRead
        };
        foreach (var key in delegatedKeys)
            token.Permissions.Add(new ApiTokenPermission { Permission = new Permission { Key = key, Name = key } });
        return token;
    }

    /// <summary>
    /// [R] G4: the binding narrows the owner's scope, never replaces it. A token bound to an entity outside its owner's
    /// current scope is refused at the request, whether it was issued before or after version 139 marked bound tokens
    /// (Q2: the fix applies to legacy tokens too), and its use is not recorded.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TestABindingOutsideTheOwnersScopeIsRefused(bool markedBound)
    {
        SeedOwnerAssignedTo7();
        TokenIs(Token(entityId: 9, bound: markedBound));

        var result = await AuthenticateResultAsync();

        Assert.False(result.Succeeded);
        Assert.Equal("Invalid API token", result.Failure?.Message);
        await _tokensService.DidNotReceiveWithAnyArgs().TouchAsync(default, default);
    }

    /// <summary>A binding inside the owner's scope (a descendant of an assignment) is accepted and carried alone.</summary>
    [Fact]
    public async Task TestABindingInsideTheOwnersScopeIsAccepted()
    {
        SeedOwnerAssignedTo7();
        TokenIs(Token(entityId: 8, bound: true));

        var principal = await AuthenticateAsync();

        Assert.Equal(new[] { "8" }, principal.FindAll("entity_id").Select(c => c.Value));
    }

    /// <summary>
    /// [R] G5: a token issued bound whose entity was deleted (the foreign key nulled its id) is refused, never treated as
    /// unbound with its owner's whole scope.
    /// </summary>
    [Fact]
    public async Task TestABoundTokenWhoseEntityIsGoneIsRefused()
    {
        SeedOwnerAssignedTo7();
        TokenIs(Token(entityId: null, bound: true));

        var result = await AuthenticateResultAsync();

        Assert.False(result.Succeeded);
        Assert.Equal("Invalid API token", result.Failure?.Message);
    }

    // --- delegated permissions (D3 — T584) --------------------------------------------------------------------------

    /// <summary>Adds a permission the owner holds directly.</summary>
    private void GrantToOwner(int id, string key)
    {
        using var db = _dal.GetContext();
        var permission = new Permission { Id = id, Key = key, Name = key, Description = key, Order = id };
        db.Permissions.Add(permission);
        db.Users.Include(u => u.Permissions).Single(u => u.Value == OwnerId).Permissions.Add(permission);
        db.SaveChanges();
    }

    /// <summary>
    /// [R] D3: a delegated token carries the keys it was delegated that its owner holds now, not every key of its owner.
    /// The owner holds <c>riskmanagement</c> and <c>configuration</c>; the token was delegated <c>riskmanagement</c> and
    /// <c>delete_risk</c>, which the owner does not hold.
    /// </summary>
    [Fact]
    public async Task TestADelegatedTokenCarriesOnlyTheIntersection()
    {
        Seed(NewUser(OwnerId, "analyst", "An Analyst"));
        GrantToOwner(3, "configuration");
        TokenIs(Token(delegated: true, delegatedKeys: ["riskmanagement", "delete_risk"]));

        var principal = await AuthenticateAsync();

        Assert.Equal(new[] { "riskmanagement" }, principal.FindAll("Permission").Select(c => c.Value));
    }

    /// <summary>
    /// D3: the intersection is live. A key the owner no longer holds is not carried, though it stays delegated, and a
    /// legacy token of the same owner carries the owner's keys as before.
    /// </summary>
    [Fact]
    public async Task TestAPermissionTheOwnerLostIsNotCarried()
    {
        Seed(NewUser(OwnerId, "analyst", "An Analyst"));
        TokenIs(Token(delegated: true, delegatedKeys: ["riskmanagement", "configuration"]));

        var principal = await AuthenticateAsync();

        Assert.Equal(new[] { "riskmanagement" }, principal.FindAll("Permission").Select(c => c.Value));
    }

    /// <summary>
    /// [R] D3 rule 4: a delegated token of a global-scope holder is unrestricted only when <c>global_scope</c> was
    /// delegated; otherwise it carries its owner's assignments, like a token of an owner without global scope.
    /// </summary>
    [Fact]
    public async Task TestADelegatedTokenIsGlobalOnlyWhenGlobalScopeIsDelegated()
    {
        SeedOwnerAssignedTo7();
        GrantGlobalScopeToOwner();

        TokenIs(Token(delegated: true, delegatedKeys: ["riskmanagement"]));
        var narrow = await AuthenticateAsync();
        Assert.False(narrow.HasClaim(BackgroundServiceHttpContextAccessor.ScopeClaimType,
            BackgroundServiceHttpContextAccessor.GlobalScope));
        Assert.Equal(new[] { "7" }, narrow.FindAll("entity_id").Select(c => c.Value));

        TokenIs(Token(delegated: true, delegatedKeys: ["riskmanagement", GlobalScopePermission.PermissionKey]));
        var global = await AuthenticateAsync();
        Assert.True(global.HasClaim(BackgroundServiceHttpContextAccessor.ScopeClaimType,
            BackgroundServiceHttpContextAccessor.GlobalScope));
        Assert.False(global.IsInRole("Admin"));
    }

    /// <summary>
    /// D3 rule 4, an administrator owner: global scope comes from the flag, so delegating <c>global_scope</c> is what
    /// makes the token unrestricted although the administrator does not hold the key; the Admin role never comes.
    /// </summary>
    [Fact]
    public async Task TestADelegatedTokenOfAnAdministratorIsGlobalOnlyWhenDelegated()
    {
        var owner = NewUser(OwnerId, "root", "The Administrator");
        owner.Admin = true;
        Seed(owner);

        TokenIs(Token(delegated: true, delegatedKeys: ["riskmanagement"]));
        Assert.False((await AuthenticateAsync()).HasClaim(BackgroundServiceHttpContextAccessor.ScopeClaimType,
            BackgroundServiceHttpContextAccessor.GlobalScope));

        TokenIs(Token(delegated: true, delegatedKeys: [GlobalScopePermission.PermissionKey]));
        var global = await AuthenticateAsync();
        Assert.True(global.HasClaim(BackgroundServiceHttpContextAccessor.ScopeClaimType,
            BackgroundServiceHttpContextAccessor.GlobalScope));
        Assert.False(global.IsInRole("Admin"));
        Assert.Empty(global.FindAll("Permission"));
    }

    /// <summary>D3 rule 5: a delegated token of a member of the seeded <c>Administrator</c> role carries no role claim.</summary>
    [Fact]
    public async Task TestADelegatedTokenCarriesNoRoleClaim()
    {
        await using (var db = _dal.GetContext())
        {
            db.Roles.Add(new Role { Value = 1, Name = "Administrator", Admin = true });
            await db.SaveChangesAsync();
        }

        var owner = NewUser(OwnerId, "roleadmin", "A Role Administrator");
        owner.RoleId = 1;
        Seed(owner);
        TokenIs(Token(delegated: true, delegatedKeys: ["riskmanagement"]));

        var principal = await AuthenticateAsync();

        Assert.Empty(principal.FindAll(ClaimTypes.Role));
        Assert.False(AdminClaims.IsAdministrator(principal));
    }

    // --- what the confinement and the rate limit read (T585, T586) --------------------------------------------------

    private static string? ClaimOf(ClaimsPrincipal principal, string type) => principal.FindFirst(type)?.Value;

    /// <summary>
    /// [R] The token says what it is: a delegated token is always confined (D4), a legacy one as the
    /// <c>api_tokens_scope_confinement</c> setting says, observed by default; and its rate limit is its own value or the
    /// policy's default.
    /// </summary>
    [Fact]
    public async Task TestTheTokenStatesItsKindConfinementAndRateLimit()
    {
        Seed(NewUser(OwnerId, "analyst", "An Analyst"));

        var legacy = await AuthenticateAsync();
        Assert.Equal(ApiTokenAuthenticationHandler.LegacyKind, ClaimOf(legacy, ApiTokenAuthenticationHandler.KindClaimType));
        Assert.Equal(ApiTokenAuthenticationHandler.ConfinementObserved,
            ClaimOf(legacy, ApiTokenAuthenticationHandler.ConfinementClaimType));
        Assert.Equal(ApiTokenPolicy.Default.DefaultRateLimitPerMinute.ToString(),
            ClaimOf(legacy, ApiTokenAuthenticationHandler.RateLimitClaimType));

        _policy.GetAsync(Arg.Any<System.Threading.CancellationToken>())
            .Returns(ApiTokenPolicy.Default with { ScopeConfinement = ApiTokenScopeConfinementMode.Enforce });
        Assert.Equal(ApiTokenAuthenticationHandler.ConfinementEnforced,
            ClaimOf(await AuthenticateAsync(), ApiTokenAuthenticationHandler.ConfinementClaimType));

        _policy.GetAsync(Arg.Any<System.Threading.CancellationToken>()).Returns(ApiTokenPolicy.Default);
        var limited = Token(delegated: true, delegatedKeys: ["riskmanagement"]);
        limited.RateLimitPerMinute = 30;
        TokenIs(limited);
        var delegated = await AuthenticateAsync();
        Assert.Equal(ApiTokenAuthenticationHandler.DelegatedKind,
            ClaimOf(delegated, ApiTokenAuthenticationHandler.KindClaimType));
        Assert.Equal(ApiTokenAuthenticationHandler.ConfinementEnforced,
            ClaimOf(delegated, ApiTokenAuthenticationHandler.ConfinementClaimType));
        Assert.Equal("30", ClaimOf(delegated, ApiTokenAuthenticationHandler.RateLimitClaimType));
    }

    /// <summary>
    /// [R] T591: the token identity carries its public key id, so a write it makes is recorded in the trail as its owner
    /// via that key id — an agent header on the request changes nothing — and never carries the secret.
    /// </summary>
    [Fact]
    public async Task TestATokensWritesAreRecordedAsItsOwnerViaItsKeyId()
    {
        Seed(NewUser(OwnerId, "analyst", "An Analyst"));
        var token = Token();
        token.KeyId = "0123456789abcdef";
        TokenIs(token);

        var principal = await AuthenticateAsync();

        Assert.Equal("0123456789abcdef", ClaimOf(principal, ApiTokenClaims.KeyIdClaimType));
        Assert.DoesNotContain(principal.Claims, c => c.Value.Contains("secret", StringComparison.Ordinal));
        var http = new DefaultHttpContext { User = principal };
        http.Request.Headers[Model.Agents.AgentContextHeader.Name] = "Qm9vdHN0cmFwSWQxMjM0NQ";
        Assert.Equal("analyst via api token 0123456789abcdef", ServerServices.Security.AgentAttribution.AuditActor(http));
    }

    /// <summary>[R] G7: the use is recorded with the address it came from, which the token screen shows.</summary>
    [Fact]
    public async Task TestTheUseIsRecordedWithTheCallersAddress()
    {
        Seed(NewUser(OwnerId, "analyst", "An Analyst"));

        await AuthenticateAsync();

        await _tokensService.Received(1).TouchAsync(5, Arg.Any<DateTime>(), CallerAddress);
    }

    /// <summary>Exposes the protected resolution every API controller uses, without picking any one controller.</summary>
    private sealed class ProbeController(IHttpContextAccessor accessor, IUsersService usersService)
        : ApiBaseController(Serilog.Core.Logger.None, accessor, usersService)
    {
        public Task<User> ResolveAsync() => GetUserAsync();
    }
}
