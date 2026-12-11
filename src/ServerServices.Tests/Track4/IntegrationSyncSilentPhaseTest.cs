using System;
using System.Linq;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using NSubstitute;
using ServerServices.Integrations;
using ServerServices.Services;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Track4;

/// <summary>
/// The pieces a long, mostly silent phase leans on: a heartbeat that does not write a progress line
/// (<see cref="IntegrationSyncRun.BeatAsync"/>, <see cref="IntegrationSyncRun.WithHeartbeatAsync{T}"/>), the marker for a run
/// the abandoned-run sweep settled while it was alive, and the wording of the settle message.
/// </summary>
[TestSubject(typeof(IntegrationSyncRun))]
public class IntegrationSyncSilentPhaseTest : InMemoryServiceTestBase
{
    private static readonly DateTime Old = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly IIntegrationSyncNotifier _notifier = Substitute.For<IIntegrationSyncNotifier>();

    private Task<IntegrationSyncRun> BeginAsync() =>
        new IntegrationSyncTracker(GetService<Serilog.ILogger>(), GetService<IDalService>(), _notifier)
            .BeginAsync(IntegrationKind.TrendMicroVisionOne, 1, "c1", "Trend Micro Vision One");

    private IntegrationSyncLog Row()
    {
        using var db = OpenContext();
        return db.IntegrationSyncLogs.Single();
    }

    private void Edit(Action<IntegrationSyncLog> change)
    {
        using var db = OpenContext();
        change(db.IntegrationSyncLogs.Single());
        db.SaveChanges();
    }

    // --- BeatAsync ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ABeatStampsTheHeartbeatWithoutWritingTheTrail()
    {
        await using var run = await BeginAsync();
        await run.FlushAsync();
        var before = DateTime.UtcNow.AddSeconds(-1);
        Edit(r => { r.StartedAt = Old; r.HeartbeatAt = Old; });
        var trail = Row().ProgressLog;

        await run.BeatAsync();

        var row = Row();
        Assert.True(row.HeartbeatAt >= before);
        Assert.Equal(trail, row.ProgressLog);
    }

    [Fact]
    public async Task ARunThatBeatsIsNotReapedEvenWhenItsLastPersistedStepIsOld()
    {
        await using var run = await BeginAsync();
        Edit(r => { r.StartedAt = DateTime.UtcNow.AddHours(-4); r.HeartbeatAt = DateTime.UtcNow.AddHours(-3); });

        await run.BeatAsync();

        await using var db = OpenContext();
        Assert.Empty(await IntegrationSyncLedger.ReapAllAsync(db, DateTime.UtcNow));
    }

    [Fact]
    public async Task ABeatDoesNotTouchARowThatIsAlreadySettled()
    {
        await using var run = await BeginAsync();
        Edit(r => { r.Status = IntegrationSyncStatus.Failed; r.FinishedAt = DateTime.UtcNow; r.HeartbeatAt = Old; });

        await run.BeatAsync();

        Assert.Equal(Old, Row().HeartbeatAt);
    }

    [Fact]
    public async Task ABeatForARowThatNoLongerExistsDoesNotThrow()
    {
        await using var run = await BeginAsync();
        Edit(_ => { });
        await using (var db = OpenContext())
        {
            db.IntegrationSyncLogs.RemoveRange(db.IntegrationSyncLogs);
            await db.SaveChangesAsync();
        }

        await run.BeatAsync();
    }

    // --- WithHeartbeatAsync ------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheWorkBeatsWhileItRunsAndKeepsItsResult()
    {
        await using var run = await BeginAsync();
        await run.FlushAsync();
        Edit(r => r.HeartbeatAt = Old);
        var seen = false;

        var value = await run.WithHeartbeatAsync(async () =>
        {
            // Beats immediately on entry and then on the interval; wipe the entry beat and wait for a timer one.
            Edit(r => r.HeartbeatAt = Old);

            for (var i = 0; i < 250 && !seen; i++)
            {
                await Task.Delay(20);
                seen = Row().HeartbeatAt != Old;
            }

            return 42;
        }, TimeSpan.FromMilliseconds(20));

        Assert.Equal(42, value);
        Assert.True(seen, "the interval never beat while the work was pending");
    }

    [Fact]
    public async Task TheBeatStopsWhenTheWorkEndsAndWhenItThrows()
    {
        await using var run = await BeginAsync();

        await run.WithHeartbeatAsync(() => Task.FromResult(1), TimeSpan.FromMilliseconds(20));
        Edit(r => r.HeartbeatAt = Old);
        await Task.Delay(150);
        Assert.Equal(Old, Row().HeartbeatAt);

        await Assert.ThrowsAsync<InvalidOperationException>(() => run.WithHeartbeatAsync<int>(
            () => throw new InvalidOperationException("boom"), TimeSpan.FromMilliseconds(20)));
        Edit(r => r.HeartbeatAt = Old);
        await Task.Delay(150);
        Assert.Equal(Old, Row().HeartbeatAt);
    }

    // --- a run the sweep settled while it was alive ------------------------------------------------------------------

    [Fact]
    public async Task ARunTheSweepSettledIsRecognisedAndItsOwnFinishIsNotAnnounced()
    {
        await using var run = await BeginAsync();

        await using (var db = OpenContext())
            await IntegrationSyncLedger.ReapAllAsync(db, DateTime.UtcNow.AddHours(3));

        var stored = Row();
        Assert.True(IntegrationSyncLedger.IsSettledAsAbandoned(stored));
        Assert.True(run.NoteIfSettledAsAbandoned(stored, IntegrationSyncStatus.Succeeded));
        Assert.Contains("finished after being settled as abandoned", run.DrainInto(stored.ProgressLog));

        await run.NotifyFinishedAsync(IntegrationSyncStatus.Succeeded, "done", null);

        await _notifier.DidNotReceive().FinishedAsync(Arg.Any<IntegrationKind>(), Arg.Any<string>(),
            Arg.Any<IntegrationSyncStatus>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<System.Threading.CancellationToken>());
    }

    [Fact]
    public async Task ARowSettledWithoutATrailLineIsRecognisedByItsMessage()
    {
        await using var run = await BeginAsync();
        Edit(r =>
        {
            r.Status = IntegrationSyncStatus.Failed;
            r.FinishedAt = DateTime.UtcNow;
            r.ErrorMessage = IntegrationSyncLedger.AbandonedMessage(TimeSpan.FromHours(3), TimeSpan.FromHours(2));
        });

        Assert.True(IntegrationSyncLedger.IsSettledAsAbandoned(Row()));
    }

    [Fact]
    public async Task ARunStillRunningOrFailedForARealReasonIsNotTreatedAsSettledByTheSweep()
    {
        await using var run = await BeginAsync();
        var running = Row();

        Assert.False(IntegrationSyncLedger.IsSettledAsAbandoned(running));
        Assert.False(run.NoteIfSettledAsAbandoned(running, IntegrationSyncStatus.Succeeded));

        Edit(r =>
        {
            r.Status = IntegrationSyncStatus.Failed;
            r.FinishedAt = DateTime.UtcNow;
            r.ErrorMessage = "Vision One answered 403.";
        });

        Assert.False(IntegrationSyncLedger.IsSettledAsAbandoned(Row()));

        await run.NotifyFinishedAsync(IntegrationSyncStatus.Failed, null, "Vision One answered 403.");
        await _notifier.Received(1).FinishedAsync(Arg.Any<IntegrationKind>(), Arg.Any<string>(),
            IntegrationSyncStatus.Failed, Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<System.Threading.CancellationToken>());
    }

    // --- the message --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheSettleMessageNamesTheSilenceNotJustTheAgeOfTheRun()
    {
        Seed(ctx => ctx.IntegrationSyncLogs.Add(new IntegrationSyncLog
        {
            Integration = IntegrationKind.TrendMicroVisionOne, ConnectionId = 1, ConnectionName = "c1",
            StartedAt = DateTime.UtcNow.AddHours(-5), HeartbeatAt = DateTime.UtcNow.AddHours(-2).AddMinutes(-10),
            Status = IntegrationSyncStatus.Running
        }));

        await using (var db = OpenContext())
            await IntegrationSyncLedger.ReapAllAsync(db, DateTime.UtcNow);

        var message = Row().ErrorMessage!;

        // Not "3 hour(s) after it started" against a two-hour limit: the operator is told how long it was silent.
        Assert.Contains("abandoned", message);
        Assert.Contains("no progress was recorded for 2 hour(s)", message);
        Assert.Contains("5 hour(s)", message);
    }
}
