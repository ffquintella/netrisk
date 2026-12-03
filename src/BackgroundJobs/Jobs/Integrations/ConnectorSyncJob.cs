using System;
using System.Threading.Tasks;
using Hangfire;
using Serilog;
using ServerServices.Integrations.Connectors;
using ServerServices.Services;

namespace BackgroundJobs.Jobs.Integrations;

/// <summary>
/// The generic connector engine's tick (connector spec S4 §4, §6; T11), every 15 minutes: reaps stale rows, claims the manual
/// requests the API queued, then runs the connections due on their anchored cadence — only for a kind whose engine switch is
/// <c>plugin</c>, so beside <see cref="TenableSyncJob"/> exactly one engine claims a queue. A run is long only while its kind
/// is switched to the plugin, when the built-in pass has nothing to do, so the two never need a third long-running worker.
/// </summary>
[DisableConcurrentExecution(timeoutInSeconds: 60)]
public class ConnectorSyncJob(ILogger logger, DalService dalService, IConnectorSyncService engine)
    : BaseJob(logger, dalService), IJob
{
    public const string JobId = "ConnectorSync";

    public const string Cron = "*/15 * * * *";

    public void Run() => RunAsync().GetAwaiter().GetResult();

    /// <summary>Never propagates: each run settles its own sync-log row, and Hangfire must not retry a pass at once.</summary>
    public async Task<ConnectorSyncTick?> RunAsync()
    {
        try
        {
            var tick = await engine.RunPendingAsync(DateTime.UtcNow);
            if (tick.Runs + tick.Failed + tick.Deferred + tick.Skipped + tick.Expired + tick.Reaped > 0)
                Log.Information(
                    "Connector sync: {Runs} run(s), {Failed} failed, {Deferred} deferred, {Skipped} skipped, {Expired} expired, "
                    + "{Reaped} reaped", tick.Runs, tick.Failed, tick.Deferred, tick.Skipped, tick.Expired, tick.Reaped);
            return tick;
        }
        catch (Exception ex)
        {
            Log.Error("The connector synchronization pass failed ({Type})", ex.GetType().Name);
            return null;
        }
    }
}
