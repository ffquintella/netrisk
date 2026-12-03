using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using JetBrains.Annotations;
using Model.Plugins;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using ServerServices.Http;
using ServerServices.Interfaces;
using ServerServices.Plugins;
using ServerServices.Services;
using ServerServices.Tests.Mock;
using ServerServices.Tests.Secrets;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Plugins;

/// <summary>
/// T398 (S57 Q2, Q3, Q6): the plugin sync receiver against a fake <see cref="IOutboundHttpClient"/> serving real
/// packages built from the <c>FixtureVaultPlugin</c>, into a plugins root each case owns. Nothing reaches a network.
/// </summary>
[Collection(PluginDirectoryCollection.Name)]
[TestSubject(typeof(PluginSyncReceiver))]
public class PluginSyncReceiverTest : InMemoryServiceTestBase, IDisposable
{
    private const string ApiUrl = "https://api.netrisk.test:5443";
    private const string ManifestPath = "/plugins/sync/manifest";

    private readonly string _parent = Path.Combine(Path.GetTempPath(), "nr-recv-" + Guid.NewGuid().ToString("N"));
    private readonly string _root;
    private readonly FakeOutboundHttpClient _http = new();
    private readonly FakePluginSyncCredentialSource _credentials = new();
    private readonly MemoryPluginSyncStatusStore _store = new();
    private readonly PluginSyncReceiverState _state = new();
    private readonly StoppedClock _clock = new(new DateTimeOffset(2026, 11, 30, 10, 0, 0, TimeSpan.Zero));
    private readonly List<LogEvent> _events = [];
    private readonly ILogger _logger;

    public PluginSyncReceiverTest()
    {
        _root = Path.Combine(_parent, "Plugins");
        Directory.CreateDirectory(_root);
        _logger = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(new CollectingSink(_events)).CreateLogger();
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(PluginsService.PluginsPathEnvironmentVariable, null);
        try
        {
            if (Directory.Exists(_parent)) Directory.Delete(_parent, recursive: true);
        }
        catch (Exception)
        {
            // A loaded plugin can hold its file open until the process ends.
        }

        GC.SuppressFinalize(this);
    }

    // --- harness ---------------------------------------------------------------------------------------------------

    private PluginSyncReceiver Receiver(ISettingsService? settings = null, IPluginsService? plugins = null,
        LeafCertificatePins? pins = null, string apiUrl = ApiUrl) =>
        new(_logger, _http, _credentials, settings ?? GetService<ISettingsService>(), _store, _state,
            new PluginSyncReceiverOptions { ApiUrl = apiUrl, PluginsRoot = _root, CertificatePins = pins },
            _clock, plugins);

    private void ServeManifest(PluginSyncManifest manifest) =>
        ServeManifestResponse(new OutboundHttpResponse
        {
            StatusCode = 200, Body = SyncManifests.Json(manifest),
            Headers = { ["etag"] = PluginSyncDigest.ETag(manifest.ManifestDigest) }
        });

    private void ServeManifestResponse(OutboundHttpResponse response)
    {
        _http.Rules.Clear();
        _http.Rules.Add((r => r.Url.EndsWith(ManifestPath, StringComparison.Ordinal), response));
    }

    private void ServeManifestStatus(int status, string? retryAfter = null)
    {
        var response = new OutboundHttpResponse { StatusCode = status, TransportError = status == 0 ? "refused" : null };
        if (retryAfter is not null) response.Headers["retry-after"] = retryAfter;
        ServeManifestResponse(response);
    }

    private void ServePackage(PluginSyncPackage package, byte[] zip) => _http.DownloadRuleFor(package.PackageDigest, zip);

    /// <summary>Installs <paramref name="package"/> through a first, successful pass.</summary>
    private async Task<string> InstallFirst(SyncPackage package)
    {
        var described = package.Describe();
        ServeManifest(SyncManifests.Of(described));
        ServePackage(described, package.Zip());
        await Receiver().SyncAsync();
        return Assert.Single(SyncedDirectories());
    }

    /// <summary>Directories the receiver committed and has not marked uninstalled.</summary>
    private string[] SyncedDirectories() => Directory.GetDirectories(_root)
        .Where(PluginSyncMarker.IsPresent)
        .Where(d => !File.Exists(Path.Combine(d, PluginPackageInstaller.UninstalledMarkerFile)))
        .ToArray();

    /// <summary>What the loader would load: no staging prefix, no uninstalled marker, a top-level *Plugin.dll.</summary>
    private string[] LoadableDirectories() => Directory.GetDirectories(_root)
        .Where(d => !PluginPackageInstaller.IsStagingDirectory(d))
        .Where(d => !File.Exists(Path.Combine(d, PluginPackageInstaller.UninstalledMarkerFile)))
        .Where(d => Directory.GetFiles(d, "*" + PluginPackageInstaller.PluginAssemblySuffix).Length > 0)
        .ToArray();

    private void AssertNoStagingLeft()
    {
        Assert.DoesNotContain(Directory.GetDirectories(_root), PluginPackageInstaller.IsStagingDirectory);
        Assert.Empty(Directory.GetFiles(_root, OutboundHttpClient.PartialDownloadPrefix + "*", SearchOption.AllDirectories));
    }

    private string[] EverythingUnderParent() =>
        Directory.GetFileSystemEntries(_parent, "*", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(_parent, p)).OrderBy(p => p, StringComparer.Ordinal).ToArray();

    private PluginSyncPackageStatus StatusOf(string digest) =>
        Assert.Single(_store.Last.Packages, p => p.PackageDigest == digest);

    private IEnumerable<LogEvent> Errors => _events.Where(e => e.Level == LogEventLevel.Error);

    private string AllLogText() => string.Join("\n", _events.Select(e =>
        e.RenderMessage() + " " + string.Join(" ", e.Properties.Select(p => p.Value.ToString())) +
        " " + e.Exception));

    // --- happy path and mirror-all ---------------------------------------------------------------------------------

    [Fact]
    public async Task InstallsAVerifiedPackageIntoAUniqueDirectoryWithAMarker()
    {
        var package = SyncPackage.FromFixture();
        var described = package.Describe();
        ServeManifest(SyncManifests.Of(described));
        ServePackage(described, package.Zip());

        var status = await Receiver().SyncAsync();

        var directory = Assert.Single(SyncedDirectories());
        Assert.StartsWith("FixtureVaultPlugin.", Path.GetFileName(directory));
        Assert.Equal(described.PackageDigest, PluginSyncMarker.TryRead(directory)!.PackageDigest);
        foreach (var (path, bytes) in package.Files)
            Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(directory, path)));
        AssertNoStagingLeft();

        Assert.Equal(PluginSyncOutcomes.Synced, status.Outcome);
        Assert.Equal(described.PackageDigest, StatusOf(described.PackageDigest).PackageDigest);
        Assert.Equal(PluginSyncPackageStates.Synced, StatusOf(described.PackageDigest).State);
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, status.LastSuccessUtc);
        Assert.Equal("backgroundjobs", status.HostId);

        var request = Assert.Single(_http.Requests);
        Assert.Equal(PluginSyncLimits.MaxManifestBytes, request.MaxResponseBytes);
        Assert.Equal(PluginSyncLimits.MaxArchiveBytes(described), Assert.Single(_http.Downloads).MaxBytes);
    }

    /// <summary>Mirror all (S57 Q4): the API-only FaceID package is installed like any other; there is no filter.</summary>
    [Fact]
    public async Task InstallsEveryPackageTheManifestLists()
    {
        var vault = SyncPackage.FromFixture();
        var faceId = SyncPackage.Synthetic("FaceIdFixturePlugin.dll", "FaceIdFixture");
        var vaultEntry = vault.Describe();
        var faceEntry = faceId.Describe();
        ServeManifest(SyncManifests.Of(vaultEntry, faceEntry));
        ServePackage(vaultEntry, vault.Zip());
        ServePackage(faceEntry, faceId.Zip());

        await Receiver().SyncAsync();

        Assert.Equal(2, SyncedDirectories().Length);
        Assert.Contains(SyncedDirectories(), d => File.Exists(Path.Combine(d, "FaceIdFixturePlugin.dll")));
        Assert.Equal(PluginSyncPackageStates.Synced, StatusOf(faceEntry.PackageDigest).State);
    }

    [Fact]
    public async Task ADisabledPluginIsCopiedAndStaysDisabled()
    {
        var settings = GetService<ISettingsService>();
        await settings.SetConfigurationKeyValueAsync("Plugin_FixtureVaultPlugin_Enabled", "false");

        await InstallFirst(SyncPackage.FromFixture());

        Assert.Equal("false", await settings.GetConfigurationKeyValueAsync("Plugin_FixtureVaultPlugin_Enabled"));
    }

    /// <summary>A package the job host cannot load is reported, and a later pass does not download it again.</summary>
    [Fact]
    public async Task APluginThatFailsToLoadIsReportedAsLoadFailedAndNotDownloadedAgain()
    {
        Environment.SetEnvironmentVariable(PluginsService.PluginsPathEnvironmentVariable, _root);
        var plugins = GetService<IPluginsService>();
        var good = SyncPackage.FromFixture();
        var broken = SyncPackage.Synthetic("BrokenFixturePlugin.dll", "BrokenFixture");
        var goodEntry = good.Describe();
        var brokenEntry = broken.Describe();
        var manifest = SyncManifests.Of(goodEntry, brokenEntry);
        ServeManifest(manifest);
        ServePackage(goodEntry, good.Zip());
        ServePackage(brokenEntry, broken.Zip());

        await Receiver(plugins: plugins).SyncAsync();

        Assert.Equal(PluginSyncPackageStates.Synced, StatusOf(goodEntry.PackageDigest).State);
        Assert.Equal(PluginSyncPackageStates.LoadFailed, StatusOf(brokenEntry.PackageDigest).State);

        _clock.Advance(TimeSpan.FromMinutes(5));
        ServeManifest(manifest);
        await Receiver(plugins: plugins).SyncAsync();

        Assert.Equal(2, _http.Downloads.Count);
        Assert.Equal(PluginSyncPackageStates.LoadFailed, StatusOf(brokenEntry.PackageDigest).State);
    }

    /// <summary>The API's real catalogue and package writer, and the receiver, agree on the wire and the digests.</summary>
    [Fact]
    public async Task InstallsWhatTheRealApiCatalogueServes()
    {
        var apiRoot = Path.Combine(_parent, "ApiPlugins");
        var apiDirectory = Path.Combine(apiRoot, "FixtureVaultPlugin.20260101000000");
        Directory.CreateDirectory(apiDirectory);
        foreach (var (path, bytes) in SyncPackage.FromFixture().Files)
            File.WriteAllBytes(Path.Combine(apiDirectory, path), bytes);
        Environment.SetEnvironmentVariable(PluginsService.PluginsPathEnvironmentVariable, apiRoot);
        var apiPlugins = GetService<IPluginsService>();
        await apiPlugins.LoadPluginsAsync();
        var catalog = new PluginSyncCatalog(_logger, apiPlugins);
        var manifest = await catalog.GetManifestAsync();
        var source = await catalog.FindPackageAsync(Assert.Single(manifest.Packages).PackageDigest);
        using var zip = new MemoryStream();
        await catalog.WritePackageAsync(source!, zip);
        ServeManifest(manifest);
        ServePackage(manifest.Packages[0], zip.ToArray());

        await Receiver().SyncAsync();

        var directory = Assert.Single(SyncedDirectories());
        Assert.Equal(File.ReadAllBytes(Path.Combine(apiDirectory, "FixtureVaultPlugin.dll")),
            File.ReadAllBytes(Path.Combine(directory, "FixtureVaultPlugin.dll")));
    }

    /// <summary>The manifest's <c>installDirectory</c> is informational; the name comes from the archive's assembly.</summary>
    [Fact]
    public async Task DerivesTheDirectoryFromTheArchiveNotTheManifest()
    {
        var package = SyncPackage.FromFixture();
        var described = package.Describe(installDirectory: "../../escaped");
        ServeManifest(SyncManifests.Of(described));
        ServePackage(described, package.Zip());

        await Receiver().SyncAsync();

        Assert.StartsWith("FixtureVaultPlugin.", Path.GetFileName(Assert.Single(SyncedDirectories())));
        Assert.Equal(["Plugins"], Directory.GetFileSystemEntries(_parent).Select(Path.GetFileName));
    }

    // --- integrity -------------------------------------------------------------------------------------------------

    /// <summary>[R] Tamper: one flipped byte refuses the package; the previous copy serves and no staging is left.</summary>
    [Fact]
    public async Task RefusesAPackageWhoseFileHashDoesNotMatch()
    {
        var previous = await InstallFirst(SyncPackage.FromFixture());
        var next = SyncPackage.FromFixture(("README.txt", "version 2"));
        var described = next.Describe();
        var tampered = next.Files["FixtureVaultPlugin.dll"].ToArray();
        tampered[tampered.Length / 2] ^= 0xFF;
        ServeManifest(SyncManifests.Of(described));
        ServePackage(described, next.Zip((archive, _) => SyncPackage.AddEntry(archive, "FixtureVaultPlugin.dll", tampered),
            omit: ["FixtureVaultPlugin.dll"]));

        await Receiver().SyncAsync();

        Assert.Equal([previous], SyncedDirectories());
        AssertNoStagingLeft();
        var refused = StatusOf(described.PackageDigest);
        Assert.Equal(PluginSyncPackageStates.Refused, refused.State);
        Assert.Contains("FixtureVaultPlugin.dll", refused.Detail);
        Assert.Contains(Errors, e => e.RenderMessage().Contains("refused", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("extra")]
    [InlineData("missing")]
    [InlineData("directory")]
    [InlineData("duplicate")]
    public async Task RefusesAnArchiveWithAnUnlistedOrMissingEntry(string variant)
    {
        var package = SyncPackage.FromFixture();
        var described = package.Describe();
        var zip = variant switch
        {
            "extra" => package.Zip((a, _) => SyncPackage.AddEntry(a, "unlisted.dll", [1, 2, 3])),
            "missing" => package.Zip(omit: ["FixtureVaultPlugin.deps.json"]),
            "directory" => package.Zip((a, _) => a.CreateEntry("runtimes/")),
            _ => package.Zip((a, files) => SyncPackage.AddEntry(a, "FixtureVaultPlugin.deps.json", files["FixtureVaultPlugin.deps.json"]))
        };
        ServeManifest(SyncManifests.Of(described));
        ServePackage(described, zip);

        await Receiver().SyncAsync();

        Assert.Empty(LoadableDirectories());
        AssertNoStagingLeft();
        Assert.Equal(PluginSyncPackageStates.Refused, StatusOf(described.PackageDigest).State);
    }

    /// <summary>[R] Hostile entry names in the archive: refused before anything is written outside staging.</summary>
    [Theory]
    [InlineData("../x")]
    [InlineData("/etc/x")]
    [InlineData("C:\\x")]
    [InlineData("a/../../b")]
    [InlineData("Contracts.dll")]
    public async Task RefusesTraversalAbsoluteAndUnsafeEntryNames(string hostile)
    {
        var package = SyncPackage.FromFixture();
        var described = package.Describe();
        ServeManifest(SyncManifests.Of(described));
        ServePackage(described, package.Zip((a, _) => SyncPackage.AddEntry(a, hostile, [1, 2, 3])));

        await Receiver().SyncAsync();

        Assert.Empty(LoadableDirectories());
        Assert.Equal(["Plugins"], EverythingUnderParent());
        Assert.Equal(PluginSyncPackageStates.Refused, StatusOf(described.PackageDigest).State);
    }

    /// <summary>[R] The same names in the manifest reject the whole manifest before any download.</summary>
    [Theory]
    [InlineData("../x")]
    [InlineData("/etc/x")]
    [InlineData("C:\\x")]
    [InlineData("a/../../b")]
    [InlineData("Contracts.dll")]
    [InlineData("a//b")]
    public async Task RefusesAManifestThatListsAnUnsafePath(string hostile)
    {
        var package = SyncPackage.FromFixture();
        package.Files[hostile] = [1, 2, 3];
        var described = package.Describe();
        ServeManifest(SyncManifests.Of(described));
        ServePackage(described, package.Zip());

        var status = await Receiver().SyncAsync();

        Assert.Empty(_http.Downloads);
        Assert.Equal(["Plugins"], EverythingUnderParent());
        Assert.Equal(PluginSyncOutcomes.Failed, status.Outcome);
        Assert.NotNull(status.LastError);
    }

    [Fact]
    public async Task RefusesASymbolicLinkEntry()
    {
        var package = SyncPackage.FromFixture();
        package.Files["link.txt"] = Encoding.UTF8.GetBytes("/etc/passwd");
        var described = package.Describe();
        ServeManifest(SyncManifests.Of(described));
        ServePackage(described, package.Zip((a, files) =>
        {
            var link = SyncPackage.AddEntry(a, "link.txt", files["link.txt"]);
            link.ExternalAttributes = unchecked((int)0xA1FF0000);
        }, omit: ["link.txt"]));

        await Receiver().SyncAsync();

        Assert.Empty(LoadableDirectories());
        Assert.Contains("link", StatusOf(described.PackageDigest).Detail, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Bounded extraction: an entry with more bytes than the manifest lists is cut at the bound and refused.</summary>
    [Fact]
    public async Task RefusesAnEntryLargerThanTheManifestSays()
    {
        var package = SyncPackage.FromFixture();
        var described = package.Describe();
        var bigger = package.Files["FixtureVaultPlugin.deps.json"].Concat(new byte[4096]).ToArray();
        ServeManifest(SyncManifests.Of(described));
        ServePackage(described, package.Zip((a, _) => SyncPackage.AddEntry(a, "FixtureVaultPlugin.deps.json", bigger),
            omit: ["FixtureVaultPlugin.deps.json"]));

        await Receiver().SyncAsync();

        Assert.Empty(LoadableDirectories());
        AssertNoStagingLeft();
        Assert.Contains("larger", StatusOf(described.PackageDigest).Detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RefusesAnArchiveLargerThanItsManifestAllows()
    {
        var package = SyncPackage.FromFixture();
        var described = package.Describe();
        var oversized = new byte[PluginSyncLimits.MaxArchiveBytes(described) + 1];
        ServeManifest(SyncManifests.Of(described));
        ServePackage(described, oversized);

        await Receiver().SyncAsync();

        Assert.Equal(PluginSyncLimits.MaxArchiveBytes(described), Assert.Single(_http.Downloads).MaxBytes);
        Assert.Empty(LoadableDirectories());
        AssertNoStagingLeft();
        Assert.Equal(PluginSyncPackageStates.Refused, StatusOf(described.PackageDigest).State);
    }

    /// <summary>Caps apply to the manifest before any download (S57 Q2).</summary>
    [Theory]
    [InlineData("packages")]
    [InlineData("body")]
    [InlineData("files")]
    [InlineData("bytes")]
    [InlineData("schema")]
    [InlineData("assemblies")]
    public async Task RefusesAManifestOverTheCaps(string cap)
    {
        var fixture = SyncPackage.FromFixture();
        PluginSyncManifest manifest;
        string? body = null;
        switch (cap)
        {
            case "packages":
                manifest = SyncManifests.Of(Enumerable.Range(0, PluginSyncLimits.MaxPackages + 1)
                    .Select(i => SyncPackage.Synthetic($"P{i}Plugin.dll", $"P{i}", 16).Describe()).ToArray());
                break;
            case "files":
                var many = SyncPackage.Synthetic("ManyPlugin.dll", "Many", 16);
                for (var i = 0; i < PluginPackageInstaller.MaxEntries; i++) many.Files[$"f{i}.txt"] = [1];
                manifest = SyncManifests.Of(many.Describe());
                break;
            case "bytes":
                var described = fixture.Describe();
                var huge = new PluginSyncFile { Path = "huge.bin", Sha256 = new string('A', 64), Bytes = PluginPackageInstaller.MaxUncompressedBytes };
                var files = described.Files.Append(huge).OrderBy(f => f.Path, StringComparer.Ordinal).ToList();
                var package = new PluginSyncPackage
                {
                    PackageDigest = PluginSyncDigest.Package(files), AssemblyName = described.AssemblyName,
                    InstallDirectory = described.InstallDirectory, Plugins = described.Plugins,
                    TotalBytes = files.Sum(f => f.Bytes), Files = files
                };
                manifest = SyncManifests.Of(package);
                break;
            case "schema":
                manifest = SyncManifests.Of(fixture.Describe());
                body = SyncManifests.Json(manifest).Replace("\"schemaVersion\":1", "\"schemaVersion\":2");
                break;
            case "assemblies":
                fixture.Files["SecondPlugin.dll"] = [1, 2, 3];
                manifest = SyncManifests.Of(fixture.Describe());
                break;
            default:
                manifest = SyncManifests.Of(fixture.Describe());
                body = SyncManifests.Json(manifest) + new string(' ', (int)PluginSyncLimits.MaxManifestBytes);
                break;
        }

        ServeManifestResponse(new OutboundHttpResponse { StatusCode = 200, Body = body ?? SyncManifests.Json(manifest) });

        var status = await Receiver().SyncAsync();

        Assert.Empty(_http.Downloads);
        Assert.Empty(LoadableDirectories());
        Assert.Equal(PluginSyncOutcomes.Failed, status.Outcome);
    }

    [Theory]
    [InlineData("manifest")]
    [InlineData("package")]
    [InlineData("malformed")]
    public async Task RefusesAManifestWhoseDigestDoesNotMatch(string which)
    {
        var package = SyncPackage.FromFixture();
        var described = package.Describe();
        var manifest = SyncManifests.Of(described);
        var body = which switch
        {
            "manifest" => SyncManifests.Json(manifest).Replace(manifest.ManifestDigest, new string('0', 64)),
            "package" => SyncManifests.Json(manifest).Replace(described.Files[0].Sha256, new string('B', 64)),
            _ => "{ \"schemaVersion\": 1, \"packages\": [ "
        };
        ServeManifestResponse(new OutboundHttpResponse { StatusCode = 200, Body = body });
        ServePackage(described, package.Zip());

        var status = await Receiver().SyncAsync();

        Assert.Empty(_http.Downloads);
        Assert.Empty(LoadableDirectories());
        Assert.Equal(PluginSyncOutcomes.Failed, status.Outcome);
        Assert.Single(Errors);
    }

    // --- signature policy ------------------------------------------------------------------------------------------

    /// <summary>[R] The policy holds on the receiver: an unsigned newer copy is refused and the previous copy serves.</summary>
    [Fact]
    public async Task RefusesAnUnsignedPackageWhenThePolicyRequiresASignature()
    {
        var previous = await InstallFirst(SyncPackage.FromFixture());
        await GetService<ISettingsService>().SetConfigurationKeyValueAsync(PluginsService.RequireSignatureSetting, "true");
        var next = SyncPackage.FromFixture(("README.txt", "version 2"));
        var described = next.Describe();
        _clock.Advance(TimeSpan.FromMinutes(5));
        ServeManifest(SyncManifests.Of(described));
        ServePackage(described, next.Zip());

        await Receiver().SyncAsync();

        Assert.Equal([previous], SyncedDirectories());
        AssertNoStagingLeft();
        Assert.Equal(PluginSyncPackageStates.Refused, StatusOf(described.PackageDigest).State);
        Assert.Contains("signature", StatusOf(described.PackageDigest).Detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RefusesAPackageFromAnUntrustedPublisher()
    {
        using var signer = SyncPackage.NewSigner();
        using var other = SyncPackage.NewSigner("CN=Someone Else");
        var settings = GetService<ISettingsService>();
        await settings.SetConfigurationKeyValueAsync(PluginsService.RequireSignatureSetting, "true");
        await settings.SetConfigurationKeyValueAsync(PluginsService.TrustedPublishersSetting, SyncPackage.Thumbprint(other));
        var package = SyncPackage.FromFixture().SignWith(signer);
        var described = package.Describe();
        ServeManifest(SyncManifests.Of(described));
        ServePackage(described, package.Zip());

        await Receiver().SyncAsync();

        Assert.Empty(LoadableDirectories());
        Assert.Equal(PluginSyncPackageStates.Refused, StatusOf(described.PackageDigest).State);
    }

    [Fact]
    public async Task InstallsASignedPackageFromATrustedPublisher()
    {
        using var signer = SyncPackage.NewSigner();
        var settings = GetService<ISettingsService>();
        await settings.SetConfigurationKeyValueAsync(PluginsService.RequireSignatureSetting, "true");
        await settings.SetConfigurationKeyValueAsync(PluginsService.TrustedPublishersSetting, SyncPackage.Thumbprint(signer));

        await InstallFirst(SyncPackage.FromFixture().SignWith(signer));

        Assert.Single(LoadableDirectories());
    }

    /// <summary>The sync fails closed: a policy that cannot be read installs nothing and removes nothing.</summary>
    [Fact]
    public async Task InstallsNothingWhenThePolicyCannotBeRead()
    {
        var previous = await InstallFirst(SyncPackage.FromFixture());
        var broken = Substitute.For<ISettingsService>();
        broken.ConfigurationKeyExistsAsync(Arg.Any<string>()).ThrowsAsync(new InvalidOperationException("database down"));
        var next = SyncPackage.FromFixture(("README.txt", "version 2"));
        var described = next.Describe();
        _clock.Advance(TimeSpan.FromMinutes(5));
        ServeManifest(SyncManifests.Of(described));
        ServePackage(described, next.Zip());

        var status = await Receiver(settings: broken).SyncAsync();

        Assert.Equal([previous], SyncedDirectories());
        Assert.Single(_http.Downloads);
        Assert.Equal(PluginSyncOutcomes.Failed, status.Outcome);
        Assert.Contains("policy", status.LastError, StringComparison.OrdinalIgnoreCase);
    }

    // --- crash safety ----------------------------------------------------------------------------------------------

    /// <summary>
    /// A pass interrupted just before the rename leaves nothing the loader loads; a staging directory and a partial
    /// download left by a killed process are swept on the next pass.
    /// </summary>
    [Fact]
    public async Task AnInterruptedExtractionLeavesNothingTheLoaderLoads()
    {
        var package = SyncPackage.FromFixture();
        var described = package.Describe();
        ServeManifest(SyncManifests.Of(described));
        ServePackage(described, package.Zip());
        string[]? loadableAtCommit = null;
        var receiver = Receiver();
        receiver.BeforeCommit = _ =>
        {
            loadableAtCommit = LoadableDirectories();
            throw new IOException("simulated crash");
        };

        await receiver.SyncAsync();

        Assert.NotNull(loadableAtCommit);
        Assert.Empty(loadableAtCommit);
        Assert.Empty(LoadableDirectories());

        var killed = PluginPackageInstaller.StagingDirectory(_root, "sync-deadbeef");
        Directory.CreateDirectory(Path.Combine(killed, "content"));
        foreach (var (path, bytes) in package.Files) File.WriteAllBytes(Path.Combine(killed, "content", path), bytes);
        File.WriteAllBytes(Path.Combine(killed, OutboundHttpClient.PartialDownloadPrefix + "abc.part"), [1, 2]);
        Assert.Empty(LoadableDirectories());

        _clock.Advance(TimeSpan.FromMinutes(5));
        await Receiver().SyncAsync();

        Assert.False(Directory.Exists(killed));
        AssertNoStagingLeft();
        Assert.Single(SyncedDirectories());
    }

    // --- supersede and removal -------------------------------------------------------------------------------------

    [Fact]
    public async Task SupersedesThePreviousSyncedCopyWhenANewVersionArrives()
    {
        var previous = await InstallFirst(SyncPackage.FromFixture());
        var next = SyncPackage.FromFixture(("README.txt", "version 2"));
        var described = next.Describe();
        _clock.Advance(TimeSpan.FromMinutes(5));
        ServeManifest(SyncManifests.Of(described));
        ServePackage(described, next.Zip());

        await Receiver().SyncAsync();

        var current = Assert.Single(SyncedDirectories());
        Assert.NotEqual(previous, current);
        Assert.Equal(described.PackageDigest, PluginSyncMarker.TryRead(current)!.PackageDigest);
        Assert.DoesNotContain(previous, LoadableDirectories());
    }

    /// <summary>The debounce: absent on two successful polls (one a 304), an interval apart, before removal.</summary>
    [Fact]
    public async Task RemovesASyncedPackageOnlyAfterTwoPollsWithoutIt()
    {
        var synced = await InstallFirst(SyncPackage.FromFixture());
        var empty = SyncManifests.Of();

        _clock.Advance(TimeSpan.FromMinutes(5));
        ServeManifest(empty);
        await Receiver().SyncAsync();
        Assert.Contains(synced, LoadableDirectories());
        Assert.Contains(_store.Last.Packages, p => p.State == PluginSyncPackageStates.PendingRemoval);

        _clock.Advance(TimeSpan.FromMinutes(5));
        ServeManifestStatus(304);
        await Receiver().SyncAsync();

        Assert.DoesNotContain(synced, LoadableDirectories());
        Assert.Empty(SyncedDirectories());
    }

    /// <summary>
    /// [R] T447: a removal reloads the host's plugin service, as an install does. The job host's jobs share that one
    /// instance, so without the reload a plugin the API dropped kept serving them until the host restarted.
    /// </summary>
    [Fact]
    public async Task APackageRemovedBySyncIsNoLongerServedByTheHostsPluginService()
    {
        Environment.SetEnvironmentVariable(PluginsService.PluginsPathEnvironmentVariable, _root);
        var plugins = GetService<IPluginsService>();
        var package = SyncPackage.FromFixture();
        var described = package.Describe();
        ServeManifest(SyncManifests.Of(described));
        ServePackage(described, package.Zip());
        await Receiver(plugins: plugins).SyncAsync();
        Assert.NotNull(await plugins.GetPluginByNameAsync<Contracts.Secrets.INetriskSecretVaultPlugin>("FixtureVaultPlugin"));

        _clock.Advance(TimeSpan.FromMinutes(5));
        ServeManifest(SyncManifests.Of());
        await Receiver(plugins: plugins).SyncAsync();
        _clock.Advance(TimeSpan.FromMinutes(5));
        ServeManifestStatus(304);
        await Receiver(plugins: plugins).SyncAsync();

        Assert.Empty(SyncedDirectories());
        Assert.Null(await plugins.GetPluginByNameAsync<Contracts.Secrets.INetriskSecretVaultPlugin>("FixtureVaultPlugin"));
    }

    [Fact]
    public async Task APollTooSoonAfterTheFirstAbsenceDoesNotCountAsTheSecond()
    {
        var synced = await InstallFirst(SyncPackage.FromFixture());

        _clock.Advance(TimeSpan.FromMinutes(5));
        ServeManifest(SyncManifests.Of());
        await Receiver().SyncAsync();
        _clock.Advance(TimeSpan.FromMinutes(4));
        await Receiver().SyncAsync();

        Assert.Contains(synced, LoadableDirectories());
    }

    [Fact]
    public async Task AFailedPollBetweenTwoAbsencesRestartsTheCount()
    {
        var synced = await InstallFirst(SyncPackage.FromFixture());

        _clock.Advance(TimeSpan.FromMinutes(5));
        ServeManifest(SyncManifests.Of());
        await Receiver().SyncAsync();
        _clock.Advance(TimeSpan.FromMinutes(5));
        ServeManifestStatus(503);
        await Receiver().SyncAsync();
        _clock.Advance(TimeSpan.FromMinutes(5));
        ServeManifest(SyncManifests.Of());
        await Receiver().SyncAsync();

        Assert.Contains(synced, LoadableDirectories());
    }

    /// <summary>The last good copy serves while the API's newest version of the same assembly is refused.</summary>
    [Fact]
    public async Task KeepsTheLastGoodCopyWhileTheNewestIsRefused()
    {
        var previous = await InstallFirst(SyncPackage.FromFixture());
        var next = SyncPackage.FromFixture(("README.txt", "version 2"));
        var described = next.Describe();
        ServeManifest(SyncManifests.Of(described));
        ServePackage(described, next.Zip((a, _) => SyncPackage.AddEntry(a, "unlisted.txt", [1])));

        for (var pass = 0; pass < 3; pass++)
        {
            _clock.Advance(TimeSpan.FromMinutes(5));
            await Receiver().SyncAsync();
        }

        Assert.Equal([previous], SyncedDirectories());
    }

    [Fact]
    public async Task NeverTouchesALocallyProvisionedDirectory()
    {
        var local = Path.Combine(_root, "FixtureVaultPlugin.local");
        Directory.CreateDirectory(local);
        foreach (var (path, bytes) in SyncPackage.FromFixture().Files) File.WriteAllBytes(Path.Combine(local, path), bytes);
        var before = Directory.GetFiles(local).Select(Path.GetFileName).OrderBy(f => f).ToArray();
        await InstallFirst(SyncPackage.FromFixture(("README.txt", "synced")));

        for (var pass = 0; pass < 3; pass++)
        {
            _clock.Advance(TimeSpan.FromMinutes(5));
            ServeManifest(SyncManifests.Of());
            await Receiver().SyncAsync();
        }

        Assert.Equal(before, Directory.GetFiles(local).Select(Path.GetFileName).OrderBy(f => f).ToArray());
        Assert.False(File.Exists(Path.Combine(local, PluginPackageInstaller.UninstalledMarkerFile)));
        Assert.Contains(_store.Last.Packages, p => p.Directory == "FixtureVaultPlugin.local" &&
                                                   p.State == PluginSyncPackageStates.Local);
    }

    // --- network behaviour -----------------------------------------------------------------------------------------

    [Fact]
    public async Task ANotModifiedManifestDoesNoWork()
    {
        var package = SyncPackage.FromFixture();
        var described = package.Describe();
        var synced = await InstallFirst(package);
        var before = EverythingUnderParent();
        _http.Downloads.Clear();
        _http.Requests.Clear();

        _clock.Advance(TimeSpan.FromMinutes(5));
        ServeManifestStatus(304);
        var status = await Receiver().SyncAsync();

        var request = Assert.Single(_http.Requests);
        Assert.Equal(PluginSyncDigest.ETag(SyncManifests.Of(described).ManifestDigest), request.Headers["If-None-Match"]);
        Assert.Empty(_http.Downloads);
        Assert.Equal(before, EverythingUnderParent());
        Assert.Equal([synced], SyncedDirectories());
        Assert.Equal(PluginSyncOutcomes.NotModified, status.Outcome);
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, status.LastSuccessUtc);
    }

    /// <summary>[R] An unreachable or failing API never removes or degrades what is installed.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(408)]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(503)]
    public async Task KeepsTheLastGoodCopyWhenTheApiIsDown(int statusCode)
    {
        var synced = await InstallFirst(SyncPackage.FromFixture());
        var before = EverythingUnderParent();

        for (var pass = 0; pass < 3; pass++)
        {
            _clock.Advance(TimeSpan.FromMinutes(5));
            ServeManifestStatus(statusCode);
            await Receiver().SyncAsync();
        }

        Assert.Equal(before, EverythingUnderParent());
        Assert.Equal([synced], SyncedDirectories());
        Assert.Equal(PluginSyncOutcomes.Failed, _store.Last.Outcome);
        Assert.Equal(3, _store.Last.ConsecutiveFailures);
        Assert.NotNull(_store.Last.LastSuccessUtc);
    }

    [Fact]
    public async Task LogsAWarningThenAnErrorAfterThreeConsecutiveFailures()
    {
        ServeManifestStatus(0);

        for (var pass = 0; pass < 3; pass++)
        {
            _clock.Advance(TimeSpan.FromMinutes(5));
            await Receiver().SyncAsync();
        }

        Assert.Equal(2, _events.Count(e => e.Level == LogEventLevel.Warning));
        Assert.Single(Errors);
    }

    [Fact]
    public async Task HonoursRetryAfterBeforeTheNextRequest()
    {
        ServeManifestStatus(429, retryAfter: "600");
        await Receiver().SyncAsync();

        _clock.Advance(TimeSpan.FromMinutes(5));
        var deferred = await Receiver().SyncAsync();
        _clock.Advance(TimeSpan.FromMinutes(6));
        await Receiver().SyncAsync();

        Assert.Equal(PluginSyncOutcomes.Deferred, deferred.Outcome);
        Assert.Equal(2, _http.Requests.Count);
    }

    /// <summary>An older API answers 404: sync is unsupported, the local folder serves, one Information line.</summary>
    [Fact]
    public async Task TreatsA404ManifestAsAnOlderApi()
    {
        var local = Path.Combine(_root, "FixtureVaultPlugin.local");
        Directory.CreateDirectory(local);
        foreach (var (path, bytes) in SyncPackage.FromFixture().Files) File.WriteAllBytes(Path.Combine(local, path), bytes);
        ServeManifestStatus(404);

        await Receiver().SyncAsync();
        _clock.Advance(TimeSpan.FromMinutes(5));
        var status = await Receiver().SyncAsync();

        Assert.Equal(PluginSyncOutcomes.Unsupported, status.Outcome);
        Assert.Equal([local], LoadableDirectories());
        Assert.Empty(Errors);
        Assert.Single(_events, e => e.Level == LogEventLevel.Information &&
                                    e.RenderMessage().Contains("does not offer", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    public async Task KeepsCopiesOn401And403(int statusCode)
    {
        var synced = await InstallFirst(SyncPackage.FromFixture());

        _clock.Advance(TimeSpan.FromMinutes(5));
        ServeManifestStatus(statusCode);
        var status = await Receiver().SyncAsync();

        Assert.Equal([synced], SyncedDirectories());
        Assert.Equal(PluginSyncOutcomes.Failed, status.Outcome);
        Assert.Single(Errors);
        if (statusCode == 401) Assert.Equal(PluginSyncCredentialStates.Refused, status.CredentialState);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task On401RereadsTheCredentialOnceAndRetriesOnlyIfItChanged(bool changed)
    {
        ServeManifestStatus(401);
        if (changed)
        {
            _credentials.Next.Enqueue(_credentials.Current);
            _credentials.Next.Enqueue(PluginSyncCredential.Usable("nrk_NEWKEY002_rotated-secret", "NEWKEY002"));
        }

        await Receiver().SyncAsync();

        Assert.Equal(2, _credentials.Reads);
        Assert.Equal(changed ? 2 : 1, _http.Requests.Count);
        if (changed) Assert.Equal("Bearer nrk_NEWKEY002_rotated-secret", _http.Requests[1].Headers["Authorization"]);
        Assert.Single(Errors);
    }

    [Fact]
    public async Task PicksUpARotatedTokenOnTheNextPass()
    {
        ServeManifest(SyncManifests.Of());
        await Receiver().SyncAsync();
        _credentials.Current = PluginSyncCredential.Usable("nrk_ROTATED3_next-secret", "ROTATED3");

        _clock.Advance(TimeSpan.FromMinutes(5));
        await Receiver().SyncAsync();

        Assert.Equal("Bearer " + FakePluginSyncCredentialSource.Token, _http.Requests[0].Headers["Authorization"]);
        Assert.Equal("Bearer nrk_ROTATED3_next-secret", _http.Requests[1].Headers["Authorization"]);
        Assert.Equal("ROTATED3", _store.Last.CredentialKeyId);
    }

    /// <summary>[R] A credential this host cannot decrypt: no network call, nothing changed, one Error per ciphertext.</summary>
    [Fact]
    public async Task ADecryptFailureFailsClosedToWhatIsOnDisk()
    {
        var synced = await InstallFirst(SyncPackage.FromFixture());
        var before = EverythingUnderParent();
        _http.Requests.Clear();
        _http.Downloads.Clear();
        _credentials.Current = PluginSyncCredential.Undecryptable(
            "ProtectedFile at /var/netrisk/NRServer/secrets/master.key, key id MK-2", "MK-2", "cipher-1");

        for (var pass = 0; pass < 2; pass++)
        {
            _clock.Advance(TimeSpan.FromMinutes(5));
            await Receiver().SyncAsync();
        }

        Assert.Empty(_http.Requests);
        Assert.Empty(_http.Downloads);
        Assert.Equal(before, EverythingUnderParent());
        Assert.Equal([synced], SyncedDirectories());
        var error = Assert.Single(Errors);
        Assert.Contains("/var/netrisk/NRServer/secrets/master.key", AllLogText());
        Assert.Equal(PluginSyncCredentialStates.Undecryptable, _store.Last.CredentialState);
        Assert.Equal("MK-2", _store.Last.MasterKeyId);
        Assert.NotNull(error);
    }

    /// <summary>
    /// No credential is not a failure: an older API never provisions one, and a new one may not have yet. One Information
    /// line, no request, and the failure count does not climb, so the local folder serves quietly as before (S57 Q5).
    /// </summary>
    [Fact]
    public async Task AnAbsentCredentialLogsOnceAndIsNotCountedAsAFailure()
    {
        _credentials.Current = PluginSyncCredential.Absent("plugins_sync_token is empty");

        for (var pass = 0; pass < 3; pass++)
        {
            _clock.Advance(TimeSpan.FromMinutes(5));
            await Receiver().SyncAsync();
        }

        Assert.Empty(_http.Requests);
        Assert.Equal(0, _store.Last.ConsecutiveFailures);
        Assert.Equal(PluginSyncOutcomes.Deferred, _store.Last.Outcome);
        Assert.Equal(PluginSyncCredentialStates.Absent, _store.Last.CredentialState);
        Assert.Single(_events, e => e.Level == LogEventLevel.Information && e.RenderMessage().Contains("plugins_sync_token"));
        Assert.DoesNotContain(_events, e => e.Level >= LogEventLevel.Warning);
    }

    [Fact]
    public async Task ACredentialNotYetProvisionedMakesNoRequest()
    {
        _credentials.Current = PluginSyncCredential.Absent("no plugins_sync_token row yet");

        var status = await Receiver().SyncAsync();

        Assert.Empty(_http.Requests);
        Assert.Equal(PluginSyncCredentialStates.Absent, status.CredentialState);
    }

    /// <summary>[R] The token never reaches the log, on any path.</summary>
    [Fact]
    public async Task NeverLogsTheToken()
    {
        await InstallFirst(SyncPackage.FromFixture());
        foreach (var statusCode in new[] { 401, 403, 500, 0, 404 })
        {
            _clock.Advance(TimeSpan.FromMinutes(5));
            ServeManifestStatus(statusCode);
            await Receiver().SyncAsync();
        }

        _credentials.Current = PluginSyncCredential.Undecryptable("cannot decrypt", "MK-9", "c");
        await Receiver().SyncAsync();

        Assert.NotEmpty(_events);
        Assert.DoesNotContain("s3cr3t", AllLogText());
        Assert.DoesNotContain("Bearer", AllLogText());
        Assert.DoesNotContain("s3cr3t", string.Join("\n", _store.Written.Select(s => System.Text.Json.JsonSerializer.Serialize(s))));
    }

    /// <summary>
    /// A pin mismatch keeps the last good copies; the seam already logged its Error, so the receiver records the state
    /// and the presented fingerprint once, and logs no second Error.
    /// </summary>
    [Fact]
    public async Task APinMismatchKeepsTheLastGoodCopiesAndRecordsTheFingerprintsOnce()
    {
        const string presented = "AB:CD:EF";
        Assert.True(LeafCertificatePins.TryParse(new string('1', 64), out var pins, out _));
        var synced = await InstallFirst(SyncPackage.FromFixture());

        for (var pass = 0; pass < 2; pass++)
        {
            _clock.Advance(TimeSpan.FromMinutes(5));
            ServeManifestResponse(new OutboundHttpResponse
            {
                StatusCode = 0, TransportError = "pin mismatch", CertificatePinMismatch = true,
                PresentedCertificateSha256 = presented
            });
            await Receiver(pins: pins).SyncAsync();
        }

        Assert.Equal([synced], SyncedDirectories());
        Assert.Equal(PluginSyncServerStates.PinMismatch, _store.Last.ServerState);
        Assert.Equal([presented], _store.Last.PresentedCertificateSha256);
        Assert.Equal(pins!.Fingerprints, _store.Last.PinnedCertificateSha256);
        Assert.Empty(Errors);
        Assert.Same(pins, _http.Requests[^1].CertificatePins);
    }

    /// <summary>A refused digest costs one download, until the catalogue or the signature policy changes.</summary>
    [Fact]
    public async Task DoesNotDownloadARefusedDigestAgainUntilTheCatalogueOrPolicyChanges()
    {
        var settings = GetService<ISettingsService>();
        await settings.SetConfigurationKeyValueAsync(PluginsService.RequireSignatureSetting, "true");
        var package = SyncPackage.FromFixture();
        var described = package.Describe();
        var manifest = SyncManifests.Of(described);
        ServePackage(described, package.Zip());

        ServeManifest(manifest);
        await Receiver().SyncAsync();
        _clock.Advance(TimeSpan.FromMinutes(5));
        ServeManifestStatus(304);
        await Receiver().SyncAsync();
        _clock.Advance(TimeSpan.FromMinutes(5));
        ServeManifest(manifest);
        await Receiver().SyncAsync();
        Assert.Single(_http.Downloads);
        Assert.Equal(PluginSyncPackageStates.Refused, StatusOf(described.PackageDigest).State);

        await settings.SetConfigurationKeyValueAsync(PluginsService.RequireSignatureSetting, "false");
        _clock.Advance(TimeSpan.FromMinutes(5));
        ServeManifestStatus(304);
        await Receiver().SyncAsync();

        Assert.Equal(2, _http.Downloads.Count);
        Assert.Single(SyncedDirectories());
    }

    [Fact]
    public async Task SkipsAPackageTheApiNoLongerOffers()
    {
        var package = SyncPackage.FromFixture();
        var described = package.Describe();
        ServeManifest(SyncManifests.Of(described));

        var status = await Receiver().SyncAsync();

        Assert.Single(_http.Downloads);
        Assert.Empty(LoadableDirectories());
        Assert.Empty(Errors);
        Assert.Equal(PluginSyncPackageStates.Pending, StatusOf(described.PackageDigest).State);
        Assert.Equal(PluginSyncOutcomes.Synced, status.Outcome);
    }

    [Fact]
    public async Task RefusesAnHttpApiUrl()
    {
        ServeManifest(SyncManifests.Of());

        var status = await Receiver(apiUrl: "http://api.netrisk.test").SyncAsync();

        Assert.Empty(_http.Requests);
        Assert.Equal(PluginSyncOutcomes.Failed, status.Outcome);
    }

    [Fact]
    public async Task TwoPackagesForOneAssemblyAreRefusedAndTheLastGoodCopyKept()
    {
        var previous = await InstallFirst(SyncPackage.FromFixture());
        var a = SyncPackage.FromFixture(("README.txt", "a"));
        var b = SyncPackage.FromFixture(("README.txt", "b"));
        var aEntry = a.Describe();
        var bEntry = b.Describe();
        ServeManifest(SyncManifests.Of(aEntry, bEntry));
        ServePackage(aEntry, a.Zip());
        ServePackage(bEntry, b.Zip());

        for (var pass = 0; pass < 3; pass++)
        {
            _clock.Advance(TimeSpan.FromMinutes(5));
            await Receiver().SyncAsync();
        }

        Assert.Equal([previous], SyncedDirectories());
        Assert.Empty(_http.Downloads.Skip(1));
        Assert.Equal(PluginSyncPackageStates.Refused, StatusOf(aEntry.PackageDigest).State);
    }

    /// <summary>The status lands in the <c>settings</c> row named for this host (S57 Q6).</summary>
    [Fact]
    public async Task WritesTheStatusRowForThisHost()
    {
        var settings = GetService<ISettingsService>();
        var store = new SettingsPluginSyncStatusStore(GetService<ServerServices.Services.IDalService>());
        ServeManifest(SyncManifests.Of());
        var receiver = new PluginSyncReceiver(_logger, _http, _credentials, settings, store, _state,
            new PluginSyncReceiverOptions { ApiUrl = ApiUrl, PluginsRoot = _root, HostId = "jobs-1" }, _clock);

        await receiver.SyncAsync();

        Assert.True(await settings.ConfigurationKeyExistsAsync("plugins_sync_status_jobs-1"));
        var read = await store.ReadAsync("jobs-1");
        Assert.Equal(PluginSyncOutcomes.Synced, read!.Outcome);
        Assert.Equal("TESTKEY01", read.CredentialKeyId);
        Assert.Throws<ArgumentException>(() => SettingsPluginSyncStatusStore.KeyFor("../x"));
    }

    /// <summary>A manifest entry for a package whose archive could exceed the package cap (never downloaded, so no file).</summary>
    private static PluginSyncPackage OversizedPackage()
    {
        List<PluginSyncFile> files =
            [new() { Path = "BigPlugin.dll", Sha256 = new string('A', 64), Bytes = PluginPackageInstaller.MaxPackageBytes }];
        return new PluginSyncPackage
        {
            PackageDigest = PluginSyncDigest.Package(files), AssemblyName = "BigPlugin.dll", InstallDirectory = "BigPlugin.1",
            Plugins = [new PluginSyncPluginIdentity { Name = "Big", Version = "1.0.0" }],
            TotalBytes = files[0].Bytes, Files = files
        };
    }

    /// <summary>
    /// A package whose zip could exceed the package cap is refused before any download, and not tried again: an API that
    /// still offers one cuts the stream at the cap, which used to read as a transfer failure retried every interval.
    /// </summary>
    [Fact]
    public async Task RefusesAPackageWhoseArchiveCouldExceedThePackageCapWithoutDownloadingIt()
    {
        var oversized = OversizedPackage();
        ServeManifest(SyncManifests.Of(oversized));
        _http.DownloadRuleFor(oversized.PackageDigest, new byte[16]);

        await Receiver().SyncAsync();
        _clock.Advance(TimeSpan.FromMinutes(5));
        ServeManifestStatus(304);
        var status = await Receiver().SyncAsync();

        Assert.Empty(_http.Downloads);
        var entry = Assert.Single(status.Packages, p => p.PackageDigest == oversized.PackageDigest);
        Assert.Equal(PluginSyncPackageStates.Refused, entry.State);
        Assert.Contains(PluginPackageInstaller.MaxPackageBytes.ToString(), entry.Detail);
        Assert.Single(Errors);
    }

    /// <summary>"plugins": null is refused with the whole manifest, before any download (it used to fail after the commit).</summary>
    [Fact]
    public async Task RefusesAManifestWhosePackageHasNoPluginList()
    {
        var package = SyncPackage.FromFixture();
        var described = package.Describe();
        var json = System.Text.Json.Nodes.JsonNode.Parse(SyncManifests.Json(SyncManifests.Of(described)))!;
        json["packages"]![0]!["plugins"] = null;
        ServeManifestResponse(new OutboundHttpResponse { StatusCode = 200, Body = json.ToJsonString() });
        ServePackage(described, package.Zip());

        var status = await Receiver().SyncAsync();

        Assert.Empty(_http.Downloads);
        Assert.Empty(LoadableDirectories());
        Assert.Equal(PluginSyncOutcomes.Failed, status.Outcome);
        Assert.Contains("plugin list", status.LastError);
    }

    /// <summary>
    /// Whatever reaches status building, the pass ends with a status row: a cached manifest whose package has no plugin
    /// list (accepted before the check above existed) used to throw out of SyncAsync on every later pass.
    /// </summary>
    [Fact]
    public async Task ACachedPackageWithoutAPluginListNeverStopsTheStatusRow()
    {
        var described = SyncPackage.Synthetic("NullListPlugin.dll", "NullList").Describe();
        var json = System.Text.Json.Nodes.JsonNode.Parse(SyncManifests.Json(SyncManifests.Of(described)))!;
        json["packages"]![0]!["plugins"] = null;
        _state.LastManifest = System.Text.Json.JsonSerializer.Deserialize<PluginSyncManifest>(json.ToJsonString());
        ServeManifestStatus(304);

        var status = await Receiver().SyncAsync();

        Assert.Equal(status.LastAttemptUtc, _store.Last.LastAttemptUtc);
        var entry = Assert.Single(_store.Last.Packages, p => p.PackageDigest == described.PackageDigest);
        Assert.Equal("NullListPlugin.dll", entry.Name);
    }

    private static PluginSyncManifest WithExpiry(PluginSyncManifest m, DateTime expires) => new()
    {
        SchemaVersion = m.SchemaVersion, GeneratedAtUtc = m.GeneratedAtUtc, ServerVersion = m.ServerVersion,
        CredentialExpiresAtUtc = expires, ManifestDigest = m.ManifestDigest, Packages = m.Packages
    };

    /// <summary>
    /// The 14-day warning reads the expiry the API recorded beside the token, read with it on every pass. A 304 replays
    /// the cached manifest, whose expiry predates a rotation, so it would warn about a token that no longer exists.
    /// </summary>
    [Fact]
    public async Task TheExpiryWarningReadsTheStoredStateNotACachedManifest()
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var rotated = now.AddDays(170);
        var manifest = WithExpiry(SyncManifests.Of(), now.AddDays(10)); // served before the rotation, replayed by 304s
        ServeManifest(manifest);
        _credentials.Current = PluginSyncCredential.Usable(FakePluginSyncCredentialSource.Token, "TESTKEY01", "MK-1", rotated);

        await Receiver().SyncAsync();
        _clock.Advance(TimeSpan.FromMinutes(5));
        ServeManifestStatus(304);
        var status = await Receiver().SyncAsync();

        Assert.Equal(PluginSyncOutcomes.NotModified, status.Outcome);
        Assert.Equal(rotated, status.CredentialExpiresAtUtc);
        Assert.DoesNotContain(_events, e => e.Level == LogEventLevel.Warning && e.RenderMessage().Contains("expires on"));
    }

    /// <summary>Without a recorded expiry (an older API), the manifest's is the fallback, as before.</summary>
    [Fact]
    public async Task WithoutARecordedExpiryTheManifestsIsUsed()
    {
        var manifest = WithExpiry(SyncManifests.Of(), _clock.GetUtcNow().UtcDateTime.AddDays(10));
        ServeManifest(manifest);

        var status = await Receiver().SyncAsync();

        Assert.Equal(manifest.CredentialExpiresAtUtc, status.CredentialExpiresAtUtc);
        Assert.Single(_events, e => e.Level == LogEventLevel.Warning && e.RenderMessage().Contains("expires on"));
    }

    /// <summary>
    /// Carried from wave 3a: a 401 on every pass logs one Error per pass (the spec's failure table), but the expiry
    /// warning once per expiry, and the status stays one overwritten row whose lists do not grow.
    /// </summary>
    [Fact]
    public async Task RepeatedRefusalsWarnOnceAboutExpiryAndKeepOneStatusRow()
    {
        var store = new SettingsPluginSyncStatusStore(GetService<ServerServices.Services.IDalService>());
        var soon = _clock.GetUtcNow().UtcDateTime.AddDays(7);
        _credentials.Current = PluginSyncCredential.Usable(FakePluginSyncCredentialSource.Token, "TESTKEY01", "MK-1", soon);
        ServeManifestStatus(401);
        var receiver = new PluginSyncReceiver(_logger, _http, _credentials, GetService<ISettingsService>(), store, _state,
            new PluginSyncReceiverOptions { ApiUrl = ApiUrl, PluginsRoot = _root }, _clock);

        for (var pass = 0; pass < 4; pass++)
        {
            _clock.Advance(TimeSpan.FromMinutes(5));
            await receiver.SyncAsync();
        }

        Assert.Equal(4, Errors.Count());
        Assert.Single(_events, e => e.Level == LogEventLevel.Warning && e.RenderMessage().Contains("expires on"));
        var rows = await store.ListAsync();
        var row = Assert.Single(rows);
        Assert.Equal(4, row.ConsecutiveFailures);
        Assert.Equal(PluginSyncCredentialStates.Refused, row.CredentialState);
        Assert.Equal(soon, row.CredentialExpiresAtUtc);
        Assert.Empty(row.PresentedCertificateSha256);
    }

    /// <summary>T401: every host's row, by host id; an unreadable row and a look-alike name are left out.</summary>
    [Fact]
    public async Task TheStatusStoreListsEveryHostsRowExactly()
    {
        var store = new SettingsPluginSyncStatusStore(GetService<ServerServices.Services.IDalService>());
        await store.WriteAsync(new PluginSyncStatus { HostId = "jobs-2", Outcome = PluginSyncOutcomes.Synced });
        await store.WriteAsync(new PluginSyncStatus { HostId = "backgroundjobs", Outcome = PluginSyncOutcomes.Failed });
        await store.WriteAsync(new PluginSyncStatus { HostId = "backgroundjobs", Outcome = PluginSyncOutcomes.Synced });
        var settings = GetService<ISettingsService>();
        await settings.SetConfigurationKeyValueAsync("plugins_sync_status_broken", "{not json");
        await settings.SetConfigurationKeyValueAsync("pluginsXsyncXstatusXlookalike",
            System.Text.Json.JsonSerializer.Serialize(new PluginSyncStatus { HostId = "lookalike" }));

        var rows = await store.ListAsync();

        Assert.Equal(["backgroundjobs", "jobs-2"], rows.Select(r => r.HostId));
        Assert.Equal(PluginSyncOutcomes.Synced, rows[0].Outcome);
        Assert.Equal(PluginSyncOutcomes.Synced, (await store.ReadAsync("backgroundjobs"))!.Outcome);
    }

    private sealed class CollectingSink(List<LogEvent> events) : ILogEventSink
    {
        public void Emit(LogEvent logEvent)
        {
            lock (events) events.Add(logEvent);
        }
    }
}
