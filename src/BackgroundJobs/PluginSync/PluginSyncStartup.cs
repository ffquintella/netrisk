using System;
using System.Threading;
using System.Threading.Tasks;
using Serilog;

namespace BackgroundJobs.PluginSync;

/// <summary>
/// The start-up sync pass (T400, S57 Q3): before Hangfire starts and before any job loads a plugin, bounded by a
/// ceiling so it never holds start-up. On timeout the pass is cancelled and the host starts with what is on disk; the
/// recurring job retries.
/// </summary>
public static class PluginSyncStartup
{
    public static readonly TimeSpan Ceiling = TimeSpan.FromSeconds(60);

    /// <returns>True when the pass finished within <paramref name="ceiling"/>.</returns>
    public static bool RunBounded(Func<CancellationToken, Task> pass, TimeSpan ceiling, ILogger logger)
    {
        var cts = new CancellationTokenSource();
        var task = Task.Run(() => pass(cts.Token));

        bool finished;
        try
        {
            finished = task.Wait(ceiling);
        }
        catch (AggregateException ex)
        {
            logger.Warning("The start-up plugin sync failed ({Message}); starting with the plugins on disk",
                ex.InnerException?.Message ?? ex.Message);
            cts.Dispose();
            return true;
        }

        if (finished)
        {
            cts.Dispose();
            return true;
        }

        cts.Cancel();
        // Disposed only once the pass has observed the cancellation, so its scope is never pulled from under it.
        _ = task.ContinueWith(t =>
        {
            _ = t.Exception;
            cts.Dispose();
        }, TaskScheduler.Default);
        logger.Warning("The start-up plugin sync did not finish within {Seconds} seconds; starting with the plugins on " +
                       "disk, and the recurring job retries", ceiling.TotalSeconds);
        return false;
    }
}
