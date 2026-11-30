using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using JetBrains.Annotations;
using ServerServices.Interfaces;
using ServerServices.Plugins;
using ServerServices.Services;
using ServerServices.Tests.Secrets;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Plugins;

/// <summary>
/// T399 (S57 Q5): in the job host a synced directory (one carrying <c>.netrisk-synced</c>) takes precedence over a
/// local copy of the same assembly; the local folder serves everything else, and a host with no synced directory (the
/// API) loads exactly what it loaded before.
/// </summary>
[Collection(PluginDirectoryCollection.Name)]
[TestSubject(typeof(PluginsService))]
public class PluginsServicePrecedenceTest : InMemoryServiceTestBase, IDisposable
{
    private const string PluginName = "FixtureVaultPlugin";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "nr-prec-" + Guid.NewGuid().ToString("N"));
    private readonly string _fixtureSource = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PluginFixtures");
    private readonly IPluginsService _plugins;

    public PluginsServicePrecedenceTest()
    {
        Assert.True(Directory.Exists(_fixtureSource), "The vault plugin fixture was not staged.");
        Directory.CreateDirectory(_root);
        Environment.SetEnvironmentVariable(PluginsService.PluginsPathEnvironmentVariable, _root);
        _plugins = GetService<IPluginsService>();
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(PluginsService.PluginsPathEnvironmentVariable, null);
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch (Exception)
        {
            // A loaded plugin can hold its file open until the process ends.
        }

        GC.SuppressFinalize(this);
    }

    private string Install(string directory, bool synced)
    {
        var destination = Path.Combine(_root, directory);
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(_fixtureSource))
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        if (synced)
            new PluginSyncMarker { PackageDigest = new string('A', 64), SyncedAtUtc = DateTime.UtcNow }.WriteTo(destination);
        return Path.GetFullPath(destination);
    }

    private string[] LoadedDirectories() =>
        _plugins.GetLoadedDirectories().Select(d => d.Path).OrderBy(p => p, StringComparer.Ordinal).ToArray();

    [Fact]
    public async Task ASyncedCopyShadowsALocalCopyOfTheSameAssembly()
    {
        Install("FixtureVaultPlugin.local", synced: false);
        var synced = Install("FixtureVaultPlugin.20261130100000", synced: true);

        await _plugins.LoadPluginsAsync();

        Assert.Equal([synced], LoadedDirectories());
        var listed = Assert.Single(await _plugins.GetPluginsAsync());
        Assert.Equal("FixtureVaultPlugin.20261130100000", listed.PackageName);
    }

    [Fact]
    public async Task ALocalCopyServesWhenNothingWasSynced()
    {
        var local = Install("FixtureVaultPlugin.local", synced: false);

        await _plugins.LoadPluginsAsync();

        Assert.Equal([local], LoadedDirectories());
        Assert.True(await _plugins.PluginExistsAsync(PluginName));
    }

    /// <summary>A synced copy that sync marked uninstalled no longer shadows: the local copy serves again.</summary>
    [Fact]
    public async Task ALocalCopyServesAgainOnceTheSyncedCopyIsUninstalled()
    {
        var local = Install("FixtureVaultPlugin.local", synced: false);
        var synced = Install("FixtureVaultPlugin.20261130100000", synced: true);
        File.WriteAllText(Path.Combine(synced, PluginPackageInstaller.UninstalledMarkerFile), "removed by sync");

        await _plugins.LoadPluginsAsync();

        Assert.Equal([local], LoadedDirectories());
    }

    /// <summary>
    /// The API has no synced directory, so its list is unchanged: two local copies of one assembly both load, as they
    /// did before precedence existed.
    /// </summary>
    [Fact]
    public async Task TheApiListsExactlyWhatItListedBefore()
    {
        var first = Install("FixtureVaultPlugin.20260101000000", synced: false);
        var second = Install("FixtureVaultPlugin.20260102000000", synced: false);

        await _plugins.LoadPluginsAsync();

        Assert.Equal([first, second], LoadedDirectories());
        var listed = Assert.Single(await _plugins.GetPluginsAsync());
        Assert.Equal(PluginName, listed.Name);
    }

    /// <summary>An uninstall in the job host removes the synced copy it loaded and never the shadowed local copy.</summary>
    [Fact]
    public async Task UninstallingRemovesTheSyncedCopyAndNeverTheShadowedLocalOne()
    {
        var local = Install("FixtureVaultPlugin.local", synced: false);
        var synced = Install("FixtureVaultPlugin.20261130100000", synced: true);
        await _plugins.LoadPluginsAsync();

        var result = await _plugins.UninstallPluginAsync(PluginName);

        Assert.True(result.Success);
        Assert.Equal("FixtureVaultPlugin.20261130100000", result.PackageName);
        Assert.True(Directory.Exists(local));
        Assert.False(File.Exists(Path.Combine(local, PluginPackageInstaller.UninstalledMarkerFile)));
        Assert.True(!Directory.Exists(synced) ||
                    File.Exists(Path.Combine(synced, PluginPackageInstaller.UninstalledMarkerFile)));
    }
}
