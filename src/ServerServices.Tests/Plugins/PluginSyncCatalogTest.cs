using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using JetBrains.Annotations;
using Model.Plugins;
using Serilog;
using ServerServices.Interfaces;
using ServerServices.Plugins;
using ServerServices.Services;
using ServerServices.Tests.Secrets;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Plugins;

/// <summary>
/// T395 (S57 Q2): the API's sync catalogue, built against the real <see cref="PluginsService"/> loading the built
/// <c>FixtureVaultPlugin</c> from a plugins root each case owns.
/// </summary>
[Collection(PluginDirectoryCollection.Name)]
[TestSubject(typeof(PluginSyncCatalog))]
public class PluginSyncCatalogTest : InMemoryServiceTestBase, IDisposable
{
    private const string AssemblyName = "FixtureVaultPlugin.dll";
    private const string Loaded = "FixtureVaultPlugin.20260101000000";

    private static readonly ILogger Log = new LoggerConfiguration().CreateLogger();

    private readonly string _pluginsRoot = Path.Combine(Path.GetTempPath(), "nr-sync-" + Guid.NewGuid().ToString("N"));
    private readonly string _fixtureSource = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PluginFixtures");
    private readonly IPluginsService _plugins;
    private readonly PluginSyncCatalog _catalog;

    public PluginSyncCatalogTest()
    {
        Assert.True(Directory.Exists(_fixtureSource), "The vault plugin fixture was not staged.");
        Directory.CreateDirectory(_pluginsRoot);
        Environment.SetEnvironmentVariable(PluginsService.PluginsPathEnvironmentVariable, _pluginsRoot);

        _plugins = GetService<IPluginsService>();
        _catalog = new PluginSyncCatalog(Log, _plugins);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(PluginsService.PluginsPathEnvironmentVariable, null);
        try
        {
            if (Directory.Exists(_pluginsRoot)) Directory.Delete(_pluginsRoot, recursive: true);
        }
        catch (Exception)
        {
            // A loaded plugin can hold its file open until the process ends.
        }

        GC.SuppressFinalize(this);
    }

    private string Install(string directory)
    {
        var destination = Path.Combine(_pluginsRoot, directory);
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(_fixtureSource))
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
        return destination;
    }

    private static string Sha256Of(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private async Task<PluginSyncManifest> LoadAndList()
    {
        await _plugins.LoadPluginsAsync();
        return await _catalog.GetManifestAsync();
    }

    // --- what is offered -------------------------------------------------------------------------------------------

    /// <summary>
    /// A directory whose zip could exceed the receiver's package cap is left out with a Warning. Offered, it made the API
    /// cut the stream at the cap and the job host download up to 100 MiB every interval without ever installing it.
    /// </summary>
    [Fact]
    public async Task ADirectoryWhoseArchiveCouldExceedThePackageCapIsNotOffered()
    {
        var events = new List<Serilog.Events.LogEvent>();
        var logger = new LoggerConfiguration().WriteTo.Sink(new EventSink(events)).CreateLogger();
        var directory = Install(Loaded);
        using (var payload = new FileStream(Path.Combine(directory, "payload.bin"), FileMode.CreateNew))
            payload.SetLength(PluginPackageInstaller.MaxPackageBytes); // sparse: under the 400 MiB expansion cap

        await _plugins.LoadPluginsAsync();
        var manifest = await new PluginSyncCatalog(logger, _plugins).GetManifestAsync();

        Assert.Empty(manifest.Packages);
        var warning = Assert.Single(events, e => e.Level == Serilog.Events.LogEventLevel.Warning);
        Assert.Contains(Loaded, warning.RenderMessage());
        Assert.Contains(PluginPackageInstaller.MaxPackageBytes.ToString(), warning.RenderMessage());
    }

    private sealed class EventSink(List<Serilog.Events.LogEvent> events) : Serilog.Core.ILogEventSink
    {
        public void Emit(Serilog.Events.LogEvent logEvent)
        {
            lock (events) events.Add(logEvent);
        }
    }

    /// <summary>
    /// A package refused by the policy, an uninstalled one, a staging one and one whose assembly fails to load are never
    /// offered; the loaded one is, with its plugin identity and signature state.
    /// </summary>
    [Fact]
    public async Task ListsOnlyDirectoriesTheHostLoaded()
    {
        Install(Loaded);
        File.WriteAllText(Path.Combine(Install("Uninstalled.1"), PluginPackageInstaller.UninstalledMarkerFile), "x");
        Install(PluginPackageInstaller.StagingDirectoryPrefix + "abc");
        var broken = Path.Combine(_pluginsRoot, "Broken.1");
        Directory.CreateDirectory(broken);
        File.WriteAllBytes(Path.Combine(broken, "BrokenPlugin.dll"), RandomNumberGenerator.GetBytes(512));

        var manifest = await LoadAndList();

        var package = Assert.Single(manifest.Packages);
        Assert.Equal(Loaded, package.InstallDirectory);
        Assert.Equal(AssemblyName, package.AssemblyName);
        var plugin = Assert.Single(package.Plugins);
        Assert.Equal("FixtureVaultPlugin", plugin.Name);
        Assert.Equal("1.0.0", plugin.Version);
        Assert.False(package.Signature.Signed);
        Assert.Equal(PluginSyncManifest.CurrentSchemaVersion, manifest.SchemaVersion);
    }

    [Fact]
    public async Task APackageTheSignaturePolicyRefusedIsNotOffered()
    {
        Install(Loaded);
        await GetService<ISettingsService>().SetConfigurationKeyValueAsync(PluginsService.RequireSignatureSetting, "true");

        var manifest = await LoadAndList();

        Assert.Empty(manifest.Packages);
        Assert.Empty(_plugins.GetLoadedDirectories());
    }

    /// <summary>Mirror all (S57 Q4): a disabled plugin is still offered; the enabled flag stays in the shared database.</summary>
    [Fact]
    public async Task ADisabledPluginIsStillOffered()
    {
        Install(Loaded);
        await _plugins.SetPluginEnabledStatusAsync("FixtureVaultPlugin", false);

        var manifest = await LoadAndList();

        Assert.Equal(Loaded, Assert.Single(manifest.Packages).InstallDirectory);
    }

    /// <summary>Every file, its SHA-256 and size, the total, and both digests recomputable from the listing.</summary>
    [Fact]
    public async Task ListsEveryFileWithItsHashAndSize()
    {
        var directory = Install(Loaded);
        Directory.CreateDirectory(Path.Combine(directory, "runtimes", "linux-x64"));
        File.WriteAllBytes(Path.Combine(directory, "runtimes", "linux-x64", "native.so"), RandomNumberGenerator.GetBytes(300));

        var manifest = await LoadAndList();
        var package = Assert.Single(manifest.Packages);

        var expected = Directory.GetFiles(directory, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(directory, f).Replace(Path.DirectorySeparatorChar, '/'))
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();
        Assert.Equal(expected, package.Files.Select(f => f.Path).ToList());
        Assert.Contains("runtimes/linux-x64/native.so", expected);

        foreach (var file in package.Files)
        {
            var path = Path.Combine(directory, file.Path.Replace('/', Path.DirectorySeparatorChar));
            Assert.Equal(Sha256Of(path), file.Sha256);
            Assert.Equal(new FileInfo(path).Length, file.Bytes);
        }

        Assert.Equal(package.Files.Sum(f => f.Bytes), package.TotalBytes);
        Assert.Equal(PluginSyncDigest.Package(package.Files), package.PackageDigest);
        Assert.Equal(PluginSyncDigest.Manifest([package.PackageDigest]), manifest.ManifestDigest);
        Assert.True(PluginSyncDigest.IsDigest(package.PackageDigest));
    }

    /// <summary>
    /// A directory the receiver would refuse, or one that could serve a file from outside it, is left out rather than
    /// breaking the whole manifest; a dot-file is skipped and its package still offered.
    /// </summary>
    [Fact]
    public async Task LeavesOutADirectoryTheReceiverWouldRefuseAndSkipsDotFiles()
    {
        var withDotFile = Install(Loaded);
        File.WriteAllText(Path.Combine(withDotFile, ".DS_Store"), "x");

        File.WriteAllText(Path.Combine(Install("WithContracts.1"), "Contracts.dll"), "x");
        File.WriteAllText(Path.Combine(Install("WithUnsafeName.1"), "bad name.txt"), "x");
        var outside = Path.Combine(_pluginsRoot, "..", "nr-outside-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(outside, "secret");
        File.CreateSymbolicLink(Path.Combine(Install("WithSymlink.1"), "linked.txt"), outside);
        File.Copy(Path.Combine(_fixtureSource, AssemblyName), Path.Combine(Install("TwoAssemblies.1"), "OtherPlugin.dll"));

        try
        {
            var manifest = await LoadAndList();

            var package = Assert.Single(manifest.Packages);
            Assert.Equal(Loaded, package.InstallDirectory);
            Assert.DoesNotContain(package.Files, f => f.Path.StartsWith('.'));
        }
        finally
        {
            File.Delete(outside);
        }
    }

    /// <summary>The wire names of schema 1 are the spec's, whatever JSON options the API or the receiver use.</summary>
    [Fact]
    public async Task TheManifestSerialisesAsSchemaOne()
    {
        Install(Loaded);
        var manifest = await LoadAndList();

        var json = System.Text.Json.JsonSerializer.Serialize(manifest);
        using var document = System.Text.Json.JsonDocument.Parse(json);
        var root = document.RootElement;

        Assert.Equal(["schemaVersion", "generatedAtUtc", "serverVersion", "credentialExpiresAtUtc", "manifestDigest", "packages"],
            root.EnumerateObject().Select(p => p.Name));
        var package = root.GetProperty("packages")[0];
        Assert.Equal(["packageDigest", "assemblyName", "installDirectory", "plugins", "totalBytes", "files", "signature"],
            package.EnumerateObject().Select(p => p.Name));
        Assert.Equal(["path", "sha256", "bytes"], package.GetProperty("files")[0].EnumerateObject().Select(p => p.Name));
        Assert.Equal(["name", "version"], package.GetProperty("plugins")[0].EnumerateObject().Select(p => p.Name));
        Assert.Equal(["signed", "thumbprint"], package.GetProperty("signature").EnumerateObject().Select(p => p.Name));
        Assert.EndsWith("Z", root.GetProperty("generatedAtUtc").GetString());

        var back = System.Text.Json.JsonSerializer.Deserialize<PluginSyncManifest>(json,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        Assert.Equal(manifest.ManifestDigest, back.ManifestDigest);
        Assert.Equal(manifest.Packages[0].Files.Select(f => (f.Path, f.Sha256, f.Bytes)),
            back.Packages[0].Files.Select(f => (f.Path, f.Sha256, f.Bytes)));
    }

    // --- digests -----------------------------------------------------------------------------------------------------

    private static List<PluginSyncFile> Files() =>
    [
        new() { Path = "A.dll", Sha256 = new string('A', 64), Bytes = 10 },
        new() { Path = "b/c.json", Sha256 = new string('B', 64), Bytes = 20 },
        new() { Path = "XPlugin.dll", Sha256 = new string('C', 64), Bytes = 30 }
    ];

    [Fact]
    public void PackageDigestChangesWhenAnyFileChanges()
    {
        var baseline = PluginSyncDigest.Package(Files());

        var hash = Files(); hash[1] = new PluginSyncFile { Path = "b/c.json", Sha256 = new string('D', 64), Bytes = 20 };
        var size = Files(); size[1] = new PluginSyncFile { Path = "b/c.json", Sha256 = new string('B', 64), Bytes = 21 };
        var path = Files(); path[1] = new PluginSyncFile { Path = "b/d.json", Sha256 = new string('B', 64), Bytes = 20 };
        var added = Files(); added.Add(new PluginSyncFile { Path = "e.txt", Sha256 = new string('E', 64), Bytes = 1 });
        var removed = Files(); removed.RemoveAt(0);

        foreach (var changed in new[] { hash, size, path, added, removed })
            Assert.NotEqual(baseline, PluginSyncDigest.Package(changed));

        Assert.Equal(baseline, PluginSyncDigest.Package(Files()));
        Assert.True(PluginSyncDigest.IsDigest(baseline));
    }

    [Fact]
    public async Task PackageDigestOfALoadedDirectoryChangesWhenAFileChanges()
    {
        var directory = Install(Loaded);
        var before = Assert.Single((await LoadAndList()).Packages).PackageDigest;

        File.AppendAllText(Path.Combine(directory, "FixtureVaultPlugin.deps.json"), " ");
        var after = Assert.Single((await LoadAndList()).Packages).PackageDigest;

        Assert.NotEqual(before, after);
    }

    [Fact]
    public void ManifestDigestIgnoresListingOrder()
    {
        var digests = new[] { new string('1', 64), new string('F', 64), new string('a', 64) };

        Assert.Equal(PluginSyncDigest.Manifest(digests), PluginSyncDigest.Manifest(digests.Reverse()));
        Assert.Equal(PluginSyncDigest.Package(Files()), PluginSyncDigest.Package(Enumerable.Reverse(Files())));
        Assert.NotEqual(PluginSyncDigest.Manifest(digests), PluginSyncDigest.Manifest(digests.Take(2)));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("abc", false)]
    [InlineData("../../etc/passwd", false)]
    [InlineData("0123456789abcdef0123456789ABCDEF0123456789abcdef0123456789abcdeg", false)]
    [InlineData("0123456789abcdef0123456789ABCDEF0123456789abcdef0123456789abcdef0", false)]
    [InlineData("0123456789abcdef0123456789ABCDEF0123456789abcdef0123456789abcdef", true)]
    public void ADigestIsExactly64HexCharacters(string? value, bool expected)
    {
        Assert.Equal(expected, PluginSyncDigest.IsDigest(value));
    }

    // --- caching and invalidation ------------------------------------------------------------------------------------

    [Fact]
    public async Task TheCatalogueIsCachedUntilTheNextLoadPass()
    {
        Install(Loaded);
        var first = await LoadAndList();

        File.AppendAllText(Path.Combine(Install("FixtureVaultPlugin.20260202000000"), "FixtureVaultPlugin.deps.json"), " ");
        Assert.Same(first, await _catalog.GetManifestAsync());

        await _plugins.LoadPluginsAsync();
        var second = await _catalog.GetManifestAsync();

        Assert.NotSame(first, second);
        Assert.Equal(2, second.Packages.Count);
    }

    /// <summary>Two loaded directories with identical content are one package: a digest names exactly one directory.</summary>
    [Fact]
    public async Task IdenticalDirectoriesAreOfferedOnce()
    {
        Install(Loaded);
        Install("FixtureVaultPlugin.20260202000000");

        var manifest = await LoadAndList();

        Assert.Equal(2, _plugins.GetLoadedDirectories().Count);
        Assert.Single(manifest.Packages);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EnablingOrDisablingAPluginInvalidatesTheCatalogue(bool enabled)
    {
        Install(Loaded);
        var first = await LoadAndList();

        await _plugins.SetPluginEnabledStatusAsync("FixtureVaultPlugin", enabled);

        Assert.NotSame(first, await _catalog.GetManifestAsync());
    }

    [Fact]
    public async Task AnUploadAndAnUninstallReachTheCatalogue()
    {
        var first = await LoadAndList();
        Assert.Empty(first.Packages);

        var zip = Path.Combine(Path.GetTempPath(), $"nr-sync-{Guid.NewGuid():N}.zip");
        try
        {
            ZipFile.CreateFromDirectory(_fixtureSource, zip);
            await using (var upload = File.OpenRead(zip))
                Assert.True((await _plugins.InstallPluginPackageAsync(upload, "FixtureVaultPlugin.zip")).Success);
        }
        finally
        {
            File.Delete(zip);
        }

        Assert.Equal(AssemblyName, Assert.Single((await _catalog.GetManifestAsync()).Packages).AssemblyName);

        Assert.True((await _plugins.UninstallPluginAsync("FixtureVaultPlugin")).Success);
        Assert.Empty((await _catalog.GetManifestAsync()).Packages);
    }

    [Fact]
    public async Task InvalidateForcesARebuild()
    {
        Install(Loaded);
        var first = await LoadAndList();

        _catalog.Invalidate();

        Assert.NotSame(first, await _catalog.GetManifestAsync());
    }

    // --- packages ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task FindsAPackageOnlyByACataloguedDigest()
    {
        var directory = Install(Loaded);
        var package = Assert.Single((await LoadAndList()).Packages);

        var found = await _catalog.FindPackageAsync(package.PackageDigest.ToLowerInvariant());
        Assert.NotNull(found);
        Assert.Equal(Path.GetFullPath(directory), Path.GetFullPath(found!.Directory));

        Assert.Null(await _catalog.FindPackageAsync(new string('0', 64)));
        Assert.Null(await _catalog.FindPackageAsync("../" + Loaded));
        Assert.Null(await _catalog.FindPackageAsync(null));
    }

    [Fact]
    public async Task AFileThatChangedSizeSinceCataloguingIsNotServed()
    {
        var directory = Install(Loaded);
        var first = await LoadAndList();
        var package = Assert.Single(first.Packages);

        File.AppendAllText(Path.Combine(directory, "FixtureVaultPlugin.deps.json"), "  ");

        Assert.Null(await _catalog.FindPackageAsync(package.PackageDigest));
        Assert.NotSame(first, await _catalog.GetManifestAsync());
    }

    /// <summary>
    /// The archive holds exactly the listed files with their bytes, written to a stream that only accepts asynchronous
    /// writes and cannot seek, as Kestrel's response body is.
    /// </summary>
    [Fact]
    public async Task ThePackageZipHoldsExactlyTheListedFiles()
    {
        var directory = Install(Loaded);
        File.WriteAllText(Path.Combine(directory, ".hidden"), "never served");
        var package = Assert.Single((await LoadAndList()).Packages);
        var source = await _catalog.FindPackageAsync(package.PackageDigest);

        var sink = new AsyncOnlyStream();
        await _catalog.WritePackageAsync(source!, sink);

        using var archive = new ZipArchive(new MemoryStream(sink.ToArray()), ZipArchiveMode.Read);
        Assert.Equal(package.Files.Select(f => f.Path).OrderBy(p => p, StringComparer.Ordinal),
            archive.Entries.Select(e => e.FullName).OrderBy(p => p, StringComparer.Ordinal));

        foreach (var entry in archive.Entries)
        {
            using var content = new MemoryStream();
            await using (var read = entry.Open()) await read.CopyToAsync(content);
            var listed = package.Files.Single(f => f.Path == entry.FullName);
            Assert.Equal(listed.Bytes, content.Length);
            Assert.Equal(listed.Sha256, Convert.ToHexString(SHA256.HashData(content.ToArray())));
        }
    }

    /// <summary>A listed file swapped for a link after cataloguing is never followed: the write fails.</summary>
    [Fact]
    public async Task WritingAPackageWhoseFileBecameALinkFails()
    {
        var directory = Install(Loaded);
        var package = Assert.Single((await LoadAndList()).Packages);
        var source = await _catalog.FindPackageAsync(package.PackageDigest);

        var deps = Path.Combine(directory, "FixtureVaultPlugin.deps.json");
        var outside = Path.Combine(Path.GetTempPath(), $"nr-outside-{Guid.NewGuid():N}.json");
        File.Copy(deps, outside);
        File.Delete(deps);
        File.CreateSymbolicLink(deps, outside);

        try
        {
            await Assert.ThrowsAsync<PluginSyncPackageUnavailableException>(() =>
                _catalog.WritePackageAsync(source!, new AsyncOnlyStream()));
        }
        finally
        {
            File.Delete(outside);
        }
    }

    [Fact]
    public async Task WritingAPackageWhoseFileShrankFails()
    {
        var directory = Install(Loaded);
        var package = Assert.Single((await LoadAndList()).Packages);
        var source = await _catalog.FindPackageAsync(package.PackageDigest);

        File.WriteAllText(Path.Combine(directory, "FixtureVaultPlugin.deps.json"), "{}");

        await Assert.ThrowsAsync<PluginSyncPackageUnavailableException>(() =>
            _catalog.WritePackageAsync(source!, new AsyncOnlyStream()));
    }

    /// <summary>
    /// The receiver downloads with <see cref="PluginSyncLimits.MaxArchiveBytes"/> as its cap, so the archive of an
    /// incompressible package must fit it.
    /// </summary>
    [Fact]
    public async Task ThePackageZipFitsItsArchiveBound()
    {
        var directory = Install(Loaded);
        for (var i = 0; i < 40; i++)
            File.WriteAllBytes(Path.Combine(directory, $"random{i}.bin"), RandomNumberGenerator.GetBytes(i == 0 ? 1_500_000 : i));
        var package = Assert.Single((await LoadAndList()).Packages);

        var sink = new AsyncOnlyStream();
        await _catalog.WritePackageAsync((await _catalog.FindPackageAsync(package.PackageDigest))!, sink);

        Assert.InRange(sink.ToArray().LongLength, 1, PluginSyncLimits.MaxArchiveBytes(package));
        Assert.Equal(PluginPackageInstaller.MaxPackageBytes,
            PluginSyncLimits.MaxArchiveBytes(new PluginSyncPackage { TotalBytes = PluginPackageInstaller.MaxPackageBytes }));
    }

    /// <summary>The API stops writing at the bound, whatever the listing claims: never more than the receiver accepts.</summary>
    [Fact]
    public async Task WritingStopsAtTheArchiveBound()
    {
        var directory = Install(Loaded);
        File.WriteAllBytes(Path.Combine(directory, "big.bin"), RandomNumberGenerator.GetBytes(200_000));
        var source = (await _catalog.FindPackageAsync(Assert.Single((await LoadAndList()).Packages).PackageDigest))!;

        var understated = new PluginSyncPackageSource(new PluginSyncPackage
        {
            PackageDigest = source.Package.PackageDigest, Files = source.Package.Files, TotalBytes = 1
        }, source.Directory);

        await Assert.ThrowsAsync<PluginSyncPackageUnavailableException>(() =>
            _catalog.WritePackageAsync(understated, new AsyncOnlyStream()));
    }

    /// <summary>Accepts only asynchronous writes, cannot seek, and keeps what it was given.</summary>
    private sealed class AsyncOnlyStream : Stream
    {
        private readonly MemoryStream _inner = new();

        public byte[] ToArray() => _inner.ToArray();

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count) =>
            throw new InvalidOperationException("Synchronous writes are not allowed.");

        public override void Write(ReadOnlySpan<byte> buffer) =>
            throw new InvalidOperationException("Synchronous writes are not allowed.");

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
            _inner.WriteAsync(buffer, offset, count, ct);

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) =>
            _inner.WriteAsync(buffer, ct);

        public override void Flush() => throw new InvalidOperationException("Synchronous flush is not allowed.");
        public override Task FlushAsync(CancellationToken ct) => Task.CompletedTask;
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
