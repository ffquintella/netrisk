using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Contracts.Connectors;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using NSubstitute;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using ServerServices.Integrations;
using ServerServices.Integrations.Connectors;
using ServerServices.Interfaces;
using ServerServices.Plugins;
using ServerServices.Services;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Track4.Connectors;

/// <summary>
/// Connector spec S4 §4 and S5 §Host "Engine tests": the queued claim is atomic and never run twice, the cadence is
/// anchored and advanced before a run, one run per connection, stale rows are reaped, the three plugin states of D9 each
/// settle as specified, and the engine touches only kinds whose switch is <c>plugin</c> (S6 §8).
/// </summary>
[TestSubject(typeof(ConnectorSyncService))]
public class ConnectorSyncServiceTest : InMemoryServiceTestBase
{
    private const string Kind = "fixture-vm";
    private const string PluginName = "FixtureConnectorPlugin";
    private const string Secret = "SK-0123456789abcdef-SECRET";
    private const int A = 2001, B = 2002;

    private readonly DateTime _now = DateTime.UtcNow;
    private readonly CapturingSink _sink = new();
    private readonly IPluginsService _plugins = Substitute.For<IPluginsService>();
    private readonly INetriskIntegrationConnectorPlugin _plugin = Substitute.For<INetriskIntegrationConnectorPlugin>();
    private readonly FakeExecutor _executor = new();
    private readonly ConnectorSyncService _svc;

    public ConnectorSyncServiceTest()
    {
        _plugin.ConnectorKind.Returns(Kind);
        PluginIs(new ConnectorResolution(_plugin, null), enabled: true);

        var logger = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(_sink).CreateLogger();
        var dal = GetService<IDalService>();
        var tracker = new IntegrationSyncTracker(logger, dal, GetService<IIntegrationSyncNotifier>());
        _svc = new ConnectorSyncService(logger, dal, tracker, _plugins, new SettingsConnectorEngineSwitch(dal), _executor);
    }

    private DateTime Later => _now.AddHours(6);

    private void PluginIs(ConnectorResolution resolution, bool enabled)
    {
        _plugins.ResolveConnectorAsync(PluginName).Returns(resolution);
        _plugins.PluginIsEnabledAsync(PluginName).Returns(enabled);
    }

    private void Switch(string kind, string value) =>
        Seed(ctx => ctx.Settings.Add(new Setting { Name = SettingsConnectorEngineSwitch.Key(kind), Value = value }));

    private void Connection(int id, DateTime? nextDueAt, string kind = Kind, bool enabled = true) =>
        Seed(ctx => ctx.IntegrationConnections.Add(new IntegrationConnection
        {
            Id = id, Kind = kind, PluginName = PluginName, Name = $"conn-{id}", Enabled = enabled, SyncIntervalHours = 24,
            NextDueAt = nextDueAt, SettingsJson = """{"region":"eu"}""", CreatedAt = _now
        }));

    private int Row(int connectionId, IntegrationSyncStatus status, DateTime startedAt, DateTime? heartbeatAt = null,
        IntegrationKind integration = IntegrationKind.Connector)
    {
        var row = new IntegrationSyncLog
        {
            Integration = integration, ConnectionId = connectionId, ConnectionName = $"conn-{connectionId}",
            StartedAt = startedAt, HeartbeatAt = heartbeatAt, Status = status
        };
        Seed(ctx => ctx.IntegrationSyncLogs.Add(row));
        return row.Id;
    }

    private int Queued(int connectionId, DateTime? at = null, IntegrationKind integration = IntegrationKind.Connector) =>
        Row(connectionId, IntegrationSyncStatus.Queued, at ?? _now, integration: integration);

    private IntegrationSyncLog Log(int id)
    {
        using var db = OpenContext();
        return db.IntegrationSyncLogs.Single(l => l.Id == id);
    }

    private List<IntegrationSyncLog> Logs(int connectionId)
    {
        using var db = OpenContext();
        return db.IntegrationSyncLogs.Where(l => l.ConnectionId == connectionId).OrderBy(l => l.Id).ToList();
    }

    private IntegrationConnection Stored(int id)
    {
        using var db = OpenContext();
        return db.IntegrationConnections.Single(c => c.Id == id);
    }

    private int Events(LogEventLevel level, string text) => _sink.Events.Count(e => e.Level == level && e.Text.Contains(text));

    private (IntegrationSyncStatus, string?) Outcome(int logId)
    {
        var row = Log(logId);
        return (row.Status, row.ErrorMessage);
    }

    // --- engine ownership (S6 §8) ------------------------------------------------------------------------------------

    // T36 (S6 §8): only a kind with a built-in implementation (tenable-vm) can be builtin; a kind without one is the
    // plugin's unless paused. The fixture kind is therefore exercised here only as paused. Since T428 tenable-vm is builtin
    // only when its switch says so (schema version 126 wrote it for installs with built-in connections).
    [Theory]
    [InlineData(ConnectorIntegrationKinds.TenableVm, "builtin", IntegrationKind.Tenable)]
    [InlineData(ConnectorIntegrationKinds.TenableVm, " Builtin ", IntegrationKind.Tenable)]
    [InlineData(ConnectorIntegrationKinds.TenableVm, "paused", IntegrationKind.Tenable)]
    [InlineData(Kind, "paused", IntegrationKind.Connector)]
    public async Task TestWithTheSwitchNotAtPluginTheEngineClaimsRunsAdvancesAndReapsNothing(string kind, string? value,
        IntegrationKind integration)
    {
        if (value is not null) Switch(kind, value);

        Connection(A, null, kind: kind);
        Connection(B, null, kind: kind);
        var first = Queued(A, integration: integration);
        var queued = Queued(B, integration: integration);
        var expired = Queued(B, _now.AddHours(-25), integration);
        var stale = Row(B, IntegrationSyncStatus.Running, _now.AddHours(-5), _now.AddHours(-3), integration);

        var tick = await _svc.RunPendingAsync(_now);

        Assert.Empty(_executor.Requests);
        Assert.Equal((0, 0, 0, 0, 0), (tick.Runs, tick.Failed, tick.Deferred, tick.Expired, tick.Reaped));
        Assert.All(new[] { first, queued, expired }, id => Assert.Equal(IntegrationSyncStatus.Queued, Log(id).Status));
        Assert.Equal(IntegrationSyncStatus.Running, Log(stale).Status);
        Assert.Equal(((DateTime?)null, (DateTime?)null), (Stored(A).NextDueAt, Stored(B).NextDueAt));
        await _plugins.DidNotReceive().ResolveConnectorAsync(Arg.Any<string>());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("builtin")]
    [InlineData("plug-in")]
    public async Task TestAKindWithoutABuiltinImplementationIsRunByTheGenericEngineUnlessPaused(string? value)
    {
        if (value is not null) Switch(Kind, value);
        Connection(B, Later);
        var queued = Queued(B);

        var tick = await _svc.RunPendingAsync(_now);

        Assert.Equal((1, IntegrationSyncStatus.Succeeded), (tick.Runs, Log(queued).Status));
        Assert.Equal(B, Assert.Single(_executor.Requests).Connection.Id);
    }

    /// <summary>
    /// T428 regression: <c>tenable-vm</c> is the plugin's too when nobody set its switch, as on a fresh install, or the value
    /// is blank or unrecognised. Before T428 the generic engine left these connections to the built-in one.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("plug-in")]
    public async Task TestTenableWithoutABuiltinSwitchIsRunByTheGenericEngine(string? value)
    {
        if (value is not null) Switch(ConnectorIntegrationKinds.TenableVm, value);
        _plugin.ConnectorKind.Returns(ConnectorIntegrationKinds.TenableVm);
        Connection(A, Later, kind: ConnectorIntegrationKinds.TenableVm);
        var queued = Queued(A, integration: IntegrationKind.Tenable);

        var tick = await _svc.RunPendingAsync(_now);

        Assert.Equal((1, IntegrationSyncStatus.Succeeded), (tick.Runs, Log(queued).Status));
        Assert.Equal(A, Assert.Single(_executor.Requests).Connection.Id);
    }

    [Fact]
    public async Task TestOnlyTheKindSwitchedToThePluginIsTouched()
    {
        const string other = "other-vm";
        Switch(Kind, "plugin");
        Switch(other, "paused");
        Connection(A, Later);
        Connection(B, Later, kind: other);
        var mine = Queued(A);
        var theirs = Queued(B);

        await _svc.RunPendingAsync(_now);

        Assert.Equal(A, Assert.Single(_executor.Requests).Connection.Id);
        Assert.Equal((IntegrationSyncStatus.Succeeded, IntegrationSyncStatus.Queued), (Log(mine).Status, Log(theirs).Status));
    }

    [Fact]
    public async Task TestTenableConnectionsKeepTheirSyncLogKindOnceTheKindIsSwitchedToThePlugin()
    {
        Switch(ConnectorIntegrationKinds.TenableVm, "plugin");
        _plugin.ConnectorKind.Returns(ConnectorIntegrationKinds.TenableVm);
        Connection(A, Later, kind: ConnectorIntegrationKinds.TenableVm);
        Connection(B, null, kind: ConnectorIntegrationKinds.TenableVm);
        var queued = Queued(A, integration: IntegrationKind.Tenable);

        await _svc.RunPendingAsync(_now);

        Assert.Equal(2, _executor.Requests.Count);
        Assert.Equal(IntegrationSyncStatus.Succeeded, Log(queued).Status);
        Assert.Equal((IntegrationKind.Tenable, IntegrationSyncStatus.Succeeded),
            (Assert.Single(Logs(B)).Integration, Logs(B)[0].Status));
    }

    // --- the switch moving during a tick (S6 §8: claim first, then re-read the switch) -------------------------------

    /// <summary>A transition committing mid-tick, as <see cref="SettingsConnectorEngineSwitch"/> would write it.</summary>
    private void Flip(string kind, string value) => Seed(ctx =>
    {
        var row = ctx.Settings.SingleOrDefault(s => s.Name == SettingsConnectorEngineSwitch.Key(kind));
        if (row is null) ctx.Settings.Add(new Setting { Name = SettingsConnectorEngineSwitch.Key(kind), Value = value });
        else row.Value = value;
    });

    /// <summary>The executor of a tick during whose run of <paramref name="connection"/> a rollback pauses the kind.</summary>
    private void PausedWhile(int connection, string kind = Kind) => _executor.Behaviour = (request, _) =>
    {
        if (request.Connection.Id == connection) Flip(kind, "paused");
        return Task.FromResult(new ConnectorRunResult { AssetsReceived = 1 });
    };

    [Fact]
    public async Task TestADueRunReachedAfterTheSwitchMovedMidTickIsNeitherRunNorLoggedNorFailed()
    {
        Connection(A, null);
        Connection(B, null);
        var cursorsBefore = Stored(B).CursorsJson;
        PausedWhile(A);

        var tick = await _svc.RunPendingAsync(_now);

        // The drain waited for A's Running row; B was claimed after the pause, so it saw paused and ran nothing.
        Assert.Equal(A, Assert.Single(_executor.Requests).Connection.Id);
        Assert.Empty(Logs(B));
        Assert.Equal((1, 0, 1), (tick.Runs, tick.Failed, tick.Deferred));
        var b = Stored(B);
        Assert.Equal(((IntegrationSyncStatus?)null, (string?)null, cursorsBefore), (b.LastSyncStatus, b.LastSyncError, b.CursorsJson));
    }

    [Fact]
    public async Task TestAQueuedRequestClaimedAfterTheSwitchMovedMidTickGoesBackToTheQueueUnrun()
    {
        Switch(ConnectorIntegrationKinds.TenableVm, "plugin");
        _plugin.ConnectorKind.Returns(ConnectorIntegrationKinds.TenableVm);
        Connection(A, Later, kind: ConnectorIntegrationKinds.TenableVm);
        Connection(B, Later, kind: ConnectorIntegrationKinds.TenableVm);
        var queuedAt = _now.AddMinutes(-3);
        Queued(A, integration: IntegrationKind.Tenable);
        var second = Queued(B, queuedAt, IntegrationKind.Tenable);
        PausedWhile(A, ConnectorIntegrationKinds.TenableVm);

        var tick = await _svc.RunPendingAsync(_now);

        // Left for the engine that owns the queue after the rollback, exactly as it was queued.
        Assert.Equal(A, Assert.Single(_executor.Requests).Connection.Id);
        var row = Log(second);
        Assert.Equal((IntegrationSyncStatus.Queued, queuedAt, (DateTime?)null, (string?)null, (DateTime?)null),
            (row.Status, row.StartedAt, row.HeartbeatAt, row.ErrorMessage, row.FinishedAt));
        Assert.Equal((1, 0, 1), (tick.Runs, tick.Failed, tick.Deferred));
        Assert.Null(Stored(B).LastSyncStatus);
    }

    // --- queued manual requests ------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestAQueuedRequestIsClaimedAndRunInItsOwnRowAndTheNextTickIsIdle()
    {
        Switch(Kind, "plugin");
        Connection(A, Later);
        var queued = Queued(A);

        var tick = await _svc.RunPendingAsync(_now);

        var request = Assert.Single(_executor.Requests);
        Assert.Same(_plugin, request.Plugin);
        Assert.Equal((A, ConnectorRunMode.Manual, 1), (request.Connection.Id, request.Mode, tick.Runs));
        var row = Assert.Single(Logs(A));
        Assert.Equal((queued, IntegrationSyncStatus.Succeeded, 1, 1), (row.Id, row.Status, row.CreatedCount, row.UpdatedCount));
        Assert.NotNull(row.HeartbeatAt);
        Assert.Contains("requested by hand", row.ProgressLog);
        Assert.Contains("2 asset(s) and 3 finding record(s) received", row.Summary);
        Assert.Equal(IntegrationSyncStatus.Succeeded, Stored(A).LastSyncStatus);

        Assert.Equal(0, (await _svc.RunPendingAsync(_now.AddMinutes(15))).Runs);
        Assert.Single(_executor.Requests);
    }

    [Fact]
    public async Task TestAManualSyncNeverMovesTheAnchor()
    {
        Switch(Kind, "plugin");
        var anchor = _now.AddHours(5);
        Connection(A, anchor);
        Queued(A);

        await _svc.RunPendingAsync(_now);

        Assert.Single(_executor.Requests);
        Assert.Equal(anchor, Stored(A).NextDueAt);
    }

    [Fact]
    public async Task TestARequestAnotherJobHostClaimedIsNeitherClaimedNorRunAgain()
    {
        Switch(Kind, "plugin");
        Connection(A, Later);
        var queued = Queued(A);

        await using (var host1 = OpenContext())
            Assert.NotNull(await IntegrationSyncQueue.ClaimAsync(host1, queued, _now, CancellationToken.None));
        await using (var host2 = OpenContext())
            Assert.Null(await IntegrationSyncQueue.ClaimAsync(host2, queued, _now, CancellationToken.None));

        await _svc.RunPendingAsync(_now);

        Assert.Empty(_executor.Requests);
        Assert.Equal(IntegrationSyncStatus.Running, Log(queued).Status);
    }

    [Fact]
    public async Task TestARequestWaitsQueuedWhileARunOfItsConnectionIsInFlight()
    {
        Switch(Kind, "plugin");
        Connection(A, Later);
        var live = Row(A, IntegrationSyncStatus.Running, DateTime.UtcNow, DateTime.UtcNow);
        var queued = Queued(A);

        var tick = await _svc.RunPendingAsync(_now);

        Assert.Empty(_executor.Requests);
        Assert.Equal(1, tick.Deferred);
        Assert.Equal((IntegrationSyncStatus.Running, IntegrationSyncStatus.Queued), (Log(live).Status, Log(queued).Status));
    }

    [Fact]
    public async Task TestADisabledConnectionFailsItsRequestAtOnceAndIsNeverScheduled()
    {
        Switch(Kind, "plugin");
        Connection(A, null, enabled: false);
        var queued = Queued(A);

        var tick = await _svc.RunPendingAsync(_now);

        Assert.Empty(_executor.Requests);
        Assert.Equal((IntegrationSyncStatus.Failed, ConnectorSyncService.ConnectionDisabledMessage), Outcome(queued));
        Assert.Single(Logs(A));
        Assert.Null(Stored(A).NextDueAt);
        Assert.Equal(1, tick.Failed);
    }

    [Fact]
    public async Task TestARequestForADeletedConnectionFailsAtOnce()
    {
        Switch(Kind, "plugin");
        var queued = Queued(9999);

        await _svc.RunPendingAsync(_now);

        Assert.Empty(_executor.Requests);
        Assert.Equal((IntegrationSyncStatus.Failed, ConnectorSyncService.ConnectionDeletedMessage), Outcome(queued));
    }

    [Fact]
    public async Task TestAConnectionDeletedWhileTheTickRanFailsItsRequestWithThatCause()
    {
        Switch(Kind, "plugin");
        Connection(A, Later);
        Connection(B, Later);
        var first = Queued(A);
        var second = Queued(B);
        _executor.Behaviour = async (_, _) =>
        {
            await using var db = OpenContext();
            db.IntegrationConnections.Remove(db.IntegrationConnections.Single(c => c.Id == B));
            await db.SaveChangesAsync();
            return new ConnectorRunResult();
        };

        await _svc.RunPendingAsync(_now);

        Assert.Single(_executor.Requests);
        Assert.Equal(IntegrationSyncStatus.Succeeded, Log(first).Status);
        Assert.Equal((IntegrationSyncStatus.Failed, ConnectorSyncService.ConnectionDeletedMessage), Outcome(second));
    }

    // --- scheduled runs and the anchored cadence -------------------------------------------------------------------------

    [Fact]
    public async Task TestADueConnectionIsAnchoredAndAdvancedBeforeItRuns()
    {
        Switch(Kind, "plugin");
        Connection(A, null);
        DateTime? storedDuringRun = null;
        _executor.Behaviour = (_, _) =>
        {
            storedDuringRun = Stored(A).NextDueAt;
            return Task.FromResult(new ConnectorRunResult());
        };

        var tick = await _svc.RunPendingAsync(_now);

        Assert.Equal(ConnectorRunMode.Scheduled, Assert.Single(_executor.Requests).Mode);
        Assert.Equal(_now.AddHours(24), storedDuringRun);
        var row = Assert.Single(Logs(A));
        Assert.Equal((IntegrationKind.Connector, IntegrationSyncStatus.Succeeded, 1), (row.Integration, row.Status, tick.Runs));
        Assert.Equal(0, (await _svc.RunPendingAsync(_now.AddMinutes(15))).Runs);
    }

    [Fact]
    public async Task TestALateTickAdvancesOnTheGridOfTheAnchor()
    {
        Switch(Kind, "plugin");
        var anchor = _now.AddHours(-3);
        Connection(A, anchor);

        await _svc.RunPendingAsync(_now);

        Assert.Single(_executor.Requests);
        Assert.Equal(anchor.AddHours(24), Stored(A).NextDueAt);
    }

    [Fact]
    public async Task TestAConnectionNotYetDueIsLeftAlone()
    {
        Switch(Kind, "plugin");
        Connection(A, Later);

        await _svc.RunPendingAsync(_now);

        Assert.Empty(_executor.Requests);
        Assert.Empty(Logs(A));
        Assert.Equal(Later, Stored(A).NextDueAt);
    }

    [Fact]
    public async Task TestAScheduledRunIsRefusedWhileOneIsInFlight()
    {
        Switch(Kind, "plugin");
        Connection(A, null);
        Row(A, IntegrationSyncStatus.Running, DateTime.UtcNow, DateTime.UtcNow);

        var tick = await _svc.RunPendingAsync(_now);

        Assert.Empty(_executor.Requests);
        Assert.Equal(1, tick.Skipped);
        Assert.Equal(IntegrationSyncStatus.Running, Assert.Single(Logs(A)).Status);
        Assert.Equal(_now.AddHours(24), Stored(A).NextDueAt);
    }

    [Fact]
    public async Task TestAManualAndAScheduledRunOfOneConnectionDoNotBothRunInOneTick()
    {
        Switch(Kind, "plugin");
        Connection(A, null);
        Queued(A);

        await _svc.RunPendingAsync(_now);

        Assert.Equal(ConnectorRunMode.Manual, Assert.Single(_executor.Requests).Mode);
        Assert.Single(Logs(A));
        Assert.Equal(_now.AddHours(24), Stored(A).NextDueAt);
    }

    [Fact]
    public async Task TestADueSlotAnotherJobHostAdvancedFirstIsNotRunAgain()
    {
        Switch(Kind, "plugin");
        Connection(A, Later);
        Connection(B, null);
        Queued(A);
        var moved = _now.AddHours(24);
        _executor.Behaviour = async (_, _) =>
        {
            await using var db = OpenContext();
            db.IntegrationConnections.Single(c => c.Id == B).NextDueAt = moved;
            await db.SaveChangesAsync();
            return new ConnectorRunResult();
        };

        await _svc.RunPendingAsync(_now);

        Assert.Equal(A, Assert.Single(_executor.Requests).Connection.Id);
        Assert.Empty(Logs(B));
        Assert.Equal(moved, Stored(B).NextDueAt);
    }

    // --- the reaper ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestARunIsReapedTwoHoursAfterItsLastHeartbeatNotAfterItsStart()
    {
        Switch(Kind, "plugin");
        Connection(A, Later);
        Connection(B, Later);
        var dead = Row(A, IntegrationSyncStatus.Running, _now.AddHours(-5), _now.AddHours(-3));
        var alive = Row(B, IntegrationSyncStatus.Running, _now.AddHours(-5), _now.AddMinutes(-10));

        var tick = await _svc.RunPendingAsync(_now);

        Assert.Equal(1, tick.Reaped);
        Assert.Equal(IntegrationSyncStatus.Failed, Log(dead).Status);
        Assert.Contains("abandoned", Log(dead).ErrorMessage);
        Assert.Equal(IntegrationSyncStatus.Running, Log(alive).Status);
    }

    [Fact]
    public async Task TestARequestNobodyClaimedInADayExpiresInsteadOfRunning()
    {
        Switch(Kind, "plugin");
        Connection(A, Later);
        var old = Queued(A, _now.AddHours(-25));

        var tick = await _svc.RunPendingAsync(_now);

        Assert.Empty(_executor.Requests);
        Assert.Equal(1, tick.Expired);
        Assert.Equal((IntegrationSyncStatus.Failed, ConnectorSyncService.QueuedExpiredMessage), Outcome(old));
    }

    // --- D9: the plugin is not on this host, is disabled, or is incompatible ----------------------------------------------

    [Fact]
    public async Task TestWhileThePluginIsNotOnThisHostTheRequestWaitsAndTheScheduleKeepsItsAnchor()
    {
        Switch(Kind, "plugin");
        PluginIs(new ConnectorResolution(null, null), enabled: false);
        var anchor = _now.AddHours(-1);
        Connection(A, anchor);
        var queued = Queued(A);

        var first = await _svc.RunPendingAsync(_now);
        await _svc.RunPendingAsync(_now.AddMinutes(15));

        Assert.Empty(_executor.Requests);
        Assert.Equal((2, 0), (first.Deferred, first.Failed));
        Assert.Equal(IntegrationSyncStatus.Queued, Log(queued).Status);
        Assert.Equal(anchor, Stored(A).NextDueAt);
        Assert.Equal(2, Events(LogEventLevel.Information, "waits for its plugin"));

        PluginIs(new ConnectorResolution(_plugin, null), enabled: true);
        await _svc.RunPendingAsync(_now.AddMinutes(30));

        Assert.Equal(ConnectorRunMode.Manual, Assert.Single(_executor.Requests).Mode);
        Assert.Equal(IntegrationSyncStatus.Succeeded, Log(queued).Status);
        Assert.Equal(anchor.AddHours(24), Stored(A).NextDueAt);
    }

    [Fact]
    public async Task TestARequestWhosePluginNeverArrivedExpiresAsNotInstalled()
    {
        Switch(Kind, "plugin");
        PluginIs(new ConnectorResolution(null, null), enabled: false);
        Connection(A, Later);
        var old = Queued(A, _now.AddHours(-25));

        await _svc.RunPendingAsync(_now);

        Assert.Equal((IntegrationSyncStatus.Failed, ConnectorSyncService.PluginNotInstalledMessage), Outcome(old));
    }

    [Fact]
    public async Task TestADisabledPluginFailsARequestAtOnceAndSkipsADueRunWithOneWarning()
    {
        Switch(Kind, "plugin");
        PluginIs(new ConnectorResolution(_plugin, null), enabled: false);
        Connection(A, Later);
        Connection(B, null);
        var queued = Queued(A);

        var tick = await _svc.RunPendingAsync(_now);

        Assert.Empty(_executor.Requests);
        Assert.Equal((IntegrationSyncStatus.Failed, ConnectorSyncService.PluginDisabledMessage), Outcome(queued));
        Assert.Empty(Logs(B));
        Assert.Equal(_now.AddHours(24), Stored(B).NextDueAt);
        Assert.Equal(1, Events(LogEventLevel.Warning, "is disabled"));
        Assert.Equal((1, 1), (tick.Failed, tick.Skipped));
    }

    /// <summary>T34: a kind collision is its own cause, not a contract version the operator would go looking for.</summary>
    [Fact]
    public async Task TestAPluginWhoseKindIsRefusedFailsTheQueuedRunWithTheKindCause()
    {
        const string refusal = "Its connector kind 'nessus' collides with the importer 'nessus'.";
        Switch(Kind, "plugin");
        PluginIs(new ConnectorResolution(null, refusal, KindRefused: true), enabled: true);
        Connection(A, Later);
        var queued = Queued(A);

        await _svc.RunPendingAsync(_now);

        Assert.Empty(_executor.Requests);
        Assert.Equal((IntegrationSyncStatus.Failed, $"{ConnectorSyncService.KindRefusedMessage} {refusal}"), Outcome(queued));
    }

    [Fact]
    public async Task TestAPluginBuiltForAnotherContractFailsBothRunsWithItsCauseOncePerSlot()
    {
        const string refusal = "Built for connector contract 2.0; this host runs 1.0 and refuses another major version.";
        Switch(Kind, "plugin");
        PluginIs(new ConnectorResolution(null, refusal), enabled: true);
        Connection(A, Later);
        Connection(B, null);
        var queued = Queued(A);

        await _svc.RunPendingAsync(_now);
        await _svc.RunPendingAsync(_now.AddMinutes(15));

        Assert.Empty(_executor.Requests);
        var expected = $"{ConnectorSyncService.WrongContractMessage} {refusal}";
        Assert.Equal((IntegrationSyncStatus.Failed, expected), Outcome(queued));
        var scheduled = Assert.Single(Logs(B));
        Assert.Equal((IntegrationSyncStatus.Failed, expected), (scheduled.Status, scheduled.ErrorMessage));
        Assert.Equal(_now.AddHours(24), Stored(B).NextDueAt);
    }

    /// <summary>D9 row 1, scheduled: the due slot writes no row and keeps its anchor, and is run on the tick the plugin arrives.</summary>
    [Fact]
    public async Task TestADueRunWaitsForItsPluginUnadvancedAndRunsOnTheFirstTickAfterItArrives()
    {
        Switch(Kind, "plugin");
        PluginIs(new ConnectorResolution(null, null), enabled: false);
        var anchor = _now.AddHours(-1);
        Connection(A, anchor);

        var waiting = await _svc.RunPendingAsync(_now);

        Assert.Equal((1, 0, 0), (waiting.Deferred, waiting.Skipped, waiting.Failed));
        Assert.Empty(Logs(A));
        Assert.Equal(anchor, Stored(A).NextDueAt);
        Assert.Equal(1, Events(LogEventLevel.Information, "waits for its plugin"));

        PluginIs(new ConnectorResolution(_plugin, null), enabled: true);
        var arrived = await _svc.RunPendingAsync(_now.AddMinutes(5));

        Assert.Equal(ConnectorRunMode.Scheduled, Assert.Single(_executor.Requests).Mode);
        Assert.Equal((1, 0), (arrived.Runs, arrived.Deferred));
        Assert.Equal(IntegrationSyncStatus.Succeeded, Assert.Single(Logs(A)).Status);
        Assert.Equal(anchor.AddHours(24), Stored(A).NextDueAt);
    }

    /// <summary>D9 row 1, queued: the request is not failed while the day lasts, only by the 24 h expiry, with the cause.</summary>
    [Fact]
    public async Task TestARequestWaitingForItsPluginStaysQueuedUntilTheDayIsOut()
    {
        Switch(Kind, "plugin");
        PluginIs(new ConnectorResolution(null, null), enabled: false);
        Connection(A, Later);
        var queued = Queued(A, _now.AddHours(-23));

        var within = await _svc.RunPendingAsync(_now);

        Assert.Equal((0, 1, 0), (within.Expired, within.Deferred, within.Failed));
        Assert.Equal(IntegrationSyncStatus.Queued, Log(queued).Status);

        var past = await _svc.RunPendingAsync(_now.AddMinutes(61));

        Assert.Equal((1, 0), (past.Expired, past.Deferred));
        Assert.Equal((IntegrationSyncStatus.Failed, ConnectorSyncService.PluginNotInstalledMessage), Outcome(queued));
        Assert.Equal(1, Events(LogEventLevel.Information, "waits for its plugin"));
        Assert.Empty(_executor.Requests);
    }

    /// <summary>D9 row 3 names the minor too: a plugin built for a newer minor fails the request with the contract cause.</summary>
    [Fact]
    public async Task TestAPluginBuiltForANewerContractMinorFailsTheQueuedRunWithTheContractCause()
    {
        var refusal = ConnectorCompatibility.Refusal(ConnectorContract.Major, ConnectorContract.Minor + 1)!;
        Switch(Kind, "plugin");
        PluginIs(new ConnectorResolution(null, refusal), enabled: true);
        Connection(A, Later);
        var queued = Queued(A);

        var tick = await _svc.RunPendingAsync(_now);

        Assert.Empty(_executor.Requests);
        Assert.Equal((IntegrationSyncStatus.Failed, $"{ConnectorSyncService.WrongContractMessage} {refusal}"), Outcome(queued));
        Assert.Equal((1, 0), (tick.Failed, tick.Deferred));
    }

    [Fact]
    public async Task TestAPluginThatNoLongerServesTheConnectionsKindIsRefused()
    {
        Switch(Kind, "plugin");
        _plugin.ConnectorKind.Returns("another-vm");
        Connection(A, Later);
        var queued = Queued(A);

        await _svc.RunPendingAsync(_now);

        Assert.Empty(_executor.Requests);
        Assert.Equal((IntegrationSyncStatus.Failed, ConnectorSyncService.WrongKindMessage(Kind)), Outcome(queued));
    }

    [Fact]
    public async Task TestAPluginLookupThatThrowsDefersTheRunInsteadOfFailingIt()
    {
        Switch(Kind, "plugin");
        _plugins.ResolveConnectorAsync(PluginName)
            .Returns(Task.FromException<ConnectorResolution>(new InvalidOperationException("loader broke")));
        Connection(A, Later);
        var queued = Queued(A);

        var tick = await _svc.RunPendingAsync(_now);

        Assert.Equal(IntegrationSyncStatus.Queued, Log(queued).Status);
        Assert.Equal(1, tick.Deferred);
        Assert.Equal(1, Events(LogEventLevel.Error, nameof(InvalidOperationException)));
    }

    // --- the outcome of a run ------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(1, 0)]
    [InlineData(0, 1)]
    public async Task TestARecordDroppedOrNotWrittenMakesTheRunPartial(int failed, int skipped)
    {
        Switch(Kind, "plugin");
        Connection(A, Later);
        var queued = Queued(A);
        _executor.Behaviour = (_, _) =>
            Task.FromResult(new ConnectorRunResult { Created = 4, Failed = failed, Skipped = skipped });

        await _svc.RunPendingAsync(_now);

        var row = Log(queued);
        Assert.Equal((IntegrationSyncStatus.PartiallySucceeded, 4, failed, skipped),
            (row.Status, row.CreatedCount, row.FailedCount, row.SkippedCount));
        Assert.Equal(IntegrationSyncStatus.PartiallySucceeded, Stored(A).LastSyncStatus);
    }

    [Fact]
    public async Task TestARedactedRunFailureIsStoredOnTheRowAndTheConnection()
    {
        const string message = "The vendor answered 403 for accessKey=[redacted].";
        Switch(Kind, "plugin");
        Connection(A, Later);
        var queued = Queued(A);
        _executor.Behaviour = (_, _) => throw new ConnectorRunFailedException(message);

        var tick = await _svc.RunPendingAsync(_now);

        Assert.Equal((IntegrationSyncStatus.Failed, message), Outcome(queued));
        var connection = Stored(A);
        Assert.Equal((IntegrationSyncStatus.Failed, message), (connection.LastSyncStatus, connection.LastSyncError));
        Assert.NotNull(connection.LastSyncAt);
        Assert.Equal(1, tick.Failed);
    }

    /// <summary>SEC-1 at the engine: an exception the seam did not redact is stored and logged as its type only.</summary>
    [Fact]
    public async Task TestAnUnredactedExceptionReachesNoRowColumnOrLogEvent()
    {
        Switch(Kind, "plugin");
        Connection(A, Later);
        var queued = Queued(A);
        _executor.Behaviour = (_, _) =>
            throw new InvalidOperationException($"refused X-ApiKeys: secretKey={Secret}", new Exception(Secret));

        await _svc.RunPendingAsync(_now);

        var row = Log(queued);
        Assert.Equal(IntegrationSyncStatus.Failed, row.Status);
        Assert.Contains(nameof(InvalidOperationException), row.ErrorMessage);
        Assert.False(Leaks(row.ErrorMessage) || Leaks(row.Summary) || Leaks(row.ProgressLog), "sync log");
        Assert.False(Leaks(Stored(A).LastSyncError), "connection");
        Assert.DoesNotContain(_sink.Events, e => Leaks(e.Text));
    }

    private static bool Leaks(string? text) => text?.Contains(Secret) == true;

    [Fact]
    public async Task TestACancelledRunIsSettledAndTheCancellationPropagates()
    {
        Switch(Kind, "plugin");
        Connection(A, Later);
        var queued = Queued(A);
        using var cts = new CancellationTokenSource();
        _executor.Behaviour = (_, ct) =>
        {
            cts.Cancel();
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new ConnectorRunResult());
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _svc.RunPendingAsync(_now, cts.Token));

        Assert.Equal((IntegrationSyncStatus.Failed, ConnectorSyncService.CancelledMessage), Outcome(queued));
    }

    [Fact]
    public async Task TestATimeoutInsideTheConnectorFailsItsRunWithoutStoppingTheTick()
    {
        Switch(Kind, "plugin");
        Connection(A, Later);
        Connection(B, Later);
        var timedOut = Queued(A);
        var next = Queued(B);
        _executor.Behaviour = (request, _) => request.Connection.Id == A
            ? throw new TaskCanceledException("The request timed out.")
            : Task.FromResult(new ConnectorRunResult());

        await _svc.RunPendingAsync(_now);

        Assert.Equal(2, _executor.Requests.Count);
        Assert.Equal(IntegrationSyncStatus.Failed, Log(timedOut).Status);
        Assert.Contains(nameof(TaskCanceledException), Log(timedOut).ErrorMessage);
        Assert.Equal(IntegrationSyncStatus.Succeeded, Log(next).Status);
    }

    /// <summary>S6 §4: the sync writes its own columns only, so an operator's edit made during a run survives its settle.</summary>
    [Fact]
    public async Task TestAnOperatorsEditDuringARunSurvivesTheRunsSettle()
    {
        Switch(Kind, "plugin");
        Connection(A, null);
        _executor.Behaviour = async (_, _) =>
        {
            await using var db = OpenContext();
            var row = db.IntegrationConnections.Single(c => c.Id == A);
            row.Name = "renamed";
            row.SettingsJson = """{"region":"us"}""";
            row.ConfigVersion++;
            await db.SaveChangesAsync();
            return new ConnectorRunResult();
        };

        await _svc.RunPendingAsync(_now);

        Assert.Equal(1, Assert.Single(_executor.Requests).Connection.ConfigVersion);
        var after = Stored(A);
        Assert.Equal(("renamed", """{"region":"us"}""", 2), (after.Name, after.SettingsJson, after.ConfigVersion));
        Assert.Equal((IntegrationSyncStatus.Succeeded, (DateTime?)_now.AddHours(24)), (after.LastSyncStatus, after.NextDueAt));
    }

    // --- doubles -------------------------------------------------------------------------------------------------------

    /// <summary>The seam with a fake connector behind it: records each request and answers with <see cref="Behaviour"/>.</summary>
    private sealed class FakeExecutor : IConnectorRunExecutor
    {
        public List<ConnectorRunRequest> Requests { get; } = [];

        public Func<ConnectorRunRequest, CancellationToken, Task<ConnectorRunResult>> Behaviour { get; set; } = (_, _) =>
            Task.FromResult(new ConnectorRunResult { AssetsReceived = 2, FindingsReceived = 3, Created = 1, Updated = 1 });

        public Task<ConnectorRunResult> ExecuteAsync(ConnectorRunRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            return Behaviour(request, ct);
        }
    }

    /// <summary>Every event as rendered, with its properties and exception, so a secret anywhere in it is found.</summary>
    private sealed class CapturingSink : ILogEventSink
    {
        public List<(LogEventLevel Level, string Text)> Events { get; } = [];

        public void Emit(LogEvent logEvent)
        {
            lock (Events)
                Events.Add((logEvent.Level,
                    logEvent.RenderMessage() + " " + string.Join(" ", logEvent.Properties.Values) + " " + logEvent.Exception));
        }
    }
}
