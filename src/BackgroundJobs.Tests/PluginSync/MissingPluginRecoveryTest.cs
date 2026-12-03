using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackgroundJobs.PluginSync;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Model.Plugins;
using ServerServices.Interfaces;
using ServerServices.Services;
using Xunit;

namespace BackgroundJobs.Tests.PluginSync;

/// <summary>
/// T462: in the job host, a by-name plugin lookup that misses runs one plugin sync pass from the API and looks again
/// before it reports "not installed", and the refusal says what is actually wrong. Everything goes through the job
/// host's own registrations, activated as Hangfire activates jobs.
/// </summary>
[Collection(JobHostPluginsRootCollection.Name)]
[TestSubject(typeof(OnMissPluginSync))]
public class MissingPluginRecoveryTest : JobHostPluginSyncHarness
{
    /// <summary>[R] The plugin is on the API but not yet here: the job's own lookup syncs it and finds it.</summary>
    [Fact]
    public async Task AMissRunsOnePassAndTheSameLookupFindsThePluginItInstalled()
    {
        var package = Package("1.13.0");
        ApiOffers(package);

        var plugin = await JobLooksUpThePlugin();

        Assert.NotNull(plugin);
        Assert.Equal(SyncedDirectoryWithDigest(package.Entry.PackageDigest), LoadedFrom(plugin));
        Assert.Equal(1, ManifestRequests);
        Assert.DoesNotContain(Logged, line => line.Contains(TokenSecret));
    }

    /// <summary>[R] A plugin the API does not offer costs one pass; the next misses inside the window start none.</summary>
    [Fact]
    public async Task AMissTheApiCannotFixRunsOnePassAndTheNextMissesInsideTheWindowRunNone()
    {
        ApiOffers();

        Assert.Null(await JobLooksUpThePlugin());
        Assert.Equal(1, ManifestRequests);

        Assert.Null(await JobLooksUpThePlugin());
        var message = await JobReadsAVaultCredentialAndIsRefused();
        Assert.Equal(1, ManifestRequests);

        Assert.StartsWith($"The secret-vault plugin '{PluginName}' that connection '{ConnectionName}' needs is not " +
                          "installed on the job host. The API does not offer it: it is not among the plugins the API has " +
                          "loaded (last sync ", message);
        Assert.EndsWith(" UTC). Install it on the API under Admin, Plugins; the job host receives it at its next sync.",
            message);
        Assert.DoesNotContain(Logged, line => line.Contains(TokenSecret));
    }

    /// <summary>[R] Concurrent misses share one pass, and every one of them finds what it installed.</summary>
    [Fact]
    public async Task ConcurrentMissesShareOnePass()
    {
        ApiOffers(TimeSpan.FromMilliseconds(300), Package("1.13.0"));

        var found = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(JobLooksUpThePlugin)));

        Assert.All(found, Assert.NotNull);
        Assert.Equal(1, ManifestRequests);
    }

    /// <summary>[R] A miss while the scheduled pass runs waits for that pass instead of starting a second one.</summary>
    [Fact]
    public async Task AMissDuringTheScheduledPassWaitsForItInsteadOfStartingAnother()
    {
        ApiOffers(TimeSpan.FromMilliseconds(500), Package("1.13.0"));
        var scheduled = SyncPass();
        await WaitUntil(() => ManifestRequests == 1);

        var plugin = await JobLooksUpThePlugin();
        await scheduled;

        Assert.NotNull(plugin);
        Assert.Equal(1, ManifestRequests);
    }

    /// <summary>[R] The pass fails: the miss comes back with the sync's own error, after one request.</summary>
    [Fact]
    public async Task AFailedPassReturnsTheMissWithTheSyncError()
    {
        ApiAnswers(TimeSpan.Zero, new OutboundHttpResponse { StatusCode = 503 });

        Assert.Null(await JobLooksUpThePlugin());
        var message = await JobReadsAVaultCredentialAndIsRefused();

        Assert.Equal(1, ManifestRequests);
        Assert.Contains("is not installed on the job host. The last plugin sync from the API (", message);
        Assert.EndsWith(" UTC) did not succeed: the API answered 503. Plugin sync retries every " +
                        $"{PluginSyncSettings.DefaultIntervalMinutes} minute(s).", message);
    }

    /// <summary>[R] The API offers the plugin but this host refuses it: the message says so, with the reason.</summary>
    [Fact]
    public async Task AnOfferedPluginTheHostRefusedIsReportedAsRefused()
    {
        using (var db = Sp.GetRequiredService<DalService>().GetContext(bypassEntityScope: true))
        {
            db.Settings.Add(new Setting { Name = PluginsService.RequireSignatureSetting, Value = "true" });
            db.SaveChanges();
        }

        ApiOffers(Package("1.13.0"));

        Assert.Null(await JobLooksUpThePlugin());
        var message = await JobReadsAVaultCredentialAndIsRefused();

        Assert.Equal(1, ManifestRequests);
        Assert.Contains("is not installed on the job host. The API offers it, but the job host did not install it " +
                        $"({PluginSyncPackageStates.Refused}: signature: ", message);
        Assert.EndsWith("). The job host log and the plugin sync status under Admin, Plugins say more.", message);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(deadline.Elapsed < TimeSpan.FromSeconds(10), "The condition did not hold within 10 seconds.");
            await Task.Delay(10);
        }
    }
}

/// <summary>T462: with plugin sync off there is nothing to sync from, and the refusal names the setting that turns it on.</summary>
[Collection(JobHostPluginsRootCollection.Name)]
[TestSubject(typeof(OnMissPluginSync))]
public class MissingPluginRecoveryWithSyncOffTest() : JobHostPluginSyncHarness(syncOn: false)
{
    [Fact]
    public async Task AMissStartsNoPassAndTheMessageNamesTheSetting()
    {
        Assert.Null(await JobLooksUpThePlugin());
        var message = await JobReadsAVaultCredentialAndIsRefused();

        Assert.Equal(0, ManifestRequests);
        Assert.Equal($"The secret-vault plugin '{PluginName}' that connection '{ConnectionName}' needs is not installed " +
                     "on the job host. Plugin sync is off (PluginSync:ApiUrl is not set), so the job host loads plugins " +
                     "only from its own Plugins folder. Set PluginSync:ApiUrl to the API's https:// address so the job " +
                     "host receives the plugins installed on the API, or copy the plugin into that folder and restart " +
                     "the job host.", message);
    }
}

/// <summary>T462: an API that never answers costs a job the on-miss bound, not a hang.</summary>
[Collection(JobHostPluginsRootCollection.Name)]
[TestSubject(typeof(OnMissPluginSync))]
public class MissingPluginRecoveryTimeoutTest() : JobHostPluginSyncHarness(configure: services =>
    services.Replace(ServiceDescriptor.Singleton(new OnMissPluginSyncOptions { Timeout = TimeSpan.FromMilliseconds(500) })))
{
    [Fact]
    public async Task AnUnansweredPassIsCancelledAtItsBoundAndTheMissSaysSo()
    {
        ApiHangs();

        var clock = Stopwatch.StartNew();
        Assert.Null(await JobLooksUpThePlugin());
        var waited = clock.Elapsed;

        var message = await JobReadsAVaultCredentialAndIsRefused();

        Assert.True(waited < TimeSpan.FromSeconds(5), $"The lookup waited {waited} for a pass bounded at 0.5 seconds.");
        Assert.Equal(1, ManifestRequests);
        Assert.EndsWith("is not installed on the job host. A plugin sync from the API, started when the plugin was looked " +
                        "up, did not finish within 0.5 seconds; check that the job host can reach the API. Plugin sync " +
                        $"retries every {PluginSyncSettings.DefaultIntervalMinutes} minute(s).", message);

        // The pass was cancelled, not abandoned: the next scheduled pass is not blocked behind it.
        ApiOffers(Package("1.13.0"));
        var status = await SyncPass();
        Assert.Equal(PluginSyncOutcomes.Synced, status.Outcome);
        Assert.NotNull(await JobLooksUpThePlugin());
    }
}

/// <summary>T462: a pass that cannot even start leaves the miss as it was, logged, and the job gets the usual refusal.</summary>
[Collection(JobHostPluginsRootCollection.Name)]
[TestSubject(typeof(OnMissPluginSync))]
public class MissingPluginRecoveryWhenThePassCannotRunTest() : JobHostPluginSyncHarness(configure: services =>
    services.Replace(ServiceDescriptor.Scoped<ServerServices.Plugins.PluginSyncReceiver>(_ =>
        throw new InvalidOperationException("the receiver could not be built"))))
{
    [Fact]
    public async Task TheMissIsReturnedAndTheMessageSaysNoPassHasFinished()
    {
        ApiOffers(Package("1.13.0"));

        Assert.Null(await JobLooksUpThePlugin());
        var message = await JobReadsAVaultCredentialAndIsRefused();

        Assert.Equal(0, ManifestRequests);
        Assert.EndsWith("is not installed on the job host. No plugin sync from the API has finished since the job host " +
                        $"started. Plugin sync retries every {PluginSyncSettings.DefaultIntervalMinutes} minute(s).", message);
        Assert.Contains(Logged, line => line.Contains("no plugin sync pass could run for it") &&
                                        line.Contains("the receiver could not be built"));
    }
}
