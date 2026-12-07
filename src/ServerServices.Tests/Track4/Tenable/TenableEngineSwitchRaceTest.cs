using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Model.Integrations;
using NSubstitute;
using Serilog;
using ServerServices.Integrations;
using ServerServices.Integrations.Connectors;
using ServerServices.Integrations.Tenable;
using ServerServices.Interfaces;
using ServerServices.Services;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Track4.Tenable;

/// <summary>
/// Connector spec S6 §8 with the <c>tenable-vm</c> switch moving while the built-in engine is mid-way: a tick claims a
/// connection and only then re-reads the switch, so a connection reached after an adoption paused the kind is neither
/// run nor logged nor failed; and a write re-checks the switch in its own transaction, so one that passed the early check
/// just before the pause lands nowhere. The in-memory provider has no locks: the MariaDB half is in DAL.IntegrationTests.
/// </summary>
[TestSubject(typeof(TenableService))]
public class TenableEngineSwitchRaceTest : InMemoryServiceTestBase
{
    private const int Conn = 7, Other = 8;
    private readonly DateTime _now = DateTime.UtcNow;
    private readonly ISecretResolver _resolver = Substitute.For<ISecretResolver>();
    private int _resolved;

    /// <summary>The built-in engine owns the kind only by an explicit <c>builtin</c> (T428), as schema version 126 stored it.</summary>
    public TenableEngineSwitchRaceTest() => Flip("builtin");

    private void Flip(string value) => Seed(ctx =>
    {
        var key = SettingsConnectorEngineSwitch.Key(ConnectorIntegrationKinds.TenableVm);
        var row = ctx.Settings.SingleOrDefault(s => s.Name == key);
        if (row is null) ctx.Settings.Add(new Setting { Name = key, Value = value });
        else row.Value = value;
    });

    private TenableService Build(IConnectorEngineSwitch? engineSwitch = null)
    {
        var logger = new LoggerConfiguration().CreateLogger();
        var dal = GetService<IDalService>();
        var client = new TenableClient(logger, FakeOutboundHttpClient) { DelayAsync = (_, _) => Task.CompletedTask };
        return new TenableService(logger, dal, GetService<ISecretProtector>(), _resolver, client,
            GetService<IFindingIngestionService>(), GetService<IFindingLifecycleService>(),
            new IntegrationSyncTracker(logger, dal, GetService<IIntegrationSyncNotifier>()),
            GetService<IExploitationSignalsSyncService>(), engineSwitch ?? new SettingsConnectorEngineSwitch(dal));
    }

    private void BuiltinConnection(int id, DateTime? nextDueAt = null) => Seed(ctx => ctx.TenableConnections.Add(
        new TenableConnection
        {
            Id = id, Name = $"tenable-{id}", BaseUrl = TenableClient.VulnerabilityManagementUrl,
            EncryptedAccessKey = $"stored-access-{id}", EncryptedSecretKey = $"stored-secret-{id}", Enabled = true,
            SyncIntervalHours = 24, SyncAssets = false, SyncFindings = false, NextDueAt = nextDueAt, CreatedAt = _now
        }));

    private int Queued(int connectionId, DateTime startedAt)
    {
        var row = new IntegrationSyncLog
        {
            Integration = IntegrationKind.Tenable, ConnectionId = connectionId, ConnectionName = $"tenable-{connectionId}",
            StartedAt = startedAt, Status = IntegrationSyncStatus.Queued
        };
        Seed(ctx => ctx.IntegrationSyncLogs.Add(row));
        return row.Id;
    }

    /// <summary>An adoption pauses the kind while <see cref="Conn"/> runs: its first credential read is the moment.</summary>
    private void PausedWhileTheFirstConnectionRuns() =>
        _resolver.ResolveAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            if (Interlocked.Increment(ref _resolved) == 1) Flip("paused");
            return "key-" + call.ArgAt<string?>(0);
        });

    // --- the tick ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestADueConnectionReachedAfterTheSwitchMovedMidTickIsNeitherRunNorLoggedNorFailed()
    {
        BuiltinConnection(Conn);
        BuiltinConnection(Other);
        PausedWhileTheFirstConnectionRuns();

        var result = await Build().RunPendingAsync(_now);

        await using var db = OpenContext();
        Assert.Equal(Conn, Assert.Single(db.IntegrationSyncLogs).ConnectionId);
        Assert.Equal(1, result.Runs);
        await _resolver.DidNotReceive().ResolveAsync($"stored-access-{Other}", Arg.Any<CancellationToken>());
        var other = db.TenableConnections.Single(c => c.Id == Other);
        Assert.Equal(((DateTime?)null, (IntegrationSyncStatus?)null, (DateTime?)null),
            (other.LastSyncAt, other.LastSyncStatus, other.FindingsCursor));
        Assert.Contains(result.Messages, m => m.Contains("paused"));
    }

    [Fact]
    public async Task TestAQueuedRequestClaimedAfterTheSwitchMovedMidTickGoesBackToTheQueueUnrun()
    {
        BuiltinConnection(Conn, _now.AddHours(6));
        BuiltinConnection(Other, _now.AddHours(6));
        Queued(Conn, _now.AddMinutes(-5));
        var queuedAt = _now.AddMinutes(-4);
        var second = Queued(Other, queuedAt);
        PausedWhileTheFirstConnectionRuns();

        var result = await Build().RunPendingAsync(_now);

        await using var db = OpenContext();
        var row = db.IntegrationSyncLogs.Single(l => l.Id == second);
        Assert.Equal((IntegrationSyncStatus.Queued, queuedAt, (DateTime?)null, (string?)null),
            (row.Status, row.StartedAt, row.HeartbeatAt, row.ErrorMessage));
        Assert.Equal(1, result.Runs);
        await _resolver.DidNotReceive().ResolveAsync($"stored-access-{Other}", Arg.Any<CancellationToken>());
        Assert.Null(db.TenableConnections.Single(c => c.Id == Other).LastSyncStatus);
    }

    // --- the writes --------------------------------------------------------------------------------------------------

    private static TenableConnectionUpsert Upsert(string name) =>
        new(name, TenableProduct.VulnerabilityManagement, null, null, true, 24, true, true, false, false, 1, 90, false,
            false, "AK", "SK", null, null, false, false);

    [Fact]
    public async Task TestAWriteThatPassedTheEarlyCheckJustBeforeThePauseLandsNowhere()
    {
        BuiltinConnection(Conn);

        // Each write's early check reads builtin; the adoption's pause commits right after it, before the save.
        foreach (var write in new Func<TenableService, Task>[]
                 {
                     svc => svc.UpdateConnectionAsync(Conn, Upsert("renamed")),
                     svc => svc.CreateConnectionAsync(Upsert("created")),
                     svc => svc.DeleteConnectionAsync(Conn)
                 })
        {
            Flip("builtin");
            var engineSwitch = new PausesAfterTheRead(new SettingsConnectorEngineSwitch(GetService<IDalService>()),
                () => Flip("paused"));

            var refused = await Assert.ThrowsAsync<TenableException>(() => write(Build(engineSwitch)));

            Assert.Equal((409, ConnectorErrors.AdoptionInProgress), (refused.Status, refused.Code));
        }

        await using var db = OpenContext();
        var only = Assert.Single(db.TenableConnections);
        Assert.Equal((Conn, $"tenable-{Conn}"), (only.Id, only.Name));
    }

    /// <summary>Answers the switch as stored, then lets the transition that commits right after the read happen.</summary>
    private sealed class PausesAfterTheRead(IConnectorEngineSwitch inner, Action transition) : IConnectorEngineSwitch
    {
        public async Task<ConnectorEngine> GetAsync(string kind, CancellationToken ct = default)
        {
            var engine = await inner.GetAsync(kind, ct);
            transition();
            return engine;
        }

        public Task<ConnectorEngineTransition> TransitionAsync(string kind, ConnectorEngine from, ConnectorEngine to,
            string? actor = null, CancellationToken ct = default) => inner.TransitionAsync(kind, from, to, actor, ct);
    }
}
