using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Contracts.Secrets;
using JetBrains.Annotations;
using ServerServices.Interfaces;
using ServerServices.Services;
using ServerServices.Tests.Secrets;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Plugins;

/// <summary>
/// T447: one plugin service instance serves a whole host (the API, and now the job host), and plugin installs and plugin
/// sync reload it while requests and jobs read it. A lookup during a reload must see the previous set or the next one,
/// never a half-built one: an empty set reads as "the plugin is not installed".
/// </summary>
[Collection(PluginDirectoryCollection.Name)]
[TestSubject(typeof(PluginsService))]
public class PluginsServiceReloadTest : InMemoryServiceTestBase, IDisposable
{
    private const string PluginName = "FixtureVaultPlugin";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "nr-reload-" + Guid.NewGuid().ToString("N"));
    private readonly IPluginsService _plugins;

    public PluginsServiceReloadTest()
    {
        var fixture = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PluginFixtures");
        Assert.True(Directory.Exists(fixture), "The vault plugin fixture was not staged.");

        var destination = Path.Combine(_root, "FixtureVaultPlugin.20261202152756");
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(fixture))
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));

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

    /// <summary>[R] Lookups racing reloads of an unchanged plugins root always find the installed plugin.</summary>
    [Fact]
    public async Task ALookupDuringAReloadStillFindsAnInstalledPlugin()
    {
        await _plugins.LoadPluginsAsync();
        Assert.NotNull(await _plugins.GetPluginByNameAsync<INetriskSecretVaultPlugin>(PluginName));

        using var reloading = new CancellationTokenSource();
        var reloads = Task.Run(async () =>
        {
            for (var i = 0; i < 30; i++) await _plugins.LoadPluginsAsync();
        });
        _ = reloads.ContinueWith(_ => reloading.Cancel(), TaskScheduler.Default);

        var lookups = 0;
        var missed = 0;
        var failures = 0;
        var watch = Stopwatch.StartNew();

        while (!reloading.IsCancellationRequested && watch.Elapsed < TimeSpan.FromSeconds(30))
        {
            lookups++;
            try
            {
                if (await _plugins.GetPluginByNameAsync<INetriskSecretVaultPlugin>(PluginName) is null) missed++;
            }
            catch (InvalidOperationException)
            {
                failures++;
            }
        }

        await reloads;

        Assert.True(lookups > 0, "no lookup ran while the plugins were reloading");
        Assert.Equal(0, missed);
        Assert.Equal(0, failures);
    }
}
