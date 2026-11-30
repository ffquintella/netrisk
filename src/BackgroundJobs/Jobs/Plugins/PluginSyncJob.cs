using System;
using System.Threading;
using System.Threading.Tasks;
using BackgroundJobs.PluginSync;
using Hangfire;
using Microsoft.Extensions.DependencyInjection;
using Model.Plugins;
using Serilog;
using ServerServices.Plugins;

namespace BackgroundJobs.Jobs.Plugins;

/// <summary>
/// One plugin sync pass from the API (T400, S57 Q3), every <c>PluginSync:IntervalMinutes</c>. Single-flight twice over:
/// Hangfire's <c>DisableConcurrentExecution</c>, and the singleton receiver state's lock, which also serialises it with
/// the start-up pass. Each pass gets its own scope, so the credential is read fresh and never cached across passes.
/// </summary>
[DisableConcurrentExecution(timeoutInSeconds: 600)]
public class PluginSyncJob(ILogger logger, PluginSyncSettings settings, IServiceScopeFactory scopes) : IJob
{
    public const string JobId = "PluginSync";

    public void Run() => RunAsync().GetAwaiter().GetResult();

    /// <returns>The pass's status, or null when sync is off or the pass failed outside the receiver.</returns>
    public async Task<PluginSyncStatus?> RunAsync(CancellationToken ct = default)
    {
        if (!settings.Enabled) return null;

        try
        {
            using var scope = scopes.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<PluginSyncReceiver>().SyncAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex)
        {
            logger.Error("The plugin sync job failed before the receiver ran ({Type}: {Message}); keeping the plugins " +
                         "on disk", ex.GetType().Name, ex.Message);
            return null;
        }
    }
}
