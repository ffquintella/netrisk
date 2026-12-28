using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Contracts.Data;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;
using Model.Findings;
using Model.Plugins;
using NSubstitute;
using ServerServices.Plugins.Approval;
using ServerServices.Plugins.Data;
using ServerServices.Security;
using Xunit;

namespace ServerServices.Tests.Plugins;

/// <summary>
/// T611 (S79 D3.3, D3.5): when a reader exists at all, and what the plugin learns about the person it runs for. Every
/// refusal here happens before the plugin has anything to call.
/// </summary>
[TestSubject(typeof(PluginDataReaderFactory))]
public class PluginDataReaderFactoryTest
{
    private readonly PluginDataTestKit _kit = new();

    private Task<PluginQueryInvocation?> OpenAsync(string key = PluginDataTestKit.PluginKey, string window = "board",
        string source = PluginDataTestKit.Everything) =>
        _kit.Factory().OpenAsync(new PluginQueryTarget(key, window, source, "pt-BR"));

    private async Task RefusedAsync(Task<PluginQueryInvocation?> opening, string reason)
    {
        Assert.Null(await opening);
        var warning = Assert.Single(_kit.LogEvents, e => e.MessageTemplate.Text.StartsWith("plugin.data.refused", StringComparison.Ordinal));
        Assert.Contains(reason, warning.RenderMessage());
        Assert.Empty(_kit.Rows());
    }

    /// <summary>A plugin without a manifest has no installation row, so there is nothing to build a reader from.</summary>
    [Fact]
    public async Task NoReaderForALegacyPlugin()
    {
        _kit.Plugins.PluginIsEnabledAsync(Arg.Any<string>()).Returns(true);
        _kit.Accessor.ActAs(new Claim(ClaimTypes.Role, "Admin"));

        await RefusedAsync(OpenAsync("ExampleLegacyPlugin"), "no active installation");
    }

    [Theory]
    [InlineData(PluginInstallationState.PendingApproval)]
    [InlineData(PluginInstallationState.Rejected)]
    [InlineData(PluginInstallationState.Revoked)]
    [InlineData(PluginInstallationState.BindingBroken)]
    [InlineData(PluginInstallationState.Superseded)]
    [InlineData(PluginInstallationState.Uninstalled)]
    public async Task NoReaderForAnInstallationThatIsNotActive(PluginInstallationState state)
    {
        await _kit.GrantEverythingAsync();
        _kit.ActAsGlobalUser(PluginDataTestKit.AllDataPermissions);
        await using var running = await _kit.OpenAsync();
        _kit.Change(db =>
        {
            db.PluginInstallations.Single().State = state;
            db.PluginGrantEvents.Add(new PluginGrantEvent
            {
                PluginInstallationId = _kit.InstallationId, PluginKey = PluginDataTestKit.PluginKey, Actor = "test",
                Event = PluginGrantEventKind.Revoked, CreatedAt = DateTime.UtcNow
            });
        });

        await RefusedAsync(OpenAsync(), "no active installation");
        // And the query that was already open reads nothing more, although every grant row still says Granted.
        await Assert.ThrowsAsync<PluginCapabilityDeniedException>(() => running.Data.GetHostAsync(1));
    }

    [Fact]
    public async Task NoReaderForAPluginThatIsSwitchedOff()
    {
        await _kit.GrantEverythingAsync();
        _kit.ActAsGlobalUser(PluginDataTestKit.AllDataPermissions);
        _kit.Plugins.PluginIsEnabledAsync(PluginDataTestKit.PluginName).Returns(false);

        await RefusedAsync(OpenAsync(), "switched off");
    }

    [Theory]
    [InlineData("board", "no-such-source")]
    [InlineData("no-such-window", "everything")]
    [InlineData("BOARD", "everything")]
    public async Task NoReaderForASourceTheApprovedManifestDoesNotDeclare(string window, string source)
    {
        await _kit.GrantEverythingAsync();
        _kit.ActAsGlobalUser(PluginDataTestKit.AllDataPermissions);

        await RefusedAsync(OpenAsync(window: window, source: source), "declares no such window and source");
    }

    [Fact]
    public async Task NoReaderWithoutASignedInUser()
    {
        await _kit.GrantEverythingAsync();
        _kit.Accessor.ActAsNobody();
        await RefusedAsync(OpenAsync(), "not a signed-in user's");
    }

    [Fact]
    public async Task NoReaderForAPrincipalWithoutAUserId()
    {
        await _kit.GrantEverythingAsync();
        _kit.Accessor.HttpContext = Request(new ClaimsIdentity([new Claim(ClaimTypes.Name, "x"), new Claim(ClaimTypes.Role, "Admin")], "Bearer"));
        await RefusedAsync(OpenAsync(), "not a signed-in user's");
    }

    /// <summary>An API token acts for an integration: it may not read through a plugin, even an administrator's.</summary>
    [Fact]
    public async Task NoReaderForAnApiToken()
    {
        await _kit.GrantEverythingAsync();
        _kit.Accessor.HttpContext = Request(new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, "x"), new Claim(ClaimTypes.Sid, "1"), new Claim(ClaimTypes.Role, "Admin")], ApiTokenClaims.SchemeName));
        await RefusedAsync(OpenAsync(), "not a signed-in user's");
    }

    /// <summary>The host's own principal is unrestricted: no job may lend it to a plugin (S79 non-goals, Q2).</summary>
    [Fact]
    public async Task NoReaderForTheHostsOwnPrincipal()
    {
        await _kit.GrantEverythingAsync();
        _kit.Accessor.HttpContext = new BackgroundServiceHttpContextAccessor().HttpContext;
        Assert.True(BackgroundServiceHttpContextAccessor.IsBackgroundPrincipal(_kit.Accessor.HttpContext!.User));

        await RefusedAsync(OpenAsync(), "not a signed-in user's");
    }

    /// <summary>
    /// The DAL answers "unrestricted" when it finds no caller. If it ever loses the caller the factory sees, that answer is
    /// not believed.
    /// </summary>
    [Fact]
    public async Task AnUnrestrictedScopeTheUsersClaimsDoNotGrantIsNotBelieved()
    {
        await _kit.GrantEverythingAsync();
        var request = new FixedAccessor(new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, "x"), new Claim(ClaimTypes.Sid, "1"), new Claim("entity_id", "10")], "Bearer"));
        _kit.Accessor.ActAsNobody();

        var opening = new PluginDataReaderFactory(_kit.Log, _kit.Dal, request, _kit.Approvals, _kit.Plugins, _kit.FaceId, _kit.Network)
            .OpenAsync(new PluginQueryTarget(PluginDataTestKit.PluginKey, "board", PluginDataTestKit.Everything, "en-US"));

        await RefusedAsync(opening, "entity scope could not be established");
    }

    [Fact]
    public async Task NoReaderWhenTheSaltCouldGiveTheUserAway()
    {
        await _kit.GrantEverythingAsync();
        _kit.ActAsGlobalUser(PluginDataTestKit.AllDataPermissions);
        _kit.Change(db =>
        {
            db.PluginInstallations.Single().CallerSalt = "short";
            db.PluginGrantEvents.Add(new PluginGrantEvent
            {
                PluginInstallationId = _kit.InstallationId, PluginKey = PluginDataTestKit.PluginKey, Actor = "test",
                Event = PluginGrantEventKind.Registered, CreatedAt = DateTime.UtcNow
            });
        });

        await RefusedAsync(OpenAsync(), "caller salt");
    }

    /// <summary>The caller is a language and a handle: stable for one person, different per person and per installation.</summary>
    [Fact]
    public async Task ThePseudonymIsStablePerUserAndNeverComparableAcrossPlugins()
    {
        await _kit.GrantEverythingAsync();
        _kit.ActAsGlobalUser(PluginDataTestKit.AllDataPermissions);
        await using var first = (await OpenAsync())!;
        await using var second = (await OpenAsync())!;

        Assert.Equal("pt-BR", first.Caller.Culture);
        Assert.Matches("^[0-9a-f]{32}$", first.Caller.Pseudonym);
        Assert.Equal(first.Caller.Pseudonym, second.Caller.Pseudonym);

        var (salt, other) = (new string('a', 43), new string('b', 43));
        Assert.Equal(PluginDataReaderFactory.Pseudonym(salt, 1), PluginDataReaderFactory.Pseudonym(salt, 1));
        Assert.NotEqual(PluginDataReaderFactory.Pseudonym(salt, 1), PluginDataReaderFactory.Pseudonym(salt, 2));
        Assert.NotEqual(PluginDataReaderFactory.Pseudonym(salt, 1), PluginDataReaderFactory.Pseudonym(other, 1));
    }

    /// <summary>The salt reverses the handle, so it is in no log line and no answer.</summary>
    [Fact]
    public async Task TheSaltIsNeverLogged()
    {
        await _kit.GrantEverythingAsync();
        _kit.ActAsGlobalUser(PluginDataTestKit.AllDataPermissions);
        await using var query = (await OpenAsync())!;
        await query.Data.GetCallerPermissionsAsync();
        var salt = (await _kit.Approvals.GetActiveInstallationAsync(PluginDataTestKit.PluginKey))!.CallerSalt;

        Assert.DoesNotContain(_kit.LogEvents, e => e.RenderMessage().Contains(salt, StringComparison.Ordinal));
        Assert.DoesNotContain(salt, (await _kit.Approvals.GetActiveInstallationAsync(PluginDataTestKit.PluginKey))!.ToString()!);
    }

    private static HttpContext Request(ClaimsIdentity identity) => new DefaultHttpContext { User = new ClaimsPrincipal(identity) };

    private sealed class FixedAccessor(ClaimsIdentity identity) : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get; set; } = Request(identity);
    }
}
