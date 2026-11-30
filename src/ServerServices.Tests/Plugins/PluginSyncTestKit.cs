using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Model.Plugins;
using ServerServices.Interfaces;
using ServerServices.Plugins;
using ServerServices.Security;

namespace ServerServices.Tests.Plugins;

/// <summary>
/// One sync package as the API would serve it: its files, its manifest entry (digests computed with the shared
/// <see cref="PluginSyncDigest"/>), and its zip, with hooks to tamper with either side.
/// </summary>
internal sealed class SyncPackage
{
    public SortedDictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);

    public string AssemblyName { get; init; } = "FixtureVaultPlugin.dll";

    public string PluginName { get; init; } = "FixtureVaultPlugin";

    public string InstallDirectory { get; init; } = "FixtureVaultPlugin.20260101000000";

    /// <summary>The built vault plugin fixture, plus any <paramref name="extra"/> files (a different version).</summary>
    public static SyncPackage FromFixture(params (string Path, string Content)[] extra)
    {
        var source = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PluginFixtures");
        var package = new SyncPackage();
        foreach (var file in Directory.GetFiles(source))
            package.Files[Path.GetFileName(file)] = File.ReadAllBytes(file);
        foreach (var (path, content) in extra) package.Files[path] = Encoding.UTF8.GetBytes(content);
        return package;
    }

    /// <summary>A package whose assembly is arbitrary bytes: the receiver installs it without loading it.</summary>
    public static SyncPackage Synthetic(string assemblyName, string pluginName, int size = 2048)
    {
        var package = new SyncPackage
        {
            AssemblyName = assemblyName,
            PluginName = pluginName,
            InstallDirectory = Path.GetFileNameWithoutExtension(assemblyName) + ".20260101000000"
        };
        // No deps.json beside it: a stub one next to an assembly the loader rejects crashed the test host (SIGSEGV).
        package.Files[assemblyName] = Encoding.ASCII.GetBytes(new string('x', size));
        package.Files["README.txt"] = Encoding.UTF8.GetBytes(pluginName);
        return package;
    }

    /// <summary>Adds a detached signature by <paramref name="signer"/> over the assembly, as the API would hold it.</summary>
    public SyncPackage SignWith(X509Certificate2 signer)
    {
        using var key = signer.GetRSAPrivateKey()!;
        var digest = SHA256.HashData(Files[AssemblyName]);
        Files[AssemblyName + PluginSignatureVerifier.SignatureExtension] =
            key.SignHash(digest, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        Files[AssemblyName + PluginSignatureVerifier.CertificateExtension] = signer.RawData;
        return this;
    }

    public static X509Certificate2 NewSigner(string subject = "CN=NetRisk Test Publisher")
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
    }

    public static string Thumbprint(X509Certificate2 certificate) =>
        Convert.ToHexString(SHA256.HashData(certificate.RawData));

    public PluginSyncPackage Describe(string? installDirectory = null)
    {
        var files = Files.Select(f => new PluginSyncFile
        {
            Path = f.Key,
            Sha256 = Convert.ToHexString(SHA256.HashData(f.Value)),
            Bytes = f.Value.LongLength
        }).ToList();

        return new PluginSyncPackage
        {
            PackageDigest = PluginSyncDigest.Package(files),
            AssemblyName = AssemblyName,
            InstallDirectory = installDirectory ?? InstallDirectory,
            Plugins = [new PluginSyncPluginIdentity { Name = PluginName, Version = "1.0.0" }],
            TotalBytes = files.Sum(f => f.Bytes),
            Files = files
        };
    }

    /// <summary>The package's zip; <paramref name="tamper"/> may add, replace or drop entries before it is closed.</summary>
    public byte[] Zip(Action<ZipArchive, IReadOnlyDictionary<string, byte[]>>? tamper = null,
        IEnumerable<string>? omit = null)
    {
        var skip = new HashSet<string>(omit ?? [], StringComparer.Ordinal);
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, bytes) in Files)
            {
                if (skip.Contains(path)) continue;
                AddEntry(archive, path, bytes);
            }

            tamper?.Invoke(archive, Files);
        }

        return buffer.ToArray();
    }

    public static ZipArchiveEntry AddEntry(ZipArchive archive, string name, byte[] bytes)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Fastest);
        using var stream = entry.Open();
        stream.Write(bytes);
        return entry;
    }
}

internal static class SyncManifests
{
    public static PluginSyncManifest Of(params PluginSyncPackage[] packages) => new()
    {
        GeneratedAtUtc = new DateTime(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc),
        ServerVersion = "2.51.1",
        CredentialExpiresAtUtc = new DateTime(2027, 5, 1, 0, 0, 0, DateTimeKind.Utc),
        ManifestDigest = PluginSyncDigest.Manifest(packages.Select(p => p.PackageDigest)),
        Packages = packages.ToList()
    };

    public static string Json(PluginSyncManifest manifest) => JsonSerializer.Serialize(manifest);
}

/// <summary>Hands out scripted credential readings, counting how often it was asked.</summary>
internal sealed class FakePluginSyncCredentialSource : IPluginSyncCredentialSource
{
    public const string Token = "nrk_TESTKEY01_s3cr3t-sync-token-value-that-must-never-be-logged";

    public Queue<PluginSyncCredential> Next { get; } = new();

    public PluginSyncCredential Current { get; set; } = PluginSyncCredential.Usable(Token, "TESTKEY01", "MK-1");

    public int Reads { get; private set; }

    public Task<PluginSyncCredential> ReadAsync(CancellationToken ct = default)
    {
        Reads++;
        return Task.FromResult(Next.Count > 0 ? Next.Dequeue() : Current);
    }
}

internal sealed class MemoryPluginSyncStatusStore : IPluginSyncStatusStore
{
    public List<PluginSyncStatus> Written { get; } = [];

    public PluginSyncStatus Last => Written[^1];

    public Task WriteAsync(PluginSyncStatus status, CancellationToken ct = default)
    {
        Written.Add(JsonSerializer.Deserialize<PluginSyncStatus>(JsonSerializer.Serialize(status))!);
        return Task.CompletedTask;
    }

    public Task<PluginSyncStatus?> ReadAsync(string hostId, CancellationToken ct = default) =>
        Task.FromResult(Written.LastOrDefault(s => s.HostId == hostId));

    public Task<List<PluginSyncStatus>> ListAsync(CancellationToken ct = default) =>
        Task.FromResult(Written.GroupBy(s => s.HostId).Select(g => g.Last()).ToList());
}
