using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using ConsoleClient.Commands.Settings;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using ServerServices.Findings;
using ServerServices.Interfaces;
using ServerServices.Security;
using ServerServices.Services;
using Spectre.Console;
using ILogger = Serilog.ILogger;
using Spectre.Console.Cli;

namespace ConsoleClient.Commands;

/// <summary>
/// <c>netrisk-console findings stale-cleanup [--dry-run]</c> (S63, T476): runs the same stale-finding cleanup as the
/// daily job, on demand. <c>--dry-run</c> lists what would close and mutates nothing. It is the console's only holder of
/// an entity-scope grant, created per run in <see cref="ComposeStaleCleanup"/>; see docs/features/stale-finding-cleanup.md.
/// </summary>
public class FindingsCommand(IConfiguration configuration, ILogger logger, INotificationEventPublisher notifications)
    : Command<FindingsSettings>
{
    public override int Execute([NotNull] CommandContext context, [NotNull] FindingsSettings settings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(settings);
        return Run(() => ComposeStaleCleanup(logger, notifications, accessor => new DalService(configuration, accessor)),
            settings, AnsiConsole.Console, DateTime.UtcNow, cancellationToken);
    }

    /// <summary>
    /// The cleanup under this command's own grant. The DAL over <see cref="BackgroundServiceHttpContextAccessor.ForStaleFindingCleanupCommand"/>
    /// is held only by the cleanup, lifecycle and settings services built here, and dropped when the run ends; the
    /// notification publisher keeps the console's shared DenyAll DAL (its tables are unscoped).
    /// </summary>
    public static IStaleFindingCleanupService ComposeStaleCleanup(ILogger logger, INotificationEventPublisher notifications,
        Func<IHttpContextAccessor, IDalService> dalOver)
    {
        var dal = dalOver(BackgroundServiceHttpContextAccessor.ForStaleFindingCleanupCommand());
        return new StaleFindingCleanupService(logger, dal, new FindingLifecycleService(logger, dal, notifications),
            new SettingsService(logger, dal));
    }

    /// <summary>The command's body over an injectable console and clock, so a test can read what it prints.</summary>
    public static int Run(IStaleFindingCleanupService cleanup, FindingsSettings settings, IAnsiConsole console,
        DateTime nowUtc, CancellationToken ct = default) => Run(() => cleanup, settings, console, nowUtc, ct);

    /// <summary>As above, with the service built only once the operation is known to be the cleanup.</summary>
    public static int Run(Func<IStaleFindingCleanupService> cleanup, FindingsSettings settings, IAnsiConsole console,
        DateTime nowUtc, CancellationToken ct = default)
    {
        switch (settings.Operation)
        {
            case "stale-cleanup":
                try
                {
                    Print(console, cleanup().RunAsync(nowUtc, settings.DryRun, ct).GetAwaiter().GetResult());
                    return 0;
                }
                catch (StaleFindingCleanupScopeException ex)
                {
                    // A service composed without the grant (any caller but ComposeStaleCleanup) refuses rather than
                    // report zero candidates as a clean run.
                    console.MarkupLine($"[red]{ex.Message.EscapeMarkup()}[/]");
                    return -1;
                }
            default:
                console.MarkupLine("[red]*** Invalid operation selected ***[/]");
                console.MarkupLine("[white] valid options are: stale-cleanup [/]");
                return -1;
        }
    }

    private static void Print(IAnsiConsole console, StaleFindingCleanupResult result)
    {
        if (!result.Enabled)
        {
            console.MarkupLine($"[yellow]Stale finding cleanup is disabled ({StaleFindingCleanupOptions.EnabledKey}). " +
                               "Nothing was done.[/]");
            return;
        }

        var options = result.Options;
        console.MarkupLine($"Threshold: {options.StaleDays} days (last seen before " +
                           $"{result.Cutoff.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}); recent-scan " +
                           $"safeguard: {(options.RequireRecentScan ? "on" : "off")}; batch size: {options.BatchSize}.");

        if (result.Findings.Count > 0)
        {
            var table = new Table();
            table.AddColumn("Id");
            table.AddColumn("Source");
            table.AddColumn("Last seen");
            table.AddColumn("Title");
            foreach (var finding in result.Findings)
                table.AddRow(finding.Id.ToString(CultureInfo.InvariantCulture), finding.ImportSource.EscapeMarkup(),
                    finding.LastDetection.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    finding.Title.EscapeMarkup());
            console.Write(table);
        }

        foreach (var (source, count) in result.SkippedBySource)
            console.MarkupLine($"[yellow]Skipped {count} finding(s) from {source.EscapeMarkup()}: no successful import " +
                               "from it inside the window (silent-scanner safeguard).[/]");

        if (result.DryRun)
        {
            console.MarkupLine($"[green]Dry run: {result.Findings.Count} finding(s) would close; nothing was changed. " +
                               $"{result.Remaining} more wait for later runs.[/]");
            return;
        }

        console.MarkupLine($"[green]Closed {result.Closed} finding(s); {result.Failed} could not be closed; " +
                           $"{result.SkippedSilentScanner} skipped; {result.Remaining} wait for later runs.[/]");
    }
}
