using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackgroundJobs.Jobs.Plugins;
using BackgroundJobs.PluginSync;
using BackgroundJobs.Tests.DI;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Model.Plugins;
using NSubstitute;
using Serilog;
using ServerServices.Interfaces;
using ServerServices.Plugins;
using ServerServices.Services;
using Xunit;

namespace BackgroundJobs.Tests.PluginSync;

/// <summary>
/// T400 (S57 Q3, Q5): the job host's plugin sync as production composes it, on the job host's own container. The local
/// <c>Plugins</c> folder keeps serving exactly as before when sync is off or the API is older.
/// </summary>
[TestSubject(typeof(PluginSyncJob))]
public class PluginSyncJobHostTest : IDisposable
{
    private const string ApiUrl = "https://netrisk-api.test:5443";

    private readonly string _root = Directory.CreateTempSubdirectory("nr-jobs-plugins-").FullName;
    private readonly List<ServiceProvider> _providers = [];

    public void Dispose()
    {
        foreach (var provider in _providers) provider.Dispose();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }

        GC.SuppressFinalize(this);
    }

    private ServiceProvider Host(bool syncOn, string interval = "5")
    {
        var settings = syncOn
            ? new Dictionary<string, string?>
            {
                [PluginSyncSettings.ApiUrlKey] = ApiUrl, [PluginSyncSettings.IntervalKey] = interval
            }
            : null;
        var sp = JobHostContainer.Build(Guid.NewGuid().ToString(), settings, _root);
        _providers.Add(sp);
        return sp;
    }

    /// <summary>A locally provisioned plugin directory: no sync marker, as an operator copies one today.</summary>
    private string LocalPlugin()
    {
        var directory = Directory.CreateDirectory(Path.Combine(_root, "LocalVaultPlugin")).FullName;
        File.WriteAllText(Path.Combine(directory, "LocalVaultPlugin.dll"), "not really an assembly");
        return directory;
    }

    private string[] Snapshot() => Directory.GetFileSystemEntries(_root, "*", SearchOption.AllDirectories)
        .Select(p => Path.GetRelativePath(_root, p)).OrderBy(p => p, StringComparer.Ordinal).ToArray();

    /// <summary>Stores a credential the substituted protector decrypts, as the API would have provisioned it.</summary>
    private static void Provision(IServiceProvider sp)
    {
        using (var db = sp.GetRequiredService<DalService>().GetContext(bypassEntityScope: true))
        {
            db.Settings.Add(new Setting { Name = PluginSyncToken.TokenSetting, Value = "enc:v2:ciphertext" });
            db.SaveChanges();
        }

        var protector = sp.GetRequiredService<ISecretProtector>();
        protector.LooksProtected("enc:v2:ciphertext").Returns(true);
        protector.Unprotect("enc:v2:ciphertext").Returns("nrk_0123456789abcdef_secret");
    }

    [Fact]
    public void StartupSyncNeverBlocksStartBeyondItsCeiling()
    {
        var cancelled = new TaskCompletionSource();
        var watch = Stopwatch.StartNew();

        var finished = PluginSyncStartup.RunBounded(async ct =>
        {
            await using var _ = ct.Register(() => cancelled.TrySetResult());
            await Task.Delay(Timeout.Infinite, ct);
        }, TimeSpan.FromMilliseconds(300), new LoggerConfiguration().CreateLogger());

        Assert.False(finished);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"start-up waited {watch.Elapsed}");
        Assert.True(cancelled.Task.Wait(TimeSpan.FromSeconds(5)), "the abandoned pass was not cancelled");
    }

    [Fact]
    public void AStartupSyncThatFinishesInTimeIsAwaited()
    {
        var ran = false;

        Assert.True(PluginSyncStartup.RunBounded(_ =>
        {
            ran = true;
            return Task.CompletedTask;
        }, TimeSpan.FromSeconds(10), new LoggerConfiguration().CreateLogger()));
        Assert.True(ran);
    }

    [Fact]
    public void AFailingStartupSyncDoesNotStopStartUp()
    {
        Assert.True(PluginSyncStartup.RunBounded(_ => throw new InvalidOperationException("boom"),
            TimeSpan.FromSeconds(10), new LoggerConfiguration().CreateLogger()));
    }

    /// <summary>[R] Sync off: no request, no job, the local folder untouched and still what the loader sees.</summary>
    [Fact]
    public async Task NoApiUrlMeansSyncIsOffAndTheLocalFolderServesAsBefore()
    {
        var sp = Host(syncOn: false);
        LocalPlugin();
        var before = Snapshot();

        ConfigurationManager.RunStartUpChecks(sp, TimeSpan.FromSeconds(10));

        Assert.Null(await sp.GetRequiredService<PluginSyncJob>().RunAsync());
        Assert.DoesNotContain(JobHostContainer.Schedule(sp), j => j.Type == typeof(PluginSyncJob));
        Assert.Empty(sp.GetRequiredService<IOutboundHttpClient>().ReceivedCalls());
        Assert.Equal(before, Snapshot());
    }

    /// <summary>[R] An API older than the sync endpoints answers 404: the local folder serves exactly as before.</summary>
    [Fact]
    public async Task AnOlderApiLeavesTheLocalFolderServing()
    {
        var sp = Host(syncOn: true);
        Provision(sp);
        LocalPlugin();
        var before = Snapshot();
        var http = sp.GetRequiredService<IOutboundHttpClient>();
        http.SendAsync(Arg.Any<OutboundHttpRequest>(), Arg.Any<CancellationToken>())
            .Returns(new OutboundHttpResponse { StatusCode = 404 });

        ConfigurationManager.RunStartUpChecks(sp, TimeSpan.FromSeconds(30));

        var request = (OutboundHttpRequest)Assert.Single(http.ReceivedCalls()).GetArguments()[0]!;
        Assert.Equal(ApiUrl + "/plugins/sync/manifest", request.Url);
        Assert.Equal("Bearer nrk_0123456789abcdef_secret", request.Headers["Authorization"]);
        Assert.Equal(before, Snapshot());

        var status = await new SettingsPluginSyncStatusStore(sp.GetRequiredService<IDalService>()).ReadAsync("backgroundjobs");
        Assert.Equal(PluginSyncOutcomes.Unsupported, status!.Outcome);
        Assert.Contains(status.Packages, p => p.State == PluginSyncPackageStates.Local && p.Directory == "LocalVaultPlugin");
    }

    /// <summary>Not provisioned yet: no request at all, and the status says why.</summary>
    [Fact]
    public async Task WithoutACredentialTheJobMakesNoRequest()
    {
        var sp = Host(syncOn: true);

        var status = await sp.GetRequiredService<PluginSyncJob>().RunAsync();

        Assert.Equal(PluginSyncCredentialStates.Absent, status!.CredentialState);
        Assert.Empty(sp.GetRequiredService<IOutboundHttpClient>().ReceivedCalls());
    }

    /// <summary>Scheduled on the configured interval, and resolvable through the activator Hangfire runs it with.</summary>
    [Fact]
    public void TheJobIsScheduledOnTheIntervalOnlyWhenSyncIsOn()
    {
        var sp = Host(syncOn: true, interval: "7");

        var scheduled = Assert.Single(JobHostContainer.Schedule(sp), j => j.Type == typeof(PluginSyncJob));

        Assert.Equal(PluginSyncJob.JobId, scheduled.Id);
        Assert.Equal("*/7 * * * *", scheduled.Cron);
        Assert.IsType<PluginSyncJob>(new HangfireActivator(sp).ActivateJob(typeof(PluginSyncJob)));
        Assert.NotNull(sp.GetRequiredService<IServiceScopeFactory>().CreateScope().ServiceProvider
            .GetRequiredService<PluginSyncReceiver>());
    }

    /// <summary>One lock across scopes: the start-up pass and the job never run at once.</summary>
    [Fact]
    public void TheReceiverStateIsOnePerProcess()
    {
        var sp = Host(syncOn: true);

        using var one = sp.CreateScope();
        using var two = sp.CreateScope();

        Assert.Same(one.ServiceProvider.GetRequiredService<PluginSyncReceiverState>(),
            two.ServiceProvider.GetRequiredService<PluginSyncReceiverState>());
        Assert.NotSame(one.ServiceProvider.GetRequiredService<PluginSyncReceiver>(),
            two.ServiceProvider.GetRequiredService<PluginSyncReceiver>());
    }
}
