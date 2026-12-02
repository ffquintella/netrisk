using System;
using System.IO;
using System.Threading.Tasks;
using Contracts.Connectors;
using JetBrains.Annotations;
using ServerServices.Interfaces;
using ServerServices.Tests.Secrets;
using ServerServices.Services;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Plugins;

/// <summary>
/// T6: a connector plugin loaded off disk is recognised across the load-context boundary, resolved
/// by name, and refused with a sentence when its contract version does not fit the host.
/// Uses the real <see cref="PluginsService"/> and a real assembly, because a substitute cannot show
/// that the connector interface is shared.
/// </summary>
[Collection(PluginDirectoryCollection.Name)]
[TestSubject(typeof(PluginsService))]
public class ConnectorPluginLoadingTest : InMemoryServiceTestBase, IDisposable
{
    private const string PluginName = "FixtureConnectorPlugin";

    private readonly IPluginsService _plugins;

    public ConnectorPluginLoadingTest()
    {
        _plugins = GetService<IPluginsService>();
        PluginDirectoryCollection.Clear();
    }

    public void Dispose()
    {
        PluginDirectoryCollection.Clear();
        GC.SuppressFinalize(this);
    }

    private static void Install(string? contractOverride = null)
    {
        var source = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PluginFixtures.Connector");

        Assert.True(Directory.Exists(source), "The connector fixture was not staged.");

        var destination = Path.Combine(PluginsService.PluginsRoot, "Connectors");

        Directory.CreateDirectory(destination);

        foreach (var file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);

        if (contractOverride is not null)
            File.WriteAllText(Path.Combine(destination, "contract.txt"), contractOverride);
    }

    [Fact]
    public async Task TestIsRecognisedAsAConnectorAcrossTheLoadContextBoundary()
    {
        Install();
        await _plugins.LoadPluginsAsync();

        var plugin = await _plugins.GetPluginByNameAsync<INetriskIntegrationConnectorPlugin>(PluginName);

        Assert.NotNull(plugin);
        Assert.Equal("fixture-connector", plugin.ConnectorKind);
    }

    [Fact]
    public async Task TestResolvesACompatibleConnectorByName()
    {
        Install();
        await _plugins.LoadPluginsAsync();

        var resolution = await _plugins.ResolveConnectorAsync(PluginName);

        Assert.NotNull(resolution.Plugin);
        Assert.Null(resolution.Refusal);
    }

    [Theory]
    [InlineData("2.0", "major")]
    [InlineData("1.99", "newer")]
    public async Task TestRefusesAnIncompatibleContractAndSaysWhy(string declared, string expected)
    {
        Install(declared);
        await _plugins.LoadPluginsAsync();

        var resolution = await _plugins.ResolveConnectorAsync(PluginName);

        Assert.Null(resolution.Plugin);
        Assert.Contains(expected, resolution.Refusal);
    }

    [Fact]
    public async Task TestAnUnknownNameIsNeitherAPluginNorARefusal()
    {
        Install();
        await _plugins.LoadPluginsAsync();

        var resolution = await _plugins.ResolveConnectorAsync("NoSuchPlugin");

        Assert.Null(resolution.Plugin);
        Assert.Null(resolution.Refusal);
    }

    [Fact]
    public async Task TestTheAdministrationListCarriesTheRefusal()
    {
        Install("2.0");
        await _plugins.LoadPluginsAsync();

        var info = Assert.Single(await _plugins.GetPluginsAsync(), p => p.Name == PluginName);

        Assert.Contains("major", info.IncompatibilityReason);
    }

    [Fact]
    public async Task TestACompatibleConnectorHasNoRefusalInTheList()
    {
        Install();
        await _plugins.LoadPluginsAsync();

        var info = Assert.Single(await _plugins.GetPluginsAsync(), p => p.Name == PluginName);

        Assert.Null(info.IncompatibilityReason);
    }
}
