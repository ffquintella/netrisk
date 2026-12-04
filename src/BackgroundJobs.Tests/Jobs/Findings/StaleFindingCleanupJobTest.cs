using System;
using System.Linq;
using System.Threading;
using BackgroundJobs.Jobs.Findings;
using BackgroundJobs.Jobs.Governance;
using BackgroundJobs.Tests.DI;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using ServerServices.Findings;
using ServerServices.Interfaces;
using ServerServices.Services;
using Xunit;

namespace BackgroundJobs.Tests.Jobs.Findings;

/// <summary>
/// S63 (M73, T475, T477): the daily stale-finding cleanup job. A thin wrapper over the service that never propagates a
/// failure, scheduled between the acceptance expiry pass and the SLA digest, and wired in the job host's own container.
/// </summary>
[TestSubject(typeof(StaleFindingCleanupJob))]
public class StaleFindingCleanupJobTest
{
    private static StaleFindingCleanupResult Result() => new()
    {
        Options = StaleFindingCleanupOptions.Default, Enabled = true, Closed = 3, Remaining = 7
    };

    [Fact]
    public void TestTheJobRunsOneRealPassAsOfNow()
    {
        var cleanup = Substitute.For<IStaleFindingCleanupService>();
        cleanup.RunAsync(Arg.Any<DateTime>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(Result());
        var before = DateTime.UtcNow;

        new StaleFindingCleanupJob(TestDoubles.Logger(), TestDoubles.DalService(), cleanup).Run();

        cleanup.Received(1).RunAsync(Arg.Is<DateTime>(d => d >= before && d <= DateTime.UtcNow), false,
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public void TestAFailingPassIsLoggedNotThrown()
    {
        var cleanup = Substitute.For<IStaleFindingCleanupService>();
        cleanup.RunAsync(Arg.Any<DateTime>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("database down"));

        Assert.Null(Record.Exception(() =>
            new StaleFindingCleanupJob(TestDoubles.Logger(), TestDoubles.DalService(), cleanup).Run()));
    }

    [Fact]
    public void TestADisabledPassDoesNotThrow()
    {
        var cleanup = Substitute.For<IStaleFindingCleanupService>();
        cleanup.RunAsync(Arg.Any<DateTime>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(new StaleFindingCleanupResult { Options = StaleFindingCleanupOptions.Default, Enabled = false });

        Assert.Null(Record.Exception(() =>
            new StaleFindingCleanupJob(TestDoubles.Logger(), TestDoubles.DalService(), cleanup).Run()));
    }

    /// <summary>"m h * * *" — minute and hour of a daily cron.</summary>
    private static TimeSpan At(string cron)
    {
        var parts = cron.Split(' ');
        Assert.Equal(new[] { "*", "*", "*" }, parts[2..]);
        return new TimeSpan(int.Parse(parts[1]), int.Parse(parts[0]), 0);
    }

    /// <summary>After the finding-level expiry (06:00), before the SLA digest (07:00), in a minute nobody else uses.</summary>
    [Fact]
    public void TestTheJobIsScheduledDailyBetweenTheExpiryPassAndTheSlaDigest()
    {
        using var sp = JobHostContainer.Build(Guid.NewGuid().ToString());
        var schedule = JobHostContainer.Schedule(sp);

        var job = Assert.Single(schedule, j => j.Type == typeof(StaleFindingCleanupJob));
        Assert.Equal(StaleFindingCleanupJob.JobId, job.Id);
        Assert.Equal(StaleFindingCleanupJob.Cron, job.Cron);

        var at = At(job.Cron);
        Assert.True(at > At(schedule.Single(j => j.Type == typeof(RiskAcceptanceExpiryJob)).Cron));
        Assert.True(at < At(schedule.Single(j => j.Type == typeof(SlaBreachNotificationJob)).Cron));
        Assert.DoesNotContain(schedule, j => j.Type != typeof(StaleFindingCleanupJob) && j.Cron == job.Cron);
        Assert.NotEqual(At(KriEvaluationJob.Cron), at);
    }

    /// <summary>
    /// The job as Hangfire constructs it, on the job host's container: it reads every entity and closes a stale finding
    /// through the lifecycle service, leaving a <c>Job</c> history row.
    /// </summary>
    [Fact]
    public void TestTheJobHostClosesAStaleFindingThroughTheLifecycle()
    {
        using var sp = JobHostContainer.Build(Guid.NewGuid().ToString());
        var now = DateTime.UtcNow;

        using (var db = sp.GetRequiredService<DalService>().GetContext(bypassEntityScope: true))
        {
            db.Vulnerabilities.AddRange(
                new Vulnerability
                {
                    Id = 1, Title = "stale", Status = 1, DetectionCount = 1, ImportSource = "nessus",
                    FirstDetection = now.AddDays(-120), LastDetection = now.AddDays(-120),
                    LifecycleStatus = FindingStatus.Active
                },
                new Vulnerability
                {
                    Id = 2, Title = "fresh", Status = 1, DetectionCount = 1, ImportSource = "nessus",
                    FirstDetection = now.AddDays(-120), LastDetection = now.AddDays(-2),
                    LifecycleStatus = FindingStatus.Active
                });
            db.ScanImports.Add(new ScanImport
            {
                Importer = "nessus", StartedAt = now.AddDays(-2), FinishedAt = now.AddDays(-2),
                Status = (int)ScanImportStatus.Succeeded
            });
            db.SaveChanges();
        }

        var job = (StaleFindingCleanupJob)new HangfireActivator(sp).ActivateJob(typeof(StaleFindingCleanupJob))!;
        job.Run();

        using var check = sp.GetRequiredService<DalService>().GetContext(bypassEntityScope: true);
        Assert.Equal(FindingStatus.Mitigated, check.Vulnerabilities.Single(v => v.Id == 1).LifecycleStatus);
        Assert.Equal(FindingStatus.Active, check.Vulnerabilities.Single(v => v.Id == 2).LifecycleStatus);
        var history = Assert.Single(check.FindingStatusHistories);
        Assert.Equal(FindingStatusChangeSource.Job, history.Source);
        Assert.Equal(1, history.VulnerabilityId);
    }
}
