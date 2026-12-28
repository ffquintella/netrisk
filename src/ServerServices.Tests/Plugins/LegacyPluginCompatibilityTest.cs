using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using Contracts;
using Contracts.Connectors;
using Contracts.Secrets;
using JetBrains.Annotations;
using Model.Plugins;
using Serilog;
using ServerServices.Interfaces;
using ServerServices.Plugins;
using ServerServices.Plugins.Approval;
using ServerServices.Services;
using ServerServices.Tests.Secrets;
using ServerServices.Tests.ServiceTests;
using ServerServices.Tests.Track4.Connectors;
using Xunit;

namespace ServerServices.Tests.Plugins;

/// <summary>
/// S79 D2.9 (T606): a plugin with no manifest — the vault and connector fixtures, and the real Tenable plugin — takes
/// exactly today's path with the approval gate in place: it loads, switches, resolves and installs as before, and
/// leaves no approval state behind.
/// </summary>
[Collection(PluginDirectoryCollection.Name)]
[TestSubject(typeof(PluginsService))]
public class LegacyPluginCompatibilityTest : InMemoryServiceTestBase, IDisposable
{
    private readonly string _pluginsRoot = Path.Combine(Path.GetTempPath(), "nr-legacy-" + Guid.NewGuid().ToString("N"));
    private readonly IPluginsService _plugins;

    public LegacyPluginCompatibilityTest()
    {
        Directory.CreateDirectory(_pluginsRoot);
        Environment.SetEnvironmentVariable(PluginsService.PluginsPathEnvironmentVariable, _pluginsRoot);
        _plugins = GetService<IPluginsService>();
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(PluginsService.PluginsPathEnvironmentVariable, null);
        try
        {
            Directory.Delete(_pluginsRoot, recursive: true);
        }
        catch (Exception)
        {
            // A loaded plugin keeps its file open until the process ends; a leaked temp root is not a failure.
        }

        GC.SuppressFinalize(this);
    }

    private void Install(string staged, string directory)
    {
        var source = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, staged);
        Assert.True(Directory.Exists(source), $"The {staged} fixture was not staged.");
        var destination = Path.Combine(_pluginsRoot, directory);
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
    }

    private void AssertNoApprovalState()
    {
        using var db = OpenContext();
        Assert.Empty(db.PluginInstallations);
        Assert.Empty(db.PluginGrantEvents);
    }

    [Theory]
    [InlineData("PluginFixtures", "FixtureVaultPlugin")]
    [InlineData("PluginFixtures.Connector", "FixtureConnectorPlugin")]
    public async Task AManifestLessPluginLoadsAndSwitchesAsBefore(string staged, string pluginName)
    {
        Install(staged, pluginName);

        await _plugins.LoadPluginsAsync();

        Assert.True(await _plugins.PluginExistsAsync(pluginName));
        Assert.NotNull(await _plugins.GetPluginByNameAsync<INetriskPlugin>(pluginName));
        Assert.Contains(_plugins.GetLoadedDirectories(), d => d.AssemblyFileName == pluginName + ".dll");
        Assert.False(await _plugins.PluginIsEnabledAsync(pluginName));

        await _plugins.SetPluginEnabledStatusAsync(pluginName, true);

        Assert.True(await _plugins.PluginIsEnabledAsync(pluginName));
        Assert.Null(Assert.Single(await _plugins.GetPluginsAsync(), p => p.Name == pluginName).PluginKey);
        AssertNoApprovalState();
    }

    [Fact]
    public async Task AManifestLessVaultAndConnectorResolveByCapability()
    {
        Install("PluginFixtures", "Vault");
        Install("PluginFixtures.Connector", "Connector");

        await _plugins.LoadPluginsAsync();

        Assert.NotNull(await _plugins.GetPluginByNameAsync<INetriskSecretVaultPlugin>("FixtureVaultPlugin"));
        var resolution = await _plugins.ResolveConnectorAsync("FixtureConnectorPlugin");
        Assert.NotNull(resolution.Plugin);
        Assert.Null(resolution.Refusal);
        AssertNoApprovalState();
    }

    /// <summary>Everything a host asks the vault and connector plugins for, as text, so two moments can be compared.</summary>
    private async Task<string[]> ObserveVaultAndConnectorAsync()
    {
        var vault = await _plugins.GetPluginByNameAsync<INetriskSecretVaultPlugin>("FixtureVaultPlugin");
        var connector = await _plugins.ResolveConnectorAsync("FixtureConnectorPlugin");
        var manifest = await new PluginSyncCatalog(new LoggerConfiguration().CreateLogger(), _plugins).GetManifestAsync();
        return
        [
            $"vault {vault?.PluginName} {vault?.PluginVersion} {vault?.VaultKind}",
            $"connector {connector.Plugin?.ConnectorKind} {connector.Plugin?.PluginVersion} {connector.Refusal}",
            ..(await _plugins.GetEnabledPluginsAsync<INetriskSecretVaultPlugin>()).Select(p => $"enabled vault {p.PluginName}"),
            ..(await _plugins.GetConnectorsAsync()).Select(c => $"candidate {c.PluginName} {c.Kind} {c.Enabled} {c.Refusal}"),
            ..(await _plugins.GetPluginsAsync()).Where(p => p.PluginKey is null).OrderBy(p => p.Name)
                .Select(p => $"listed {p.Name} {p.Version} {p.IsEnabled} {p.PackageName} {p.IncompatibilityReason}"),
            ..manifest.Packages.Where(p => p.AssemblyName != "FixtureExtensionPlugin.dll").OrderBy(p => p.AssemblyName)
                .Select(p => $"synced {p.AssemblyName} {p.PackageDigest}")
        ];
    }

    /// <summary>
    /// T621: what the host gets from the vault and connector plugins is the same, answer for answer, before any extension
    /// plugin is installed and while one is approved, switched on and loaded beside them.
    /// </summary>
    [Fact]
    public async Task TheVaultAndConnectorAnswerTheSameWithAnApprovedExtensionBesideThem()
    {
        Install("PluginFixtures", "Vault");
        Install("PluginFixtures.Connector", "Connector");
        await _plugins.LoadPluginsAsync();
        await _plugins.SetPluginEnabledStatusAsync("FixtureVaultPlugin", true);
        await _plugins.SetPluginEnabledStatusAsync("FixtureConnectorPlugin", true);
        var before = await ObserveVaultAndConnectorAsync();
        Assert.Equal(8, before.Length);
        Assert.Contains("vault FixtureVaultPlugin 1.0.0 fixture", before);
        Assert.Contains("connector fixture-connector 1.0.0 ", before);

        Install("PluginFixtures.Extension", "Extension");
        await _plugins.LoadPluginsAsync();
        var approvals = GetService<IPluginApprovalService>();
        var request = Assert.Single(await approvals.GetPendingAsync());
        await _plugins.ApplyApprovalOutcomeAsync(await approvals.DecideAsync(request.InstallationId, new PluginApprovalDecision
        {
            ManifestSha256 = request.ManifestSha256, AcknowledgeUnsigned = true, AcknowledgeHighRisk = true,
            Decisions = request.Capabilities.Select(c => new PluginCapabilityDecisionInput { Capability = c.Capability, Grant = true }).ToList()
        }, new PluginApprovalActor(1, "admin")));
        await _plugins.SetPluginEnabledStatusAsync("FixtureExtensionPlugin", true);

        Assert.True(await _plugins.PluginIsEnabledAsync("FixtureExtensionPlugin"));
        Assert.NotNull(await _plugins.CreateUiExtensionAsync("netrisk.fixture.extension", "1.0.0"));
        Assert.Equal(before, await ObserveVaultAndConnectorAsync());
    }

    [Fact]
    public async Task TheRealTenablePluginLoadsAsBefore()
    {
        TenablePluginArtifact.RequireStaged();
        Install(TenablePluginArtifact.StagedDirectory, "Integrations");

        await _plugins.LoadPluginsAsync();

        Assert.NotNull(await _plugins.GetPluginByNameAsync<INetriskIntegrationConnectorPlugin>(TenablePluginArtifact.PluginName));
        AssertNoApprovalState();
    }

    [Fact]
    public async Task AManifestLessUploadIsInstalledAndLoadedWithNoApprovalRequest()
    {
        var package = Path.Combine(Path.GetTempPath(), $"nr-pkg-{Guid.NewGuid():N}-FixtureVaultPlugin.zip");
        try
        {
            using (var archive = ZipFile.Open(package, ZipArchiveMode.Create))
                foreach (var file in Directory.GetFiles(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PluginFixtures")))
                    archive.CreateEntryFromFile(file, Path.GetFileName(file));

            await using var stream = File.OpenRead(package);
            var result = await _plugins.InstallPluginPackageAsync(stream, "FixtureVaultPlugin.zip", new PluginApprovalActor(1, "admin"));

            Assert.True(result.Success, result.Message);
            Assert.Null(result.ApprovalRequest);
            Assert.Equal(["FixtureVaultPlugin"], result.LoadedPlugins);
            AssertNoApprovalState();
        }
        finally
        {
            File.Delete(package);
        }
    }
}
