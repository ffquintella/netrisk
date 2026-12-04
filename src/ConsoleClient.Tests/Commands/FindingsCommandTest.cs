using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ConsoleClient.Commands;
using ConsoleClient.Commands.Settings;
using DAL.Context;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Serilog;
using ServerServices.Findings;
using ServerServices.Interfaces;
using ServerServices.Security;
using ServerServices.Services;
using Spectre.Console;
using Xunit;

namespace ConsoleClient.Tests.Commands;

/// <summary>
/// S63 (T476, T477): <c>netrisk-console findings stale-cleanup [--dry-run]</c> runs the job's service on demand,
/// forwards <c>--dry-run</c> so nothing is written, and prints what closed or would close.
/// </summary>
[TestSubject(typeof(FindingsCommand))]
public class FindingsCommandTest
{
    private static readonly DateTime Now = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    private readonly IStaleFindingCleanupService _cleanup = Substitute.For<IStaleFindingCleanupService>();
    private readonly StringWriter _out = new();
    private readonly IAnsiConsole _console;

    public FindingsCommandTest()
    {
        _console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No, ColorSystem = ColorSystemSupport.NoColors, Interactive = InteractionSupport.No,
            Out = new AnsiConsoleOutput(_out)
        });
        _console.Profile.Width = 400;
    }

    private static StaleFindingCleanupResult Result(bool dryRun, int closed) => new()
    {
        Options = StaleFindingCleanupOptions.Default,
        Enabled = true,
        DryRun = dryRun,
        Cutoff = Now.AddDays(-90),
        Findings = [new StaleFindingCandidate(42, "OpenSSL [Heartbleed]", "nessus", Now.AddDays(-120))],
        Closed = closed,
        SkippedBySource = new Dictionary<string, int> { ["trivy"] = 5 },
        Remaining = 9
    };

    [Fact]
    public void TestDryRunIsForwardedAndListsWhatWouldClose()
    {
        _cleanup.RunAsync(Now, true, Arg.Any<CancellationToken>()).Returns(Result(dryRun: true, closed: 0));

        var exit = FindingsCommand.Run(_cleanup, new FindingsSettings { Operation = "stale-cleanup", DryRun = true },
            _console, Now);

        Assert.Equal(0, exit);
        _cleanup.Received(1).RunAsync(Now, true, Arg.Any<CancellationToken>());
        _cleanup.DidNotReceive().RunAsync(Arg.Any<DateTime>(), false, Arg.Any<CancellationToken>());
        var output = _out.ToString();
        Assert.Contains("42", output);
        // Scanner text is escaped, not interpreted as markup.
        Assert.Contains("OpenSSL [Heartbleed]", output);
        Assert.Contains("would close; nothing was changed", output);
        Assert.Contains("Skipped 5 finding(s) from trivy", output);
    }

    [Fact]
    public void TestWithoutDryRunTheCommandClosesAndReportsTheCounts()
    {
        _cleanup.RunAsync(Now, false, Arg.Any<CancellationToken>()).Returns(Result(dryRun: false, closed: 1));

        var exit = FindingsCommand.Run(_cleanup, new FindingsSettings { Operation = "stale-cleanup" }, _console, Now);

        Assert.Equal(0, exit);
        _cleanup.Received(1).RunAsync(Now, false, Arg.Any<CancellationToken>());
        Assert.Contains("Closed 1 finding(s)", _out.ToString());
        Assert.Contains("9 wait for later runs", _out.ToString());
    }

    [Fact]
    public void TestADisabledCleanupSaysSo()
    {
        _cleanup.RunAsync(Now, false, Arg.Any<CancellationToken>())
            .Returns(new StaleFindingCleanupResult { Options = StaleFindingCleanupOptions.Default, Enabled = false });

        var exit = FindingsCommand.Run(_cleanup, new FindingsSettings { Operation = "stale-cleanup" }, _console, Now);

        Assert.Equal(0, exit);
        Assert.Contains("disabled", _out.ToString());
    }

    [Fact]
    public void TestAnUnknownOperationNeverReachesTheService()
    {
        var exit = FindingsCommand.Run(_cleanup, new FindingsSettings { Operation = "purge" }, _console, Now);

        Assert.Equal(-1, exit);
        Assert.Empty(_cleanup.ReceivedCalls());
    }

    [Fact]
    public void TestDryRunDefaultsToOff() => Assert.False(new FindingsSettings().DryRun);

    /// <summary>A refusal from the service is printed and exits non-zero, rather than escaping as a crash.</summary>
    [Fact]
    public void TestARefusalIsPrintedAndExitsNonZero()
    {
        _cleanup.RunAsync(Now, false, Arg.Any<CancellationToken>())
            .Returns(Task.FromException<StaleFindingCleanupResult>(new StaleFindingCleanupScopeException()));

        var exit = FindingsCommand.Run(_cleanup, new FindingsSettings { Operation = "stale-cleanup" }, _console, Now);

        Assert.Equal(-1, exit);
        Assert.Contains("needs an unrestricted entity scope", _out.ToString());
    }

    // --- the console's real accessor and DAL, over an in-memory store ----------------------------------------------

    private static readonly IConfiguration Configuration = new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:ConnectionString"] = "server=localhost;database=netrisk_tests"
        })
        .Build();

    private readonly string _database = Guid.NewGuid().ToString();
    private readonly INotificationEventPublisher _notifications = Substitute.For<INotificationEventPublisher>();
    private readonly ILogger _logger = new LoggerConfiguration().CreateLogger();

    private InMemoryConsoleDalService DalOver(IHttpContextAccessor accessor) => new(Configuration, accessor, _database);

    /// <summary>One finding last seen 200 days ago and a successful import of its scanner yesterday.</summary>
    private void SeedStaleFinding()
    {
        using var db = DalOver(new BackgroundServiceHttpContextAccessor()).GetContext(bypassEntityScope: true);
        db.Vulnerabilities.Add(new Vulnerability
        {
            Id = 1, Title = "stale", Status = 1, DetectionCount = 1, ImportSource = "nessus",
            FirstDetection = Now.AddDays(-200), LastDetection = Now.AddDays(-200), LifecycleStatus = FindingStatus.Active
        });
        db.ScanImports.Add(new ScanImport
        {
            Importer = "nessus", StartedAt = Now.AddDays(-1), Status = (int)ScanImportStatus.Succeeded
        });
        db.SaveChanges();
    }

    private AuditableContext Unscoped() =>
        DalOver(new BackgroundServiceHttpContextAccessor()).GetContext(bypassEntityScope: true);

    private int RunTheCommand(bool dryRun) =>
        FindingsCommand.Run(() => FindingsCommand.ComposeStaleCleanup(_logger, _notifications, DalOver),
            new FindingsSettings { Operation = "stale-cleanup", DryRun = dryRun }, _console, Now);

    /// <summary>T476: under its own grant the command sees the candidate; a dry run lists it and writes nothing.</summary>
    [Fact]
    public void TestTheCommandsGrantSeesTheCandidateAndADryRunWritesNothing()
    {
        SeedStaleFinding();

        Assert.Equal(0, RunTheCommand(dryRun: true));

        Assert.Contains("Dry run: 1 finding(s) would close", _out.ToString());
        using var db = Unscoped();
        Assert.Equal(FindingStatus.Active, db.Vulnerabilities.Single().LifecycleStatus);
        Assert.Empty(db.FindingStatusHistories);
        Assert.Empty(_notifications.ReceivedCalls());
    }

    /// <summary>T476: a real run closes it through the lifecycle, with a <c>Job</c> history row and the notification.</summary>
    [Fact]
    public void TestTheCommandsGrantClosesTheCandidateWithAJobHistoryRow()
    {
        SeedStaleFinding();

        Assert.Equal(0, RunTheCommand(dryRun: false));

        Assert.Contains("Closed 1 finding(s)", _out.ToString());
        using var db = Unscoped();
        Assert.Equal(FindingStatus.Mitigated, db.Vulnerabilities.Single().LifecycleStatus);
        var history = Assert.Single(db.FindingStatusHistories);
        Assert.Equal(FindingStatusChangeSource.Job, history.Source);
        Assert.Equal(FindingStatus.Active, history.FromStatus);
        Assert.Equal(FindingStatus.Mitigated, history.ToStatus);
        _notifications.Received(1).FindingStatusChangedAsync(Arg.Is<Vulnerability>(v => v.Id == 1),
            Arg.Is<FindingStatus?>(FindingStatus.Active), Arg.Is(FindingStatus.Mitigated),
            Arg.Is(FindingStatusChangeSource.Job), Arg.Any<string?>());
    }

    /// <summary>
    /// Any other caller keeps the console's shared principal: a cleanup composed over it reads DenyAll and refuses
    /// instead of reporting zero candidates as a clean run.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TestACleanupOverTheConsolesSharedPrincipalStillRefuses(bool dryRun)
    {
        SeedStaleFinding();
        var dal = DalOver(new BackgroundServiceHttpContextAccessor());
        var lifecycle = Substitute.For<IFindingLifecycleService>();
        var service = new StaleFindingCleanupService(_logger, dal, lifecycle, Substitute.For<ISettingsService>());

        var exit = FindingsCommand.Run(service, new FindingsSettings { Operation = "stale-cleanup", DryRun = dryRun },
            _console, Now);

        Assert.Equal(-1, exit);
        Assert.Contains("needs an unrestricted entity scope", _out.ToString());
        Assert.Empty(lifecycle.ReceivedCalls());
        using var db = Unscoped();
        Assert.Equal(FindingStatus.Active, db.Vulnerabilities.Single().LifecycleStatus);
    }

    /// <summary>
    /// Every other command is built from the console's shared identity, which stays DenyAll: registered as the plain
    /// background accessor type, never a factory or an instance, and unchanged after the cleanup command has run.
    /// </summary>
    [Fact]
    public void TestEveryOtherCommandKeepsTheConsolesDenyAllIdentity()
    {
        var services = new ServiceCollection();
        services.AddSingleton(Configuration);
        global::ConsoleClient.Program.AddConsoleIdentity(services);
        using var sp = services.BuildServiceProvider();

        Assert.All(services.Where(d => d.ServiceType == typeof(IHttpContextAccessor)), d =>
        {
            Assert.Equal(typeof(BackgroundServiceHttpContextAccessor), d.ImplementationType);
            Assert.Null(d.ImplementationFactory);
            Assert.Null(d.ImplementationInstance);
        });
        Assert.Same(EntityScope.DenyAll, sp.GetRequiredService<IDalService>().GetCurrentEntityScope());

        SeedStaleFinding();
        Assert.Equal(0, RunTheCommand(dryRun: false));

        Assert.Same(EntityScope.DenyAll, sp.GetRequiredService<IDalService>().GetCurrentEntityScope());
        Assert.DoesNotContain(sp.GetRequiredService<IHttpContextAccessor>().HttpContext!.User.Claims,
            c => c.Type == BackgroundServiceHttpContextAccessor.ScopeClaimType);
    }

    /// <summary>The real <see cref="DalService"/> with only its provider swapped, so scope comes from the real accessor.</summary>
    private sealed class InMemoryConsoleDalService(
        IConfiguration configuration,
        IHttpContextAccessor accessor,
        string databaseName) : DalService(configuration, accessor)
    {
        protected override DbContextOptionsBuilder<NRDbContext> GetDbContextOptionsBuilder() =>
            new DbContextOptionsBuilder<NRDbContext>().UseInMemoryDatabase(databaseName);
    }
}
