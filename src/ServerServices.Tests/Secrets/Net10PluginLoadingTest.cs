using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Contracts.Secrets;
using JetBrains.Annotations;
using Model.Secrets;
using ServerServices.Interfaces;
using ServerServices.Services;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Secrets;

/// <summary>
/// A plugin built for .NET 10 against a .NET 10 build of the SDK, loaded by this .NET 11 host (T385, S56).
///
/// <para>This is the question "do plugins already installed in the field survive the runtime upgrade":
/// <c>FixtureVaultPluginNet10</c> compiles the fixture for <c>net10.0</c> against <c>Contracts</c> compiled
/// for <c>net10.0</c>, and the real <see cref="PluginsService"/> loads it while the host answers with its own
/// <c>net11.0</c> <c>Contracts</c>. The plugin's reference resolves to the host's copy by name, so the
/// interface is one type on both sides.</para>
/// </summary>
[Collection(PluginDirectoryCollection.Name)]
[TestSubject(typeof(PluginsService))]
public class Net10PluginLoadingTest : InMemoryServiceTestBase, IDisposable
{
    private const string PluginName = "FixtureVaultPlugin";

    private readonly IPluginsService _plugins;

    public Net10PluginLoadingTest()
    {
        _plugins = GetService<IPluginsService>();
        PluginDirectoryCollection.Clear();

        var source = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PluginFixtures.Net10");
        Assert.True(Directory.Exists(source), "The net10 plugin fixture was not staged. See StageVaultPluginFixture.");

        var destination = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Plugins", SecretVaultDefaults.PluginDirectory);
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
    }

    public void Dispose()
    {
        PluginDirectoryCollection.Clear();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void TheStagedPluginReallyTargetsNet10AndTheHostIsNet11()
    {
        var staged = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PluginFixtures.Net10", "FixtureVaultPlugin.dll");
        var assembly = Assembly.LoadFile(staged);
        var target = assembly.GetCustomAttributes<System.Runtime.Versioning.TargetFrameworkAttribute>().Single();

        Assert.Equal(".NETCoreApp,Version=v10.0", target.FrameworkName);
        Assert.Equal(11, Environment.Version.Major);
    }

    [Fact]
    public async Task ANet10PluginIsLoadedAndRecognisedByTheNet11Host()
    {
        await _plugins.LoadPluginsAsync();

        var plugin = await _plugins.GetPluginByNameAsync<INetriskSecretVaultPlugin>(PluginName);

        Assert.NotNull(plugin);
        Assert.Equal("fixture", plugin.VaultKind);
        Assert.Equal(".NETCoreApp,Version=v10.0",
            plugin.GetType().Assembly.GetCustomAttributes<System.Runtime.Versioning.TargetFrameworkAttribute>()
                .Single().FrameworkName);
    }
}
