using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Model.Integrations;
using NSubstitute;
using ServerServices.Integrations;
using ServerServices.Integrations.TrendMicro;
using ServerServices.Interfaces;
using ServerServices.Services;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Track4;

/// <summary>
/// A Vision One sync of a large tenant runs close to four hours. Two things went wrong with one that did: the phases that
/// work without writing a progress step (the EPSS recording, the exploit-signal loop, the patch-target lookup) gave the
/// abandoned-run sweep no heartbeat, so the hourly sweep settled the live run as Failed ("abandoned"); and when the run
/// then finished, it overwrote that row and announced "finished" on top of the "abandoned" one — two contradictory
/// notifications for one run.
/// </summary>
[TestSubject(typeof(TrendMicroService))]
public class TrendMicroSyncSettlementTest : InMemoryServiceTestBase
{
    private const string Devices = """{"items":[{"id":"agent-1","name":"db-prod-01"}]}""";

    private const string VulnerableWithEpss = """
        {"items":[{"id":"agent-1","cveRecords":[
            {"id":"CVE-2026-1111","severity":"critical","epssScore":0.42,"virtualPatchApplied":true}]}]}
        """;

    private readonly IIntegrationSyncNotifier _notifier = Substitute.For<IIntegrationSyncNotifier>();
    private readonly IExploitationSignalsSyncService _signals = Substitute.For<IExploitationSignalsSyncService>();
    private readonly IFindingLifecycleService _lifecycle = Substitute.For<IFindingLifecycleService>();

    public TrendMicroSyncSettlementTest()
    {
        Seed(ctx => ctx.Entities.Add(new Entity
        {
            Id = 7, DefinitionName = "Acme", DefinitionVersion = "1", Status = "active"
        }));

        FakeOutboundHttpClient.RuleFor("/asrm/attackSurfaceDevices", Devices);
        FakeOutboundHttpClient.RuleFor("/asrm/vulnerableDevices", VulnerableWithEpss);
    }

    private async Task<int> ConnectionAsync(bool virtualPatchCloses = false)
    {
        var view = await GetService<ITrendMicroService>().CreateConnectionAsync(new TrendMicroConnection
        {
            Name = "Acme Vision One", Region = "eu", BaseUrl = "", EntityId = 7, Enabled = true,
            SyncIntervalHours = 24, SyncVulnerabilities = true, SyncRiskScores = true,
            VirtualPatchClosesFinding = virtualPatchCloses
        }, "api-key");

        return view.Id;
    }

    private TrendMicroService Build(TimeSpan heartbeatInterval) => new(
        GetService<Serilog.ILogger>(), GetService<IDalService>(), GetService<ISecretProtector>(),
        GetService<ISecretResolver>(), GetService<ITrendMicroClient>(), GetService<IFindingIngestionService>(),
        _lifecycle, new IntegrationSyncTracker(GetService<Serilog.ILogger>(), GetService<IDalService>(), _notifier),
        _signals)
    {
        HeartbeatInterval = heartbeatInterval
    };

    private IntegrationSyncLog Row()
    {
        using var db = OpenContext();
        return db.IntegrationSyncLogs.Single();
    }

    private void SetHeartbeat(DateTime? heartbeatAt)
    {
        using var db = OpenContext();
        db.IntegrationSyncLogs.Single().HeartbeatAt = heartbeatAt;
        db.SaveChanges();
    }

    private void OnEpss(Func<Task> during) =>
        _signals.RecordVisionOneEpssAsync(Arg.Any<IReadOnlyDictionary<string, double>>(), Arg.Any<DateTime>(),
                Arg.Any<CancellationToken>())
            .Returns(async _ =>
            {
                await during();
                return 0;
            });

    // --- the silent phases beat ---------------------------------------------------------------------------------------

    [Fact]
    public async Task TheEpssRecordingBeatsWhileItWorksSoTheSweepDoesNotSettleItAsAbandoned()
    {
        var connectionId = await ConnectionAsync();
        var beatDuringEpss = false;

        OnEpss(async () =>
        {
            // The call is opaque: it writes no step. Wipe whatever the earlier phases stamped, then wait for a beat
            // that can only come from the phase itself.
            SetHeartbeat(null);

            for (var i = 0; i < 250 && !beatDuringEpss; i++)
            {
                await Task.Delay(20);
                beatDuringEpss = Row().HeartbeatAt != null;
            }
        });

        await Build(TimeSpan.FromMilliseconds(20)).SyncAsync(connectionId);

        Assert.True(beatDuringEpss, "no heartbeat was recorded while the EPSS call was running");
    }

    [Fact]
    public async Task TheTimerBehindTheEpssBeatStopsWhenTheCallEnds()
    {
        var connectionId = await ConnectionAsync(virtualPatchCloses: true);
        var old = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        DateTime? afterTheWait = null;

        OnEpss(() => Task.CompletedTask);

        // The next phase runs with the row still Running, so a timer that outlived the EPSS call would stamp it here.
        _lifecycle.TransitionAsync(Arg.Any<int>(), Arg.Any<FindingStatus>(), Arg.Any<int?>(),
                Arg.Any<FindingStatusChangeSource>(), Arg.Any<string?>(), Arg.Any<int?>(), Arg.Any<int?>())
            .Returns(async _ =>
            {
                SetHeartbeat(old);
                await Task.Delay(200);
                afterTheWait = Row().HeartbeatAt;
                return new Vulnerability();
            });

        await Build(TimeSpan.FromMilliseconds(20)).SyncAsync(connectionId);

        Assert.Equal(old, afterTheWait);
    }

    [Fact]
    public async Task TheExploitSignalAndPatchTargetPhasesBeatWithoutWritingASteppedLine()
    {
        var connectionId = await ConnectionAsync(virtualPatchCloses: true);
        DateTime? beforeTheFirstTransition = null;
        var transitioned = false;

        // Hour-long interval: the EPSS timer cannot tick, so a heartbeat found later was written by a later phase.
        OnEpss(() =>
        {
            SetHeartbeat(null);
            return Task.CompletedTask;
        });

        _lifecycle.TransitionAsync(Arg.Any<int>(), Arg.Any<FindingStatus>(), Arg.Any<int?>(),
                Arg.Any<FindingStatusChangeSource>(), Arg.Any<string?>(), Arg.Any<int?>(), Arg.Any<int?>())
            .Returns(_ =>
            {
                beforeTheFirstTransition = Row().HeartbeatAt;
                transitioned = true;
                return Task.FromResult(new Vulnerability());
            });

        await Build(TimeSpan.FromHours(1)).SyncAsync(connectionId);

        Assert.True(transitioned, "the virtual-patch loop never ran");
        Assert.NotNull(beforeTheFirstTransition);
    }

    // --- one run, one outcome -----------------------------------------------------------------------------------------

    [Fact]
    public async Task ARunTheSweepAlreadySettledKeepsItsRealOutcomeAndIsNotAnnouncedAgain()
    {
        var connectionId = await ConnectionAsync();

        // What the hourly sweep does to a row whose heartbeat it could not see: the real job host's own reaper, driven
        // from inside the run, announcing through the same notifier the run uses.
        OnEpss(async () => await new IntegrationSyncReaper(GetService<Serilog.ILogger>(), GetService<IDalService>(),
            _notifier).ReapAsync(DateTime.UtcNow.AddHours(3)));

        var result = await Build(TimeSpan.FromMinutes(5)).SyncAsync(connectionId);

        Assert.Equal(1, result.FindingsCreated);

        var row = Row();

        // The real result is written over the abandoned one, with the explanation for the operator.
        Assert.Equal(IntegrationSyncStatus.Succeeded, row.Status);
        Assert.Null(row.ErrorMessage);
        Assert.Equal(result.HostsCreated + result.FindingsCreated, row.CreatedCount);
        Assert.Contains("finding(s) created", row.Summary);
        Assert.Contains("reaped:", row.ProgressLog);
        Assert.Contains("finished after being settled as abandoned", row.ProgressLog);

        var connection = await GetService<ITrendMicroService>().GetConnectionAsync(connectionId);
        Assert.Equal(IntegrationSyncStatus.Succeeded, connection.LastSyncStatus);

        // One announcement for the run: the sweep's. A second, contradictory "finished" is what this guards.
        await _notifier.Received(1).FinishedAsync(Arg.Any<IntegrationKind>(), Arg.Any<string>(),
            Arg.Any<IntegrationSyncStatus>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _notifier.DidNotReceive().FinishedAsync(Arg.Any<IntegrationKind>(), Arg.Any<string>(),
            IntegrationSyncStatus.Succeeded, Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ARunStillRunningWhenItFinishesIsAnnouncedAsBefore()
    {
        var connectionId = await ConnectionAsync();
        OnEpss(() => Task.CompletedTask);

        await Build(TimeSpan.FromMinutes(5)).SyncAsync(connectionId);

        var row = Row();

        Assert.Equal(IntegrationSyncStatus.Succeeded, row.Status);
        Assert.DoesNotContain("settled as abandoned", row.ProgressLog);

        await _notifier.Received(1).FinishedAsync(IntegrationKind.TrendMicroVisionOne, "Acme Vision One",
            IntegrationSyncStatus.Succeeded, Arg.Any<string?>(), Arg.Is<string?>(e => e == null),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ARunThatFailsForRealWhileStillRunningIsAnnouncedAsFailed()
    {
        var connectionId = await ConnectionAsync();
        FakeOutboundHttpClient.Rules.Clear();
        FakeOutboundHttpClient.RuleFor("/asrm/attackSurfaceDevices", """{"error":{"code":"AccessDenied"}}""", 403);

        await Build(TimeSpan.FromMinutes(5)).SyncAsync(connectionId);

        Assert.Equal(IntegrationSyncStatus.Failed, Row().Status);

        await _notifier.Received(1).FinishedAsync(IntegrationKind.TrendMicroVisionOne, "Acme Vision One",
            IntegrationSyncStatus.Failed, Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }
}
