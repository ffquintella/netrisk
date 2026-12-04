using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using BackgroundJobs.Jobs.Integrations;
using BackgroundJobs.Tests.DI;
using DAL.Enums;
using Hangfire;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Model.ExploitationSignals;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using ServerServices.ExploitationSignals;
using ServerServices.Interfaces;
using Xunit;

namespace BackgroundJobs.Tests.Jobs.Integrations;

/// <summary>
/// S62 §11, §13 (T466) — the weekly ATT&amp;CK catalogue job: one call to the service, no exception ever escapes, no
/// automatic retry, Mondays at 05:30 after the KEV and EPSS syncs and in a minute no other job uses.
/// </summary>
[TestSubject(typeof(AttackCatalogueSyncJob))]
public class AttackCatalogueSyncJobTest
{
    private static ExploitationSignalSyncDto Run(SignalSyncOutcome outcome) => new()
    {
        Feed = ExploitationSignalFeed.MitreAttack, Outcome = outcome, CatalogueVersion = "17.1",
        Error = outcome == SignalSyncOutcome.Succeeded ? null : "x"
    };

    [Theory]
    [InlineData(SignalSyncOutcome.Succeeded)]
    [InlineData(SignalSyncOutcome.Unchanged)]
    [InlineData(SignalSyncOutcome.DelistingHeld)]
    [InlineData(SignalSyncOutcome.Malformed)]
    public void TestTheJobCallsTheSyncOnce(SignalSyncOutcome outcome)
    {
        var sync = Substitute.For<IAttackCatalogueSyncService>();
        sync.SyncAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<ExploitationSignalSyncDto?>(Run(outcome)));

        new AttackCatalogueSyncJob(TestDoubles.Logger(), TestDoubles.DalService(), sync).Run();

        sync.Received(1).SyncAsync(Arg.Any<CancellationToken>());
        sync.DidNotReceiveWithAnyArgs().ImportFileAsync(default!, default, default);
    }

    [Fact]
    public void TestADisabledFeedIsQuiet()
    {
        var sync = Substitute.For<IAttackCatalogueSyncService>();
        sync.SyncAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<ExploitationSignalSyncDto?>(null));

        Assert.Null(Record.Exception(() =>
            new AttackCatalogueSyncJob(TestDoubles.Logger(), TestDoubles.DalService(), sync).Run()));
    }

    [Fact]
    public void TestAFailingSyncDoesNotThrow()
    {
        var sync = Substitute.For<IAttackCatalogueSyncService>();
        sync.SyncAsync(Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("database down"));

        Assert.Null(Record.Exception(() =>
            new AttackCatalogueSyncJob(TestDoubles.Logger(), TestDoubles.DalService(), sync).Run()));
    }

    [Fact]
    public void TestTheSchedulerNeverRetriesTheJob()
    {
        var retry = typeof(AttackCatalogueSyncJob).GetCustomAttribute<AutomaticRetryAttribute>();

        Assert.NotNull(retry);
        Assert.Equal(0, retry.Attempts);
    }

    /// <summary>Mondays at 05:30: after the KEV (05:00) and EPSS (05:20), before the 06:00 expiry pass; a minute of its own.</summary>
    [Fact]
    public void TestTheJobIsScheduledWeeklyAfterTheOtherFeeds()
    {
        using var sp = JobHostContainer.Build(Guid.NewGuid().ToString());
        var schedule = JobHostContainer.Schedule(sp);

        var job = Assert.Single(schedule, j => j.Type == typeof(AttackCatalogueSyncJob));
        Assert.Equal((AttackCatalogueSyncJob.JobId, "30 5 * * 1"), (job.Id, job.Cron));

        Assert.Equal(["30", "5", "*", "*", "1"], job.Cron.Split(' '));
        var minute = new TimeSpan(5, 30, 0);
        Assert.True(minute > TimeSpan.Parse("05:20") && TimeSpan.Parse("05:20") == At(EpssSyncJob.Cron));
        Assert.True(minute < TimeSpan.FromHours(6));
        Assert.DoesNotContain(schedule, j => j.Type != typeof(AttackCatalogueSyncJob) &&
                                             j.Cron.Split(' ')[..2].SequenceEqual(["30", "5"]));
    }

    /// <summary>The job resolves on the job host's container with the shared service behind it.</summary>
    [Fact]
    public void TestTheJobHostResolvesTheJobAndItsService()
    {
        using var sp = JobHostContainer.Build(Guid.NewGuid().ToString());
        using var scope = sp.CreateScope();

        Assert.NotNull(scope.ServiceProvider.GetRequiredService<AttackCatalogueSyncJob>());
        Assert.IsType<AttackCatalogueSyncService>(scope.ServiceProvider.GetRequiredService<IAttackCatalogueSyncService>());
    }

    private static TimeSpan At(string cron)
    {
        var parts = cron.Split(' ');
        return new TimeSpan(int.Parse(parts[1]), int.Parse(parts[0]), 0);
    }
}
