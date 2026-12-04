using System;
using System.Threading.Tasks;
using Serilog;
using ServerServices.Interfaces;
using ServerServices.Services;

namespace BackgroundJobs.Jobs.Findings;

/// <summary>
/// The daily stale-finding cleanup (S63, M73, T475). A thin wrapper: the rules live in
/// <see cref="IStaleFindingCleanupService"/>, and this job only runs it and logs closed / skipped_silent_scanner /
/// remaining. At 06:30: after the finding-level acceptance expiry (06:00), before the SLA digest (07:00), so a finding
/// closed this morning is not in this morning's digest. It never propagates an exception: Hangfire would retry at once.
/// </summary>
public class StaleFindingCleanupJob(
    ILogger logger,
    DalService dalService,
    IStaleFindingCleanupService cleanup)
    : BaseJob(logger, dalService), IJob
{
    public const string JobId = "StaleFindingCleanup";

    /// <summary>After the acceptance expiry pass (06:00), before the SLA digest (07:00).</summary>
    public const string Cron = "30 6 * * *";

    public void Run()
    {
        RunAsync().GetAwaiter().GetResult();
    }

    private async Task RunAsync()
    {
        try
        {
            var result = await cleanup.RunAsync(DateTime.UtcNow);

            if (!result.Enabled)
            {
                Log.Information("Stale finding cleanup is disabled; nothing was closed");
                return;
            }

            Log.Information(
                "Stale finding cleanup: closed={Closed} skipped_silent_scanner={Skipped} remaining={Remaining} " +
                "failed={Failed}", result.Closed, result.SkippedSilentScanner, result.Remaining, result.Failed);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "The stale finding cleanup pass failed");
        }
    }
}
