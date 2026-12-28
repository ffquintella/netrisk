using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Model.Plugins;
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

    private readonly string _extension = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PluginFixtures.Extension");

    private (PluginSyncPackage Entry, byte[] Zip) ExtensionPackage()
    {
        Assert.True(Directory.Exists(_extension), "The extension plugin fixture was not staged.");
        var files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var file in Directory.GetFiles(_extension)) files[Path.GetFileName(file)] = File.ReadAllBytes(file);

        var described = files.Select(f => new PluginSyncFile
        {
            Path = f.Key, Sha256 = Convert.ToHexString(SHA256.HashData(f.Value)), Bytes = f.Value.LongLength
        }).ToList();

        var entry = new PluginSyncPackage
        {
            PackageDigest = PluginSyncDigest.Package(described), AssemblyName = ExtensionName + ".dll",
            InstallDirectory = ExtensionName + ".20261218120000",
            Plugins = [new PluginSyncPluginIdentity { Name = ExtensionName, Version = "1.0.0" }],
            TotalBytes = described.Sum(f => f.Bytes), Files = described
        };

        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (path, bytes) in files)
            {
                using var stream = archive.CreateEntry(path, CompressionLevel.Fastest).Open();
                stream.Write(bytes);
            }

        return (entry, buffer.ToArray());
    }

    /// <summary>What the API recorded when an administrator approved every capability of the fixture.</summary>
    private async Task ApprovedOnTheApiAsync()
    {
        var approvals = Sp.GetRequiredService<IPluginApprovalService>();
        var read = PluginManifestReader.ReadFromAssembly(Path.Combine(_extension, ExtensionName + ".dll"));
        var package = PluginPackageDigest.Compute(_extension, out var problem);
        Assert.True(package is not null, problem);

        var admin = new PluginApprovalActor(1, "admin");
        var request = (await approvals.RegisterAsync(new PluginPackageCandidate(read.Manifest!, read.ManifestJson!,
            read.ManifestSha256!, package!, false, null, ExtensionName + ".20261218115959"), admin)).Request;
        await approvals.DecideAsync(request.InstallationId, new PluginApprovalDecision
        {
            ManifestSha256 = request.ManifestSha256, AcknowledgeUnsigned = true, AcknowledgeHighRisk = true,
            Decisions = request.Capabilities.Select(c => new PluginCapabilityDecisionInput { Capability = c.Capability, Grant = true }).ToList()
        }, admin);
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
}
