using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using BackgroundJobs.Jobs.Plugins;
using BackgroundJobs.PluginSync;
using BackgroundJobs.Tests.DI;
using Contracts.Secrets;
using DAL.Entities;
using Microsoft.Extensions.DependencyInjection;
using Model.Exceptions;
using Model.Plugins;
using Model.Secrets;
using NSubstitute;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using ServerServices.Interfaces;
using ServerServices.Plugins;
using ServerServices.Services;
using Xunit;

namespace BackgroundJobs.Tests.PluginSync;

/// <summary>
/// The job host as production composes it, with the plugins root its plugin sync writes to and its loader reads from
/// pointed at a directory the test owns, and an API that serves the fixture vault plugin through a substituted HTTP seam.
/// Jobs are activated the way Hangfire activates them (<see cref="HangfireActivator"/>).
/// </summary>
public abstract class JobHostPluginSyncHarness : IDisposable
{
    protected const string ApiUrl = "https://netrisk-api.test:5443";
    protected const string PluginName = "FixtureVaultPlugin";
    protected const string ConnectionName = "BastionVault – Prod";

    protected readonly string Root = Directory.CreateTempSubdirectory("nr-jobs-synced-").FullName;
    protected readonly ServiceProvider Sp;
    protected readonly HangfireActivator Jobs;

    private readonly string _fixture = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PluginFixtures");
    private int _manifestRequests;

    protected JobHostPluginSyncHarness(bool syncOn = true, Action<IServiceCollection>? configure = null)
    {
        Assert.True(Directory.Exists(_fixture),
            "The vault plugin fixture was not staged. See the StageVaultPluginFixture target in BackgroundJobs.Tests.csproj.");

        // The receiver writes where PluginSyncSettings says and PluginsService reads PluginsRoot: one root, as in
        // production, where both default to Plugins beside the binaries.
        Environment.SetEnvironmentVariable(PluginsService.PluginsPathEnvironmentVariable, Root);

        var logger = new LoggerConfiguration().MinimumLevel.Debug().WriteTo.Sink(new Sink(_logged)).CreateLogger();
        Sp = JobHostContainer.Build(Guid.NewGuid().ToString(),
            syncOn ? new Dictionary<string, string?> { [PluginSyncSettings.ApiUrlKey] = ApiUrl } : null, Root,
            logger, configure);
        Jobs = new HangfireActivator(Sp);

        Provision();
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(PluginsService.PluginsPathEnvironmentVariable, null);
        Sp.Dispose();
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (Exception)
        {
            // A loaded plugin can hold its file open until the process ends.
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>How many times the job host asked the API for its manifest.</summary>
    protected int ManifestRequests => Volatile.Read(ref _manifestRequests);

    /// <summary>Everything the job host logged, rendered, with any exception's message.</summary>
    protected IReadOnlyList<string> Logged
    {
        get
        {
            lock (_logged) return _logged.Select(e => e.RenderMessage() + " " + e.Exception?.Message).ToList();
        }
    }

    /// <summary>The plugin sync token the substituted protector hands the receiver; it must never be shown.</summary>
    protected const string TokenSecret = "0123456789abcdef_secret";

    private readonly List<LogEvent> _logged = [];

    private sealed class Sink(List<LogEvent> events) : ILogEventSink
    {
        public void Emit(LogEvent logEvent)
        {
            lock (events) events.Add(logEvent);
        }
    }

    /// <summary>The credential the API provisions, decrypted by the substituted protector; the plugin switched on.</summary>
    private void Provision()
    {
        using (var db = Sp.GetRequiredService<DalService>().GetContext(bypassEntityScope: true))
        {
            db.Settings.Add(new Setting { Name = PluginSyncToken.TokenSetting, Value = "enc:v2:ciphertext" });
            db.Settings.Add(new Setting { Name = "Plugin_" + PluginName + "_Enabled", Value = "true" });
            db.SaveChanges();
        }

        var protector = Sp.GetRequiredService<ISecretProtector>();
        protector.LooksProtected("enc:v2:ciphertext").Returns(true);
        protector.Unprotect("enc:v2:ciphertext").Returns("nrk_" + TokenSecret);
    }

    /// <summary>The fixture plugin as the API's catalogue would offer it; <paramref name="readme"/> makes a new version.</summary>
    protected (PluginSyncPackage Entry, byte[] Zip) Package(string readme) => Package("PluginFixtures", PluginName, readme);

    /// <summary>A staged fixture as the API's catalogue would offer it.</summary>
    protected static (PluginSyncPackage Entry, byte[] Zip) Package(string staged, string pluginName, string? readme = null)
    {
        var source = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, staged);
        Assert.True(Directory.Exists(source), $"The {staged} fixture was not staged.");
        var files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var file in Directory.GetFiles(source)) files[Path.GetFileName(file)] = File.ReadAllBytes(file);
        if (readme is not null) files["README.txt"] = Encoding.UTF8.GetBytes(readme);

        var described = files.Select(f => new PluginSyncFile
        {
            Path = f.Key, Sha256 = Convert.ToHexString(SHA256.HashData(f.Value)), Bytes = f.Value.LongLength
        }).ToList();

        var entry = new PluginSyncPackage
        {
            PackageDigest = PluginSyncDigest.Package(described),
            AssemblyName = pluginName + ".dll",
            InstallDirectory = pluginName + ".20261202152756",
            Plugins = [new PluginSyncPluginIdentity { Name = pluginName, Version = "1.0.0" }],
            TotalBytes = described.Sum(f => f.Bytes),
            Files = described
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

    /// <summary>The API now lists exactly <paramref name="packages"/>, answering each request after <paramref name="delay"/>.</summary>
    protected void ApiOffers(TimeSpan delay, params (PluginSyncPackage Entry, byte[] Zip)[] packages)
    {
        var manifest = new PluginSyncManifest
        {
            GeneratedAtUtc = DateTime.UtcNow,
            ManifestDigest = PluginSyncDigest.Manifest(packages.Select(p => p.Entry.PackageDigest)),
            Packages = packages.Select(p => p.Entry).ToList()
        };

        ApiAnswers(delay, new OutboundHttpResponse { StatusCode = 200, Body = JsonSerializer.Serialize(manifest) });

        // Re-specified per call: the last arrangement wins, so each pass downloads what the API offers now.
        Sp.GetRequiredService<IOutboundHttpClient>()
            .DownloadToFileAsync(Arg.Any<OutboundDownloadRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var request = call.Arg<OutboundDownloadRequest>();
                var zip = packages.Single(p => request.Url.EndsWith(p.Entry.PackageDigest, StringComparison.OrdinalIgnoreCase)).Zip;
                File.WriteAllBytes(request.DestinationPath, zip);
                return new OutboundDownloadResponse
                {
                    StatusCode = 200, FilePath = request.DestinationPath, BytesWritten = zip.Length
                };
            });
    }

    protected void ApiOffers(params (PluginSyncPackage Entry, byte[] Zip)[] packages) => ApiOffers(TimeSpan.Zero, packages);

    /// <summary>Every manifest request gets <paramref name="response"/>, after <paramref name="delay"/>.</summary>
    protected void ApiAnswers(TimeSpan delay, OutboundHttpResponse response) =>
        Sp.GetRequiredService<IOutboundHttpClient>()
            .SendAsync(Arg.Any<OutboundHttpRequest>(), Arg.Any<CancellationToken>())
            .Returns(call => Answer(delay, response, call.Arg<CancellationToken>()));

    /// <summary>The API accepts the connection and never answers; only cancellation ends the request.</summary>
    protected void ApiHangs() => ApiAnswers(Timeout.InfiniteTimeSpan, new OutboundHttpResponse());

    private async Task<OutboundHttpResponse> Answer(TimeSpan delay, OutboundHttpResponse response, CancellationToken ct)
    {
        Interlocked.Increment(ref _manifestRequests);
        if (delay != TimeSpan.Zero) await Task.Delay(delay, ct);
        return response;
    }

    /// <summary>One scheduled plugin sync pass, activated the way Hangfire activates it.</summary>
    protected async Task<PluginSyncStatus> SyncPass()
    {
        var job = Assert.IsType<PluginSyncJob>(Jobs.ActivateJob(typeof(PluginSyncJob)));
        var status = await job.RunAsync();
        Assert.NotNull(status);
        return status;
    }

    /// <summary>What a job's credential read asks for (SecretVaultService.OpenAsync), from a job Hangfire just activated.</summary>
    protected async Task<INetriskSecretVaultPlugin?> JobLooksUpThePlugin()
    {
        var plugins = Assert.IsAssignableFrom<IPluginsService>(Jobs.ActivateJob(typeof(IPluginsService)));
        return await plugins.GetPluginByNameAsync<INetriskSecretVaultPlugin>(PluginName);
    }

    /// <summary>
    /// A job reads a vault-backed credential through a connection that needs the fixture plugin, as the Trend Micro and
    /// SecurityScorecard syncs do, and gets the "not installed" refusal; returns its message.
    /// </summary>
    protected async Task<string> JobReadsAVaultCredentialAndIsRefused()
    {
        int id;
        using (var db = Sp.GetRequiredService<DalService>().GetContext(bypassEntityScope: true))
        {
            var connection = db.SecretVaultConnections.FirstOrDefault(c => c.Name == ConnectionName);
            if (connection is null)
            {
                connection = new SecretVaultConnection
                {
                    Name = ConnectionName, PluginName = PluginName, BaseUrl = "https://vault.test", Enabled = true,
                    EncryptedApiKey = "enc:v2:vault-key", CreatedAt = DateTime.UtcNow
                };
                db.SecretVaultConnections.Add(connection);
                db.SaveChanges();
            }

            id = connection.Id;
        }

        var vaults = Assert.IsAssignableFrom<ISecretVaultService>(Jobs.ActivateJob(typeof(ISecretVaultService)));
        var refused = await Assert.ThrowsAsync<SecretVaultResolutionException>(() =>
            vaults.ResolveAsync(SecretReference.Create(id, "netrisk/trendmicro", "token")));

        Assert.Contains("not installed", refused.Message);
        Assert.DoesNotContain("Plugins/Secrets", refused.Message);
        Assert.DoesNotContain("nrk_", refused.Message);
        Assert.DoesNotContain(TokenSecret, refused.Message);
        return refused.Message;
    }

    /// <summary>The name of the synced directory holding <paramref name="digest"/>.</summary>
    protected string SyncedDirectoryWithDigest(string digest) => Path.GetFileName(Assert.Single(Directory.GetDirectories(Root),
        d => string.Equals(PluginSyncMarker.TryRead(d)?.PackageDigest, digest, StringComparison.OrdinalIgnoreCase)));

    /// <summary>The name of the directory <paramref name="plugin"/> was loaded from.</summary>
    protected static string LoadedFrom(object plugin) =>
        Path.GetFileName(Path.GetDirectoryName(plugin.GetType().Assembly.Location))!;
}

/// <summary>
/// Serialises the job-host tests that point <see cref="PluginsService.PluginsRoot"/> at their own root through the
/// process-wide <c>NETRISK_PLUGINS_PATH</c>: beside another test that loads plugins, either would see the other's.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public class JobHostPluginsRootCollection
{
    public const string Name = "JobHostPluginsRoot";
}
