using System.Threading.Tasks;
using JetBrains.Annotations;
using Model.Plugins;
using ServerServices.Services;
using Xunit;

namespace BackgroundJobs.Tests.PluginSync;

/// <summary>
/// T447: a plugin the job host's plugin sync installs is the plugin its jobs resolve, without a restart. Hangfire
/// activates jobs from the root container, so before the fix their "scoped" plugin service was one root-cached instance
/// that loaded once, at the first lookup, while the receiver reloaded another. A host that looked before the sync
/// installed the vault plugin then failed every vault credential with "not installed" until it restarted.
/// </summary>
[Collection(JobHostPluginsRootCollection.Name)]
[TestSubject(typeof(PluginsService))]
public class SyncedPluginReachesJobsTest : JobHostPluginSyncHarness
{
    /// <summary>
    /// [R] The production symptom: the host starts with an empty plugins root and the API does not offer the vault
    /// plugin yet, so a job finds none; then a scheduled sync installs it and reports it synced and loading. Every later
    /// job run must find it.
    /// </summary>
    [Fact]
    public async Task APluginSyncedAfterAJobLookedForItIsFoundByTheNextJobRun()
    {
        ApiOffers();
        Assert.Null(await JobLooksUpThePlugin());

        var package = Package("1.13.0");
        ApiOffers(package);
        var status = await SyncPass();

        // The sync's own view: installed, loaded, nothing to report.
        Assert.Equal(PluginSyncOutcomes.Synced, status.Outcome);
        Assert.Equal(PluginSyncPackageStates.Synced,
            Assert.Single(status.Packages, p => p.PackageDigest == package.Entry.PackageDigest).State);

        // The jobs' view must agree with it.
        var plugin = await JobLooksUpThePlugin();
        Assert.NotNull(plugin);
        Assert.Equal("fixture", plugin.VaultKind);

        var vaults = Assert.IsAssignableFrom<ServerServices.Interfaces.ISecretVaultService>(
            Jobs.ActivateJob(typeof(ServerServices.Interfaces.ISecretVaultService)));
        Assert.Contains(await vaults.GetAvailablePluginsAsync(), p => p.PluginName == PluginName);
    }

    /// <summary>
    /// [R] An upgrade synced while the host runs: the next job run gets the new copy, not the superseded one the jobs
    /// had loaded before (whose directory the sync has since marked uninstalled and swept).
    /// </summary>
    [Fact]
    public async Task AnUpgradeSyncedWhileTheHostRunsIsWhatTheNextJobRunGets()
    {
        var previous = Package("1.12.0");
        ApiOffers(previous);
        await SyncPass();
        var before = await JobLooksUpThePlugin();
        Assert.NotNull(before);
        Assert.Equal(SyncedDirectoryWithDigest(previous.Entry.PackageDigest), LoadedFrom(before));

        var next = Package("1.13.0");
        ApiOffers(next);
        var status = await SyncPass();
        Assert.Equal(PluginSyncPackageStates.Synced,
            Assert.Single(status.Packages, p => p.PackageDigest == next.Entry.PackageDigest).State);

        var after = await JobLooksUpThePlugin();

        Assert.NotNull(after);
        Assert.Equal(SyncedDirectoryWithDigest(next.Entry.PackageDigest), LoadedFrom(after));
    }
}
