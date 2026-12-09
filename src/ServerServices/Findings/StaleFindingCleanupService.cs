using System.Globalization;
using System.Linq.Expressions;
using DAL.Entities;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Model.Exceptions;
using ServerServices.Interfaces;
using ServerServices.Services;
using ILogger = Serilog.ILogger;

namespace ServerServices.Findings;

/// <summary>
/// The stale-finding cleanup (S63, docs/features/stale-finding-cleanup.md; M73, T473–T474): closes open, scanner-sourced
/// findings last seen strictly before <c>now − StaleDays</c>, skipping sources that went quiet recently (a successful
/// import in the last six months, none since the cutoff, and no finding of the source seen since the cutoff: the
/// silent-scanner safeguard) and capping each run at the batch size, oldest first. A source with no successful import
/// for six months is treated as retired and not skipped.
/// </summary>
public class StaleFindingCleanupService(
    ILogger logger,
    IDalService dalService,
    IFindingLifecycleService lifecycle,
    ISettingsService settings)
    : ServiceBase(logger, dalService), IStaleFindingCleanupService
{
    public async Task<StaleFindingCleanupResult> RunAsync(DateTime nowUtc, bool dryRun = false,
        CancellationToken ct = default)
    {
        // Checked before anything is read: under a restricted scope the pass would see none or part of the findings and
        // of the scan imports the safeguard judges by, and report that as a clean run (the console reads DenyAll).
        if (!DalService.GetCurrentEntityScope().IsUnrestricted)
        {
            Logger.Warning("Stale finding cleanup refused: the caller's entity scope is restricted");
            throw new StaleFindingCleanupScopeException();
        }

        var options = await StaleFindingCleanupOptions.ReadAsync(settings, Logger);

        if (!options.Enabled)
        {
            Logger.Information("Stale finding cleanup is disabled ({Key}); nothing was done",
                StaleFindingCleanupOptions.EnabledKey);
            return new StaleFindingCleanupResult { Options = options, DryRun = dryRun, Enabled = false };
        }

        var cutoff = nowUtc.AddDays(-options.StaleDays);
        var candidate = IsCandidate(cutoff);

        // A source with no successful import since this instant is retired, not broken (see AbandonedAfterMonths).
        var abandonedCutoff = nowUtc.AddMonths(-StaleFindingCleanupOptions.AbandonedAfterMonths);

        List<SourceCount> bySource;
        HashSet<string> recentlyScanned;
        HashSet<string> importedWithinSixMonths;

        await using (var db = DalService.GetContext())
        {
            bySource = await db.Vulnerabilities.AsNoTracking()
                .Where(candidate)
                .GroupBy(v => v.ImportSource!)
                .Select(g => new SourceCount(g.Key, g.Count()))
                .ToListAsync(ct);

            // Only a successful import counts: a failed or cancelled run is what an expired credential produces, and
            // it is no evidence that the scanner still sees the hosts.
            var succeeded = (int)ScanImportStatus.Succeeded;
            var lastImports = await db.ScanImports.AsNoTracking()
                .Where(i => i.Status == succeeded && i.StartedAt > abandonedCutoff)
                .GroupBy(i => i.Importer)
                .Select(g => new { Importer = g.Key, Last = g.Max(i => i.StartedAt) })
                .ToListAsync(ct);

            // Case-insensitive, as the server's collation compares import_source with importer everywhere else.
            recentlyScanned = new HashSet<string>(lastImports.Where(i => i.Last > cutoff).Select(i => i.Importer),
                StringComparer.OrdinalIgnoreCase);

            // The desktop's importers write through the REST API and leave no ScanImport row, but they do move
            // LastDetection. A finding of the same source seen inside the window, in any state, shows the scanner is
            // alive; without this a source that imports from the desktop would always look silent.
            var seenRecently = await db.Vulnerabilities.AsNoTracking()
                .Where(v => v.LastDetection >= cutoff && v.ImportSource != null)
                .Select(v => v.ImportSource!)
                .Distinct()
                .ToListAsync(ct);
            recentlyScanned.UnionWith(seenRecently);
            importedWithinSixMonths = new HashSet<string>(lastImports.Select(i => i.Importer),
                StringComparer.OrdinalIgnoreCase);
        }

        var skipped = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var eligibleSources = new List<string>();
        var eligibleTotal = 0;

        foreach (var group in bySource)
        {
            // Protected only while the source went quiet recently: imported inside the last six months, but not inside
            // the stale window. A source silent for the whole six months is treated as retired, so its findings close.
            if (options.RequireRecentScan && !recentlyScanned.Contains(group.Source)
                                          && importedWithinSixMonths.Contains(group.Source))
            {
                skipped[group.Source] = skipped.GetValueOrDefault(group.Source) + group.Count;
                Logger.Warning(
                    "Stale finding cleanup skipped {Count} finding(s) from {Source}: no successful import from it since " +
                    "{Cutoff:yyyy-MM-dd}, so the scanner may have stopped rather than the findings been fixed " +
                    "(they become eligible once it has had none since {Abandoned:yyyy-MM-dd})",
                    group.Count, group.Source, cutoff, abandonedCutoff);
                continue;
            }

            eligibleSources.Add(group.Source);
            eligibleTotal += group.Count;
        }

        var batch = new List<StaleFindingCandidate>();

        if (eligibleSources.Count > 0)
        {
            await using var db = DalService.GetContext();

            batch = await db.Vulnerabilities.AsNoTracking()
                .Where(candidate)
                .Where(v => eligibleSources.Contains(v.ImportSource!))
                // Oldest first, so a backlog larger than one batch drains in the order the findings went quiet.
                .OrderBy(v => v.LastDetection)
                .ThenBy(v => v.Id)
                .Take(options.BatchSize)
                .Select(v => new StaleFindingCandidate(v.Id, v.Title, v.ImportSource!, v.LastDetection))
                .ToListAsync(ct);
        }

        var result = new StaleFindingCleanupResult
        {
            Options = options,
            Enabled = true,
            DryRun = dryRun,
            Cutoff = cutoff,
            Findings = batch,
            SkippedBySource = skipped,
            Remaining = eligibleTotal - batch.Count
        };

        if (dryRun)
        {
            Logger.Information(
                "Stale finding cleanup dry run: {Count} finding(s) would close, {Skipped} skipped (silent scanner), " +
                "{Remaining} remaining for later runs", batch.Count, result.SkippedSilentScanner, result.Remaining);
            return result;
        }

        foreach (var finding in batch)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                await lifecycle.TransitionAsync(finding.Id, FindingStatus.Mitigated, userId: null,
                    FindingStatusChangeSource.Job, Justification(finding.LastDetection, options.StaleDays));
                result.Closed++;
            }
            catch (Exception ex) when (ex is InvalidStateTransitionException or DataNotFoundException
                                           or InvalidParameterException)
            {
                // The finding changed between the selection and its turn (triaged, deleted) and the status machine
                // refused it, which is the correct outcome; the rest of the batch still runs.
                result.Failed++;
                Logger.Warning("Stale finding cleanup could not close finding {Id}: {Message}", finding.Id, ex.Message);
            }
        }

        Logger.Information(
            "Stale finding cleanup: closed={Closed} failed={Failed} skipped_silent_scanner={Skipped} remaining={Remaining} " +
            "(threshold {Days} days, cutoff {Cutoff:yyyy-MM-dd})",
            result.Closed, result.Failed, result.SkippedSilentScanner, result.Remaining, options.StaleDays, cutoff);

        return result;
    }

    /// <summary>The fixed sentence every closure records: the last-seen date and the threshold that closed it.</summary>
    public static string Justification(DateTime lastDetection, int staleDays) =>
        string.Format(CultureInfo.InvariantCulture,
            "Closed automatically: not reported by any scan since {0:yyyy-MM-dd}, more than {1} days ago. " +
            "A later scan that reports it again reopens it.", lastDetection, staleDays);

    /// <summary>
    /// The source the desktop client stamps on a finding raised from an assessment answer. A person wrote it, no scan
    /// will ever report it, so rule 3 treats it as manual: without this, turning the safeguard off would close it.
    /// </summary>
    public const string AssessmentSource = "assessment";

    /// <summary>S63 "Definition of not seen", rules 1–3, as one translatable predicate.</summary>
    private static Expression<Func<Vulnerability, bool>> IsCandidate(DateTime cutoff) =>
        v => (v.LifecycleStatus == FindingStatus.Active || v.LifecycleStatus == FindingStatus.Verified)
             && v.LastDetection < cutoff
             && v.ImportSource != null
             && v.ImportSource.Trim() != ""
             && v.ImportSource != AssessmentSource;

    private sealed record SourceCount(string Source, int Count);
}

/// <summary>
/// Thrown when a caller without an unrestricted entity scope runs the cleanup, such as a service resolved from the
/// console's shared container (<c>DenyAll</c>). The daily job and <c>findings stale-cleanup</c> hold the scope it needs.
/// </summary>
public sealed class StaleFindingCleanupScopeException() : InvalidOperationException(
    "The stale finding cleanup needs an unrestricted entity scope, and this caller's scope is restricted: it would see " +
    "none or only part of the findings and report a clean run. It runs in the daily StaleFindingCleanup job and in " +
    "'netrisk-console findings stale-cleanup', which hold that scope.");

/// <summary>A finding a cleanup pass selected: closed by it, or in a dry run, that it would close.</summary>
public sealed record StaleFindingCandidate(int Id, string Title, string ImportSource, DateTime LastDetection);

/// <summary>What one cleanup pass did, for the job's log line and the console's report.</summary>
public sealed class StaleFindingCleanupResult
{
    public required StaleFindingCleanupOptions Options { get; init; }

    /// <summary>False when <c>stale_finding_cleanup_enabled</c> is off; nothing else is set then.</summary>
    public bool Enabled { get; init; }

    public bool DryRun { get; init; }

    /// <summary>Findings last seen strictly before this instant were candidates.</summary>
    public DateTime Cutoff { get; init; }

    /// <summary>The batch, oldest first: closed, or in a dry run, that would close.</summary>
    public IReadOnlyList<StaleFindingCandidate> Findings { get; init; } = [];

    /// <summary>Findings actually moved to Mitigated. Always zero in a dry run.</summary>
    public int Closed { get; set; }

    /// <summary>Selected findings the status machine refused because they changed meanwhile.</summary>
    public int Failed { get; set; }

    /// <summary>Candidates skipped by the silent-scanner safeguard, per import source.</summary>
    public IReadOnlyDictionary<string, int> SkippedBySource { get; init; } = new Dictionary<string, int>();

    public int SkippedSilentScanner => SkippedBySource.Values.Sum();

    /// <summary>Eligible candidates beyond the batch size, left for the next run.</summary>
    public int Remaining { get; init; }
}
