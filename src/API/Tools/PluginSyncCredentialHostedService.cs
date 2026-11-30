using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using ServerServices.Interfaces;
using ServerServices.Security.MasterKey;
using ILogger = Serilog.ILogger;

namespace API.Tools;

/// <summary>
/// S57 (T405 carried): the API's start-up resolve of the master key. In managed mode a missing key file is reported as the
/// host starts, by the provider's one Error naming the file, and the host keeps starting. Outside managed mode it does
/// nothing, so the key is resolved at first use exactly as before. Registered before the provisioner.
/// </summary>
public sealed class MasterKeyStartupCheck(MasterKeyStatus status) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        status.CheckAtStartUp();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>
/// Runs the plugin-sync credential check (T402, S57 Q1) at start-up and every 6 hours, never blocking start-up and never
/// taking the host down. A check that throws is retried after 15 minutes rather than 6 hours, so an API that starts
/// before its database is reachable or upgraded still provisions soon after.
/// </summary>
public sealed class PluginSyncCredentialHostedService(ILogger logger, IPluginSyncCredentialService credential)
    : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(6);
    public static readonly TimeSpan RetryAfterFailure = TimeSpan.FromMinutes(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = await RunOnceAsync(stoppingToken);

            try
            {
                await Task.Delay(delay, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <returns>How long to wait before the next check.</returns>
    public async Task<TimeSpan> RunOnceAsync(CancellationToken ct)
    {
        try
        {
            await credential.CheckAsync(ct);
            return Interval;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Interval;
        }
        catch (Exception ex)
        {
            logger.Error("The plugin-sync credential check failed ({Type}: {Message}); retrying in {Minutes} minutes",
                ex.GetType().Name, ex.Message, RetryAfterFailure.TotalMinutes);
            return RetryAfterFailure;
        }
    }
}
