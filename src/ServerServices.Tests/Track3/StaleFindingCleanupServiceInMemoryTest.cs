using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Contracts.Importers;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Model.Exceptions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using ServerServices.Findings;
using ServerServices.Importers;
using ServerServices.Interfaces;
using ServerServices.Services;
using ServerServices.Tests.ServiceTests;
using ServerServices.Tests.Track3.Fixtures;
using Xunit;
using ILogger = Serilog.ILogger;

namespace ServerServices.Tests.Track3;

/// <summary>
/// S63 (M73, T473, T474, T477): the stale-finding cleanup against a real EF context and the real lifecycle service, so
/// every closure is checked through the history row and status machine production uses.
/// </summary>
[TestSubject(typeof(StaleFindingCleanupService))]
public class StaleFindingCleanupServiceInMemoryTest : InMemoryServiceTestBase
{
    private static readonly DateTime Now = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    private readonly IStaleFindingCleanupService _svc;

    public StaleFindingCleanupServiceInMemoryTest()
    {
        _svc = GetService<IStaleFindingCleanupService>();
    }

    private static Vulnerability NewFinding(int id, int daysAgo, FindingStatus status = FindingStatus.Active,
        string? source = "nessus") => new()
    {
        Id = id,
        Title = $"Finding {id}",
        FirstDetection = Now.AddDays(-daysAgo),
        LastDetection = Now.AddDays(-daysAgo),
        DetectionCount = 1,
        Status = 1,
        ImportSource = source,
        LifecycleStatus = status
    };

    private static ScanImport NewImport(string importer, int daysAgo,
        ScanImportStatus status = ScanImportStatus.Succeeded) => new()
    {
        Importer = importer,
        StartedAt = Now.AddDays(-daysAgo),
        FinishedAt = Now.AddDays(-daysAgo),
        Status = (int)status
    };

    private static Setting NewSetting(string name, string value) => new() { Name = name, Value = value };

    private FindingStatus StatusOf(int id)
    {
        using var db = OpenContext();
        return db.Vulnerabilities.Single(v => v.Id == id).LifecycleStatus;
    }

    // --- threshold ------------------------------------------------------------------------------------

    [Theory]
    [InlineData(91, FindingStatus.Active, FindingStatus.Mitigated)]
    [InlineData(91, FindingStatus.Verified, FindingStatus.Mitigated)]
    [InlineData(89, FindingStatus.Active, FindingStatus.Active)]
    // Exactly at the threshold is not "more than 90 days": LastDetection must be strictly older than the cutoff.
    [InlineData(90, FindingStatus.Active, FindingStatus.Active)]
    public async Task TestOnlyAnOpenFindingLastSeenMoreThan90DaysAgoCloses(int daysAgo, FindingStatus before,
        FindingStatus expected)
    {
        Seed(ctx =>
        {
            ctx.Vulnerabilities.Add(NewFinding(1, daysAgo, before));
            ctx.ScanImports.Add(NewImport("nessus", 1));
        });

        var result = await _svc.RunAsync(Now);

        Assert.Equal(expected, StatusOf(1));
        Assert.Equal(expected == FindingStatus.Mitigated ? 1 : 0, result.Closed);
        Assert.Equal(Now.AddDays(-90), result.Cutoff);
    }

    [Fact]
    public async Task TestSuppressedDuplicateMitigatedAndManualFindingsAreNeverTouched()
    {
        Seed(ctx =>
        {
            ctx.Vulnerabilities.AddRange(
                NewFinding(1, 200, FindingStatus.RiskAccepted),
                NewFinding(2, 200, FindingStatus.FalsePositive),
                NewFinding(3, 200, FindingStatus.OutOfScope),
                NewFinding(4, 200, FindingStatus.Mitigated),
                NewFinding(5, 200, FindingStatus.Duplicate),
                NewFinding(6, 200, source: null),
                NewFinding(7, 200, source: ""),
                NewFinding(8, 200, source: "   "));
            ctx.ScanImports.Add(NewImport("nessus", 1));
        });

        var result = await _svc.RunAsync(Now);

        Assert.Empty(result.Findings);
        Assert.Equal(0, result.Closed);
        Assert.Equal(0, result.Remaining);

        await using var db = OpenContext();
        Assert.Equal(
            new[]
            {
                FindingStatus.RiskAccepted, FindingStatus.FalsePositive, FindingStatus.OutOfScope, FindingStatus.Mitigated,
                FindingStatus.Duplicate, FindingStatus.Active, FindingStatus.Active, FindingStatus.Active
            },
            db.Vulnerabilities.OrderBy(v => v.Id).Select(v => v.LifecycleStatus).ToArray());
        Assert.Empty(db.FindingStatusHistories);
    }

    /// <summary>An assessment answer's finding is manual work no scan reports, so it stays open even with the safeguard off.</summary>
    [Fact]
    public async Task TestAnAssessmentFindingIsNeverClosedEvenWithTheSafeguardOff()
    {
        Seed(ctx =>
        {
            ctx.Vulnerabilities.AddRange(NewFinding(1, 200, source: StaleFindingCleanupService.AssessmentSource),
                NewFinding(2, 200, source: "nessus"));
            ctx.Settings.Add(NewSetting(StaleFindingCleanupOptions.RequireRecentScanKey, "false"));
        });

        var result = await _svc.RunAsync(Now);

        Assert.Equal(FindingStatus.Active, StatusOf(1));
        Assert.Equal(FindingStatus.Mitigated, StatusOf(2));
        Assert.Equal(new[] { 2 }, result.Findings.Select(f => f.Id).ToArray());
        Assert.Equal(0, result.Remaining);
    }

    // --- silent-scanner safeguard --------------------------------------------------------------------

    /// <summary>
    /// A source that imported successfully at some point in the last six months but not inside the 90-day window has
    /// gone quiet recently: it may have broken rather than the findings been fixed, so it is protected.
    /// </summary>
    [Theory]
    // An import older than the cutoff says nothing about the window, but it is recent enough to be a broken scanner.
    [InlineData(120, ScanImportStatus.Succeeded)]
    [InlineData(170, ScanImportStatus.Succeeded)]
    public async Task TestASourceThatWentQuietWithinSixMonthsIsSkipped(int importDaysAgo, ScanImportStatus importStatus)
    {
        Seed(ctx =>
        {
            ctx.Vulnerabilities.AddRange(NewFinding(1, 120), NewFinding(2, 150));
            ctx.ScanImports.Add(NewImport("nessus", importDaysAgo, importStatus));
        });

        var result = await _svc.RunAsync(Now);

        Assert.Equal(FindingStatus.Active, StatusOf(1));
        Assert.Equal(FindingStatus.Active, StatusOf(2));
        Assert.Equal(0, result.Closed);
        Assert.Equal(2, result.SkippedSilentScanner);
        Assert.Equal(2, result.SkippedBySource["nessus"]);
        Assert.Equal(0, result.Remaining);
    }

    /// <summary>
    /// A source with no successful import for six months is treated as retired, not broken, so its findings are no
    /// longer protected and can be closed. A failed or cancelled run never counts as an import.
    /// </summary>
    [Theory]
    [InlineData(null, ScanImportStatus.Succeeded)]
    [InlineData(200, ScanImportStatus.Succeeded)]
    [InlineData(1, ScanImportStatus.Failed)]
    [InlineData(1, ScanImportStatus.Cancelled)]
    public async Task TestASourceSilentForSixMonthsIsNoLongerProtected(int? importDaysAgo,
        ScanImportStatus importStatus)
    {
        Seed(ctx =>
        {
            ctx.Vulnerabilities.AddRange(NewFinding(1, 120), NewFinding(2, 150));
            if (importDaysAgo is { } days) ctx.ScanImports.Add(NewImport("nessus", days, importStatus));
        });

        var result = await _svc.RunAsync(Now);

        Assert.Equal(FindingStatus.Mitigated, StatusOf(1));
        Assert.Equal(FindingStatus.Mitigated, StatusOf(2));
        Assert.Equal(2, result.Closed);
        Assert.Equal(0, result.SkippedSilentScanner);
    }

    /// <summary>The six-month line: an import exactly six months ago is retired, one a minute newer still protects.</summary>
    [Theory]
    [InlineData(0, FindingStatus.Mitigated)]
    [InlineData(1, FindingStatus.Active)]
    public async Task TestTheSixMonthBoundaryIsStrict(int minutesInsideTheWindow, FindingStatus expected)
    {
        Seed(ctx =>
        {
            ctx.Vulnerabilities.Add(NewFinding(1, 120));
            ctx.ScanImports.Add(new ScanImport
            {
                Importer = "nessus",
                StartedAt = Now.AddMonths(-StaleFindingCleanupOptions.AbandonedAfterMonths)
                    .AddMinutes(minutesInsideTheWindow),
                Status = (int)ScanImportStatus.Succeeded
            });
        });

        await _svc.RunAsync(Now);

        Assert.Equal(expected, StatusOf(1));
    }

    [Fact]
    public async Task TestTheSafeguardIsPerSource()
    {
        Seed(ctx =>
        {
            ctx.Vulnerabilities.AddRange(NewFinding(1, 120, source: "nessus"), NewFinding(2, 120, source: "trivy"),
                NewFinding(3, 120, source: "retired"));
            ctx.ScanImports.AddRange(NewImport("nessus", 3), NewImport("trivy", 170), NewImport("retired", 200));
        });

        var result = await _svc.RunAsync(Now);

        Assert.Equal(FindingStatus.Mitigated, StatusOf(1));
        Assert.Equal(FindingStatus.Active, StatusOf(2));
        Assert.Equal(FindingStatus.Mitigated, StatusOf(3));
        Assert.Equal(2, result.Closed);
        Assert.Equal(1, result.SkippedBySource["trivy"]);
        Assert.False(result.SkippedBySource.ContainsKey("nessus"));
        Assert.False(result.SkippedBySource.ContainsKey("retired"));
    }

    /// <summary>
    /// The desktop's importers write through the REST API and leave no <c>ScanImport</c> row, but they do move
    /// <c>LastDetection</c>. A finding of the same source seen inside the window is evidence the scanner is alive.
    /// </summary>
    [Theory]
    [InlineData(10, FindingStatus.Active)]
    // Any state counts as evidence: the scanner saw the host, whatever triage did with the finding afterwards.
    [InlineData(10, FindingStatus.Mitigated)]
    [InlineData(10, FindingStatus.FalsePositive)]
    public async Task TestASourceWhoseOtherFindingsWereSeenRecentlyIsNotSilentWithoutAScanImport(int recentDaysAgo,
        FindingStatus recentStatus)
    {
        Seed(ctx =>
        {
            ctx.Vulnerabilities.AddRange(NewFinding(1, 400), NewFinding(2, recentDaysAgo, recentStatus));
            // A successful import 120 days ago keeps the source in the "went quiet recently" band that protects it.
            ctx.ScanImports.Add(NewImport("nessus", 120));
        });

        var result = await _svc.RunAsync(Now);

        Assert.Equal(FindingStatus.Mitigated, StatusOf(1));
        Assert.Equal(1, result.Closed);
        Assert.Equal(0, result.SkippedSilentScanner);
    }

    [Fact]
    public async Task TestARecentFindingOfAnotherSourceDoesNotLiftTheSafeguard()
    {
        Seed(ctx =>
        {
            ctx.Vulnerabilities.AddRange(NewFinding(1, 400, source: "nessus"), NewFinding(2, 10, source: "trivy"));
            ctx.ScanImports.Add(NewImport("nessus", 120));
        });

        var result = await _svc.RunAsync(Now);

        Assert.Equal(FindingStatus.Active, StatusOf(1));
        Assert.Equal(0, result.Closed);
        Assert.Equal(1, result.SkippedBySource["nessus"]);
    }

    [Fact]
    public async Task TestDisablingTheSafeguardClosesAFindingOfASilentScanner()
    {
        Seed(ctx =>
        {
            ctx.Vulnerabilities.Add(NewFinding(1, 120));
            ctx.Settings.Add(NewSetting(StaleFindingCleanupOptions.RequireRecentScanKey, "false"));
        });

        var result = await _svc.RunAsync(Now);

        Assert.Equal(FindingStatus.Mitigated, StatusOf(1));
        Assert.Equal(1, result.Closed);
        Assert.Equal(0, result.SkippedSilentScanner);
        Assert.False(result.Options.RequireRecentScan);
    }

    // --- audit trail and reversibility ---------------------------------------------------------------

    [Fact]
    public async Task TestTheClosureIsAJobTransitionAndALaterReimportReactivatesTheFinding()
    {
        Seed(ctx => ctx.Users.Add(new User
        {
            Value = 1, Name = "analyst", Login = "analyst", Enabled = true, Type = "local", Salt = "s",
            Password = Encoding.UTF8.GetBytes("p"), Email = "analyst@example.invalid"
        }));

        var ingestion = GetService<IFindingIngestionService>();
        var firstSeen = Now.AddDays(-100);
        await ingestion.IngestAsync(await ParseNessusAsync(firstSeen), NessusRequest(firstSeen));
        // The scanner is still running: a later import of a scope that no longer contains these findings.
        Seed(ctx => ctx.ScanImports.Add(NewImport("nessus", 1)));

        int[] ids;
        await using (var db = OpenContext())
            ids = db.Vulnerabilities.Where(v => v.LifecycleStatus == FindingStatus.Active).Select(v => v.Id).ToArray();
        Assert.NotEmpty(ids);

        var result = await _svc.RunAsync(Now);

        Assert.Equal(ids.Length, result.Closed);
        await using (var db = OpenContext())
        {
            Assert.All(ids, id => Assert.Equal(FindingStatus.Mitigated,
                db.Vulnerabilities.Single(v => v.Id == id).LifecycleStatus));

            var closures = db.FindingStatusHistories.Where(h => h.ToStatus == FindingStatus.Mitigated).ToList();
            Assert.Equal(ids.Length, closures.Count);
            Assert.All(closures, h =>
            {
                Assert.Equal(FindingStatusChangeSource.Job, h.Source);
                Assert.Equal(FindingStatus.Active, h.FromStatus);
                Assert.Null(h.UserId);
                Assert.Equal(StaleFindingCleanupService.Justification(firstSeen, 90), h.Justification);
                Assert.Contains(firstSeen.ToString("yyyy-MM-dd"), h.Justification);
                Assert.Contains("90 days", h.Justification);
            });
        }

        await ingestion.IngestAsync(await ParseNessusAsync(Now), NessusRequest(Now));

        await using (var db = OpenContext())
        {
            Assert.All(ids, id => Assert.Equal(FindingStatus.Active,
                db.Vulnerabilities.Single(v => v.Id == id).LifecycleStatus));
            Assert.All(ids, id => Assert.Contains(db.FindingStatusHistories, h =>
                h.VulnerabilityId == id && h.Source == FindingStatusChangeSource.Import &&
                h.FromStatus == FindingStatus.Mitigated && h.ToStatus == FindingStatus.Active));
        }
    }

    private async Task<ImportResult> ParseNessusAsync(DateTime at)
    {
        var importer = await GetService<IImporterRegistry>().ResolveAsync("nessus");
        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(ImporterFixtures.Nessus));
        return await importer.ImportAsync(stream,
            new ImportContext { FileName = "scan", IgnoreNegligible = true, UserId = 1, ImportedAt = at },
            CancellationToken.None);
    }

    private static ImportIngestionRequest NessusRequest(DateTime at) =>
        new() { Importer = "nessus", FileName = "scan.nessus", UserId = 1, ImportedAt = at };

    // --- settings ------------------------------------------------------------------------------------

    [Fact]
    public async Task TestTheMasterSwitchOffDoesNothing()
    {
        Seed(ctx =>
        {
            ctx.Vulnerabilities.Add(NewFinding(1, 200));
            ctx.ScanImports.Add(NewImport("nessus", 1));
            ctx.Settings.Add(NewSetting(StaleFindingCleanupOptions.EnabledKey, "false"));
        });

        var result = await _svc.RunAsync(Now);

        Assert.False(result.Enabled);
        Assert.Empty(result.Findings);
        Assert.Equal(FindingStatus.Active, StatusOf(1));
        await using var db = OpenContext();
        Assert.Empty(db.FindingStatusHistories);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-30")]
    [InlineData("ninety")]
    [InlineData("36501")]
    public async Task TestAnInvalidThresholdFallsBackTo90Days(string days)
    {
        Seed(ctx =>
        {
            ctx.Vulnerabilities.AddRange(NewFinding(1, 91), NewFinding(2, 89));
            ctx.ScanImports.Add(NewImport("nessus", 1));
            ctx.Settings.Add(NewSetting(StaleFindingCleanupOptions.DaysKey, days));
        });

        var result = await _svc.RunAsync(Now);

        Assert.Equal(90, result.Options.StaleDays);
        Assert.Equal(FindingStatus.Mitigated, StatusOf(1));
        Assert.Equal(FindingStatus.Active, StatusOf(2));
    }

    [Fact]
    public async Task TestAConfiguredThresholdIsHonoured()
    {
        Seed(ctx =>
        {
            ctx.Vulnerabilities.AddRange(NewFinding(1, 31), NewFinding(2, 29));
            ctx.ScanImports.Add(NewImport("nessus", 1));
            ctx.Settings.Add(NewSetting(StaleFindingCleanupOptions.DaysKey, "30"));
        });

        var result = await _svc.RunAsync(Now);

        Assert.Equal(30, result.Options.StaleDays);
        Assert.Equal(FindingStatus.Mitigated, StatusOf(1));
        Assert.Equal(FindingStatus.Active, StatusOf(2));
    }

    [Fact]
    public async Task TestTheBatchSizeCapsARunOldestFirstAndTheRestWaitForTheNext()
    {
        Seed(ctx =>
        {
            ctx.Vulnerabilities.AddRange(NewFinding(1, 100), NewFinding(2, 300), NewFinding(3, 200),
                NewFinding(4, 150), NewFinding(5, 120));
            ctx.ScanImports.Add(NewImport("nessus", 1));
            ctx.Settings.Add(NewSetting(StaleFindingCleanupOptions.BatchSizeKey, "2"));
        });

        var first = await _svc.RunAsync(Now);

        Assert.Equal(2, first.Closed);
        Assert.Equal(new[] { 2, 3 }, first.Findings.Select(f => f.Id).ToArray());
        Assert.Equal(3, first.Remaining);

        var second = await _svc.RunAsync(Now);

        Assert.Equal(new[] { 4, 5 }, second.Findings.Select(f => f.Id).ToArray());
        Assert.Equal(1, second.Remaining);
        Assert.Equal(FindingStatus.Active, StatusOf(1));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("many")]
    public async Task TestAnInvalidBatchSizeFallsBackTo500(string batchSize)
    {
        Seed(ctx => ctx.Settings.Add(NewSetting(StaleFindingCleanupOptions.BatchSizeKey, batchSize)));

        var result = await _svc.RunAsync(Now);

        Assert.Equal(StaleFindingCleanupOptions.DefaultBatchSize, result.Options.BatchSize);
    }

    // --- dry run and refusals ------------------------------------------------------------------------

    /// <summary>A restricted caller would see part of the register (or none of it) and report a clean run; it is refused.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TestARestrictedScopeIsRefusedAndNothingIsWritten(bool denyAll)
    {
        SeedUnscoped(ctx =>
        {
            ctx.Vulnerabilities.Add(NewFinding(1, 200));
            ctx.ScanImports.Add(NewImport("nessus", 1));
        });
        if (denyAll) ScopeToNothing(); else ScopeTo(1);

        var ex = await Assert.ThrowsAsync<StaleFindingCleanupScopeException>(() => _svc.RunAsync(Now));

        Assert.Contains("daily StaleFindingCleanup job", ex.Message);
        ScopeToEverything();
        Assert.Equal(FindingStatus.Active, StatusOf(1));
        await using var db = OpenContext();
        Assert.Empty(db.FindingStatusHistories);
    }

    [Fact]
    public async Task TestADryRunListsWhatWouldCloseAndWritesNothing()
    {
        Seed(ctx =>
        {
            ctx.Vulnerabilities.AddRange(NewFinding(1, 120), NewFinding(2, 10));
            ctx.ScanImports.Add(NewImport("nessus", 1));
        });
        var savesBefore = SaveChangesCount;

        var result = await _svc.RunAsync(Now, dryRun: true);

        Assert.True(result.DryRun);
        Assert.Equal(new[] { 1 }, result.Findings.Select(f => f.Id).ToArray());
        Assert.Equal(0, result.Closed);
        Assert.Equal(savesBefore, SaveChangesCount);
        Assert.Equal(FindingStatus.Active, StatusOf(1));
        await using var db = OpenContext();
        Assert.Empty(db.FindingStatusHistories);
    }

    [Fact]
    public async Task TestARefusedTransitionIsCountedAndTheRestOfTheBatchStillCloses()
    {
        Seed(ctx =>
        {
            ctx.Vulnerabilities.AddRange(NewFinding(1, 200), NewFinding(2, 150));
            ctx.ScanImports.Add(NewImport("nessus", 1));
        });
        var lifecycle = Substitute.For<IFindingLifecycleService>();
        lifecycle.TransitionAsync(1, Arg.Any<FindingStatus>(), Arg.Any<int?>(), Arg.Any<FindingStatusChangeSource>(),
                Arg.Any<string?>(), Arg.Any<int?>(), Arg.Any<int?>())
            .ThrowsAsync(new InvalidStateTransitionException("FalsePositive", "Mitigated", "triaged meanwhile"));
        var svc = new StaleFindingCleanupService(GetService<ILogger>(), GetService<IDalService>(), lifecycle,
            GetService<ISettingsService>());

        var result = await svc.RunAsync(Now);

        Assert.Equal(1, result.Failed);
        Assert.Equal(1, result.Closed);
        await lifecycle.Received(1).TransitionAsync(Arg.Is(2), Arg.Is(FindingStatus.Mitigated), Arg.Is<int?>(u => u == null),
            Arg.Is(FindingStatusChangeSource.Job), Arg.Any<string?>(), Arg.Any<int?>(), Arg.Any<int?>());
    }
}
