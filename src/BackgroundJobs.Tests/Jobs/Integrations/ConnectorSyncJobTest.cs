using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using BackgroundJobs.Jobs.Integrations;
using BackgroundJobs.Tests.DI;
using Hangfire;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using ServerServices.Integrations.Connectors;
using Xunit;

namespace BackgroundJobs.Tests.Jobs.Integrations;

/// <summary>
/// T11 (connector spec S4 §4, §6): the generic connector engine's tick runs on the job host — scheduled every 15 minutes,
/// single-flight, resolvable from the job host's real container, and a pass that throws never propagates to Hangfire.
/// </summary>
[TestSubject(typeof(ConnectorSyncJob))]
public class ConnectorSyncJobTest
{
    [Fact]
    public async Task TestTheTickAsksTheEngineWhatIsDueAndReturnsItsCounts()
    {
        var engine = Substitute.For<IConnectorSyncService>();
        engine.RunPendingAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns(new ConnectorSyncTick { Runs = 2 });

        var tick = await new ConnectorSyncJob(TestDoubles.Logger(), TestDoubles.DalService(), engine).RunAsync();

        Assert.Equal(2, tick!.Runs);
        await engine.Received(1).RunPendingAsync(Arg.Is<DateTime>(d => d.Kind == DateTimeKind.Utc), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void TestAFailingPassDoesNotPropagate()
    {
        var engine = Substitute.For<IConnectorSyncService>();
        engine.RunPendingAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("down"));

        new ConnectorSyncJob(TestDoubles.Logger(), TestDoubles.DalService(), engine).Run();
    }

    [Fact]
    public void TestTheJobIsSingleFlightOnTheTenableTick()
    {
        Assert.NotNull(typeof(ConnectorSyncJob).GetCustomAttribute<DisableConcurrentExecutionAttribute>());
        Assert.Equal(TenableSyncJob.Cron, ConnectorSyncJob.Cron);
    }

    [Fact]
    public void TestTheJobIsScheduledAndResolvesWithItsEngineFromTheJobHostContainer()
    {
        using var sp = JobHostContainer.Build(Guid.NewGuid().ToString());

        Assert.Contains(JobHostContainer.Schedule(sp), j => j.Type == typeof(ConnectorSyncJob) && j.Cron == ConnectorSyncJob.Cron);
        using var scope = sp.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<ConnectorSyncJob>());
        Assert.IsType<ConnectorSyncService>(scope.ServiceProvider.GetRequiredService<IConnectorSyncService>());
        Assert.IsType<ConnectorRunExecutor>(scope.ServiceProvider.GetRequiredService<IConnectorRunExecutor>());
        Assert.IsType<SettingsConnectorEngineSwitch>(scope.ServiceProvider.GetRequiredService<IConnectorEngineSwitch>());
    }
}
