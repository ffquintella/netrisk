using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ServerServices.Auth;
using ServerServices.Security;
using ILogger = Serilog.ILogger;

namespace API.Tools;

/// <summary>
/// T442: the API does not start on an inconsistent security-key policy (an allow-list without direct attestation, or
/// without a metadata blob that loads and verifies). Hosted services start before the server listens, so this throws first.
/// </summary>
public sealed class SecurityKeyStartupCheck(IConfiguration configuration, ISecurityKeyMetadataService metadata,
    ILogger logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        ServerServices.Security.SecurityKeyStartupCheck.EnsureValid(SecurityKeyPolicy.From(configuration), metadata, logger);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Ends expired enrolment tickets once a minute and deletes the pending keys they leave (S60 T434).</summary>
public sealed class EnrolmentTicketJanitor(IServiceScopeFactory scopes, ILogger logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<IEnrolmentTicketService>().PruneAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.Error(ex, "Pruning expired enrolment tickets failed; retrying in {Interval}", Interval);
            }

            try
            {
                await Task.Delay(Interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
