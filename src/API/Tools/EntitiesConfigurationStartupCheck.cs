using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using ServerServices.Services;
using ILogger = Serilog.ILogger;

namespace API.Tools;

/// <summary>
/// T684 (S82 D3): the API does not start on an entity configuration its loader refuses — a property a token must never
/// write declared <c>tokenWritable</c>, a type it must never create declared <c>tokenCreatable</c> — nor on one it cannot
/// read. Without it the API started and then failed every entity read and write. Hosted services start before the server
/// listens, so this throws first. It only reads the file: no database, so a host without one is not affected.
/// </summary>
public sealed class EntitiesConfigurationStartupCheck(ILogger logger) : IHostedService
{
    /// <summary>The file the loader reads (<see cref="EntitiesService.ConfigurationPath"/>); a test points it elsewhere.</summary>
    public string Path { get; init; } = EntitiesService.ConfigurationPath();

    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            EntitiesService.LoadConfiguration(Path);
        }
        catch (Exception refused)
        {
            var message = $"The API does not start: the entity configuration {Path} is refused. {refused.Message}";
            logger.Fatal("Entity configuration check ; {Message}", message);
            throw new InvalidOperationException(message, refused);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
