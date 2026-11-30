using System;
using System.Threading;
using System.Threading.Tasks;
using API.Tools;
using JetBrains.Annotations;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Serilog;
using ServerServices.Interfaces;
using Xunit;

namespace API.Tests.APITests;

/// <summary>T402 (S57 Q1): the API's hosted provisioning check never takes the host down and retries a failure sooner.</summary>
[TestSubject(typeof(PluginSyncCredentialHostedService))]
public class PluginSyncCredentialHostedServiceTest
{
    private static readonly ILogger Logger = new LoggerConfiguration().CreateLogger();

    [Fact]
    public async Task ACheckThatSucceedsRunsAgainInSixHours()
    {
        var credential = Substitute.For<IPluginSyncCredentialService>();
        credential.CheckAsync(Arg.Any<CancellationToken>())
            .Returns(new PluginSyncProvisioningResult(PluginSyncProvisioningOutcome.Unchanged));

        var delay = await new PluginSyncCredentialHostedService(Logger, credential).RunOnceAsync(CancellationToken.None);

        Assert.Equal(TimeSpan.FromHours(6), delay);
    }

    /// <summary>A database that is down or not yet upgraded at start-up must not wait six hours for the next try.</summary>
    [Fact]
    public async Task ACheckThatThrowsIsLoggedAndRetriedInFifteenMinutes()
    {
        var credential = Substitute.For<IPluginSyncCredentialService>();
        credential.CheckAsync(Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("db down"));

        var delay = await new PluginSyncCredentialHostedService(Logger, credential).RunOnceAsync(CancellationToken.None);

        Assert.Equal(TimeSpan.FromMinutes(15), delay);
    }

    /// <summary>The first check runs as the host starts, without holding start-up.</summary>
    [Fact]
    public async Task TheFirstCheckRunsAtStartUpWithoutBlockingIt()
    {
        var started = new TaskCompletionSource();
        var credential = Substitute.For<IPluginSyncCredentialService>();
        credential.CheckAsync(Arg.Any<CancellationToken>()).Returns(async call =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, call.Arg<CancellationToken>());
            return new PluginSyncProvisioningResult(PluginSyncProvisioningOutcome.Unchanged);
        });
        var service = new PluginSyncCredentialHostedService(Logger, credential);

        var start = service.StartAsync(CancellationToken.None);
        Assert.True(start.IsCompleted);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await service.StopAsync(CancellationToken.None);
    }
}
