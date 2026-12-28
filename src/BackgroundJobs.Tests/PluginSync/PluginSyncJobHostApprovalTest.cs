using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Contracts.Connectors;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Model.Exceptions;
using Model.Plugins;
using NSubstitute;
using ServerServices.Auth;
using ServerServices.Interfaces;
using ServerServices.Plugins;
using ServerServices.Plugins.Approval;
using ServerServices.Plugins.Manifest;
using ServerServices.Services;
using Xunit;

namespace BackgroundJobs.Tests.PluginSync;

/// <summary>
/// S79 D2.10 (T606): a manifest plugin that reaches the job host — synced, or copied by hand — loads there only when the
/// shared database holds an active approval of exactly its files, and the job host never writes approval state.
/// Composed as production composes the job host (<c>ConfigurationManager</c>), so the host role is the real wiring.
/// </summary>
[Collection(JobHostPluginsRootCollection.Name)]
[TestSubject(typeof(PluginsService))]
public class PluginSyncJobHostApprovalTest : JobHostPluginSyncHarness
{
    private const string ExtensionName = "FixtureExtensionPlugin";
    private const string ConnectorName = "FixtureConnectorPlugin";

    private readonly string _extension = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PluginFixtures.Extension");

    private static (PluginSyncPackage Entry, byte[] Zip) ExtensionPackage() => Package("PluginFixtures.Extension", ExtensionName);

    private static (PluginSyncPackage Entry, byte[] Zip) ConnectorPackage() => Package("PluginFixtures.Connector", ConnectorName);

    private static readonly PluginApprovalActor Administrator = new(1, "admin");

    /// <summary>What the API recorded when an administrator approved every capability of the fixture.</summary>
    private async Task ApprovedOnTheApiAsync()
    {
        // The API's approval service, over the shared database: the job host has no way to ask for a security key (T620).
        var key = Substitute.For<ISecurityKeyStepUpService>();
        key.RedeemAsync(default!, default!, default, default).ReturnsForAnyArgs(StepUpOutcome.Accepted);
        var approvals = new PluginApprovalService(Serilog.Core.Logger.None, Sp.GetRequiredService<DalService>(), key);

        var (installationId, decision) = await RequestedAsync(approvals);
        await approvals.DecideAsync(installationId, decision, Administrator);
    }

    /// <summary>The fixture waiting for a decision, and the one that grants everything it asks for.</summary>
    private async Task<(int InstallationId, PluginApprovalDecision Decision)> RequestedAsync(IPluginApprovalService approvals)
    {
        var read = PluginManifestReader.ReadFromAssembly(Path.Combine(_extension, ExtensionName + ".dll"));
        var package = PluginPackageDigest.Compute(_extension, out var problem);
        Assert.True(package is not null, problem);

        var request = (await approvals.RegisterAsync(new PluginPackageCandidate(read.Manifest!, read.ManifestJson!,
            read.ManifestSha256!, package!, false, null, ExtensionName + ".20261218115959"), Administrator)).Request;
        return (request.InstallationId, new PluginApprovalDecision
        {
            ManifestSha256 = request.ManifestSha256, AcknowledgeUnsigned = true, AcknowledgeHighRisk = true,
            Decisions = request.Capabilities.Select(c => new PluginCapabilityDecisionInput { Capability = c.Capability, Grant = true }).ToList()
        });
    }

    private (int Installations, int Events) ApprovalRows()
    {
        using var db = Sp.GetRequiredService<DalService>().GetContext(bypassEntityScope: true);
        return (db.PluginInstallations.Count(), db.PluginGrantEvents.Count());
    }

    [Fact]
    public async Task ASyncedPackageWithNoApprovalIsNotLoaded()
    {
        ApiOffers(ExtensionPackage());

        await SyncPass();

        Assert.Single(Directory.GetDirectories(Root));
        Assert.False(await Sp.GetRequiredService<PluginsService>().PluginExistsAsync(ExtensionName));
        Assert.Equal((0, 0), ApprovalRows());
    }

    /// <summary>
    /// [R] T610 (S79 D3): no plugin reads through the job host. It runs with no person, whose permissions and scope a read
    /// is limited to, and its own principal sees every entity.
    /// </summary>
    [Fact]
    public void TheJobHostCannotOpenAPluginDataReader()
    {
        Assert.NotNull(Sp.GetService<IPluginApprovalService>()); // the container is the job host's own
        Assert.Null(Sp.GetService<ServerServices.Plugins.Data.IPluginDataReaderFactory>());
        // T616: nor does it answer the windows that read through one.
        Assert.Null(Sp.GetService<ServerServices.Plugins.Extensions.IPluginExtensionService>());
    }

    /// <summary>
    /// [R] T620: the job host's own approval service, as production registers it, cannot approve: it has no security-key
    /// step, and that refuses rather than waives it.
    /// </summary>
    [Fact]
    public async Task TheJobHostCannotApproveAPlugin()
    {
        Assert.Null(Sp.GetService<ISecurityKeyStepUpService>());
        var approvals = Sp.GetRequiredService<IPluginApprovalService>();
        var (installationId, decision) = await RequestedAsync(approvals);

        var refused = await Assert.ThrowsAsync<PluginApprovalRefusedException>(
            () => approvals.DecideAsync(installationId, decision, Administrator));

        Assert.Equal(PluginApprovalRefusedException.SecurityKeyProofRequired, refused.Code);
        Assert.Null(await approvals.GetActiveBindingAsync("netrisk.fixture.extension"));
    }

    [Fact]
    public async Task ASyncedPackageTheApiApprovedLoadsWithoutAnotherDecision()
    {
        await ApprovedOnTheApiAsync();
        var rows = ApprovalRows();
        ApiOffers(ExtensionPackage());

        await SyncPass();

        Assert.True(await Sp.GetRequiredService<PluginsService>().PluginExistsAsync(ExtensionName));
        Assert.Equal(rows, ApprovalRows());
    }

    /// <summary>What a connector job asks for, from the plugin service Hangfire hands it.</summary>
    private async Task<ConnectorResolution> JobResolvesTheConnector() =>
        await Assert.IsAssignableFrom<IPluginsService>(Jobs.ActivateJob(typeof(IPluginsService))).ResolveConnectorAsync(ConnectorName);

    /// <summary>
    /// T621: the vault and connector plugins every installation has, beside an approved extension plugin. The jobs resolve
    /// both exactly as they did before the feature, with no approval record of either.
    /// </summary>
    [Fact]
    public async Task TheVaultAndConnectorPluginsWorkUnchangedBesideAnApprovedExtension()
    {
        await ApprovedOnTheApiAsync();
        var rows = ApprovalRows();
        ApiOffers(Package("1.0.0"), ConnectorPackage(), ExtensionPackage());

        var status = await SyncPass();

        Assert.Equal(3, status.Packages.Count);
        Assert.All(status.Packages, p => Assert.Equal(PluginSyncPackageStates.Synced, p.State));

        var vault = await JobLooksUpThePlugin();
        Assert.Equal("fixture", vault?.VaultKind);
        var vaults = Assert.IsAssignableFrom<ISecretVaultService>(Jobs.ActivateJob(typeof(ISecretVaultService)));
        Assert.Equal([PluginName], (await vaults.GetAvailablePluginsAsync()).Select(p => p.PluginName));

        var connector = await JobResolvesTheConnector();
        Assert.Null(connector.Refusal);
        Assert.Equal("fixture-connector", connector.Plugin?.ConnectorKind);

        Assert.True(await Sp.GetRequiredService<PluginsService>().PluginExistsAsync(ExtensionName));
        Assert.Equal(rows, ApprovalRows());
    }

    /// <summary>
    /// T619 on the job host as production composes it: with <c>plugins_require_manifest</c> on, a synced plugin without a
    /// manifest is not loaded — a job's by-name lookup, which asks for a sync when it misses, included — and an approved
    /// one still is.
    /// </summary>
    [Fact]
    public async Task WithTheManifestPolicyOnTheJobHostLoadsOnlyTheApprovedManifestPlugin()
    {
        await ApprovedOnTheApiAsync();
        using (var db = Sp.GetRequiredService<DalService>().GetContext(bypassEntityScope: true))
        {
            db.Settings.Add(new Setting { Name = PluginsService.RequireManifestSetting, Value = "true" });
            db.SaveChanges();
        }

        ApiOffers(Package("1.0.0"), ConnectorPackage(), ExtensionPackage());

        var status = await SyncPass();

        Assert.Null(await JobLooksUpThePlugin());
        Assert.Null((await JobResolvesTheConnector()).Plugin);
        Assert.True(await Sp.GetRequiredService<PluginsService>().PluginExistsAsync(ExtensionName));
        var refused = await Sp.GetRequiredService<PluginsService>().GetPluginsWithoutManifestAsync();
        Assert.True(refused.RequireManifest);
        Assert.Equal([(ConnectorName, false), (PluginName, false)], refused.Plugins.Select(p => (p.Name, p.IsLoaded)));
        Assert.Equal([ConnectorName, PluginName], status.Packages.Where(p => p.State == PluginSyncPackageStates.LoadFailed).Select(p => p.Name).Order());
    }

    /// <summary>Turned on while the job host runs: the plugins it already loaded go at its next load pass.</summary>
    [Fact]
    public async Task ThePolicyTurnedOnLaterRefusesAtTheNextLoadPass()
    {
        ApiOffers(Package("1.0.0"));
        await SyncPass();
        Assert.NotNull(await JobLooksUpThePlugin());

        await Sp.GetRequiredService<ISettingsService>().SetConfigurationKeyValueAsync(PluginsService.RequireManifestSetting, "true");
        Assert.NotNull(await JobLooksUpThePlugin());
        await Sp.GetRequiredService<PluginsService>().LoadPluginsAsync();

        Assert.Null(await JobLooksUpThePlugin());
    }
}
