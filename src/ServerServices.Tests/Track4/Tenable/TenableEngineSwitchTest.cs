using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Model.Integrations;
using ServerServices.Integrations.Connectors;
using ServerServices.Integrations.Tenable;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Track4.Tenable;

/// <summary>
/// T36 (connector spec S6 §8, S4 §4): the built-in Tenable engine claims, runs, advances and reaps nothing unless the
/// <c>tenable-vm</c> switch is <c>builtin</c>, so exactly one engine owns the kind-7 queue; its endpoints refuse to read or
/// write the built-in store while that store is not authoritative; and deleting a built-in connection removes the generic
/// shadow a rollback left, so a later adoption cannot bring it back. Since T428 the switch is <c>builtin</c> only when its row
/// says so: a switch nobody set is the plugin's.
/// </summary>
[TestSubject(typeof(TenableService))]
public class TenableEngineSwitchTest : InMemoryServiceTestBase
{
    private const int Conn = 7, Other = 8;
    private readonly DateTime _now = DateTime.UtcNow;
    private readonly ITenableService _svc;

    public TenableEngineSwitchTest() => _svc = GetService<ITenableService>();

    private void Switch(string value) => Seed(ctx => ctx.Settings.Add(new Setting
    {
        Name = SettingsConnectorEngineSwitch.Key(ConnectorIntegrationKinds.TenableVm), Value = value
    }));

    private void BuiltinConnection(int id = Conn) => Seed(ctx => ctx.TenableConnections.Add(new TenableConnection
    {
        Id = id, Name = $"tenable-{id}", BaseUrl = TenableClient.VulnerabilityManagementUrl, EncryptedAccessKey = "enc:v2:a",
        EncryptedSecretKey = "enc:v2:s", Enabled = true, SyncIntervalHours = 24, CreatedAt = _now
    }));

    private int Log(IntegrationSyncStatus status, DateTime startedAt, DateTime? heartbeatAt = null)
    {
        var row = new IntegrationSyncLog
        {
            Integration = IntegrationKind.Tenable, ConnectionId = Conn, ConnectionName = "tenable", StartedAt = startedAt,
            HeartbeatAt = heartbeatAt, Status = status
        };
        Seed(ctx => ctx.IntegrationSyncLogs.Add(row));
        return row.Id;
    }

    private IntegrationSyncStatus StatusOf(int id)
    {
        using var db = OpenContext();
        return db.IntegrationSyncLogs.Single(l => l.Id == id).Status;
    }

    /// <summary>A queued request, an expired one, a dead run and a due connection: work the built-in engine would take.</summary>
    private (int Queued, int Expired, int Stale) Backlog()
    {
        BuiltinConnection();
        return (Log(IntegrationSyncStatus.Queued, _now), Log(IntegrationSyncStatus.Queued, _now.AddHours(-25)),
            Log(IntegrationSyncStatus.Running, _now.AddHours(-5), _now.AddHours(-3)));
    }

    [Theory]
    [InlineData("paused")]
    [InlineData("plugin")]
    public async Task TestUnlessBuiltinTheBuiltinEngineClaimsRunsAdvancesAndReapsNothing(string value)
    {
        Switch(value);
        var (queued, expired, stale) = Backlog();

        var result = await _svc.RunPendingAsync(_now);

        Assert.Equal((0, 0), (result.Runs, result.Errors));
        Assert.Contains(value, Assert.Single(result.Messages));
        Assert.Equal((IntegrationSyncStatus.Queued, IntegrationSyncStatus.Queued, IntegrationSyncStatus.Running),
            (StatusOf(queued), StatusOf(expired), StatusOf(stale)));
        await using var db = OpenContext();
        Assert.Null(db.TenableConnections.Single().NextDueAt);
        Assert.Empty(FakeOutboundHttpClient.Requests);
    }

    /// <summary>
    /// T428 regression: with no switch row, or a blank or unrecognised one, the kind is the plugin's and the built-in engine
    /// takes none of the backlog. Before T428 it worked it, as if the switch said builtin.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("plug-in")]
    public async Task TestWithoutABuiltinSwitchTheBuiltinEngineTakesNothing(string? value)
    {
        if (value is not null) Switch(value);
        var (queued, expired, stale) = Backlog();

        var result = await _svc.RunPendingAsync(_now);

        Assert.Equal((0, 0), (result.Runs, result.Errors));
        Assert.Contains("plugin", Assert.Single(result.Messages));
        Assert.Equal((IntegrationSyncStatus.Queued, IntegrationSyncStatus.Queued, IntegrationSyncStatus.Running),
            (StatusOf(queued), StatusOf(expired), StatusOf(stale)));
        Assert.Empty(FakeOutboundHttpClient.Requests);
    }

    /// <summary>The control for the tests above: the same backlog is taken, settled and reaped while the switch is builtin.</summary>
    [Theory]
    [InlineData("builtin")]
    [InlineData(" Builtin ")]
    public async Task TestWhileBuiltinTheSameBacklogIsWorked(string value)
    {
        Switch(value);
        var (queued, expired, stale) = Backlog();

        var result = await _svc.RunPendingAsync(_now);

        Assert.True(result.Runs >= 1);
        Assert.All(new[] { queued, expired, stale }, id => Assert.NotEqual(IntegrationSyncStatus.Queued, StatusOf(id)));
        Assert.Equal(IntegrationSyncStatus.Failed, StatusOf(stale));
    }

    [Theory]
    [InlineData("paused", ConnectorErrors.AdoptionInProgress)]
    [InlineData("plugin", ConnectorErrors.EnginePlugin)]
    public async Task TestEveryEndpointRefusesTheBuiltinStoreWhileItIsNotAuthoritative(string value, string code)
    {
        Switch(value);
        BuiltinConnection();
        var upsert = new TenableConnectionUpsert("renamed", TenableProduct.VulnerabilityManagement, null, null, true, 24,
            true, true, false, false, 1, 90, false, false, "AK", "SK", null, null, false, false);

        foreach (var call in new Func<Task>[]
                 {
                     () => _svc.GetConnectionsAsync(), () => _svc.GetConnectionAsync(Conn), () => _svc.GetSyncLogAsync(),
                     () => _svc.CreateConnectionAsync(upsert with { Name = "new" }), () => _svc.UpdateConnectionAsync(Conn, upsert),
                     () => _svc.DeleteConnectionAsync(Conn), () => _svc.TestConnectionAsync(Conn), () => _svc.QueueSyncAsync(Conn)
                 })
        {
            var refused = await Assert.ThrowsAsync<TenableException>(call);
            Assert.Equal((409, code), (refused.Status, refused.Code));
        }

        await using var db = OpenContext();
        Assert.Equal($"tenable-{Conn}", Assert.Single(db.TenableConnections).Name);
        Assert.Empty(db.IntegrationSyncLogs);
        Assert.Empty(FakeOutboundHttpClient.Requests);
    }

    [Fact]
    public async Task TestDeletingABuiltinConnectionRemovesTheShadowARollbackLeftAndNothingElse()
    {
        Switch("builtin");
        BuiltinConnection();
        Seed(ctx =>
        {
            ctx.IntegrationConnections.Add(Generic(Conn, adoptedFrom: Conn));
            ctx.IntegrationConnections.Add(Generic(Other, adoptedFrom: Other));
            ctx.IntegrationConnectionSecrets.Add(new IntegrationConnectionSecret
                { ConnectionId = Conn, FieldKey = "access_key", EncryptedValue = "enc:v2:x", CreatedAt = _now });
            ctx.IntegrationConnectionSecrets.Add(new IntegrationConnectionSecret
                { ConnectionId = Other, FieldKey = "access_key", EncryptedValue = "enc:v2:y", CreatedAt = _now });
        });

        await _svc.DeleteConnectionAsync(Conn);

        await using var db = OpenContext();
        Assert.Empty(db.TenableConnections);
        Assert.Equal(Other, Assert.Single(db.IntegrationConnections).Id);
        Assert.Equal(Other, Assert.Single(db.IntegrationConnectionSecrets).ConnectionId);
    }

    private IntegrationConnection Generic(int id, int? adoptedFrom, bool enabled = true, string settings = "{}",
        DateTime? lastSyncAt = null) => new()
    {
        Id = id, Kind = ConnectorIntegrationKinds.TenableVm, PluginName = "TenablePlugin", Name = $"generic-{id}",
        Enabled = enabled, SettingsJson = settings, AdoptedFromId = adoptedFrom, LastSyncAt = lastSyncAt,
        LastSyncStatus = lastSyncAt is null ? null : IntegrationSyncStatus.Succeeded, CreatedAt = _now
    };

    // --- the readers of S6 §5 ---------------------------------------------------------------------------------------

    private async Task<List<TenableConnectionSummary>> ListAsync()
    {
        await using var db = OpenContext();
        return await TenableConnectionStore.ListAsync(db);
    }

    private async Task<bool> ExistsAsync(int id)
    {
        await using var db = OpenContext();
        return await TenableConnectionStore.ExistsAsync(db, id);
    }

    /// <summary>One connection, adopted with its id kept: its built-in row frozen and disabled, its generic row live.</summary>
    private void Adopted()
    {
        BuiltinConnection();
        Seed(ctx =>
        {
            ctx.TenableConnections.Single(c => c.Id == Conn).Enabled = false;
            ctx.IntegrationConnections.Add(Generic(Conn, Conn,
                settings: """{"collect_acr":"true","collect_aes":"false","sync_assets":"true","sync_findings":"false"}""",
                lastSyncAt: _now));
        });
    }

    [Fact]
    public async Task TestUnderBuiltinOnlyTheBuiltinStoreIsRead()
    {
        Switch("builtin");
        BuiltinConnection();
        Seed(ctx => ctx.IntegrationConnections.Add(Generic(Other, Other)));

        Assert.Equal(Conn, Assert.Single(await ListAsync()).Id);
        Assert.True(await ExistsAsync(Conn));
        Assert.False(await ExistsAsync(Other));
    }

    /// <summary>
    /// T428 regression: with no switch row the readers of S6 §5 read the generic store only, so a built-in row is not served
    /// to them. This is why schema version 126 stores <c>builtin</c> on every install that has built-in connections.
    /// </summary>
    [Fact]
    public async Task TestWithNoSwitchRowOnlyTheGenericStoreIsRead()
    {
        BuiltinConnection();
        Seed(ctx => ctx.IntegrationConnections.Add(Generic(Other, Other)));

        Assert.Equal(Other, Assert.Single(await ListAsync()).Id);
        Assert.True(await ExistsAsync(Other));
        Assert.False(await ExistsAsync(Conn));
    }

    [Fact]
    public async Task TestUnderPluginOnlyTheGenericStoreIsReadWithItsSettings()
    {
        Switch("plugin");
        Adopted();
        Seed(ctx => ctx.TenableConnections.Add(new TenableConnection
        {
            Id = Other, Name = "built-in only", BaseUrl = TenableClient.VulnerabilityManagementUrl, CreatedAt = _now
        }));

        var only = Assert.Single(await ListAsync());
        Assert.Equal((Conn, true, false, true, false, true, (DateTime?)_now),
            (only.Id, only.Enabled, only.SyncFindings, only.SyncAssets, only.CollectAes, only.CollectAcr, only.LastSyncAt));
        Assert.True(await ExistsAsync(Conn));
        Assert.False(await ExistsAsync(Other));
    }

    [Fact]
    public async Task TestUnderPluginUnreadableSettingsReadAsTheDefaults()
    {
        Switch("plugin");
        Seed(ctx => ctx.IntegrationConnections.Add(Generic(Conn, null, settings: "not json")));

        var only = Assert.Single(await ListAsync());
        Assert.Equal((true, true, false, false), (only.SyncFindings, only.SyncAssets, only.CollectAes, only.CollectAcr));
    }

    /// <summary>Paused: each id once, from whichever store is live — never twice, whichever side of the adoption it is.</summary>
    [Fact]
    public async Task TestUnderPausedEachIdIsReadOnceFromTheLiveRow()
    {
        Switch("paused");
        BuiltinConnection();
        Seed(ctx => ctx.IntegrationConnections.Add(Generic(Conn, Conn, enabled: true, lastSyncAt: _now.AddDays(-30))));

        var before = Assert.Single(await ListAsync());
        Assert.Null(before.LastSyncAt);

        Seed(ctx => ctx.TenableConnections.Single(c => c.Id == Conn).Enabled = false);
        Seed(ctx => ctx.IntegrationConnections.Single(c => c.Id == Conn).LastSyncAt = _now);

        var after = Assert.Single(await ListAsync());
        Assert.Equal(((DateTime?)_now, true), (after.LastSyncAt, after.Enabled));
        Assert.True(await ExistsAsync(Conn));
    }
}
