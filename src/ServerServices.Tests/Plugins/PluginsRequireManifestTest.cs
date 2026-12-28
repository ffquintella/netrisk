using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using Contracts;
using Contracts.Connectors;
using Contracts.Secrets;
using DAL.Enums;
using JetBrains.Annotations;
using Model.Plugins;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using ServerServices.Interfaces;
using ServerServices.Plugins;
using ServerServices.Plugins.Approval;
using ServerServices.Services;
using ServerServices.Tests.Secrets;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Plugins;

/// <summary>
/// S79 D2.9 (T619): <c>plugins_require_manifest</c>. Off by default, and then a plugin without a manifest loads as it
/// always did; on, neither the API nor the job host loads one, the refusal names the setting, and an approved plugin
/// with a manifest is untouched. The listing answers "what would it refuse" before anyone turns it on.
/// </summary>
[Collection(PluginDirectoryCollection.Name)]
[TestSubject(typeof(PluginsService))]
public class PluginsRequireManifestTest : InMemoryServiceTestBase, IDisposable
{
    private const string Vault = "FixtureVaultPlugin";
    private const string Connector = "FixtureConnectorPlugin";
    private const string Extension = "FixtureExtensionPlugin";
    private static readonly PluginApprovalActor Admin = new(1, "admin");

    private readonly string _pluginsRoot = Path.Combine(Path.GetTempPath(), "nr-manifest-" + Guid.NewGuid().ToString("N"));
    private readonly CollectingSink _log = new();
    private readonly IPluginApprovalService _approvals;
    private readonly ILogger _previousLog = Log.Logger;

    public PluginsRequireManifestTest()
    {
        Directory.CreateDirectory(_pluginsRoot);
        Environment.SetEnvironmentVariable(PluginsService.PluginsPathEnvironmentVariable, _pluginsRoot);
        _approvals = GetService<IPluginApprovalService>();
        Log.Logger = new LoggerConfiguration().WriteTo.Sink(_log).CreateLogger();
    }

    public void Dispose()
    {
        Log.Logger = _previousLog;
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

    private sealed class CollectingSink : ILogEventSink
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<LogEvent> _events = new();

        public void Emit(LogEvent logEvent) => _events.Enqueue(logEvent);

        public string[] At(LogEventLevel level) => _events.Where(e => e.Level == level).Select(e => e.RenderMessage()).ToArray();
    }

    private PluginsService Host(PluginHostRole role = PluginHostRole.Api, ISettingsService? settings = null) =>
        new(new LoggerConfiguration().CreateLogger(), GetService<IDalService>(), settings ?? GetService<ISettingsService>(),
            _approvals, role);

    private Task RequireManifestAsync(string value) =>
        GetService<ISettingsService>().SetConfigurationKeyValueAsync(PluginsService.RequireManifestSetting, value);

    private static string Staged(string staged)
    {
        var source = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, staged);
        Assert.True(Directory.Exists(source), $"The {staged} fixture was not staged.");
        return source;
    }

    private void Install(string staged, string directory)
    {
        var destination = Path.Combine(_pluginsRoot, directory);
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(Staged(staged)))
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
    }

    private static MemoryStream Package(string staged)
    {
        var package = new MemoryStream();
        using (var archive = new ZipArchive(package, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var file in Directory.GetFiles(Staged(staged)))
                archive.CreateEntryFromFile(file, Path.GetFileName(file));
        package.Position = 0;
        return package;
    }

    private async Task ApproveAllPendingAsync(IPluginsService host)
    {
        await host.LoadPluginsAsync();
        var request = Assert.Single(await _approvals.GetPendingAsync());
        await _approvals.DecideAsync(request.InstallationId, new PluginApprovalDecision
        {
            ManifestSha256 = request.ManifestSha256, AcknowledgeUnsigned = true, AcknowledgeHighRisk = true,
            Decisions = request.Capabilities.Select(c => new PluginCapabilityDecisionInput { Capability = c.Capability, Grant = true }).ToList()
        }, Admin);
    }

    [Theory]
    [InlineData(PluginHostRole.Api)]
    [InlineData(PluginHostRole.JobHost)]
    public async Task ByDefaultAPluginWithoutAManifestLoadsAsBefore(PluginHostRole role)
    {
        Install("PluginFixtures", "Vault");
        Install("PluginFixtures.Connector", "Connector");
        Assert.False(await GetService<ISettingsService>().ConfigurationKeyExistsAsync("plugins_require_manifest"));
        var host = Host(role);

        await host.LoadPluginsAsync();

        Assert.NotNull(await host.GetPluginByNameAsync<INetriskSecretVaultPlugin>(Vault));
        Assert.NotNull((await host.ResolveConnectorAsync(Connector)).Plugin);
        Assert.Equal(2, host.GetLoadedDirectories().Count);
        Assert.Empty(_log.At(LogEventLevel.Error));
    }

    [Theory]
    [InlineData(PluginHostRole.Api, "true")]
    [InlineData(PluginHostRole.Api, " YES ")]
    [InlineData(PluginHostRole.JobHost, "true")]
    [InlineData(PluginHostRole.JobHost, "1")]
    public async Task WhenOnNoHostLoadsAPluginWithoutAManifestAndTheRefusalNamesTheSetting(PluginHostRole role, string value)
    {
        Install("PluginFixtures", "Vault");
        Install("PluginFixtures.Connector", "Connector");
        await RequireManifestAsync(value);
        var host = Host(role);

        await host.LoadPluginsAsync();

        Assert.False(await host.PluginExistsAsync(Vault));
        Assert.False(await host.PluginExistsAsync(Connector));
        Assert.Null(await host.GetPluginByNameAsync<INetriskSecretVaultPlugin>(Vault));
        Assert.Null((await host.ResolveConnectorAsync(Connector)).Plugin);
        Assert.Empty(host.GetLoadedDirectories());

        var refusals = _log.At(LogEventLevel.Error);
        Assert.Equal(2, refusals.Length);
        Assert.All(refusals, r => Assert.Contains("plugins_require_manifest", r));
        Assert.Contains(refusals, r => r.Contains(Vault));
        Assert.Contains(refusals, r => r.Contains(Connector));
    }

    [Theory]
    [InlineData("false")]
    [InlineData("0")]
    [InlineData("")]
    public async Task AnyOtherValueLeavesItOff(string value)
    {
        Install("PluginFixtures", "Vault");
        await RequireManifestAsync(value);
        var host = Host();

        await host.LoadPluginsAsync();

        Assert.True(await host.PluginExistsAsync(Vault));
    }

    [Fact]
    public async Task AnApprovedPluginWithAManifestLoadsWhileThePolicyIsOn()
    {
        Install("PluginFixtures.Extension", "Extension");
        Install("PluginFixtures", "Vault");
        var host = Host();
        await ApproveAllPendingAsync(host);
        await RequireManifestAsync("true");

        await host.LoadPluginsAsync();

        Assert.True(await host.PluginExistsAsync(Extension));
        Assert.False(await host.PluginExistsAsync(Vault));
        Assert.Equal([Vault + ".dll"], (await host.GetPluginsWithoutManifestAsync()).Plugins.Select(p => p.AssemblyName));
    }

    /// <summary>
    /// A settings table that cannot be read must not take every credential plugin down with it: the same rule as the
    /// signature policy, and it is logged.
    /// </summary>
    [Fact]
    public async Task ASettingThatCannotBeReadIsTreatedAsOffAndLogged()
    {
        Install("PluginFixtures", "Vault");
        var settings = Substitute.For<ISettingsService>();
        settings.ConfigurationKeyExistsAsync(PluginsService.RequireManifestSetting)
            .ThrowsAsync(new InvalidOperationException("database unavailable"));
        var host = Host(settings: settings);

        await host.LoadPluginsAsync();

        Assert.True(await host.PluginExistsAsync(Vault));
        Assert.Contains(_log.At(LogEventLevel.Warning), w => w.Contains("plugins_require_manifest") && w.Contains("database unavailable"));
    }

    [Fact]
    public async Task TheListingSaysWhatThePolicyWouldRefuseBeforeItIsTurnedOnAndWhatItRefusedAfter()
    {
        Install("PluginFixtures", "Vault");
        Install("PluginFixtures.Connector", "Connector");
        Install("PluginFixtures.Extension", "Extension");
        var host = Host();

        var before = await host.GetPluginsWithoutManifestAsync();

        Assert.False(before.RequireManifest);
        Assert.Equal([Connector, Vault], before.Plugins.Select(p => p.Name));
        Assert.All(before.Plugins, p => Assert.True(p.IsLoaded));
        Assert.All(before.Plugins, p => Assert.False(string.IsNullOrEmpty(p.Version)));
        Assert.Equal(["Connector", "Vault"], before.Plugins.Select(p => p.PackageName));

        // Turned on but not reloaded yet: still running, and the answer says so instead of claiming they are gone.
        await RequireManifestAsync("true");
        var turnedOn = await host.GetPluginsWithoutManifestAsync();
        Assert.True(turnedOn.RequireManifest);
        Assert.All(turnedOn.Plugins, p => Assert.True(p.IsLoaded));

        await host.LoadPluginsAsync();
        var after = await host.GetPluginsWithoutManifestAsync();

        Assert.True(after.RequireManifest);
        Assert.Equal([Connector + ".dll", Vault + ".dll"], after.Plugins.Select(p => p.AssemblyName));
        Assert.Equal([Connector, Vault], after.Plugins.Select(p => p.Name));
        Assert.All(after.Plugins, p => Assert.False(p.IsLoaded));
        Assert.All(after.Plugins, p => Assert.Null(p.Version));
    }

    /// <summary>
    /// The listing answers for the manifest policy only: a plugin the signature policy already refuses would not come
    /// back by turning this one off.
    /// </summary>
    [Fact]
    public async Task APluginTheSignaturePolicyRefusesIsNotListed()
    {
        Install("PluginFixtures", "Vault");
        await GetService<ISettingsService>().SetConfigurationKeyValueAsync(PluginsService.RequireSignatureSetting, "true");
        await RequireManifestAsync("true");
        var host = Host();

        await host.LoadPluginsAsync();

        Assert.False(await host.PluginExistsAsync(Vault));
        Assert.Empty((await host.GetPluginsWithoutManifestAsync()).Plugins);
        Assert.All(_log.At(LogEventLevel.Error), e => Assert.Contains("plugins_require_signature", e));
    }

    /// <summary>Accepting it would delete the installed version and then load nothing.</summary>
    [Fact]
    public async Task AnUploadWithoutAManifestIsRefusedWhileThePolicyIsOnAndTheInstalledVersionStays()
    {
        Install("PluginFixtures", "Vault");
        var host = Host();
        await host.LoadPluginsAsync();
        await RequireManifestAsync("true");

        await using var package = Package("PluginFixtures");
        var result = await host.InstallPluginPackageAsync(package, "FixtureVaultPlugin.zip", Admin);

        Assert.False(result.Success);
        Assert.Contains("plugins_require_manifest", result.Message);
        Assert.Equal(["Vault"], Directory.GetDirectories(_pluginsRoot).Select(Path.GetFileName));
        Assert.True(File.Exists(Path.Combine(_pluginsRoot, "Vault", "FixtureVaultPlugin.dll")));
    }

    [Fact]
    public async Task AnUploadWithAManifestIsStillOfferedForApprovalWhileThePolicyIsOn()
    {
        await RequireManifestAsync("true");
        var host = Host();

        await using var package = Package("PluginFixtures.Extension");
        var result = await host.InstallPluginPackageAsync(package, "FixtureExtensionPlugin.zip", Admin);

        Assert.True(result.Success, result.Message);
        Assert.Equal(PluginInstallationState.PendingApproval, result.ApprovalRequest!.State);
    }

    [Fact]
    public async Task TurningThePolicyOffBringsTheRefusedPluginsBackAsTheyWere()
    {
        Install("PluginFixtures", "Vault");
        var host = Host();
        await host.LoadPluginsAsync();
        await host.SetPluginEnabledStatusAsync(Vault, true);
        await RequireManifestAsync("true");
        await host.LoadPluginsAsync();
        Assert.False(await host.PluginExistsAsync(Vault));

        await RequireManifestAsync("false");
        await host.LoadPluginsAsync();

        Assert.True(await host.PluginExistsAsync(Vault));
        Assert.True(await host.PluginIsEnabledAsync(Vault));
    }
}
