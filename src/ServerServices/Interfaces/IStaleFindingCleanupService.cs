using ServerServices.Findings;

namespace ServerServices.Interfaces;

/// <summary>
/// Closes findings no scan has reported for longer than the configured threshold (S63, M73, T473–T474).
///
/// The time-based backstop for what the per-import auto-close cannot see: a retired scanner, a host that left the scan
/// scope, a partial importer. Every closure goes through <see cref="IFindingLifecycleService.TransitionAsync"/> with
/// source <c>Job</c>, so it is audited, notified and bound by the status machine like any other transition.
/// </summary>
public interface IStaleFindingCleanupService
{
    /// <summary>
    /// One cleanup pass, as of <paramref name="nowUtc"/>. With <paramref name="dryRun"/> it selects exactly what a real
    /// pass would close and writes nothing. Settings are read on every call, so a change takes effect on the next run.
    /// </summary>
    Task<StaleFindingCleanupResult> RunAsync(DateTime nowUtc, bool dryRun = false, CancellationToken ct = default);
}
