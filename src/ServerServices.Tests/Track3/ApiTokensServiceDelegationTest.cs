using System;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.EntityFrameworkCore;
using Model.Entities;
using Model.Exceptions;
using Model.Findings;
using ServerServices.Findings;
using ServerServices.Interfaces;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Track3;

/// <summary>
/// S77 over the real token service and an in-memory store: the entity binding checked at issue (G4, T583), a bound
/// token whose entity is gone (G5, T583), the delegated permission subset (D3 rule 1 and 4, T584) and the last-use
/// write at most once a minute, without an audit row per request (G7, T586). Tests marked [R] were seen failing on the
/// code before the change.
/// </summary>
[TestSubject(typeof(ApiTokensService))]
public class ApiTokensServiceDelegationTest : InMemoryServiceTestBase
{
    // Every user also holds vulnerabilities, which vulnerabilities:read requires (T587: a request naming no permissions
    // is delegated its scopes' required keys, so each owner must hold them).
    private const int Issuer = 1;         // configuration + riskmanagement + hosts + hosts_create, assigned to 100 (child 101)
    private const int Administrator = 2;  // admin flag + configuration, no assignment
    private const int Analyst = 4;        // riskmanagement + hosts, assigned to 101
    private const int Outsider = 7;       // riskmanagement, assigned to 200 (another root)

    private const int Parent = 100;
    private const int Child = 101;
    private const int OtherRoot = 200;
    private const int Missing = 999;

    private readonly IApiTokensService _tokens;

    public ApiTokensServiceDelegationTest()
    {
        _tokens = GetService<IApiTokensService>();

        Seed(db =>
        {
            var configuration = Permission(1, "configuration");
            var riskManagement = Permission(2, "riskmanagement");
            var deleteRisk = Permission(3, "delete_risk");
            var globalScope = Permission(4, GlobalScopePermission.PermissionKey);
            var vulnerabilities = Permission(5, "vulnerabilities");
            var hosts = Permission(6, "hosts");
            var hostsCreate = Permission(7, "hosts_create");
            db.Permissions.AddRange(configuration, riskManagement, deleteRisk, globalScope, vulnerabilities, hosts,
                hostsCreate);

            db.Users.AddRange(
                NewUser(Issuer, "issuer", configuration, riskManagement, vulnerabilities, hosts, hostsCreate),
                NewUser(Administrator, "admin", configuration, vulnerabilities).With(u => u.Admin = true),
                NewUser(Analyst, "analyst", riskManagement, vulnerabilities, hosts),
                NewUser(Outsider, "outsider", riskManagement, vulnerabilities));

            db.Entities.AddRange(Entity(Parent, null), Entity(Child, Parent), Entity(OtherRoot, null));
            db.UserEntityRoles.AddRange(
                Assignment(1, Issuer, Parent), Assignment(2, Analyst, Child), Assignment(3, Outsider, OtherRoot));
        });
    }

    private static Permission Permission(int id, string key) =>
        new() { Id = id, Key = key, Name = key, Description = key, Order = id };

    private static User NewUser(int id, string login, params Permission[] permissions)
    {
        var user = new User
        {
            Value = id, Enabled = true, Lockout = 0, Login = login, Name = login, Email = $"{login}@example.invalid",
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

    private static UserEntityRole Assignment(int id, int userId, int entityId) =>
        new() { Id = id, UserId = userId, EntityId = entityId, RoleId = 1, CreatedAt = DateTime.UtcNow };

    private Task<IssuedApiToken> Issue(int issuer, int? actsAs, int? entityId = null, string[]? permissions = null,
        int? rateLimit = null) =>
        _tokens.IssueRequestedAsync(issuer, actsAs, "pipeline", ApiTokenScopes.VulnerabilitiesRead,
            entityId: entityId, rateLimitPerMinute: rateLimit, permissions: permissions);

    private ApiToken Row(int id)
    {
        using var db = OpenContext();
        return db.ApiTokens.AsNoTracking().Include(t => t.Permissions).ThenInclude(p => p.Permission)
            .Single(t => t.Id == id);
    }

    private int TokenCount()
    {
        using var db = OpenContext();
        return db.ApiTokens.Count();
    }

    private static void AssertRefused(ApiTokenIssuanceRefusedException ex, int status, string error)
    {
        Assert.Equal(status, ex.StatusCode);
        Assert.Equal(error, ex.Error);
    }

    // --- binding (G4) ------------------------------------------------------------------------------------------------

    /// <summary>
    /// [R] G4: a binding outside the issuer's scope is refused 403 <c>entity_outside_scope</c>, and a missing id gets the
    /// same answer as a foreign one, so the check cannot be used to learn which ids exist (the T282 rule).
    /// </summary>
    [Fact]
    public async Task TestABindingOutsideTheIssuersScopeIsRefusedBeforeAnyExistenceCheck()
    {
        var foreign = await Assert.ThrowsAsync<ApiTokenIssuanceRefusedException>(() => Issue(Issuer, null, OtherRoot));
        var missing = await Assert.ThrowsAsync<ApiTokenIssuanceRefusedException>(() => Issue(Issuer, null, Missing));

        AssertRefused(foreign, 403, ApiTokenIssuanceRefusedException.EntityOutsideScopeError);
        AssertRefused(missing, 403, ApiTokenIssuanceRefusedException.EntityOutsideScopeError);
        Assert.Equal(foreign.Message, missing.Message);
        Assert.Equal(0, TokenCount());
    }

    /// <summary>
    /// [R] G4: the binding must be inside the owner's scope too. The issuer sees 100 and its child; the analyst only the
    /// child, so a token acting as the analyst bound to 100 would read more than the analyst can.
    /// </summary>
    [Fact]
    public async Task TestABindingOutsideTheOwnersScopeIsRefused()
    {
        var ex = await Assert.ThrowsAsync<ApiTokenIssuanceRefusedException>(() => Issue(Issuer, Analyst, Parent));

        AssertRefused(ex, 403, ApiTokenIssuanceRefusedException.EntityOutsideScopeError);
        Assert.Equal(0, TokenCount());
    }

    /// <summary>[R] A binding inside both scopes is issued and marked bound, which is what G5's check reads.</summary>
    [Fact]
    public async Task TestABindingInsideBothScopesIsIssuedAndMarkedBound()
    {
        var issued = await Issue(Issuer, Analyst, Child);

        var row = Row(issued.Id);
        Assert.Equal(Child, row.EntityId);
        Assert.True(row.IsEntityBound);
        Assert.Equal(Analyst, row.UserId);
    }

    /// <summary>An unbound token is not marked bound.</summary>
    [Fact]
    public async Task TestAnUnboundTokenIsNotMarkedBound()
    {
        var issued = await Issue(Issuer, null);

        Assert.False(Row(issued.Id).IsEntityBound);
    }

    /// <summary>
    /// [R] An administrator's scope is global, so for them the binding passes the scope check and a missing entity is a
    /// plain invalid parameter (400) rather than a foreign-key failure answered 500.
    /// </summary>
    [Fact]
    public async Task TestABindingToAMissingEntityInsideAGlobalScopeIs400()
    {
        var ex = await Assert.ThrowsAsync<InvalidParameterException>(() => Issue(Administrator, null, Missing));

        Assert.Equal("entityId", ex.ParameterName);
        Assert.Equal(0, TokenCount());
    }

    // --- a bound entity that is gone (G5) ---------------------------------------------------------------------------

    /// <summary>
    /// [R] G5: <c>fk_api_tokens_entity_id</c> is <c>ON DELETE SET NULL</c>, which EF applies here to the tracked token.
    /// A token issued bound must then stop working, never become unbound and carry its owner's whole scope. The same
    /// path through MariaDB is <c>DAL.IntegrationTests/ApiTokenEntityDeletionTests</c>.
    /// </summary>
    [Fact]
    public async Task TestDeletingTheBoundEntityDisablesTheToken()
    {
        var issued = await Issue(Issuer, Analyst, Child);
        Assert.NotNull(await _tokens.AuthenticateAsync(issued.Secret));

        await using (var db = OpenContext())
        {
            var token = await db.ApiTokens.SingleAsync(t => t.Id == issued.Id);
            db.Entities.Remove(await db.Entities.SingleAsync(e => e.Id == Child));
            await db.SaveChangesAsync();
            Assert.Null(token.EntityId);
        }

        var row = Row(issued.Id);
        Assert.Null(row.EntityId);
        Assert.True(row.IsEntityBound);
        Assert.True(row.IsBindingLost);
        Assert.Null(await _tokens.AuthenticateAsync(issued.Secret));
    }

    // --- delegation (D3, T584) --------------------------------------------------------------------------------------

    /// <summary>
    /// [R] D3 rule 1: the delegated keys are a subset of the issuer's and the owner's keys. <c>delete_risk</c> neither
    /// holds, <c>configuration</c> only the issuer holds, and an unknown key nobody holds: each is refused 403
    /// <c>permission_not_delegable</c> and nothing is written. The keys both hold are stored, and the token is delegated.
    /// </summary>
    [Fact]
    public async Task TestDelegatedMustBeASubsetOfIssuerAndOwner()
    {
        foreach (var keys in new[] { new[] { "delete_risk" }, new[] { "configuration" }, new[] { "no_such_key" } })
        {
            var ex = await Assert.ThrowsAsync<ApiTokenIssuanceRefusedException>(() =>
                Issue(Issuer, Analyst, permissions: keys));
            AssertRefused(ex, 403, ApiTokenIssuanceRefusedException.PermissionNotDelegableError);
        }

        Assert.Equal(0, TokenCount());

        var issued = await Issue(Issuer, Analyst, permissions: ["vulnerabilities"]);

        var row = Row(issued.Id);
        Assert.False(row.InheritsUserPermissions);
        Assert.Equal(["vulnerabilities"], row.Permissions.Select(p => p.Permission!.Key));
    }

    /// <summary>[R] An empty delegation would issue a token that can do nothing: refused as an invalid parameter.</summary>
    [Fact]
    public async Task TestAnEmptyDelegationIsRefused()
    {
        var ex = await Assert.ThrowsAsync<InvalidParameterException>(() => Issue(Issuer, null, permissions: []));

        Assert.Equal("permissions", ex.ParameterName);
        Assert.Equal(0, TokenCount());
    }

    /// <summary>
    /// [R] D3 rule 4: <c>global_scope</c> is delegable only when the owner (and the issuer) grant global scope. The issuer
    /// does not; an administrator does, through the flag, although administrators do not hold the key.
    /// </summary>
    [Fact]
    public async Task TestGlobalScopeIsDelegableOnlyWhenTheOwnerGrantsIt()
    {
        var ex = await Assert.ThrowsAsync<ApiTokenIssuanceRefusedException>(() =>
            Issue(Issuer, null, permissions: ["vulnerabilities", GlobalScopePermission.PermissionKey]));
        AssertRefused(ex, 403, ApiTokenIssuanceRefusedException.PermissionNotDelegableError);

        var issued = await Issue(Administrator, null,
            permissions: ["vulnerabilities", GlobalScopePermission.PermissionKey]);

        Assert.Equal([GlobalScopePermission.PermissionKey, "vulnerabilities"],
            Row(issued.Id).Permissions.Select(p => p.Permission!.Key).OrderBy(k => k, StringComparer.Ordinal));
    }

    // --- default delegation and D3 rules 2-3 (T587) ------------------------------------------------------------------

    /// <summary>
    /// [R] D3, D8: a request that names no permissions (an older desktop's) issues a <i>delegated</i> token carrying its
    /// scopes' required keys, never a legacy one carrying every permission of its owner. Replaces T584's interim
    /// "stays legacy" test, which pinned the behaviour this task changes.
    /// </summary>
    [Fact]
    public async Task TestATokenRequestWithoutPermissionsIsDelegatedItsScopesRequiredKeys()
    {
        var issued = await Issue(Issuer, Analyst);

        var row = Row(issued.Id);
        Assert.False(row.InheritsUserPermissions);
        Assert.Equal(["vulnerabilities"], row.Permissions.Select(p => p.Permission!.Key));
    }

    /// <summary>
    /// [R] Rule 3 for such a request: a scope whose required key the owner does not hold is refused at issue (403, the
    /// scope and the key named), rather than issuing a token that holds a scope it cannot use. Nothing is written.
    /// </summary>
    [Fact]
    public async Task TestARequestWithoutPermissionsForAScopeTheOwnerCannotUseIsRefused()
    {
        var ex = await Assert.ThrowsAsync<ApiTokenIssuanceRefusedException>(() =>
            _tokens.IssueRequestedAsync(Issuer, Analyst, "inventory", ApiTokenScopes.HostsWrite));

        AssertRefused(ex, 403, ApiTokenIssuanceRefusedException.PermissionNotDelegableError);
        Assert.Contains(ApiTokenScopes.HostsWrite, ex.Message);
        Assert.Contains("hosts_create", ex.Message);
        Assert.Equal(0, TokenCount());
    }

    /// <summary>
    /// [R] An older desktop cannot ask for global scope, so an unbound request of an owner and issuer who both grant it
    /// keeps the reach its legacy token had: <c>global_scope</c> is delegated beside the required keys.
    /// </summary>
    [Fact]
    public async Task TestAGlobalOwnersUnboundRequestWithoutPermissionsKeepsItsReach()
    {
        var issued = await Issue(Administrator, null);

        Assert.Equal([GlobalScopePermission.PermissionKey, "vulnerabilities"],
            Row(issued.Id).Permissions.Select(p => p.Permission!.Key).OrderBy(k => k, StringComparer.Ordinal));
    }

    /// <summary>[R] A bound request is not given global scope: the binding is the token's whole reach.</summary>
    [Fact]
    public async Task TestABoundRequestWithoutPermissionsIsNotGivenGlobalScope()
    {
        var issued = await Issue(Administrator, null, Parent);

        Assert.Equal(["vulnerabilities"], Row(issued.Id).Permissions.Select(p => p.Permission!.Key));
    }

    /// <summary>
    /// [R] Rule 2: a key both hold but no chosen scope requires or allows is refused (400, the key named): under
    /// confinement it could only matter on an action the token cannot reach.
    /// </summary>
    [Fact]
    public async Task TestAPermissionNoChosenScopeUsesIsRefused()
    {
        var ex = await Assert.ThrowsAsync<ApiTokenIssuanceRefusedException>(() =>
            Issue(Issuer, Analyst, permissions: ["vulnerabilities", "riskmanagement"]));

        AssertRefused(ex, 400, ApiTokenIssuanceRefusedException.PermissionNotUsedByScopeError);
        Assert.Contains("riskmanagement", ex.Message);
        Assert.Equal(0, TokenCount());
    }

    /// <summary>[R] Rule 3: every chosen scope's required keys must be delegated (400, the scope and the key named).</summary>
    [Fact]
    public async Task TestAChosenScopeWhoseRequiredPermissionIsNotDelegatedIsRefused()
    {
        var ex = await Assert.ThrowsAsync<ApiTokenIssuanceRefusedException>(() =>
            _tokens.IssueRequestedAsync(Issuer, null, "inventory",
                $"{ApiTokenScopes.VulnerabilitiesRead},{ApiTokenScopes.HostsRead}", permissions: ["vulnerabilities"]));

        AssertRefused(ex, 400, ApiTokenIssuanceRefusedException.ScopeNeedsPermissionError);
        Assert.Contains(ApiTokenScopes.HostsRead, ex.Message);
        Assert.Contains("'hosts'", ex.Message);
        Assert.Equal(0, TokenCount());
    }

    /// <summary>
    /// [R] T587 review: a person's request — on behalf or their own — may name only scopes the catalogue offers at
    /// issuance. <c>risks:read</c> (declared by no action) and <c>plugins:sync</c> (the API's own) are refused 400
    /// <c>scope_not_issuable</c> even when owner and issuer hold every key they need, alone or beside an offered scope.
    /// </summary>
    [Fact]
    public async Task TestAPersonsRequestNamingAScopeThatIsNotOfferedIsRefused()
    {
        Seed(db =>
        {
            var sync = Permission(8, Model.Plugins.PluginSyncPermissions.Sync);
            db.Permissions.Add(sync);
            db.Users.Include(u => u.Permissions).Single(u => u.Value == Analyst).Permissions.Add(sync);
        });

        var refusals = new[]
        {
            await Assert.ThrowsAsync<ApiTokenIssuanceRefusedException>(() =>
                _tokens.IssueRequestedAsync(Issuer, null, "risk-report", ApiTokenScopes.RisksRead)),
            await Assert.ThrowsAsync<ApiTokenIssuanceRefusedException>(() =>
                _tokens.IssueRequestedAsync(Administrator, Analyst, "sync", ApiTokenScopes.PluginsSync)),
            await Assert.ThrowsAsync<ApiTokenIssuanceRefusedException>(() =>
                _tokens.IssueOwnAsync(Issuer, "risk-report", ApiTokenScopes.RisksRead)),
            await Assert.ThrowsAsync<ApiTokenIssuanceRefusedException>(() =>
                _tokens.IssueOwnAsync(Analyst, "sync", $"{ApiTokenScopes.VulnerabilitiesRead},{ApiTokenScopes.PluginsSync}",
                    permissions: ["vulnerabilities", Model.Plugins.PluginSyncPermissions.Sync]))
        };

        Assert.All(refusals, ex => AssertRefused(ex, 400, ApiTokenIssuanceRefusedException.ScopeNotIssuableError));
        Assert.Contains(ApiTokenScopes.RisksRead, refusals[0].Message);
        Assert.Contains(ApiTokenScopes.PluginsSync, refusals[3].Message);
        Assert.Equal(0, TokenCount());

        // An offered scope on the same paths still issues.
        Assert.NotNull(await _tokens.IssueOwnAsync(Issuer, "findings", ApiTokenScopes.VulnerabilitiesRead));
    }

    /// <summary>
    /// [R] D3 rule 4 review: <c>global_scope</c> is not delegated to a token bound to an entity — the binding is the token's
    /// whole reach — even for an owner and issuer who grant global scope: 400 <c>global_scope_with_binding</c>, nothing
    /// written. The same request unbound is issued (see <see cref="TestGlobalScopeIsDelegableOnlyWhenTheOwnerGrantsIt"/>).
    /// </summary>
    [Fact]
    public async Task TestGlobalScopeIsNotDelegatedToABoundToken()
    {
        string[] permissions = ["vulnerabilities", GlobalScopePermission.PermissionKey];

        var onBehalf = await Assert.ThrowsAsync<ApiTokenIssuanceRefusedException>(() =>
            Issue(Administrator, null, Parent, permissions));
        var own = await Assert.ThrowsAsync<ApiTokenIssuanceRefusedException>(() =>
            _tokens.IssueOwnAsync(Administrator, "pipeline", ApiTokenScopes.VulnerabilitiesRead, entityId: Parent,
                permissions: permissions));

        AssertRefused(onBehalf, 400, ApiTokenIssuanceRefusedException.GlobalScopeWithBindingError);
        AssertRefused(own, 400, ApiTokenIssuanceRefusedException.GlobalScopeWithBindingError);
        Assert.Equal(0, TokenCount());
    }

    /// <summary>
    /// The system path (the plugin-sync provisioner's, which issues inside its own locked transaction) still issues a
    /// legacy token when it names no permissions; T406 confines that token. Not a person's request, so not derived.
    /// </summary>
    [Fact]
    public async Task TestTheSystemIssuancePathStillIssuesALegacyToken()
    {
        await using var db = OpenContext();
        var issued = await _tokens.IssueAsync(db, "plugin-sync", ApiTokenScopes.PluginsSync, Analyst, null,
            DateTime.UtcNow.AddDays(30), null, 30);

        var row = Row(issued.Id);
        Assert.True(row.InheritsUserPermissions);
        Assert.Empty(row.Permissions);
    }

    /// <summary>[R] The authenticated token carries its delegation, which the handler intersects with the owner's keys.</summary>
    [Fact]
    public async Task TestAuthenticationLoadsTheDelegation()
    {
        var issued = await Issue(Issuer, Analyst, permissions: ["vulnerabilities"]);

        var token = await _tokens.AuthenticateAsync(issued.Secret);

        Assert.NotNull(token);
        Assert.False(token!.InheritsUserPermissions);
        Assert.Equal(["vulnerabilities"], token.Permissions.Select(p => p.Permission!.Key));
    }

    // --- rate limit bounds (G6) -------------------------------------------------------------------------------------

    /// <summary>[R] A per-token limit is a positive number of requests a minute, at most the policy's ceiling.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(ApiTokenPolicy.MaxRateLimitPerMinute + 1)]
    public async Task TestARateLimitOutsideItsBoundsIsRefused(int limit)
    {
        var ex = await Assert.ThrowsAsync<InvalidParameterException>(() => Issue(Issuer, null, rateLimit: limit));

        Assert.Equal("rateLimitPerMinute", ex.ParameterName);
        Assert.Equal(0, TokenCount());
    }

    // --- revocation reason (D7) -------------------------------------------------------------------------------------

    /// <summary>[R] A revocation through the endpoint records why: by hand.</summary>
    [Fact]
    public async Task TestRevokingRecordsAManualReason()
    {
        var issued = await Issue(Issuer, null);

        await _tokens.RevokeAsync(issued.Id, Issuer);

        Assert.Equal(ApiTokenRevocationReason.Manual, Row(issued.Id).RevocationReason);
    }

    // --- last use (G7, T586) ----------------------------------------------------------------------------------------

    /// <summary>
    /// [R] G7: a token's last use and address are written at most once a minute, so a busy pipeline does not write a row
    /// per request; and the write is not audited, so it does not write an audit row per request either.
    /// </summary>
    [Fact]
    public async Task TestTouchWritesAtMostOncePerMinute()
    {
        var issued = await Issue(Issuer, null);
        var start = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

        await _tokens.TouchAsync(issued.Id, start, "192.0.2.10");
        var first = Row(issued.Id);
        Assert.Equal(start, first.LastUsedAt);
        Assert.Equal("192.0.2.10", first.LastUsedIp);

        await _tokens.TouchAsync(issued.Id, start.AddSeconds(30), "192.0.2.11");
        var throttled = Row(issued.Id);
        Assert.Equal(start, throttled.LastUsedAt);
        Assert.Equal("192.0.2.10", throttled.LastUsedIp);

        await _tokens.TouchAsync(issued.Id, start.AddSeconds(61), "2001:db8::1");
        var next = Row(issued.Id);
        Assert.Equal(start.AddSeconds(61), next.LastUsedAt);
        Assert.Equal("2001:db8::1", next.LastUsedIp);

        await using var db = OpenContext();
        Assert.DoesNotContain(db.Audits.AsNoTracking().ToList(),
            a => a.TableName == nameof(ApiToken) && a.Type == "Update");
    }

    /// <summary>The throttle is per token: one token's use never holds back another's.</summary>
    [Fact]
    public async Task TestTheTouchThrottleIsPerToken()
    {
        var one = await Issue(Issuer, null);
        var two = await _tokens.IssueRequestedAsync(Issuer, null, "other", ApiTokenScopes.VulnerabilitiesRead);
        var now = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

        await _tokens.TouchAsync(one.Id, now, "192.0.2.10");
        await _tokens.TouchAsync(two.Id, now.AddSeconds(1), "192.0.2.20");

        Assert.Equal(now, Row(one.Id).LastUsedAt);
        Assert.Equal(now.AddSeconds(1), Row(two.Id).LastUsedAt);
    }

    /// <summary>An address longer than the column (45, the longest textual IPv6 form) is cut, never a failed write.</summary>
    [Fact]
    public async Task TestALongAddressIsTruncatedToTheColumn()
    {
        var issued = await Issue(Issuer, null);

        await _tokens.TouchAsync(issued.Id, DateTime.UtcNow, new string('a', 80));

        Assert.Equal(45, Row(issued.Id).LastUsedIp!.Length);
    }

    // ---- T719 (S82 D10): entities:move ------------------------------------------------------------------------------

    /// <summary>
    /// [R] <c>entities:move</c> only widens what <c>entities:write</c> does, so a person's request naming it without
    /// <c>entities:write</c> is refused (400 <c>scope_needs_scope</c>, naming the missing scope) on each issuing path,
    /// before the delegation is looked at; nothing is issued.
    /// </summary>
    [Fact]
    public async Task TestTheMoveScopeIsNotIssuedWithoutTheWriteScope()
    {
        var refusals = new[]
        {
            await Assert.ThrowsAsync<ApiTokenIssuanceRefusedException>(() => _tokens.IssueOwnAsync(Issuer, "mover", "entities:move")),
            await Assert.ThrowsAsync<ApiTokenIssuanceRefusedException>(() =>
                _tokens.IssueRequestedAsync(Issuer, null, "mover", "entities:read,entities:move"))
        };

        Assert.All(refusals, ex => AssertRefused(ex, 400, "scope_needs_scope"));
        Assert.All(refusals, ex => Assert.Contains(ApiTokenScopes.EntitiesWrite, ex.Message));
        Assert.Equal(0, TokenCount());
    }

    /// <summary>
    /// [R] With <c>entities:write</c> the move scope is issued, needs no permission beyond the write scope's (<c>asset</c>,
    /// <c>entities_manage</c>), and a rotation carries it to the new token.
    /// </summary>
    [Fact]
    public async Task TestTheMoveScopeIsIssuedWithTheWriteScopeAndKeptByRotation()
    {
        Seed(db =>
        {
            var asset = Permission(9, "asset");
            var manage = Permission(10, EntityPermissions.Manage);
            db.Permissions.AddRange(asset, manage);
            var issuer = db.Users.Include(u => u.Permissions).Single(u => u.Value == Issuer);
            issuer.Permissions.Add(asset);
            issuer.Permissions.Add(manage);
        });

        var issued = await _tokens.IssueOwnAsync(Issuer, "cmdb-mover", "entities:read,entities:write,entities:move");
        var rotated = await _tokens.RotateAsync(issued.Id, Issuer, Issuer);

        Assert.Equal(["entities:read", "entities:write", "entities:move"], issued.Scopes);
        Assert.Contains("entities:move", rotated.Scopes);
        Assert.Equal(["asset", EntityPermissions.Manage], Row(issued.Id).Permissions.Select(p => p.Permission.Key).Order().ToArray());
    }
}
