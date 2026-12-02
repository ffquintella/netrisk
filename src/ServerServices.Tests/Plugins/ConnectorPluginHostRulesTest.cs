using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Contracts.Connectors;
using JetBrains.Annotations;
using ServerServices.Interfaces;
using ServerServices.Services;
using ServerServices.Tests.Secrets;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Plugins;

/// <summary>
/// T34 and T35 (connector spec S2 §2, S4 §2, S5 SEC-1b): with a real connector assembly loaded off disk, the host refuses a
/// kind that collides with an importer, a reserved name or another loaded connector, says so in the administration list,
/// and hands out a connector only after initialising it with no logger.
/// </summary>
[Collection(PluginDirectoryCollection.Name)]
[TestSubject(typeof(PluginsService))]
public class ConnectorPluginHostRulesTest : InMemoryServiceTestBase, IDisposable
{
    private const string PluginName = "FixtureConnectorPlugin";

    private readonly IPluginsService _plugins;

    public ConnectorPluginHostRulesTest()
    {
        _plugins = GetService<IPluginsService>();
        PluginDirectoryCollection.Clear();
    }

    public void Dispose()
    {
        PluginDirectoryCollection.Clear();
        GC.SuppressFinalize(this);
    }

    private static void Install(string directory = "Connectors", string? kind = null, string? name = null)
    {
        var source = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PluginFixtures.Connector");
        Assert.True(Directory.Exists(source), "The connector fixture was not staged.");

        var destination = Path.Combine(PluginsService.PluginsRoot, directory);
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);

        if (kind is not null) File.WriteAllText(Path.Combine(destination, "kind.txt"), kind);
        if (name is not null) File.WriteAllText(Path.Combine(destination, "name.txt"), name);
    }

    private static T Read<T>(object plugin, string property) => (T)plugin.GetType().GetProperty(property)!.GetValue(plugin)!;

    // --- SEC-1b ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ConnectorInitializeReceivesNoLogger()
    {
        Install();
        await _plugins.LoadPluginsAsync();

        var resolved = (await _plugins.ResolveConnectorAsync(PluginName)).Plugin;
        var listed = Assert.Single(await _plugins.GetConnectorsAsync()).Plugin;

        foreach (var plugin in new object?[] { resolved, listed })
        {
            Assert.NotNull(plugin);
            Assert.Equal(1, Read<int>(plugin, "InitializeCalls"));
            Assert.False(Read<bool>(plugin, "ReceivedLogger"));
        }
    }

    [Fact]
    public async Task TestARefusedConnectorIsNeverInitialisedNorHandedOut()
    {
        Install(kind: "nessus");
        await _plugins.LoadPluginsAsync();

        var candidate = Assert.Single(await _plugins.GetConnectorsAsync());

        Assert.Null(candidate.Plugin);
        Assert.True(candidate.KindRefused);
    }

    // --- kind collisions -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestAKindThatCollidesWithAnImporterIsRefusedAndTheListSaysWhy()
    {
        Install(kind: "nessus");
        await _plugins.LoadPluginsAsync();

        var resolution = await _plugins.ResolveConnectorAsync(PluginName);
        var info = Assert.Single(await _plugins.GetPluginsAsync(), p => p.Name == PluginName);

        Assert.Null(resolution.Plugin);
        Assert.True(resolution.KindRefused);
        Assert.Contains("collides with the importer 'nessus'", resolution.Refusal);
        Assert.Contains("collides with the importer 'nessus'", info.IncompatibilityReason);
    }

    [Fact]
    public async Task TestAReservedKindIsRefused()
    {
        Install(kind: "auto");
        await _plugins.LoadPluginsAsync();

        Assert.Contains("reserved", (await _plugins.ResolveConnectorAsync(PluginName)).Refusal);
    }

    [Fact]
    public async Task TestTwoLoadedConnectorsOfOneKindAreBothRefused()
    {
        Install("ConnectorA", kind: "shared-vm", name: "ConnectorA");
        Install("ConnectorB", kind: "shared-vm", name: "ConnectorB");
        await _plugins.LoadPluginsAsync();

        var a = await _plugins.ResolveConnectorAsync("ConnectorA");
        var b = await _plugins.ResolveConnectorAsync("ConnectorB");

        Assert.Null(a.Plugin);
        Assert.Null(b.Plugin);
        Assert.True(a.KindRefused && b.KindRefused);
        Assert.Contains("'ConnectorB'", a.Refusal);
        Assert.Contains("'ConnectorA'", b.Refusal);
        Assert.All(await _plugins.GetConnectorsAsync(), c => Assert.NotNull(c.Refusal));
    }

    // --- a connector whose own code throws -------------------------------------------------------------------------------

    /// <summary>
    /// One plugin whose constructor or identity getter throws is refused on its own, with the reason in the administration
    /// list; the other connectors resolve and are listed as before, so /Connectors/kinds and the sync tick keep working.
    /// </summary>
    [Theory]
    [InlineData("constructor")]
    [InlineData("PluginVersion")]
    [InlineData("ContractMajor")]
    public async Task TestAConnectorWhoseCodeThrowsIsRefusedAloneAndListedWithTheReason(string member)
    {
        Install("Healthy", kind: "healthy-vm", name: "Healthy");
        Install("Broken", kind: "broken-vm", name: "Broken");
        File.WriteAllText(Path.Combine(PluginsService.PluginsRoot, "Broken", "throw.txt"), member);
        await _plugins.LoadPluginsAsync();

        var connectors = await _plugins.GetConnectorsAsync();
        var healthy = Assert.Single(connectors, c => c.PluginName == "Healthy");
        var broken = Assert.Single(connectors, c => c.PluginName != "Healthy");

        Assert.NotNull(healthy.Plugin);
        Assert.Null(healthy.Refusal);
        Assert.NotNull((await _plugins.ResolveConnectorAsync("Healthy")).Plugin);
        Assert.Null(broken.Plugin);
        Assert.Contains(nameof(InvalidOperationException), broken.Refusal);

        var listed = await _plugins.GetPluginsAsync();
        Assert.Null(Assert.Single(listed, p => p.Name == "Healthy").IncompatibilityReason);
        Assert.Contains(nameof(InvalidOperationException),
            Assert.Single(listed, p => p.PackageName == "Broken").IncompatibilityReason);
    }

    [Theory]
    [InlineData("PluginVersion")]
    [InlineData("ContractMajor")]
    public async Task TestABrokenConnectorWhoseNameIsKnownResolvesAsRefusedNotAsMissing(string member)
    {
        Install("Broken", kind: "broken-vm", name: "Broken");
        File.WriteAllText(Path.Combine(PluginsService.PluginsRoot, "Broken", "throw.txt"), member);
        await _plugins.LoadPluginsAsync();

        var resolution = await _plugins.ResolveConnectorAsync("Broken");

        Assert.Null(resolution.Plugin);
        Assert.Contains(nameof(InvalidOperationException), resolution.Refusal);
    }

    [Fact]
    public async Task TestADistinctKindStillResolvesAndIsListedWithoutARefusal()
    {
        Install(kind: "fixture-vm");
        await _plugins.LoadPluginsAsync();

        var candidate = Assert.Single(await _plugins.GetConnectorsAsync());

        Assert.NotNull((await _plugins.ResolveConnectorAsync(PluginName)).Plugin);
        Assert.Equal("fixture-vm", candidate.Kind);
        Assert.Null(candidate.Refusal);
        Assert.IsAssignableFrom<INetriskIntegrationConnectorPlugin>(candidate.Plugin);
        Assert.Null(Assert.Single(await _plugins.GetPluginsAsync(), p => p.Name == PluginName).IncompatibilityReason);
    }
}
