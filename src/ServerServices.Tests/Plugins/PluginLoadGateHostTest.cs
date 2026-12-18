using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.EntityFrameworkCore;
using Model.Plugins;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Serilog;
using ServerServices.Interfaces;
using ServerServices.Plugins;
using ServerServices.Plugins.Approval;
using ServerServices.Services;
using ServerServices.Tests.Secrets;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Plugins;

/// <summary>
/// S79 D2.8 and D2.10 (T606): the load gate on each kind of host. The job host loads an approved package from its own
/// directory and never writes approval state; a host that cannot consult approvals loads no manifest plugin, and
/// legacy plugins load either way.
/// </summary>
[Collection(PluginDirectoryCollection.Name)]
[TestSubject(typeof(PluginsService))]
public class PluginLoadGateHostTest : InMemoryServiceTestBase, IDisposable
{
    private const string ExtensionName = "FixtureExtensionPlugin";
    private const string ExtensionKey = "netrisk.fixture.extension";
    private static readonly PluginApprovalActor Admin = new(1, "admin");

    private readonly string _pluginsRoot = Path.Combine(Path.GetTempPath(), "nr-gate-" + Guid.NewGuid().ToString("N"));
    private readonly IPluginApprovalService _approvals;

    public PluginLoadGateHostTest()
    {
        Directory.CreateDirectory(_pluginsRoot);
        Environment.SetEnvironmentVariable(PluginsService.PluginsPathEnvironmentVariable, _pluginsRoot);
        _approvals = GetService<IPluginApprovalService>();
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

    private PluginsService Host(PluginHostRole role, IPluginApprovalService? approvals) =>
        new(new LoggerConfiguration().CreateLogger(), GetService<IDalService>(), GetService<ISettingsService>(), approvals, role);

    private string Install(string staged, string directory, Func<byte[], byte[]>? patch = null)
    {
        var source = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, staged);
        Assert.True(Directory.Exists(source), $"The {staged} fixture was not staged.");
        var destination = Path.Combine(_pluginsRoot, directory);
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(source))
        {
            var bytes = File.ReadAllBytes(file);
            if (patch is not null && file.EndsWith(".dll", StringComparison.Ordinal)) bytes = patch(bytes);
            File.WriteAllBytes(Path.Combine(destination, Path.GetFileName(file)), bytes);
        }

        return destination;
    }

    /// <summary>The API finds the package, an administrator approves all of it, and the job host gets a synced copy.</summary>
    private async Task<int> ApprovedOnTheApiAsync()
    {
        Install("PluginFixtures.Extension", "ApiCopy");
        await Host(PluginHostRole.Api, _approvals).LoadPluginsAsync();
        var request = Assert.Single(await _approvals.GetPendingAsync());
        await _approvals.DecideAsync(request.InstallationId, new PluginApprovalDecision
        {
            ManifestSha256 = request.ManifestSha256, AcknowledgeUnsigned = true, AcknowledgeHighRisk = true,
            Decisions = request.Capabilities.Select(c => new PluginCapabilityDecisionInput { Capability = c.Capability, Grant = true }).ToList()
        }, Admin);
        Directory.Delete(Path.Combine(_pluginsRoot, "ApiCopy"), recursive: true);
        return request.InstallationId;
    }

    private string SyncedCopy()
    {
        var directory = Install("PluginFixtures.Extension", "FixtureExtensionPlugin_synced");
        new PluginSyncMarker { PackageDigest = "ignored", SyncedAtUtc = DateTime.UtcNow }.WriteTo(directory);
        return directory;
    }

    private (int Installations, int Events) ApprovalRows()
    {
        using var db = OpenContext();
        return (db.PluginInstallations.Count(), db.PluginGrantEvents.Count());
    }

    [Fact]
    public async Task TheJobHostSkipsAPackageWithNoApprovalAndRegistersNothing()
    {
        SyncedCopy();
        var host = Host(PluginHostRole.JobHost, _approvals);

        await host.LoadPluginsAsync();

        Assert.False(await host.PluginExistsAsync(ExtensionName));
        Assert.Equal((0, 0), ApprovalRows());
    }

    [Fact]
    public async Task TheJobHostLoadsTheApprovedPackageFromItsOwnSyncedDirectory()
    {
        await ApprovedOnTheApiAsync();
        SyncedCopy();
        var host = Host(PluginHostRole.JobHost, _approvals);

        await host.LoadPluginsAsync();

        Assert.True(await host.PluginExistsAsync(ExtensionName));
    }

    [Fact]
    public async Task TheJobHostRefusesATamperedCopyWithoutWritingState()
    {
        var id = await ApprovedOnTheApiAsync();
        File.WriteAllText(Path.Combine(SyncedCopy(), "Extra.txt"), "added on the job host");
        var rows = ApprovalRows();
        var host = Host(PluginHostRole.JobHost, _approvals);

        await host.LoadPluginsAsync();

        Assert.False(await host.PluginExistsAsync(ExtensionName));
        Assert.Equal(rows, ApprovalRows());
        using var db = OpenContext();
        Assert.Equal(PluginInstallationState.Approved, db.PluginInstallations.AsNoTracking().Single(i => i.Id == id).State);
    }

    [Fact]
    public async Task AHostWithNoApprovalServiceLoadsLegacyPluginsAndNoManifestPlugin()
    {
        Install("PluginFixtures", "Vault");
        Install("PluginFixtures.Extension", "Extension");
        var host = Host(PluginHostRole.Api, approvals: null);

        await host.LoadPluginsAsync();

        Assert.True(await host.PluginExistsAsync("FixtureVaultPlugin"));
        Assert.False(await host.PluginExistsAsync(ExtensionName));
    }

    [Fact]
    public async Task ApprovalStateThatCannotBeReadRefusesTheManifestPlugin()
    {
        Install("PluginFixtures", "Vault");
        Install("PluginFixtures.Extension", "Extension");
        var failing = Substitute.For<IPluginApprovalService>();
        failing.GetActiveBindingAsync(ExtensionKey).ThrowsAsync(new InvalidOperationException("database unavailable"));
        var host = Host(PluginHostRole.Api, failing);

        await host.LoadPluginsAsync();

        Assert.True(await host.PluginExistsAsync("FixtureVaultPlugin"));
        Assert.False(await host.PluginExistsAsync(ExtensionName));
        await failing.DidNotReceiveWithAnyArgs().RegisterAsync(default!, default!);
    }

    [Fact]
    public async Task AManifestTheHostRefusesIsNotLoadedNorRegistered()
    {
        Install("PluginFixtures.Extension", "Extension", dll => Patch(dll, "\"schema\": 1", "\"schema\": 9"));
        var host = Host(PluginHostRole.Api, _approvals);

        await host.LoadPluginsAsync();

        Assert.False(await host.PluginExistsAsync(ExtensionName));
        Assert.Equal((0, 0), ApprovalRows());
    }

    private static byte[] Patch(byte[] assembly, string from, string to)
    {
        var source = Encoding.UTF8.GetBytes(from);
        var target = Encoding.UTF8.GetBytes(to);
        var at = assembly.AsSpan().IndexOf(source);
        Assert.True(at >= 0, $"The fixture carries no '{from}'.");
        target.CopyTo(assembly, at);
        return assembly;
    }
}
