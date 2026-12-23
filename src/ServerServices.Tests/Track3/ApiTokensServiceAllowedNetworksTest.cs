using System;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.EntityFrameworkCore;
using Model.Entities;
using Model.Exceptions;
using Model.Findings;
using Model.Plugins;
using ServerServices.Findings;
using ServerServices.Interfaces;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Track3;

/// <summary>
/// T596 (S77 D7, S82 N8) over the real token service and an in-memory store: a token's allowed networks are set at issue
/// (both routes), stored normalised, carried by rotation, and changed later only through <c>SetAllowedNetworksAsync</c> —
/// freely by a <c>configuration</c> holder (widening a more privileged owner's token is issuance and keeps its rule), only
/// narrowed by the owner. No list is no restriction. Addresses are from the documentation ranges.
/// </summary>
[TestSubject(typeof(ApiTokensService))]
public class ApiTokensServiceAllowedNetworksTest : InMemoryServiceTestBase
{
    private const int Owner = 1;     // hosts + vulnerabilities + api_tokens_own
    private const int Admin = 2;     // admin flag + configuration + vulnerabilities
    private const int Operator = 3;  // configuration + vulnerabilities, not an administrator
    private const int Other = 4;     // hosts + api_tokens_own

    private readonly IApiTokensService _tokens;

    public ApiTokensServiceAllowedNetworksTest()
    {
        Seed(db =>
        {
            var configuration = Permission(1, "configuration");
            var vulnerabilities = Permission(2, "vulnerabilities");
            var hosts = Permission(3, "hosts");
            var own = Permission(4, ApiTokenPolicy.OwnTokensPermission);
            // An administrator's unbound token is derived global scope, so the catalogue must hold the key to store it.
            var globalScope = Permission(5, GlobalScopePermission.PermissionKey);
            db.Permissions.AddRange(configuration, vulnerabilities, hosts, own, globalScope);

            db.Users.AddRange(
                NewUser(Owner, "owner", hosts, vulnerabilities, own),
                NewUser(Admin, "admin", configuration, vulnerabilities).With(u => u.Admin = true),
                NewUser(Operator, "operator", configuration, vulnerabilities, hosts),
                NewUser(Other, "other", hosts, own));
        });

        _tokens = GetService<IApiTokensService>();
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

    private string? Stored(int id)
    {
        using var db = OpenContext();
        return db.ApiTokens.AsNoTracking().Single(t => t.Id == id).AllowedNetworks;
    }

    private int TokenCount()
    {
        using var db = OpenContext();
        return db.ApiTokens.Count();
    }

    private Task<IssuedApiToken> IssueOwn(params string[]? networks) =>
        _tokens.IssueOwnAsync(Owner, "inventory", ApiTokenScopes.HostsRead, allowedNetworks: networks);

    private static void AssertRefused(ApiTokenIssuanceRefusedException ex, int status, string error)
    {
        Assert.Equal(status, ex.StatusCode);
        Assert.Equal(error, ex.Error);
    }

    // --- issue -------------------------------------------------------------------------------------------------------

    /// <summary>[R] Both issue paths store the list normalised and answer it; the answer never carries more than the list.</summary>
    [Fact]
    public async Task TestIssueStoresTheNormalisedList()
    {
        var own = await IssueOwn("192.0.2.10", "2001:DB8::/32", "192.0.2.10/32");
        Assert.Equal("192.0.2.10/32,2001:db8::/32", Stored(own.Id));
        Assert.Equal(["192.0.2.10/32", "2001:db8::/32"], own.AllowedNetworks);

        var administered = await _tokens.IssueRequestedAsync(Admin, Owner, "ci", ApiTokenScopes.HostsRead,
            allowedNetworks: ["198.51.100.0/24"]);
        Assert.Equal("198.51.100.0/24", Stored(administered.Id));
        Assert.Equal(["198.51.100.0/24"], administered.AllowedNetworks);
    }

    /// <summary>[R] No list, or an empty one, is no restriction: the column stays null, as on every older token.</summary>
    [Fact]
    public async Task TestIssueWithoutAListStoresNoRestriction()
    {
        var none = await IssueOwn(null);
        var empty = await _tokens.IssueOwnAsync(Owner, "second", ApiTokenScopes.HostsRead, allowedNetworks: []);

        Assert.Null(Stored(none.Id));
        Assert.Null(Stored(empty.Id));
        Assert.Empty(none.AllowedNetworks);
    }

    /// <summary>[R] A bad entry refuses the whole issue with 400 on <c>allowedNetworks</c>, and nothing is written.</summary>
    [Theory]
    [InlineData("app.example.com")]
    [InlineData("192.0.2.0/33")]
    [InlineData("")]
    [InlineData("192.0.2.*")]
    [InlineData("0.0.0.0/0")]
    public async Task TestABadEntryRefusesTheIssue(string entry)
    {
        var own = await Assert.ThrowsAsync<InvalidParameterException>(() => IssueOwn("192.0.2.0/24", entry));
        Assert.Equal("allowedNetworks", own.ParameterName);

        var administered = await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _tokens.IssueRequestedAsync(Admin, Owner, "ci", ApiTokenScopes.HostsRead, allowedNetworks: [entry]));
        Assert.Equal("allowedNetworks", administered.ParameterName);

        Assert.Equal(0, TokenCount());
    }

    [Fact]
    public async Task TestTwentyOneEntriesRefuseTheIssue()
    {
        var entries = Enumerable.Range(1, 21).Select(i => $"192.0.2.{i}").ToArray();

        var ex = await Assert.ThrowsAsync<InvalidParameterException>(() => IssueOwn(entries));

        Assert.Equal("allowedNetworks", ex.ParameterName);
        Assert.Equal(0, TokenCount());
    }

    // --- rotation ------------------------------------------------------------------------------------------------------

    /// <summary>[R] Rotation carries the list to the successor unchanged, from either route.</summary>
    [Fact]
    public async Task TestRotationCarriesTheList()
    {
        var issued = await IssueOwn("192.0.2.0/24", "2001:db8::/32");

        var own = await _tokens.RotateAsync(issued.Id, Owner, Owner);
        Assert.Equal("192.0.2.0/24,2001:db8::/32", Stored(own.Id));
        Assert.Equal(["192.0.2.0/24", "2001:db8::/32"], own.AllowedNetworks);

        var administered = await _tokens.RotateAsync(own.Id, Admin);
        Assert.Equal("192.0.2.0/24,2001:db8::/32", Stored(administered.Id));
    }

    [Fact]
    public async Task TestRotationOfATokenWithoutAListKeepsNone()
    {
        var issued = await IssueOwn(null);

        var rotated = await _tokens.RotateAsync(issued.Id, Owner, Owner);

        Assert.Null(Stored(rotated.Id));
    }

    // --- the administrator's change ----------------------------------------------------------------------------------

    /// <summary>[R] A <c>configuration</c> holder sets, widens and clears any token's list; the record answers it.</summary>
    [Fact]
    public async Task TestAnAdministratorSetsWidensAndClearsTheList()
    {
        var issued = await IssueOwn("192.0.2.10");

        var widened = await _tokens.SetAllowedNetworksAsync(issued.Id, Admin, ["192.0.2.0/24", "198.51.100.0/24"]);
        Assert.Equal("192.0.2.0/24,198.51.100.0/24", Stored(issued.Id));
        Assert.Equal("192.0.2.0/24,198.51.100.0/24", widened.Token.AllowedNetworks);

        await _tokens.SetAllowedNetworksAsync(issued.Id, Admin, []);
        Assert.Null(Stored(issued.Id));
    }

    /// <summary>
    /// [R] The change is recorded in the trail like any other change of the token row, with both values. (A change from
    /// or to no list is recorded by column name only: the context keeps no value when either side is null.)
    /// </summary>
    [Fact]
    public async Task TestTheChangeIsAudited()
    {
        var issued = await IssueOwn("192.0.2.10");

        await _tokens.SetAllowedNetworksAsync(issued.Id, Admin, ["192.0.2.0/24"]);

        using var db = OpenContext();
        var audit = Assert.Single(db.Audits.AsNoTracking()
            .Where(a => a.TableName == nameof(ApiToken) && a.Type == "Update").ToList());
        Assert.Contains(nameof(ApiToken.AllowedNetworks), audit.AffectedColumns);
        Assert.Contains("192.0.2.10/32", audit.OldValues);
        Assert.Contains("192.0.2.0/24", audit.NewValues);
    }

    /// <summary>[R] Somebody else's change is told to the owner in-app, as issue, rotation and revocation are (T591).</summary>
    [Fact]
    public async Task TestTheOwnerIsToldOfAnotherUsersChange()
    {
        var issued = await IssueOwn(null);

        await _tokens.SetAllowedNetworksAsync(issued.Id, Admin, ["192.0.2.0/24"]);

        using var db = OpenContext();
        var message = Assert.Single(db.Messages.AsNoTracking().Where(m => m.UserId == Owner).ToList());
        Assert.Contains(issued.KeyId, message.Message1);
        Assert.Contains("192.0.2.0/24", message.Message1);
    }

    [Fact]
    public async Task TestABadEntryChangesNothing()
    {
        var issued = await IssueOwn("192.0.2.0/24");

        var ex = await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _tokens.SetAllowedNetworksAsync(issued.Id, Admin, ["app.example.com"]));

        Assert.Equal("allowedNetworks", ex.ParameterName);
        Assert.Equal("192.0.2.0/24", Stored(issued.Id));
    }

    [Fact]
    public async Task TestAMissingListIsRefusedRatherThanReadAsAClear()
    {
        var issued = await IssueOwn("192.0.2.0/24");

        await Assert.ThrowsAsync<InvalidParameterException>(() => _tokens.SetAllowedNetworksAsync(issued.Id, Admin, null));

        Assert.Equal("192.0.2.0/24", Stored(issued.Id));
    }

    /// <summary>
    /// [R] Narrowing is a restriction anybody who manages the token may impose; widening a token is issuing reach, so a
    /// non-administrator cannot widen an administrator's token (403 <c>owner_more_privileged</c>), as they cannot rotate it.
    /// </summary>
    [Fact]
    public async Task TestWideningAMorePrivilegedOwnersTokenKeepsTheOnBehalfRule()
    {
        var administrators = await _tokens.IssueRequestedAsync(Admin, null, "admin-ci", ApiTokenScopes.VulnerabilitiesRead,
            allowedNetworks: ["192.0.2.0/24"]);

        await _tokens.SetAllowedNetworksAsync(administrators.Id, Operator, ["192.0.2.0/25"]);
        Assert.Equal("192.0.2.0/25", Stored(administrators.Id));

        var ex = await Assert.ThrowsAsync<ApiTokenIssuanceRefusedException>(() =>
            _tokens.SetAllowedNetworksAsync(administrators.Id, Operator, ["192.0.2.0/24"]));
        AssertRefused(ex, 403, ApiTokenIssuanceRefusedException.OwnerMorePrivilegedError);
        Assert.Equal("192.0.2.0/25", Stored(administrators.Id));
    }

    [Fact]
    public async Task TestARevokedTokenIsNotChanged()
    {
        var issued = await IssueOwn("192.0.2.0/24");
        await _tokens.RevokeAsync(issued.Id, Admin);

        var ex = await Assert.ThrowsAsync<ApiTokenIssuanceRefusedException>(() =>
            _tokens.SetAllowedNetworksAsync(issued.Id, Admin, []));

        AssertRefused(ex, 409, ApiTokenIssuanceRefusedException.TokenRevokedError);
        Assert.Equal("192.0.2.0/24", Stored(issued.Id));
    }

    /// <summary>The plugin-sync token is the API's own; its source filter is <c>PluginSync:AllowedClientCidrs</c>.</summary>
    [Fact]
    public async Task TestThePluginSyncTokenIsNotChanged()
    {
        int id;
        await using (var db = OpenContext())
        {
            var token = new ApiToken
            {
                Name = PluginSyncToken.TokenName, KeyId = "00aa00aa00aa00aa", SecretHash = "h", UserId = Admin,
                Scopes = ApiTokenScopes.PluginsSync, CreatedAt = DateTime.UtcNow
            };
            db.ApiTokens.Add(token);
            await db.SaveChangesAsync();
            id = token.Id;
        }

        var ex = await Assert.ThrowsAsync<ApiTokenIssuanceRefusedException>(() =>
            _tokens.SetAllowedNetworksAsync(id, Admin, ["192.0.2.0/24"]));

        AssertRefused(ex, 409, ApiTokenIssuanceRefusedException.SystemTokenError);
        Assert.Null(Stored(id));
    }

    [Fact]
    public async Task TestAMissingTokenIsNotFound()
    {
        await Assert.ThrowsAsync<DataNotFoundException>(() => _tokens.SetAllowedNetworksAsync(999, Admin, []));
    }

    // --- the owner's change ------------------------------------------------------------------------------------------

    /// <summary>[R] The owner may narrow the list, keep it, or set one on a token that has none.</summary>
    [Fact]
    public async Task TestTheOwnerMayNarrowOrKeepTheList()
    {
        var unrestricted = await IssueOwn(null);
        await _tokens.SetAllowedNetworksAsync(unrestricted.Id, Owner, ["192.0.2.0/24"], Owner);
        Assert.Equal("192.0.2.0/24", Stored(unrestricted.Id));

        await _tokens.SetAllowedNetworksAsync(unrestricted.Id, Owner, ["192.0.2.0/24"], Owner);
        await _tokens.SetAllowedNetworksAsync(unrestricted.Id, Owner, ["192.0.2.128/25", "192.0.2.7"], Owner);
        Assert.Equal("192.0.2.128/25,192.0.2.7/32", Stored(unrestricted.Id));
    }

    /// <summary>
    /// [R] The owner never widens: an entry outside the current list, a wider range, or clearing the list (which accepts
    /// every address) is 403 <c>allowed_networks_widened</c> and nothing changes — including a list an administrator set.
    /// </summary>
    [Theory]
    [InlineData("192.0.2.0/23")]
    [InlineData("192.0.2.0/25 198.51.100.0/24")]
    [InlineData("2001:db8::/32")]
    [InlineData("")]
    public async Task TestTheOwnerCannotWidenTheList(string proposed)
    {
        var issued = await IssueOwn(null);
        await _tokens.SetAllowedNetworksAsync(issued.Id, Admin, ["192.0.2.0/24"]);

        var ex = await Assert.ThrowsAsync<ApiTokenIssuanceRefusedException>(() =>
            _tokens.SetAllowedNetworksAsync(issued.Id, Owner,
                proposed.Split(' ', StringSplitOptions.RemoveEmptyEntries), Owner));

        AssertRefused(ex, 403, ApiTokenIssuanceRefusedException.AllowedNetworksWidenedError);
        Assert.Equal("192.0.2.0/24", Stored(issued.Id));
    }

    /// <summary>[R] Another user's token is not found through the owner's path, as for every self-service action.</summary>
    [Fact]
    public async Task TestAnotherUsersTokenIsNotFoundToTheOwner()
    {
        var others = await _tokens.IssueOwnAsync(Other, "theirs", ApiTokenScopes.HostsRead);

        await Assert.ThrowsAsync<DataNotFoundException>(() =>
            _tokens.SetAllowedNetworksAsync(others.Id, Owner, ["192.0.2.0/24"], Owner));

        Assert.Null(Stored(others.Id));
    }
}
