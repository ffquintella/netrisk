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
using Model.Messages;
using ServerServices.Findings;
using ServerServices.Interfaces;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Track3;

/// <summary>
/// S77 D7 and D8 over the real token service and an in-memory store: the required expiry, self-service issuance and its
/// limits, rotation with overlap, revocation reasons, the owner and state filters and the delegable read (T590), and the
/// owner's in-app notice of what somebody else did to a token acting as them (T591). Every test here was seen failing.
/// </summary>
[TestSubject(typeof(ApiTokensService))]
public class ApiTokensServiceManagementTest : InMemoryServiceTestBase
{
    private const int Owner = 1;     // vulnerabilities + hosts + api_tokens_own, assigned to 100 (child 101)
    private const int Admin = 2;     // admin flag + configuration + vulnerabilities, no assignment
    private const int Other = 3;     // vulnerabilities + api_tokens_own, assigned to 200
    private const int Disabled = 4;  // vulnerabilities, disabled

    private const int Parent = 100;
    private const int Child = 101;
    private const int OtherRoot = 200;

    private readonly IApiTokensService _tokens;

    public ApiTokensServiceManagementTest()
    {
        Seed(db =>
        {
            var configuration = Permission(1, "configuration", "Configuration");
            var riskManagement = Permission(2, "riskmanagement", "Risk management");
            var globalScope = Permission(3, GlobalScopePermission.PermissionKey, "Global scope");
            var vulnerabilities = Permission(4, "vulnerabilities", "Vulnerabilities");
            var hosts = Permission(5, "hosts", "Hosts");
            var hostsCreate = Permission(6, "hosts_create", "Create hosts");
            var own = Permission(7, ApiTokenPolicy.OwnTokensPermission, "Own API tokens");
            db.Permissions.AddRange(configuration, riskManagement, globalScope, vulnerabilities, hosts, hostsCreate, own);

            db.Users.AddRange(
                NewUser(Owner, "owner", vulnerabilities, hosts, own),
                NewUser(Admin, "admin", configuration, vulnerabilities).With(u => u.Admin = true),
                NewUser(Other, "other", vulnerabilities, own),
                NewUser(Disabled, "departed", vulnerabilities).With(u => u.Enabled = false));

            db.Entities.AddRange(Entity(Parent, null), Entity(Child, Parent), Entity(OtherRoot, null));
            db.EntitiesProperties.Add(new EntitiesProperty
            {
                Id = 1, Entity = Child, Type = "name", Name = "name", Value = "Application A", OldValue = ""
            });
            db.UserEntityRoles.AddRange(Assignment(1, Owner, Parent), Assignment(2, Other, OtherRoot));
        });

        _tokens = GetService<IApiTokensService>();
    }

    private static Permission Permission(int id, string key, string name) =>
        new() { Id = id, Key = key, Name = name, Description = name + " description", Order = id };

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

    /// <summary>A fresh service, so a policy setting seeded by the test is read rather than an earlier cached one.</summary>
    private IApiTokensService WithSettings(params (string Name, string Value)[] settings)
    {
        Seed(db => db.Settings.AddRange(settings.Select(s => new Setting { Name = s.Name, Value = s.Value })));
        return GetService<IApiTokensService>();
    }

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

    /// <summary>Deletes an entity with the token tracked, so EF applies the foreign key's set-null as MariaDB would (G5).</summary>
    private void DeleteEntityBehind(int tokenId, int entityId)
    {
        using var db = OpenContext();
        var token = db.ApiTokens.Single(t => t.Id == tokenId);
        db.EntitiesProperties.RemoveRange(db.EntitiesProperties.Where(p => p.Entity == entityId));
        db.Entities.Remove(db.Entities.Single(e => e.Id == entityId));
        db.SaveChanges();
        Assert.Null(token.EntityId);
    }

    private Message[] MessagesTo(int userId)
    {
        using var db = OpenContext();
        return db.Messages.AsNoTracking().Where(m => m.UserId == userId).ToArray();
    }

    private Task<IssuedApiToken> IssueOwn(string name = "inventory", string scopes = ApiTokenScopes.HostsRead,
        DateTime? expiresAt = null, int? entityId = null, string[]? permissions = null) =>
        _tokens.IssueOwnAsync(Owner, name, scopes, expiresAt, entityId, permissions);

    private static void AssertRefused(ApiTokenIssuanceRefusedException ex, int status, string error)
    {
        Assert.Equal(status, ex.StatusCode);
        Assert.Equal(error, ex.Error);
    }

    // --- D7 expiry ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// [R] D7: a token a person asks for always expires. Without an expiry it gets the default (90 days) and the response
    /// says so; beyond the ceiling (180 days) it is refused; within it, the asked expiry is kept. Nothing is written for
    /// the refusal.
    /// </summary>
    [Fact]
    public async Task TestANewTokenAlwaysExpiresWithinTheCeiling()
    {
        var before = DateTime.UtcNow;
        var defaulted = await _tokens.IssueRequestedAsync(Admin, null, "ci", ApiTokenScopes.VulnerabilitiesRead);

        Assert.True(defaulted.ExpiryDefaulted);
        Assert.NotNull(defaulted.ExpiresAt);
        Assert.InRange(defaulted.ExpiresAt!.Value, before.AddDays(90).AddMinutes(-1), DateTime.UtcNow.AddDays(90).AddMinutes(1));
        Assert.Equal(defaulted.ExpiresAt, Row(defaulted.Id).ExpiresAt);

        var ex = await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _tokens.IssueRequestedAsync(Admin, null, "ci", ApiTokenScopes.VulnerabilitiesRead, DateTime.UtcNow.AddDays(181)));
        Assert.Equal("expiresAt", ex.ParameterName);
        Assert.Equal(1, TokenCount());

        var asked = DateTime.UtcNow.AddDays(30);
        var kept = await _tokens.IssueRequestedAsync(Admin, null, "ci", ApiTokenScopes.VulnerabilitiesRead, asked);
        Assert.False(kept.ExpiryDefaulted);
        Assert.Equal(asked, Row(kept.Id).ExpiresAt);
    }

    /// <summary>[R] The ceiling and the default are the policy's settings, read from <c>settings</c>.</summary>
    [Fact]
    public async Task TestTheLifetimeFollowsThePolicySettings()
    {
        var tokens = WithSettings((ApiTokenPolicy.DefaultLifetimeDaysSetting, "7"), (ApiTokenPolicy.MaxLifetimeDaysSetting, "10"));

        var issued = await tokens.IssueOwnAsync(Owner, "short", ApiTokenScopes.HostsRead);
        Assert.InRange(issued.ExpiresAt!.Value, DateTime.UtcNow.AddDays(7).AddMinutes(-1), DateTime.UtcNow.AddDays(7).AddMinutes(1));

        var ex = await Assert.ThrowsAsync<InvalidParameterException>(() =>
            tokens.IssueOwnAsync(Owner, "long", ApiTokenScopes.HostsRead, DateTime.UtcNow.AddDays(11)));
        Assert.Equal("expiresAt", ex.ParameterName);
    }

    // --- self-service (D7) -------------------------------------------------------------------------------------------

    /// <summary>[R] A self-service token acts as its owner, issued by them, delegated, with no per-token rate limit.</summary>
    [Fact]
    public async Task TestOwnIssuanceIsDelegatedAndActsAsTheOwner()
    {
        var issued = await IssueOwn(entityId: Child, permissions: ["hosts"]);

        var row = Row(issued.Id);
        Assert.Equal(Owner, row.UserId);
        Assert.Equal(Owner, row.CreatedById);
        Assert.False(row.InheritsUserPermissions);
        Assert.Null(row.RateLimitPerMinute);
        Assert.Equal(["hosts"], row.Permissions.Select(p => p.Permission!.Key));
        Assert.StartsWith(ApiToken.SecretPrefix, issued.Secret);
        Assert.Empty(MessagesTo(Owner));
    }

    /// <summary>[R] At most the policy's number of usable tokens: 409 <c>too_many_tokens</c>; a revoked one does not count.</summary>
    [Fact]
    public async Task TestOwnIssuanceIsLimitedToTheActiveMaximum()
    {
        var tokens = WithSettings((ApiTokenPolicy.MaxActivePerUserSetting, "2"));
        var first = await tokens.IssueOwnAsync(Owner, "one", ApiTokenScopes.HostsRead);
        await tokens.IssueOwnAsync(Owner, "two", ApiTokenScopes.HostsRead);

        var ex = await Assert.ThrowsAsync<ApiTokenIssuanceRefusedException>(() =>
            tokens.IssueOwnAsync(Owner, "three", ApiTokenScopes.HostsRead));
        AssertRefused(ex, 409, ApiTokenIssuanceRefusedException.TooManyTokensError);
        Assert.Equal(2, TokenCount());

        await tokens.RevokeAsync(first.Id, Owner);
        await tokens.IssueOwnAsync(Owner, "three", ApiTokenScopes.HostsRead);
        Assert.Equal(3, TokenCount());
    }

    /// <summary>[R] A name is unique among the owner's usable tokens (409 <c>name_in_use</c>); a revoked token's is free again.</summary>
    [Fact]
    public async Task TestOwnIssuanceRefusesANameInUse()
    {
        var first = await IssueOwn("inventory");

        var ex = await Assert.ThrowsAsync<ApiTokenIssuanceRefusedException>(() => IssueOwn(" Inventory "));
        AssertRefused(ex, 409, ApiTokenIssuanceRefusedException.NameInUseError);

        await _tokens.IssueOwnAsync(Other, "inventory", ApiTokenScopes.VulnerabilitiesRead);
        await _tokens.RevokeAsync(first.Id, Owner);
        await IssueOwn("inventory");
        Assert.Equal(3, TokenCount());
    }

    /// <summary>[R] Self-service keeps every issuance rule: a key the owner does not hold is still refused 403.</summary>
    [Fact]
    public async Task TestOwnIssuanceKeepsTheDelegationRules()
    {
        var ex = await Assert.ThrowsAsync<ApiTokenIssuanceRefusedException>(() =>
            IssueOwn(scopes: ApiTokenScopes.HostsWrite));

        AssertRefused(ex, 403, ApiTokenIssuanceRefusedException.PermissionNotDelegableError);
        Assert.Equal(0, TokenCount());
    }

    // --- rotation (D7) -----------------------------------------------------------------------------------------------

    /// <summary>
    /// [R] D7: rotation issues a new delegated token with the same name, scopes, delegation, binding, rate limit and owner,
    /// a fresh default expiry and a link to the old one, whose expiry becomes the end of the overlap (24 hours). Both
    /// secrets work during the overlap, and the new one is shown once.
    /// </summary>
    [Fact]
    public async Task TestRotationIssuesALinkedCopyAndShortensTheOldOne()
    {
        var old = await _tokens.IssueRequestedAsync(Admin, Owner, "inventory", ApiTokenScopes.HostsRead,
            DateTime.UtcNow.AddDays(100), Child, 60, ["hosts"]);

        var before = DateTime.UtcNow;
        var rotated = await _tokens.RotateAsync(old.Id, Owner, ownerId: Owner);

        var oldRow = Row(old.Id);
        var newRow = Row(rotated.Id);
        Assert.NotEqual(old.Id, rotated.Id);
        Assert.NotEqual(old.Secret, rotated.Secret);
        Assert.Equal(old.Id, newRow.ReplacesTokenId);
        Assert.Equal(old.Id, rotated.ReplacesTokenId);
        Assert.Equal(("inventory", ApiTokenScopes.HostsRead, Child, Owner, 60),
            (newRow.Name, newRow.Scopes, newRow.EntityId, newRow.UserId, newRow.RateLimitPerMinute));
        Assert.True(newRow.IsEntityBound);
        Assert.False(newRow.InheritsUserPermissions);
        Assert.Equal(["hosts"], newRow.Permissions.Select(p => p.Permission!.Key));
        Assert.Equal(Owner, newRow.CreatedById);
        Assert.InRange(newRow.ExpiresAt!.Value, before.AddDays(90).AddMinutes(-1), DateTime.UtcNow.AddDays(90).AddMinutes(1));

        Assert.InRange(oldRow.ExpiresAt!.Value, before.AddHours(24).AddMinutes(-1), DateTime.UtcNow.AddHours(24).AddMinutes(1));
        Assert.Equal(oldRow.ExpiresAt, rotated.ReplacedTokenExpiresAt);
        Assert.Null(oldRow.RevokedAt);
        Assert.NotNull(await _tokens.AuthenticateAsync(old.Secret));
        Assert.NotNull(await _tokens.AuthenticateAsync(rotated.Secret));
    }

    /// <summary>[R] The overlap never extends the old token: one expiring in two hours keeps its own expiry.</summary>
    [Fact]
    public async Task TestRotationNeverExtendsTheOldTokensExpiry()
    {
        var soon = DateTime.UtcNow.AddHours(2);
        var old = await IssueOwn(expiresAt: soon);

        await _tokens.RotateAsync(old.Id, Owner, ownerId: Owner);

        Assert.Equal(soon, Row(old.Id).ExpiresAt);
    }

    /// <summary>[R] With a zero overlap the old token is revoked at once, its reason <c>Rotated</c>.</summary>
    [Fact]
    public async Task TestAZeroOverlapRevokesTheOldTokenAsRotated()
    {
        var tokens = WithSettings((ApiTokenPolicy.RotationOverlapHoursSetting, "0"));
        var old = await tokens.IssueOwnAsync(Owner, "inventory", ApiTokenScopes.HostsRead);

        var rotated = await tokens.RotateAsync(old.Id, Owner);

        var row = Row(old.Id);
        Assert.NotNull(row.RevokedAt);
        Assert.Equal(ApiTokenRevocationReason.Rotated, row.RevocationReason);
        Assert.Null(await tokens.AuthenticateAsync(old.Secret));
        Assert.NotNull(await tokens.AuthenticateAsync(rotated.Secret));
    }

    /// <summary>
    /// [R] D3: rotating a legacy token makes it delegated, with its scopes' required keys — the rotation path an older
    /// token takes out of "every permission of its owner".
    /// </summary>
    [Fact]
    public async Task TestRotatingALegacyTokenMakesItDelegatedWithItsScopesRequiredKeys()
    {
        int legacyId;
        await using (var db = OpenContext())
            legacyId = (await _tokens.IssueAsync(db, "report", ApiTokenScopes.HostsRead, Owner, Admin,
                DateTime.UtcNow.AddDays(30), null, null)).Id;
        Assert.True(Row(legacyId).InheritsUserPermissions);

        var rotated = await _tokens.RotateAsync(legacyId, Admin);

        var row = Row(rotated.Id);
        Assert.False(row.InheritsUserPermissions);
        Assert.Equal(["hosts"], row.Permissions.Select(p => p.Permission!.Key));
    }

    /// <summary>[R] A revoked token, a token already rotated, and one bound to a deleted entity cannot be rotated: 409.</summary>
    [Fact]
    public async Task TestATokenThatCannotGoOnIsNotRotated()
    {
        var revoked = await IssueOwn("revoked");
        await _tokens.RevokeAsync(revoked.Id, Owner);
        var rotatedOnce = await IssueOwn("rotated");
        await _tokens.RotateAsync(rotatedOnce.Id, Owner);
        var bound = await IssueOwn("bound", entityId: Child);
        DeleteEntityBehind(bound.Id, Child);

        var count = TokenCount();
        foreach (var id in new[] { revoked.Id, rotatedOnce.Id, bound.Id })
        {
            var ex = await Assert.ThrowsAsync<ApiTokenIssuanceRefusedException>(() => _tokens.RotateAsync(id, Owner));
            AssertRefused(ex, 409, ApiTokenIssuanceRefusedException.TokenNotRotatableError);
        }

        Assert.Equal(count, TokenCount());
    }

    /// <summary>[R] The plugin-sync token is the API's own to rotate: 409 <c>system_token</c>.</summary>
    [Fact]
    public async Task TestTheSystemTokenIsNotRotatedByHand()
    {
        int id;
        await using (var db = OpenContext())
            id = (await _tokens.IssueAsync(db, Model.Plugins.PluginSyncToken.TokenName, ApiTokenScopes.PluginsSync, Admin,
                null, DateTime.UtcNow.AddDays(30), null, 30)).Id;

        var ex = await Assert.ThrowsAsync<ApiTokenIssuanceRefusedException>(() => _tokens.RotateAsync(id, Admin));

        AssertRefused(ex, 409, ApiTokenIssuanceRefusedException.SystemTokenError);
    }

    /// <summary>
    /// [R] Rotation is issuance again: a delegated key the owner lost since is refused (403), and nothing changes — the
    /// old token keeps its expiry and no new token is written.
    /// </summary>
    [Fact]
    public async Task TestRotationChecksTheDelegationAgainAndWritesNothingWhenRefused()
    {
        var old = await IssueOwn(permissions: ["hosts"]);
        var expiry = Row(old.Id).ExpiresAt;
        await using (var db = OpenContext())
        {
            var owner = await db.Users.Include(u => u.Permissions).SingleAsync(u => u.Value == Owner);
            owner.Permissions.Remove(owner.Permissions.Single(p => p.Key == "hosts"));
            await db.SaveChangesAsync();
        }

        var ex = await Assert.ThrowsAsync<ApiTokenIssuanceRefusedException>(() => _tokens.RotateAsync(old.Id, Owner));

        AssertRefused(ex, 403, ApiTokenIssuanceRefusedException.PermissionNotDelegableError);
        Assert.Equal(1, TokenCount());
        Assert.Equal(expiry, Row(old.Id).ExpiresAt);
    }

    /// <summary>[R] Rotating another user's token is issuing one acting as them: the on-behalf rule refuses it unchanged.</summary>
    [Fact]
    public async Task TestRotationKeepsTheOnBehalfRule()
    {
        var admins = await _tokens.IssueOwnAsync(Admin, "admins", ApiTokenScopes.VulnerabilitiesRead);
        var expiry = Row(admins.Id).ExpiresAt;

        var ex = await Assert.ThrowsAsync<ApiTokenIssuanceRefusedException>(() => _tokens.RotateAsync(admins.Id, Owner));

        AssertRefused(ex, 403, ApiTokenIssuanceRefusedException.OwnerMorePrivilegedError);
        Assert.Equal(1, TokenCount());
        Assert.Equal(expiry, Row(admins.Id).ExpiresAt);
    }

    // --- the owner restriction (/mine) -------------------------------------------------------------------------------

    /// <summary>[R] Through the owner restriction another user's token is not found — read, rotated or revoked — and nothing changes.</summary>
    [Fact]
    public async Task TestAnotherUsersTokenIsNotFoundThroughTheOwnerRestriction()
    {
        var foreign = await _tokens.IssueOwnAsync(Other, "theirs", ApiTokenScopes.VulnerabilitiesRead);

        await Assert.ThrowsAsync<DataNotFoundException>(() => _tokens.GetRecordAsync(foreign.Id, Owner));
        await Assert.ThrowsAsync<DataNotFoundException>(() => _tokens.RotateAsync(foreign.Id, Owner, Owner));
        await Assert.ThrowsAsync<DataNotFoundException>(() =>
            _tokens.RevokeAsync(foreign.Id, Owner, ApiTokenRevocationReason.Manual, Owner));
        await Assert.ThrowsAsync<DataNotFoundException>(() => _tokens.GetRecordAsync(9999, Owner));

        var row = Row(foreign.Id);
        Assert.Null(row.RevokedAt);
        Assert.Equal(1, TokenCount());
    }

    /// <summary>[R] D7: the owner may revoke a token issued on their behalf; the reason given is recorded.</summary>
    [Fact]
    public async Task TestTheOwnerRevokesATokenIssuedOnTheirBehalf()
    {
        var onBehalf = await _tokens.IssueRequestedAsync(Admin, Owner, "inventory", ApiTokenScopes.HostsRead);

        await _tokens.RevokeAsync(onBehalf.Id, Owner, ApiTokenRevocationReason.Policy, Owner);

        var row = Row(onBehalf.Id);
        Assert.Equal(Owner, row.RevokedById);
        Assert.Equal(ApiTokenRevocationReason.Policy, row.RevocationReason);
    }

    /// <summary>[R] <c>Rotated</c> is the rotation's own reason and is not accepted by hand.</summary>
    [Fact]
    public async Task TestARevocationCannotClaimToBeARotation()
    {
        var issued = await IssueOwn();

        var ex = await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _tokens.RevokeAsync(issued.Id, Owner, ApiTokenRevocationReason.Rotated));

        Assert.Equal("reason", ex.ParameterName);
        Assert.Null(Row(issued.Id).RevokedAt);
    }

    // --- lists (D8) --------------------------------------------------------------------------------------------------

    /// <summary>
    /// [R] D8: each token's state, filtered by owner and by state; revoked tokens only when asked for. A disabled owner's
    /// token is <c>OwnerDisabled</c>, one expiring within 14 days <c>ExpiringSoon</c>, a deleted binding <c>EntityDeleted</c>.
    /// </summary>
    [Fact]
    public async Task TestTheListCarriesStatesAndFiltersByOwnerAndState()
    {
        var active = await IssueOwn("active");
        var soon = await IssueOwn("soon", expiresAt: DateTime.UtcNow.AddDays(5));
        var revoked = await IssueOwn("revoked");
        await _tokens.RevokeAsync(revoked.Id, Owner);
        var bound = await IssueOwn("bound", entityId: Child);
        var departed = await _tokens.IssueRequestedAsync(Admin, null, "departed", ApiTokenScopes.VulnerabilitiesRead);
        await using (var db = OpenContext())
        {
            (await db.ApiTokens.SingleAsync(t => t.Id == departed.Id)).UserId = Disabled;
            await db.SaveChangesAsync();
        }
        DeleteEntityBehind(bound.Id, Child);

        var states = (await _tokens.ListAsync(new ApiTokenListFilter { IncludeRevoked = true }))
            .ToDictionary(r => r.Token.Id, r => r.State);
        Assert.Equal(ApiTokenState.Active, states[active.Id]);
        Assert.Equal(ApiTokenState.ExpiringSoon, states[soon.Id]);
        Assert.Equal(ApiTokenState.Revoked, states[revoked.Id]);
        Assert.Equal(ApiTokenState.EntityDeleted, states[bound.Id]);
        Assert.Equal(ApiTokenState.OwnerDisabled, states[departed.Id]);

        Assert.DoesNotContain(await _tokens.ListAsync(new ApiTokenListFilter()), r => r.Token.Id == revoked.Id);
        Assert.Equal([departed.Id], (await _tokens.ListAsync(new ApiTokenListFilter { OwnerId = Disabled }))
            .Select(r => r.Token.Id));
        Assert.Equal([revoked.Id], (await _tokens.ListAsync(new ApiTokenListFilter { State = ApiTokenState.Revoked }))
            .Select(r => r.Token.Id));
        Assert.Equal([soon.Id], (await _tokens.ListAsync(new ApiTokenListFilter
            { OwnerId = Owner, State = ApiTokenState.ExpiringSoon })).Select(r => r.Token.Id));
    }

    /// <summary>
    /// [R] D3/D8: a delegated key the owner no longer holds is dormant, not hidden; effective keys are those carried now.
    /// The record names the owner, the issuer, the bound entity and the rotation link.
    /// </summary>
    [Fact]
    public async Task TestARecordShowsDormantKeysTheIssuerTheEntityAndTheRotationLink()
    {
        var old = await _tokens.IssueRequestedAsync(Admin, Owner, "inventory", ApiTokenScopes.HostsRead,
            entityId: Child, permissions: ["hosts"]);
        var rotated = await _tokens.RotateAsync(old.Id, Admin);
        await using (var db = OpenContext())
        {
            var owner = await db.Users.Include(u => u.Permissions).SingleAsync(u => u.Value == Owner);
            owner.Permissions.Remove(owner.Permissions.Single(p => p.Key == "hosts"));
            await db.SaveChangesAsync();
        }

        var record = await _tokens.GetRecordAsync(old.Id);
        Assert.Equal(rotated.Id, record.ReplacedByTokenId);
        Assert.Equal(["hosts"], record.DelegatedPermissions);
        Assert.Equal(["hosts"], record.DormantPermissions);
        Assert.Empty(record.EffectivePermissions);
        Assert.Equal("owner", record.Token.User!.Login);
        Assert.Equal("admin", record.Token.CreatedBy!.Login);
        Assert.Equal("Application A", record.EntityName);
    }

    // --- delegable (D8) ----------------------------------------------------------------------------------------------

    /// <summary>
    /// [R] D8: what may be delegated is what both hold that an offered scope uses, named from the permission catalogue;
    /// global scope is offered only when both grant it, and never listed as a key.
    /// </summary>
    [Fact]
    public async Task TestDelegableIsWhatBothHoldThatAScopeUses()
    {
        var own = await _tokens.GetDelegableAsync(Owner);
        Assert.Equal(Owner, own.UserId);
        Assert.Equal(["hosts", "vulnerabilities"], own.Permissions.Select(p => p.Key).Order(StringComparer.Ordinal));
        Assert.Equal("Hosts", own.Permissions.Single(p => p.Key == "hosts").Name);
        Assert.False(own.GlobalScopeOfferable);

        var admin = await _tokens.GetDelegableAsync(Admin);
        Assert.True(admin.GlobalScopeOfferable);
        Assert.DoesNotContain(admin.Permissions, p => p.Key is "configuration" or GlobalScopePermission.PermissionKey);

        var onBehalf = await _tokens.GetDelegableAsync(Admin, Owner);
        Assert.Equal(["hosts", "vulnerabilities"], onBehalf.Permissions.Select(p => p.Key).Order(StringComparer.Ordinal));
        Assert.False(onBehalf.GlobalScopeOfferable);
    }

    /// <summary>
    /// [R] T592: the delegable read carries the lifetime policy the desktop's issue dialog enforces (default and ceiling)
    /// and the rotation overlap its confirmation states, as the settings hold it, so the dialog never guesses 180 days.
    /// </summary>
    [Fact]
    public async Task TestDelegableCarriesTheLifetimePolicyTheDialogEnforces()
    {
        var tokens = WithSettings((ApiTokenPolicy.DefaultLifetimeDaysSetting, "30"),
            (ApiTokenPolicy.MaxLifetimeDaysSetting, "60"), (ApiTokenPolicy.RotationOverlapHoursSetting, "6"));

        var delegable = await tokens.GetDelegableAsync(Owner);

        Assert.Equal(30, delegable.DefaultLifetimeDays);
        Assert.Equal(60, delegable.MaxLifetimeDays);
        Assert.Equal(6, delegable.RotationOverlapHours);
    }

    /// <summary>[R] For an owner issuance would refuse, the read is refused the same way and reveals nothing.</summary>
    [Fact]
    public async Task TestDelegableIsRefusedForAnOwnerIssuanceWouldRefuse()
    {
        var disabled = await Assert.ThrowsAsync<ApiTokenIssuanceRefusedException>(() => _tokens.GetDelegableAsync(Admin, Disabled));
        AssertRefused(disabled, 400, ApiTokenIssuanceRefusedException.OwnerUnavailableError);

        var moreprivileged = await Assert.ThrowsAsync<ApiTokenIssuanceRefusedException>(() => _tokens.GetDelegableAsync(Owner, Admin));
        AssertRefused(moreprivileged, 403, ApiTokenIssuanceRefusedException.OwnerMorePrivilegedError);
    }

    // --- owner notices (T591) ----------------------------------------------------------------------------------------

    /// <summary>
    /// [R] T591: when somebody else issues, rotates or revokes a token acting as a user, that user gets an in-app message
    /// naming who did it and the token's name and key id — never its secret.
    /// </summary>
    [Fact]
    public async Task TestAnOwnerIsToldWhenSomebodyElseActsOnTheirToken()
    {
        var issued = await _tokens.IssueRequestedAsync(Admin, Owner, "inventory", ApiTokenScopes.HostsRead);
        var rotated = await _tokens.RotateAsync(issued.Id, Admin);
        await _tokens.RevokeAsync(rotated.Id, Admin);

        var messages = MessagesTo(Owner);
        Assert.Equal(3, messages.Length);
        Assert.All(messages, m =>
        {
            Assert.Equal((int)ChatTypes.GeneralAlerts, m.ChatId);
            Assert.Equal((int)MessageType.Warning, m.Type);
            Assert.Contains("admin", m.Message1);
            Assert.Contains("inventory", m.Message1);
            Assert.DoesNotContain(issued.Secret, m.Message1);
            Assert.DoesNotContain(rotated.Secret, m.Message1);
        });
        Assert.Contains(messages, m => m.Message1!.Contains("issued") && m.Message1.Contains(issued.KeyId));
        Assert.Contains(messages, m => m.Message1!.Contains("rotated") && m.Message1.Contains(rotated.KeyId));
        Assert.Contains(messages, m => m.Message1!.Contains("revoked") && m.Message1.Contains(rotated.KeyId));
        Assert.Empty(MessagesTo(Admin));
    }

    /// <summary>[R] An owner acting on their own token is not told about it.</summary>
    [Fact]
    public async Task TestNoNoticeWhenTheOwnerActs()
    {
        var issued = await IssueOwn();
        var rotated = await _tokens.RotateAsync(issued.Id, Owner, Owner);
        await _tokens.RevokeAsync(rotated.Id, Owner, ApiTokenRevocationReason.Manual, Owner);

        Assert.Empty(MessagesTo(Owner));
    }
}
