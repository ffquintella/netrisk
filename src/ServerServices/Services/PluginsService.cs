using Contracts;
using Contracts.Connectors;
using Contracts.Extensions;
using Contracts.Importers;
using Contracts.Secrets;
using System.IO.Compression;
using McMaster.NETCore.Plugins;
using Model.Plugins;
using Model.Services;
using Serilog;
using ServerServices.Interfaces;
using ServerServices.Plugins;
using ServerServices.Plugins.Approval;
using ServerServices.Plugins.Manifest;
using ServerServices.Security;
using Tools.Security;

namespace ServerServices.Services;

public class PluginsService: ServiceBase, IPluginsService
{

    private List<string> _plugins = new List<string>();
    private List<LoadedPluginAssembly> _pluginLoaders = new List<LoadedPluginAssembly>();
    private bool _initialized = false;

    /// <summary>
    /// Every plugin directory name this process has loaded from, whether or not it is still on
    /// disk. An installation never writes into one of them again: CoreCLR caches a loaded assembly
    /// image by path, so a directory that once held a plugin would serve that same plugin's old
    /// code even after being deleted and rewritten. See
    /// <see cref="PluginPackageInstaller.UniqueInstallDirectoryName"/>.
    /// </summary>
    private readonly HashSet<string> _directoriesEverLoaded = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The types a plugin shares with the host: every capability interface of the SDK, and the HTTP client the host hands
    /// in. Listing them is documentation rather than strictly necessary — they all live in Contracts.dll and sharing any
    /// type shares the whole assembly — but the next capability may not, and a plugin whose interface is loaded twice
    /// fails an IsAssignableFrom check with no message that says why. A capability interface missing here fails
    /// <c>PluginSharedTypesInventoryTest</c> (T614).
    /// </summary>
    internal static readonly Type[] SharedPluginTypes =
    [
        typeof(INetriskPlugin), typeof(INetriskModelPlugin), typeof(INetriskFaceIDPlugin),
        typeof(INetriskVulnerabilityClassificationPlugin), typeof(INetriskVulnerabilityImporterPlugin),
        typeof(IDeduplicationStrategyPlugin), typeof(INetriskSecretVaultPlugin), typeof(INetriskIntegrationConnectorPlugin),
        typeof(INetriskUiExtensionPlugin), typeof(IPluginHttpClient)
    ];

    /// <summary>What the last load pass loaded, for the plugin sync catalogue (T395); replaced whole, never mutated.</summary>
    private IReadOnlyList<LoadedPluginDirectory> _loadedDirectories = [];

    /// <summary>The assemblies without a manifest the last load pass met, loaded or refused (T619); replaced whole.</summary>
    private IReadOnlyList<PluginWithoutManifestView> _withoutManifest = [];

    private long _catalogueGeneration;
    private ISettingsService SettingsService { get; }

    /// <summary>
    /// Whether an unsigned or untrusted plugin is refused rather than merely reported
    /// (security finding NR-2026-027). Off by default: turning it on in an upgrade would silently
    /// disable every plugin an installation already runs, and a security control that arrives as an
    /// outage is a control that gets turned back off.
    /// </summary>
    public const string RequireSignatureSetting = "plugins_require_signature";

    /// <summary>SHA-256 thumbprints of the publishers this installation trusts. Empty means any
    /// valid signature is accepted, which still proves the file was not swapped after signing.</summary>
    public const string TrustedPublishersSetting = "plugins_trusted_publishers";

    /// <summary>
    /// Whether a plugin without a manifest is refused rather than loaded (S79 D2.9, T619). Off by default for the reason
    /// <see cref="RequireSignatureSetting"/> is: every plugin that exists today has none.
    /// </summary>
    public const string RequireManifestSetting = "plugins_require_manifest";

    private readonly PluginSignatureVerifier _signatureVerifier;

    /// <summary>
    /// A loaded plugin assembly together with the directory it came from.
    ///
    /// The directory is carried rather than re-derived because it is the unit of installation and of
    /// removal: a plugin is a directory under <c>Plugins/</c>, and both "which installation is this
    /// row" and "what does deleting this plugin delete" are unanswerable from a loader alone.
    /// </summary>
    private sealed record LoadedPluginAssembly(PluginLoader Loader, string Directory, string? PluginKey = null);

    /// <summary>S79 D2: the approval state the load gate consults. Null on a host with none: no manifest plugin loads there.</summary>
    private readonly IPluginApprovalService? _approvals;

    /// <summary>Only the API writes approval state; the job host's copy may be the one at fault (D2.8, D2.10).</summary>
    private readonly PluginHostRole _role;

    public PluginsService(ILogger logger, IDalService dalService, ISettingsService settingsService,
        IPluginApprovalService? approvals = null, PluginHostRole role = PluginHostRole.Api) : base(logger, dalService)
    {
        SettingsService = settingsService;
        _signatureVerifier = new PluginSignatureVerifier(logger);
        _approvals = approvals;
        _role = role;
    }

    /// <summary>
    /// The signature policy in force. Read once per load pass rather than per plugin, and any
    /// failure to read it falls back to "report but do not refuse" — a settings table that cannot be
    /// reached must not take the whole plugin surface down with it.
    /// </summary>
    private async Task<(bool Require, string[] Trusted)> ReadSignaturePolicyAsync()
    {
        try
        {
            var policy = await PluginSignaturePolicy.ReadAsync(SettingsService);
            return (policy.RequireSignature, policy.TrustedPublishers.ToArray());
        }
        catch (Exception ex)
        {
            Log.Warning("Could not read the plugin signature policy, defaulting to report-only: {Message}",
                ex.Message);
            return (false, []);
        }
    }
    
    /// <summary>
    /// Whether <see cref="RequireManifestSetting"/> is on, for one load pass or one upload. Unreadable is off and logged,
    /// the rule of <see cref="ReadSignaturePolicyAsync"/>: refusing would take every vault and connector plugin down
    /// with the settings table, and a plugin without a manifest gains nothing by loading that it did not have before.
    /// </summary>
    private async Task<bool> ReadRequireManifestAsync()
    {
        try
        {
            return await PluginPolicySwitch.IsOnAsync(SettingsService, RequireManifestSetting);
        }
        catch (Exception ex)
        {
            Log.Warning("Could not read '{Setting}', so plugins without a manifest are loaded: {Message}",
                RequireManifestSetting, ex.Message);
            return false;
        }
    }

    private List<PluginDll> GetPluginsDlls()
    {
        var dlls = new List<PluginDll>();

        var dirs = GetPluginsDirs();

        // S57 Q5: a synced copy of an assembly shadows a local one. No directory on the API carries the marker.
        var synced = SyncedAssemblies(dirs);

        foreach (var dir in dirs)
        {
            var pluginPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, dir);
        
            if (Directory.Exists(pluginPath))
            {
                // A directory whose plugin was uninstalled while its assembly was still locked by
                // this process is skipped and swept: the plugin has to disappear from the list on
                // the uninstall, and the files can only go once nothing holds them, which in
                // practice is the next start.
                if (File.Exists(Path.Combine(pluginPath, PluginPackageInstaller.UninstalledMarkerFile)))
                {
                    SweepUninstalled(pluginPath);

                    if (Directory.Exists(pluginPath))
                        Log.Information(
                            "Skipping plugin directory {Path}: it is marked uninstalled and its files " +
                            "are still in use. They will be removed on a later start.", pluginPath);

                    continue;
                }

                var dirPaths = Directory.GetFiles(pluginPath, "*Plugin.dll");
                var isSynced = PluginSyncMarker.IsPresent(pluginPath);

                foreach (var dirPath in dirPaths)
                {
                    if (!isSynced && synced.TryGetValue(Path.GetFileName(dirPath), out var syncedDirectory))
                    {
                        Log.Warning("Skipping the local plugin copy in {Local}: the synced copy in {Synced} takes " +
                                    "precedence for the same assembly", pluginPath, syncedDirectory);
                        continue;
                    }

                    var pdll = new PluginDll
                    {
                        Name = Path.GetFileNameWithoutExtension(dirPath),
                        Path = dirPath,
                        Type = dir
                    };
                    
                    dlls.Add(pdll);
                }
                
            }
            else
            {
                Log.Information("Plugins directory doesn't exist ... creating one");
                Directory.CreateDirectory(pluginPath);
            }
        }

        return dlls;
    }

    /// <summary>
    /// The top-level <c>*Plugin.dll</c> file names carried by synced directories (marker present, not marked uninstalled),
    /// each with the directory that carries it.
    /// </summary>
    private static Dictionary<string, string> SyncedAssemblies(IEnumerable<string> directories)
    {
        var synced = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var directory in directories)
        {
            if (!PluginSyncMarker.IsPresent(directory)) continue;
            if (File.Exists(Path.Combine(directory, PluginPackageInstaller.UninstalledMarkerFile))) continue;

            foreach (var assembly in SafeEnumerate(directory, d => Directory.GetFiles(d, "*Plugin.dll")))
                synced.TryAdd(Path.GetFileName(assembly), directory);
        }

        return synced;
    }

    private string[] GetPluginsDirs()
    {
        var pluginPath = PluginsRoot;

        // A host with no Plugins directory has no plugins; it does not have a broken installation.
        // Without this guard Directory.GetDirectories throws, LoadPluginsAsync fails, and every
        // caller that asks "is a plugin available" gets an exception instead of "no" — which now
        // includes the secret-vault resolver on the credential read path of every integration.
        if (!Directory.Exists(pluginPath))
        {
            Log.Information("Plugins directory {Path} doesn't exist ... creating one", pluginPath);
            Directory.CreateDirectory(pluginPath);
            return [];
        }

        // A staging directory is the previous version of a plugin held aside while its replacement
        // is extracted, so it carries a plugin assembly and would otherwise load as a second copy
        // of the same plugin.
        return Directory.GetDirectories(pluginPath)
            .Where(d => !PluginPackageInstaller.IsStagingDirectory(d))
            .ToArray();
    }

    public async Task<bool> PluginExistsAsync(string pluginName)
    {
        if(!IsInitialized()) await LoadPluginsAsync();
        
        if (_plugins.Contains(pluginName))
        {
            return true;
        }

        return false;
    }

    public async Task<bool> PluginIsEnabledAsync(string pluginName)
    {
        if(!IsInitialized()) await LoadPluginsAsync();
        
        var configured = await SettingsService.ConfigurationKeyExistsAsync("Plugin_" + pluginName + "_Enabled");

        if (configured)
        {
            var enabledVal = await SettingsService.GetConfigurationKeyValueAsync("Plugin_" + pluginName + "_Enabled");
            if (enabledVal == "true")
            {
                return true;
            }
            else
            {
                return false;
            }
        }

        return false;
    }

    public bool IsInitialized()
    {
        return Volatile.Read(ref _initialized);
    }
    

    /// <summary>
    /// Serialises load passes. One instance serves a whole host, and installs and plugin sync reload it while requests
    /// and jobs read it (T447), so two passes must not interleave their writes.
    /// </summary>
    private readonly SemaphoreSlim _loadPass = new(1, 1);

    public async Task LoadPluginsAsync()
    {
        await _loadPass.WaitAsync();
        try
        {
            await LoadPassAsync();
        }
        finally
        {
            _loadPass.Release();
        }
    }

    /// <summary>
    /// One load pass. It builds the new set aside and publishes it whole at the end: a reader during a reload sees the
    /// previous set or the next one. Clearing the lists first made every lookup during a reload answer "not installed"
    /// (PluginsServiceReloadTest).
    /// </summary>
    private async Task LoadPassAsync()
    {
        var (requireSignature, trustedPublishers) = await ReadSignaturePolicyAsync();
        var requireManifest = await ReadRequireManifestAsync();

        var pDlls = GetPluginsDlls();
        var packageDigests = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var loadedDirectories = new List<LoadedPluginDirectory>();
        var pluginLoaders = new List<LoadedPluginAssembly>();
        var plugins = new List<string>();
        var loadedKeys = new HashSet<string>(StringComparer.Ordinal);
        var withoutManifest = new List<PluginWithoutManifestView>();

        foreach (var pDll in pDlls)
        {
            if (!pDll.Path.EndsWith("Plugin.dll")) continue;
            if (!File.Exists(pDll.Path)) continue;

            // Finding NR-2026-027. This does not confine the plugin — nothing in .NET can — but it
            // turns "any DLL in the directory" into "a DLL from a publisher this installation named",
            // and it puts the publisher in the log beside every load.
            var signature = _signatureVerifier.Verify(pDll.Path);
            var trusted = PluginSignatureVerifier.IsTrusted(signature, trustedPublishers);

            if (trusted)
                Log.Information("Plugin assembly {Path} is signed by {Publisher} ({Thumbprint})",
                    pDll.Path, signature.Publisher, signature.Thumbprint);
            else if (requireSignature)
            {
                Log.Error(
                    "REFUSING plugin assembly {Path}: {Detail} The '{Setting}' policy requires a " +
                    "signature from a trusted publisher before a plugin is loaded into the API process.",
                    pDll.Path, signature.Detail ?? "the signature is not from a trusted publisher.",
                    RequireSignatureSetting);
                continue;
            }
            else
                Log.Warning(
                    "Plugin assembly {Path} is loading unverified: {Detail} It will run with the API's " +
                    "full authority. Set '{Setting}' to true once your plugins are signed.",
                    pDll.Path, signature.Detail ?? "no trusted signature.", RequireSignatureSetting);

            // S79 D2.8: a manifest plugin loads only as the active installation approved it. A legacy one is untouched.
            // A gate that cannot decide refuses this one assembly; it never ends the pass for the others.
            GateVerdict gate;
            try
            {
                gate = await GateAsync(pDll.Path, signature, trusted, packageDigests);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "REFUSING plugin assembly {Path}: the load gate could not check it", pDll.Path);
                continue;
            }

            if (gate.Skip) continue;
            var manifest = gate.Manifest;

            PluginWithoutManifestView? legacy = null;
            if (manifest is null)
            {
                legacy = WithoutManifest(pDll.Path);
                withoutManifest.Add(legacy);

                if (requireManifest)
                {
                    Log.Error(
                        "REFUSING plugin assembly {Path}: it carries no manifest and the '{Setting}' policy requires one. " +
                        "Install a version with a manifest, or turn the policy off.", pDll.Path, RequireManifestSetting);
                    continue;
                }
            }

            // One copy per plugin key in a pass: two would answer every lookup with an undefined choice (D2.1).
            if (manifest is not null && loadedKeys.Contains(manifest.Id))
            {
                Log.Warning("Skipping plugin {Key} in {Path}: another copy of it is already loaded", manifest.Id, pDll.Path);
                continue;
            }

            PluginLoader? manifestLoader = null;

            try
            {
                var pluginLoader = PluginLoader.CreateFromAssemblyFile(pDll.Path, sharedTypes: SharedPluginTypes);
                var loadedFrom = Path.GetDirectoryName(pDll.Path) ?? string.Empty;
                if (manifest is null) pluginLoaders.Add(new LoadedPluginAssembly(pluginLoader, loadedFrom));
                else manifestLoader = pluginLoader;
                _directoriesEverLoaded.Add(new DirectoryInfo(loadedFrom).Name);

                var pluginTypes = pluginLoader.LoadDefaultAssembly()
                    .GetTypes()
                    .Where(t => typeof(INetriskPlugin).IsAssignableFrom(t));

                var identities = new List<LoadedPluginIdentity>();
                var instances = new List<INetriskPlugin>();

                void Record(INetriskPlugin plugin)
                {
                    // A name is recorded once even when two directories hold the same plugin: the
                    // list is asked "does this plugin exist", and answering it twice served no
                    // caller while making every duplicate installation look like two plugins.
                    if (!plugins.Contains(plugin.PluginName)) plugins.Add(plugin.PluginName);
                    identities.Add(new LoadedPluginIdentity(plugin.PluginName, plugin.PluginVersion));

                    Log.Information($"Plugin {plugin.PluginName} loaded");
                }

                foreach (var pluginType in pluginTypes)
                {
                    var plugin = (INetriskPlugin)Activator.CreateInstance(pluginType)! as INetriskPlugin;

                    if (manifest is null) Record(plugin);
                    else instances.Add(plugin);
                }

                // D2.8 step 3: a manifest plugin that is not what its manifest says is discarded before it is listed.
                if (manifest is not null)
                {
                    var refusal = PluginIdentityCheck.Refusal(manifest, instances);
                    if (refusal is not null)
                    {
                        Log.Error("REFUSING plugin assembly {Path} ({Key}): {Refusal}. It is not loaded.", pDll.Path,
                            manifest.Id, refusal);
                        pluginLoader.Dispose();
                        continue;
                    }

                    pluginLoaders.Add(new LoadedPluginAssembly(pluginLoader, loadedFrom, manifest.Id));
                    loadedKeys.Add(manifest.Id);
                    manifestLoader = null;
                    instances.ForEach(Record);
                }

                // Recorded only once every plugin type instantiated: the sync catalogue offers what actually loaded.
                loadedDirectories.Add(new LoadedPluginDirectory(Path.GetFullPath(loadedFrom),
                    Path.GetFileName(pDll.Path), identities, signature.IsSigned, signature.Thumbprint));

                if (legacy is not null && identities.Count > 0)
                {
                    legacy.Name = string.Join(", ", identities.Select(i => i.Name));
                    legacy.Version = string.Join(", ", identities.Select(i => i.Version).Distinct());
                    legacy.IsLoaded = true;
                }
            }
            catch (Exception e)
            {
                Log.Error(e, $"Error loading plugin {pDll}");
                manifestLoader?.Dispose();
            }
        }
    
        Volatile.Write(ref _pluginLoaders, pluginLoaders);
        Volatile.Write(ref _plugins, plugins);
        Volatile.Write(ref _loadedDirectories, loadedDirectories);
        Volatile.Write(ref _withoutManifest, withoutManifest);
        Interlocked.Increment(ref _catalogueGeneration);
        Volatile.Write(ref _initialized, true);
    }
    
    private static PluginWithoutManifestView WithoutManifest(string assemblyPath) => new()
    {
        Name = Path.GetFileNameWithoutExtension(assemblyPath),
        AssemblyName = Path.GetFileName(assemblyPath),
        PackageName = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(assemblyPath)) ?? string.Empty).Name
    };

    public async Task<PluginsWithoutManifestView> GetPluginsWithoutManifestAsync()
    {
        if (!IsInitialized()) await LoadPluginsAsync();

        return new PluginsWithoutManifestView
        {
            RequireManifest = await PluginPolicySwitch.IsOnAsync(SettingsService, RequireManifestSetting),
            Plugins = Volatile.Read(ref _withoutManifest).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList()
        };
    }

    /// <summary>What the load gate decided for one assembly: skip it, or load it (with its manifest, or as a legacy plugin).</summary>
    private readonly record struct GateVerdict(bool Skip, PluginManifest? Manifest);

    /// <summary>
    /// S79 D2.8 steps 1 and 2, before any code of the assembly runs. A legacy plugin (no manifest) passes unchanged
    /// (D2.9). A manifest plugin loads only when its files are the active installation's: same package digest, manifest
    /// digest and signature thumbprint. Every failure to tell is a refusal.
    /// </summary>
    private async Task<GateVerdict> GateAsync(string assemblyPath, PluginSignatureResult signature, bool trusted,
        Dictionary<string, string?> packageDigests)
    {
        var read = PluginManifestReader.ReadFromAssembly(assemblyPath);
        if (read.Status == PluginManifestStatus.Legacy) return new GateVerdict(false, null);
        if (read.Status != PluginManifestStatus.Valid || read.Manifest is null)
        {
            Log.Error("REFUSING plugin assembly {Path}: its manifest is refused: {Error}", assemblyPath, read.Error);
            return new GateVerdict(true, null);
        }

        var manifest = read.Manifest;
        if (_approvals is null)
        {
            Log.Error("REFUSING plugin assembly {Path} ({Key}): this host has no approval service to check it against",
                assemblyPath, manifest.Id);
            return new GateVerdict(true, null);
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(assemblyPath)) ?? string.Empty;
        if (!packageDigests.TryGetValue(directory, out var packageSha256))
        {
            packageSha256 = PluginPackageDigest.Compute(directory, out var problem);
            if (packageSha256 is null)
                Log.Error("REFUSING plugin assembly {Path} ({Key}): its package cannot be digested: {Problem}",
                    assemblyPath, manifest.Id, problem);
            packageDigests[directory] = packageSha256;
        }

        if (packageSha256 is null) return new GateVerdict(true, null);

        var observed = new PluginBindingObservation(read.ManifestSha256, packageSha256,
            signature.IsSigned ? signature.Thumbprint : null);
        var directoryName = new DirectoryInfo(directory).Name;

        try
        {
            var binding = await _approvals.GetActiveBindingAsync(manifest.Id);
            var differs = binding is null ? null : PluginApprovalService.Differs(binding, observed);
            var ownDirectory = binding is not null && SameName(binding.InstallDirectory, directoryName);

            if (binding is not null && differs is null)
            {
                // The API loads the approved directory only: an identical copy elsewhere would be a second, independently
                // switched instance. The job host's synced copies carry names of their own, so there the digest decides.
                if (_role != PluginHostRole.Api || ownDirectory) return new GateVerdict(false, manifest);
                Log.Warning("Skipping plugin {Key} {Version} in {Directory}: a copy of the approved package, which loads from {Approved}",
                    manifest.Id, manifest.Version, directory, binding.InstallDirectory);
                return new GateVerdict(true, null);
            }

            // The approved directory itself no longer holds what was approved: tampered, or half-replaced by hand.
            if (binding is not null && ownDirectory)
            {
                Log.Error("REFUSING plugin {Key} {Version} in {Directory}: its {Differs} differs from the approved package",
                    manifest.Id, manifest.Version, directory, differs);
                if (_role == PluginHostRole.Api) await _approvals.MarkBindingBrokenAsync(binding.InstallationId, differs!);
                return new GateVerdict(true, null);
            }

            if (_role != PluginHostRole.Api)
            {
                Log.Warning("Skipping plugin {Key} {Version} in {Directory}: it is not the approved package{Detail}",
                    manifest.Id, manifest.Version, directory,
                    binding is null ? " (no installation of it is approved)" : $" ({differs} differs)");
                return new GateVerdict(true, null);
            }

            // A directory whose recorded installation no longer matches its files (a broken binding's, typically) is not
            // offered for review by the load pass: the changed files would read as an ordinary new request. Only an
            // administrator's upload, or "Verify again" once the files are put back, brings that plugin back.
            var recorded = await _approvals.GetBindingByDirectoryAsync(directoryName);
            if (recorded is not null && PluginApprovalService.Differs(recorded, observed) is { } changed)
            {
                Log.Error("REFUSING plugin {Key} {Version} in {Directory}: its {Differs} differs from what was recorded for that " +
                          "directory ({Recorded} {RecordedVersion}); upload the package to have it reviewed",
                    manifest.Id, manifest.Version, directory, changed, recorded.PluginKey, recorded.PluginVersion);
                return new GateVerdict(true, null);
            }

            // Found on disk by the API: registered for review (or carried over, D2.5) under the host's own name.
            var registration = await _approvals.RegisterAsync(new PluginPackageCandidate(manifest, read.ManifestJson!,
                read.ManifestSha256!, packageSha256, trusted, observed.SignatureThumbprint, directoryName), PluginApprovalActor.System);

            if (registration.IsActive)
            {
                // Loaded only as the active installation's own directory, the same rule as above.
                var active = await _approvals.GetActiveBindingAsync(manifest.Id);
                if (active is not null && active.InstallationId == registration.Request.InstallationId &&
                    SameName(active.InstallDirectory, directoryName) && PluginApprovalService.Differs(active, observed) is null)
                    return new GateVerdict(false, manifest);

                Log.Warning("Skipping plugin {Key} {Version} in {Directory}: it is approved in another directory",
                    manifest.Id, manifest.Version, directory);
                return new GateVerdict(true, null);
            }

            Log.Information("Plugin {Key} {Version} in {Directory} waits for approval ({State}); it is not loaded",
                manifest.Id, manifest.Version, directory, registration.Request.State);
            return new GateVerdict(true, null);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "REFUSING plugin {Key} in {Directory}: its approval could not be checked", manifest.Id, directory);
            return new GateVerdict(true, null);
        }
    }

    private static bool SameName(string? left, string? right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    public async Task<ServiceInformation> GetInfoAsync()
    {
        return await Task.Run(() =>
        {
            var information = new ServiceInformation
            {
                IsServiceAvailable = true,
                ServiceName = "PluginsService",
                ServiceVersion = "1.0",
                ServiceDescription = "Plugins service for managing plugins",
                ServiceUrl = "/plugins",
                ServiceNeedsPlugin = false,
                ServicePluginInstalled = false
            };

            return information;
        });
        
    }

    public async Task SetPluginEnabledStatusAsync(string pluginName, bool enabled)
    {
        if (enabled)
        {
            await SettingsService.SetConfigurationKeyValueAsync("Plugin_" + pluginName + "_Enabled", "true");
        }
        else
        {
            await SettingsService.SetConfigurationKeyValueAsync("Plugin_" + pluginName + "_Enabled", "false");
        }

        Interlocked.Increment(ref _catalogueGeneration);
    }

    public async Task<List<PluginInfo>> GetPluginsAsync()
    {

        var pluginInfos = new List<PluginInfo>();
        
        if(!IsInitialized()) await LoadPluginsAsync();

        ConnectorCensus? census = null;

        foreach (var loaded in _pluginLoaders)
        {
            var pluginTypes = LoadableTypes(loaded.Loader).Where(t => typeof(INetriskPlugin).IsAssignableFrom(t));

            foreach (var pluginType in pluginTypes)
            {
                var packageName = new DirectoryInfo(loaded.Directory).Name;

                // A plugin whose constructor or identity throws is listed with the reason, never instantiated again.
                if (!TryCreate(pluginType, loaded.Directory, out var created, out var name, out var version, out var reason))
                {
                    pluginInfos.Add(new PluginInfo
                    {
                        Name = name ?? pluginType.Name, Version = version ?? string.Empty,
                        IsEnabled = await PluginIsEnabledAsync(name ?? pluginType.Name), PackageName = packageName,
                        IncompatibilityReason = reason, PluginKey = loaded.PluginKey
                    });
                    continue;
                }

                var netriskPlugin = created!;
                var pluginInfo = new PluginInfo
                {
                    Name = name!,
                    Description = SafeDescription(netriskPlugin),
                    Version = version!,
                    IsEnabled = await PluginIsEnabledAsync(name!),
                    PackageName = packageName,
                    PluginKey = loaded.PluginKey,
                    IncompatibilityReason = (netriskPlugin as INetriskIntegrationConnectorPlugin) is { } connector
                        ? ConnectorCompatibility.Refusal(connector) ??
                          (census ??= TakeConnectorCensus()).KindRefusal(connector, name!)
                        : null
                };

                pluginInfos.Add(pluginInfo);
            }
        }

        return PluginListing.CollapseVersions(pluginInfos);
    }

    public async Task<T> GetPluginAsync<T>(string pluginName) where T: INetriskPlugin
    {
        if(!IsInitialized()) await LoadPluginsAsync();
        
        if(!await PluginExistsAsync(pluginName)) throw new Exception($"Plugin {pluginName} not found");

        //if (typeof(T).Name != pluginName) throw new Exception($"Plugin Name must match the return type not found");

        foreach (var pluginLoader in _pluginLoaders.Select(l => l.Loader))
        {
            var pluginTypes = pluginLoader.LoadDefaultAssembly()
                .GetTypes()
                .Where(tp => typeof(T).IsAssignableFrom(tp));

            foreach (var pluginType in pluginTypes)
            {
                var netriskPlugin = (T)Activator.CreateInstance(pluginType)!;
                    
                return netriskPlugin;
                
            }  
        }
        
        throw new Exception($"Plugin {pluginName} not found");
        
    }

    public async Task<T?> GetPluginByNameAsync<T>(string pluginName) where T : INetriskPlugin
    {
        if (!IsInitialized()) await LoadPluginsAsync();

        // The name is matched, not assumed. GetPluginAsync<T> checks that *some* plugin with the
        // requested name exists and then returns the first instance assignable to T from any loader,
        // which on an installation with two plugins of the same capability silently returns the
        // wrong one. A vault connection names the plugin that services it precisely so that cannot
        // happen, so this overload has to honour it.
        //
        // Matching the name is not sufficient on its own, because the same name can be on disk
        // twice. Of those, the newest version serves: see PluginListing.PreferNewestPerName.
        return Newest(Candidates<T>(), pluginName);
    }

    /// <summary>The newest installed version named <paramref name="pluginName"/>, by the identity read once per instance.</summary>
    private static T? Newest<T>(IEnumerable<PluginCandidate<T>> candidates, string pluginName) where T : INetriskPlugin
    {
        var matches = candidates.Where(c => string.Equals(c.Name, pluginName, StringComparison.Ordinal)).ToList();
        return PluginListing.PreferNewestPerName(matches, c => c.Name, c => c.Version).Select(c => c.Plugin).FirstOrDefault();
    }

    public async Task<ConnectorResolution> ResolveConnectorAsync(string pluginName)
    {
        if (!IsInitialized()) await LoadPluginsAsync();

        var broken = new List<BrokenPlugin>();
        var plugin = Newest(Candidates<INetriskIntegrationConnectorPlugin>(broken), pluginName);

        if (plugin is null)
        {
            // Installed but unusable is a refusal, not "not installed": its runs fail at once rather than wait (S4 §4).
            if (broken.FirstOrDefault(b => string.Equals(b.Name, pluginName, StringComparison.Ordinal)) is not { } unusable)
                return new ConnectorResolution(null, null);
            Log.Warning("Connector plugin {Name} refused: {Reason}", pluginName, unusable.Reason);
            return new ConnectorResolution(null, unusable.Reason, Broken: true);
        }

        var refusal = ConnectorCompatibility.Refusal(plugin);
        var kindRefused = false;

        if (refusal is null)
        {
            refusal = TakeConnectorCensus().KindRefusal(plugin, pluginName);
            kindRefused = refusal is not null;
        }

        refusal ??= InitializeWithoutLogger(plugin);

        if (refusal is not null)
            Log.Warning("Connector plugin {Name} refused: {Reason}", pluginName, refusal);

        return refusal is null
            ? new ConnectorResolution(plugin, null)
            : new ConnectorResolution(null, refusal, kindRefused);
    }

    public async Task<IReadOnlyList<ConnectorCandidate>> GetConnectorsAsync()
    {
        if (!IsInitialized()) await LoadPluginsAsync();

        var census = TakeConnectorCensus();
        var candidates = new List<ConnectorCandidate>();

        foreach (var (plugin, name) in census.Connectors)
        {
            var refusal = ConnectorCompatibility.Refusal(plugin);
            var kindRefused = false;

            if (refusal is null)
            {
                refusal = census.KindRefusal(plugin, name);
                kindRefused = refusal is not null;
            }

            refusal ??= InitializeWithoutLogger(plugin);

            candidates.Add(new ConnectorCandidate(refusal is null ? plugin : null, name, ConnectorCensus.SafeKind(plugin),
                await PluginIsEnabledAsync(name), refusal, kindRefused));
        }

        // One whose constructor or identity threw is listed refused, with no kind; the others are unaffected.
        foreach (var unusable in census.Broken)
            candidates.Add(new ConnectorCandidate(null, unusable.Name, null, await PluginIsEnabledAsync(unusable.Name),
                unusable.Reason, false));

        return candidates;
    }

    /// <summary>
    /// A connector gets no host logger (connector spec S2 §2, SEC-1b): it logs only through the redacting
    /// <c>ConnectorContext.Logger</c>. A plugin that cannot initialise without one is refused, not run.
    /// </summary>
    private static string? InitializeWithoutLogger(INetriskIntegrationConnectorPlugin plugin)
    {
        try
        {
            plugin.Initialize(null);
            return null;
        }
        catch (Exception ex)
        {
            return $"The connector plugin failed to initialise without a host logger ({ex.GetType().Name}).";
        }
    }

    /// <summary>The loaded connectors and importer names a connector kind is checked against (T34).</summary>
    private ConnectorCensus TakeConnectorCensus()
    {
        var broken = new List<BrokenPlugin>();
        var connectors = PluginListing
            .PreferNewestPerName(Candidates<INetriskIntegrationConnectorPlugin>(broken), c => c.Name, c => c.Version)
            .Select(c => (c.Plugin, c.Name))
            .ToList();

        var importers = ServerServices.Importers.ImporterRegistry.BuiltInNames
            .Concat(Candidates<Contracts.Importers.INetriskVulnerabilityImporterPlugin>()
                .Select(c => ConnectorCensus.SafeImporterName(c.Plugin)))
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .ToList();

        return new ConnectorCensus(connectors, importers, broken);
    }

    private sealed class ConnectorCensus(
        List<(INetriskIntegrationConnectorPlugin Plugin, string Name)> connectors,
        List<string?> importers,
        List<BrokenPlugin> broken)
    {
        public List<(INetriskIntegrationConnectorPlugin Plugin, string Name)> Connectors { get; } = connectors;

        /// <summary>Connector types whose constructor or identity getter threw: refused, with the reason.</summary>
        public List<BrokenPlugin> Broken { get; } = broken;

        private readonly List<(string PluginName, string? Kind)> _kinds =
            connectors.Select(c => (c.Name, SafeKind(c.Plugin))).ToList();

        public string? KindRefusal(INetriskIntegrationConnectorPlugin plugin, string pluginName) =>
            ConnectorKindRules.Refusal(pluginName, SafeKind(plugin), _kinds, importers);

        /// <summary>Third-party code: a getter that throws reads as no kind, which the rules refuse.</summary>
        public static string? SafeKind(INetriskIntegrationConnectorPlugin plugin)
        {
            try
            {
                return plugin.ConnectorKind;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static string? SafeImporterName(Contracts.Importers.INetriskVulnerabilityImporterPlugin plugin)
        {
            try
            {
                return plugin.Name;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }

    /// <summary>One plugin instance with the directory it came from and its identity, read once.</summary>
    private sealed record PluginCandidate<T>(T Plugin, string Directory, string Name, string Version);

    /// <summary>A plugin type whose constructor or identity getter threw. It is never handed out; it is listed refused.</summary>
    private sealed record BrokenPlugin(string Name, string Directory, string Reason);

    /// <summary>Types already reported broken, so each is logged once rather than on every listing and lookup.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Type, byte> _reportedBroken = new();

    /// <summary>
    /// Every instantiable plugin implementing <typeparamref name="T"/>, in loader order, with the
    /// directory each came from. One that throws is skipped (and added to <paramref name="broken"/>),
    /// so a single faulty plugin never fails the lookup of the others.
    /// </summary>
    private List<PluginCandidate<T>> Candidates<T>(List<BrokenPlugin>? broken = null) where T : INetriskPlugin
    {
        var candidates = new List<PluginCandidate<T>>();

        foreach (var loaded in _pluginLoaders)
        {
            foreach (var pluginType in LoadableTypes(loaded.Loader).Where(t => typeof(T).IsAssignableFrom(t)))
            {
                if (!TryCreate(pluginType, loaded.Directory, out var created, out var name, out var version, out var reason))
                {
                    broken?.Add(new BrokenPlugin(name ?? pluginType.Name, loaded.Directory, reason!));
                    continue;
                }

                if (created is not T candidate) continue;

                candidates.Add(new PluginCandidate<T>(candidate, loaded.Directory, name!, version!));
            }
        }

        return candidates;
    }

    /// <summary>
    /// Third-party code runs here — the constructor and the <c>PluginName</c> and <c>PluginVersion</c>
    /// getters — inside a guard: a throw refuses that plugin alone, with a reason naming the member and
    /// the exception type (never its message, which is the plugin's text), logged once per type.
    /// </summary>
    private bool TryCreate(Type type, string directory, out INetriskPlugin? plugin, out string? name, out string? version,
        out string? reason)
    {
        plugin = null;
        name = null;
        version = null;
        reason = null;
        var member = "constructor";

        try
        {
            var created = (INetriskPlugin)Activator.CreateInstance(type)!;
            member = nameof(INetriskPlugin.PluginName);
            name = created.PluginName;
            member = nameof(INetriskPlugin.PluginVersion);
            version = created.PluginVersion;
            plugin = created;
            return true;
        }
        catch (Exception ex)
        {
            var cause = ex is System.Reflection.TargetInvocationException { InnerException: { } inner } ? inner : ex;
            reason = member == "constructor"
                ? $"The plugin could not be created: its constructor threw {cause.GetType().Name}."
                : $"The plugin cannot be used: reading its {member} threw {cause.GetType().Name}.";
            if (_reportedBroken.TryAdd(type, 0))
                Log.Error("Plugin type {Type} in {Directory} is refused: {Reason}", type.FullName, directory, reason);
            return false;
        }
    }

    /// <summary>The description for the administration list; a getter that throws reads as none.</summary>
    private static string SafeDescription(INetriskPlugin plugin)
    {
        try
        {
            return plugin.PluginDescription ?? string.Empty;
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    public async Task<List<T>> GetEnabledPluginsAsync<T>() where T : INetriskPlugin
    {
        if (!IsInitialized()) await LoadPluginsAsync();

        // One entry per plugin name, newest version. A plugin installed twice used to be offered
        // twice here — two rows in the vault connection editor for one plugin, and no way for the
        // caller to tell which of them a later lookup would resolve to.
        var candidates = PluginListing.PreferNewestPerName(Candidates<T>(), c => c.Name, c => c.Version);

        var found = new List<T>();

        foreach (var candidate in candidates)
        {
            if (!await PluginIsEnabledAsync(candidate.Name)) continue;

            found.Add(candidate.Plugin);
        }

        return found;
    }

    public async Task<INetriskUiExtensionPlugin?> CreateUiExtensionAsync(string pluginKey, string version)
    {
        if (!IsInitialized()) await LoadPluginsAsync();

        // By manifest key and not by name: a plugin without a manifest can call itself anything, and it was approved as nothing.
        foreach (var loaded in _pluginLoaders.Where(l => l.PluginKey is not null && l.PluginKey == pluginKey))
        foreach (var type in LoadableTypes(loaded.Loader).Where(t => typeof(INetriskUiExtensionPlugin).IsAssignableFrom(t)))
        {
            if (!TryCreate(type, loaded.Directory, out var created, out _, out var createdVersion, out _)) continue;
            if (created is INetriskUiExtensionPlugin extension && createdVersion == version) return extension;

            Log.Warning("Extension plugin {Key} is loaded as version {Loaded}, and the approved one is {Approved}: not used",
                pluginKey, createdVersion, version);
        }

        return null;
    }

    /// <summary>
    /// Overrides the plugins root. Set it to keep plugins outside the deployed application
    /// directory -- a mounted volume in a container, a path a test owns -- and leave it unset for
    /// the default, which is <c>Plugins</c> beside the host's binaries.
    /// </summary>
    public const string PluginsPathEnvironmentVariable = "NETRISK_PLUGINS_PATH";

    /// <summary>
    /// The host's plugins root — the directory whose subdirectories each hold one plugin.
    /// </summary>
    /// <remarks>
    /// Read on every access rather than cached, because the value it answers has to be able to
    /// change between load passes: that is what lets a test give each case its own root, and a
    /// loaded plugin assembly stays locked by this process for its lifetime, so reusing one root
    /// across cases cannot be cleaned up between them.
    /// </remarks>
    public static string PluginsRoot
    {
        get
        {
            var configured = Environment.GetEnvironmentVariable(PluginsPathEnvironmentVariable);

            return string.IsNullOrWhiteSpace(configured)
                ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Plugins")
                : configured;
        }
    }

    public Task<PluginInstallResult> InstallPluginPackageAsync(Stream package, string fileName) =>
        InstallPluginPackageAsync(package, fileName, PluginApprovalActor.System);

    /// <summary>
    /// The file side of an approval decision (S79 D2.4–D2.6): removes the directories the decision retired, switches a
    /// revoked plugin off, and reloads so the gate sees the new state.
    /// </summary>
    public async Task ApplyApprovalOutcomeAsync(PluginApprovalOutcome outcome)
    {
        var remove = outcome.DirectoriesToRemove.ToList();
        foreach (var legacy in LegacyCopiesOf(outcome))
            if (!remove.Contains(legacy, StringComparer.OrdinalIgnoreCase))
            {
                Log.Information("Retiring the legacy copy {Directory} of plugin {Name}: its manifest version was approved",
                    legacy, outcome.PluginName);
                remove.Add(legacy);
            }

        foreach (var name in remove)
        {
            string directory;
            try
            {
                directory = SafePathTool.CombineWithin(PluginsRoot, name);
            }
            catch (ArgumentException ex)
            {
                Log.Error(ex, "Refused to remove the plugin directory {Directory}: it is not inside the plugins root", name);
                continue;
            }

            if (!Directory.Exists(directory)) continue;
            TryDelete(directory);
            if (Directory.Exists(directory)) MarkUninstalled(directory);
        }

        if (outcome.DisablePlugin) await SetPluginEnabledStatusAsync(outcome.PluginName, false);

        await LoadPluginsAsync();
    }

    /// <summary>
    /// D2.9 to D2.5: the legacy (no manifest) directories an approval retires. An upload left them serving while its
    /// manifest version waited; once that version is active they would load beside it under one plugin name. Found
    /// by the same assembly file name, as an upload finds what it supersedes, or by providing the approved plugin's name.
    /// </summary>
    private List<string> LegacyCopiesOf(PluginApprovalOutcome outcome)
    {
        if (outcome.ActivatedDirectory is null) return [];

        string activated;
        try
        {
            activated = SafePathTool.CombineWithin(PluginsRoot, outcome.ActivatedDirectory);
        }
        catch (ArgumentException)
        {
            return [];
        }

        if (!Directory.Exists(activated)) return [];

        var assemblyNames = SafeEnumerate(activated, d => Directory.GetFiles(d, "*" + PluginPackageInstaller.PluginAssemblySuffix))
            .Select(Path.GetFileName).Where(f => f is not null).Select(f => f!).ToList();

        return SupersededDirectories(PluginsRoot, outcome.ActivatedDirectory, assemblyNames)
            .Concat(DirectoriesProviding(outcome.PluginName))
            .Where(d => !SameDirectory(d, activated) && IsLegacyDirectory(d))
            .Select(d => new DirectoryInfo(d).Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>A directory whose plugin assemblies all carry no manifest; a manifest package is never retired this way.</summary>
    private static bool IsLegacyDirectory(string directory)
    {
        var assemblies = SafeEnumerate(directory, d => Directory.GetFiles(d, "*" + PluginPackageInstaller.PluginAssemblySuffix));
        return assemblies.Length > 0 &&
               assemblies.All(a => PluginManifestReader.ReadFromAssembly(a).Status == PluginManifestStatus.Legacy);
    }

    /// <summary>"Verify again" (D2.8): re-hashes a broken installation's directory and restores it if the files match.</summary>
    public async Task<PluginApprovalOutcome> VerifyInstallationAsync(int installationId, PluginApprovalActor actor)
    {
        var approvals = _approvals ?? throw new InvalidOperationException("This host has no plugin approval service.");
        var binding = await approvals.GetBindingAsync(installationId) ?? throw new Model.Exceptions.PluginApprovalRefusedException(
            Model.Exceptions.PluginApprovalRefusedException.NotFound, $"There is no plugin installation {installationId}.");

        var observed = Observe(binding.InstallDirectory);
        var outcome = await approvals.RestoreBindingAsync(installationId, observed, actor);
        await LoadPluginsAsync();
        return outcome;
    }

    /// <summary>What the files of one installation directory hash to now; nulls where they cannot be read.</summary>
    private PluginBindingObservation Observe(string directoryName)
    {
        string directory;
        try
        {
            directory = SafePathTool.CombineWithin(PluginsRoot, directoryName);
        }
        catch (ArgumentException)
        {
            return new PluginBindingObservation(null, null, null);
        }

        var assembly = Directory.Exists(directory)
            ? Directory.GetFiles(directory, "*" + PluginPackageInstaller.PluginAssemblySuffix).OrderBy(f => f, StringComparer.Ordinal).FirstOrDefault()
            : null;
        if (assembly is null) return new PluginBindingObservation(null, null, null);

        var read = PluginManifestReader.ReadFromAssembly(assembly);
        var signature = _signatureVerifier.Verify(assembly);
        return new PluginBindingObservation(read.ManifestSha256, PluginPackageDigest.Compute(directory, out _),
            signature.IsSigned ? signature.Thumbprint : null);
    }

    public async Task<PluginInstallResult> InstallPluginPackageAsync(Stream package, string fileName, PluginApprovalActor actor)
    {
        var fallbackName = PluginPackageInstaller.DerivePackageName(fileName);
        var packageName = fallbackName;

        if (packageName is null)
            return Failure(string.Empty,
                $"'{fileName}' does not give a usable plugin directory name. Rename the package using " +
                "letters, digits, dashes and underscores.");

        // The upload is buffered to disk before anything is inspected. ZipArchive needs a seekable
        // stream, and a request body is not one; buffering also puts a hard ceiling on the upload
        // before the archive gets a say in how big it claims to be.
        var tempFile = Path.Combine(Path.GetTempPath(), $"netrisk-plugin-{Guid.NewGuid():N}.zip");

        try
        {
            await using (var buffer = File.Create(tempFile))
            {
                var copied = await CopyBoundedAsync(package, buffer, PluginPackageInstaller.MaxPackageBytes);

                if (copied is null)
                    return Failure(packageName,
                        $"The package is larger than {PluginPackageInstaller.MaxPackageBytes / (1024 * 1024)} MB.");

                if (copied == 0)
                    return Failure(packageName, "The uploaded file is empty.");
            }

            using var archive = OpenArchive(tempFile, out var openError);

            if (archive is null)
                return Failure(packageName, openError!);

            var validation = PluginPackageInstaller.Validate(PluginPackageInstaller.Describe(archive));

            if (!validation.IsValid)
                return Failure(packageName, validation.Error!);

            // The directory is named after the plugin assembly, not the uploaded file: a package
            // named for its release (BastionVaultPlugin-1.2.1.zip) would otherwise install under a
            // name that says nothing about the plugin inside it, and the earlier installation
            // could not be recognised and removed.
            var baseName = PluginPackageInstaller.DeriveInstallDirectoryName(validation) ?? fallbackName!;

            var pluginsRoot = PluginsRoot;
            Directory.CreateDirectory(pluginsRoot);

            // ...and it carries an install stamp, so every upload lands on a path this process has
            // never loaded. Installing over the previous directory does not work: the runtime
            // caches a loaded assembly image by path and hands the old one back on the reload, so
            // the upload reported success and the list kept showing the version before it until
            // the host was restarted. The previous directory is removed below rather than reused.
            packageName = PluginPackageInstaller.UniqueInstallDirectoryName(
                baseName, DateTime.UtcNow,
                candidate => _directoriesEverLoaded.Contains(candidate) ||
                             Directory.Exists(Path.Combine(pluginsRoot, candidate)));

            var targetDirectory = SafePathTool.CombineWithin(pluginsRoot, packageName);
            var replaced = Directory.Exists(targetDirectory);

            // Every earlier installation of this same plugin assembly, under whatever name it
            // was given. This is the whole of the replacement now that the target is always a new
            // directory, and it is not optional: two copies of one plugin have two independent
            // enabled switches, and which of them a capability lookup resolves is not defined.
            var superseded = SupersededDirectories(pluginsRoot, packageName,
                PluginPackageInstaller.PluginAssemblyNames(validation.Files));

            // A replacement is staged, not overwritten in place: if extraction dies half-way the
            // installation would otherwise be left with a directory holding half of one version of
            // the plugin and half of another, which loads and misbehaves rather than failing.
            // Staged beside the target rather than under the temp directory: the staging step is a
            // rename, and a rename only works within one filesystem. On a Linux host the temp
            // directory is a different one from the application directory, so every upload over an
            // already-installed plugin failed with "Invalid cross-device link" (EXDEV). See
            // PluginPackageInstaller.StagingDirectory.
            ClearStagingDirectories(pluginsRoot);

            var backup = replaced
                ? PluginPackageInstaller.StagingDirectory(pluginsRoot, Guid.NewGuid().ToString("N"))
                : null;

            if (backup is not null) Directory.Move(targetDirectory, backup);

            List<string> written;

            try
            {
                written = PluginPackageInstaller.Extract(archive, validation, targetDirectory);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to extract plugin package {Package}", packageName);

                TryDelete(targetDirectory);
                if (backup is not null) Directory.Move(backup, targetDirectory);

                return Failure(packageName,
                    $"The package could not be unpacked: {ex.Message}" +
                    (backup is not null ? " The previous version was restored." : string.Empty));
            }

            // S79 D2: a package with a manifest is registered for approval before anything of it loads. Pending, it leaves
            // every earlier installation in place: the approved version keeps serving until the new one is decided (D2.5).
            PluginRegistration? registration;
            try
            {
                registration = await RegisterUploadAsync(targetDirectory, packageName, actor);
            }
            catch (Exception ex)
            {
                if (ex is not PackageRefusedException)
                    Log.Error(ex, "Could not register plugin package {Package} for approval", packageName);

                TryDelete(targetDirectory);
                if (backup is not null) Directory.Move(backup, targetDirectory);
                return Failure(packageName, ex is PackageRefusedException
                    ? ex.Message
                    : "The package could not be registered for approval. Check the server log.");
            }

            if (backup is not null) TryDelete(backup);

            var removedDirectories = new List<string>();

            if (registration is { IsActive: false }) superseded = [];

            foreach (var directory in superseded)
            {
                TryDelete(directory);

                if (Directory.Exists(directory))
                {
                    MarkUninstalled(directory);
                    Log.Warning(
                        "Superseded plugin directory {Directory} could not be deleted; it is marked " +
                        "uninstalled and will be removed on a later start.", directory);
                }

                removedDirectories.Add(new DirectoryInfo(directory).Name);
            }

            await LoadPluginsAsync();

            // The plugins this package provides, not the ones that are new to the process. A new
            // version of an installed plugin adds no name, so a diff of the loaded set reported a
            // successful upgrade as "no new plugin was discovered" and told the operator to go and
            // read the log.
            var loaded = PluginNamesInDirectory(targetDirectory);

            if (registration is { IsActive: false })
                return new PluginInstallResult
                {
                    Success = true,
                    PackageName = packageName,
                    ReplacedExisting = false,
                    InstalledFiles = written,
                    LoadedPlugins = loaded,
                    RemovedDirectories = removedDirectories,
                    ApprovalRequest = registration.Request,
                    Message = $"Uploaded {registration.Request.PluginName} {registration.Request.PluginVersion} from " +
                              $"{packageName}. It is not loaded until an administrator approves what it asks for."
                };

            Log.Information(
                "Plugin package {Package} installed into {Directory} ({Count} files); plugins now loaded: {Loaded}",
                packageName, targetDirectory, written.Count, string.Join(", ", loaded));

            return new PluginInstallResult
            {
                Success = true,
                PackageName = packageName,
                ReplacedExisting = replaced || removedDirectories.Count > 0,
                InstalledFiles = written,
                LoadedPlugins = loaded,
                RemovedDirectories = removedDirectories,
                ApprovalRequest = registration?.Request,
                Message = DescribeInstall(packageName, replaced, loaded, removedDirectories)
            };
        }
        catch (ArgumentException ex)
        {
            // SafePathTool refusing a segment. Reachable only if DerivePackageName and the validator
            // disagree with it, but this is the write path and it stays defended.
            Log.Error(ex, "Refused a plugin package path for {Package}", packageName);
            return Failure(packageName, "The package resolves to a path this server will not write.");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Unexpected failure installing plugin package {Package}", packageName);
            return Failure(packageName, $"The package could not be installed: {ex.Message}");
        }
        finally
        {
            TryDeleteFile(tempFile);
            Interlocked.Increment(ref _catalogueGeneration);
        }
    }

    /// <summary>A package the installer refuses after extracting it; the message is the operator's.</summary>
    private sealed class PackageRefusedException(string message) : Exception(message);

    /// <summary>
    /// Registers an extracted package whose assembly carries a manifest; null for a legacy package. Throws
    /// <see cref="PackageRefusedException"/> for a manifest the host refuses, or when there is nothing to register it with.
    /// </summary>
    private async Task<PluginRegistration?> RegisterUploadAsync(string directory, string directoryName, PluginApprovalActor actor)
    {
        var assemblies = Directory.GetFiles(directory, "*" + PluginPackageInstaller.PluginAssemblySuffix);
        var manifests = assemblies.Select(a => (Path: a, Read: PluginManifestReader.ReadFromAssembly(a)))
            .Where(m => m.Read.Status != PluginManifestStatus.Legacy).ToList();
        if (manifests.Count == 0)
        {
            // Accepting it would replace the installed version and then load nothing.
            if (await ReadRequireManifestAsync())
                throw new PackageRefusedException($"This server refuses plugins without a manifest ('{RequireManifestSetting}'). " +
                                                  "Upload a version of the plugin that carries one, or turn the setting off.");
            return null;
        }

        if (manifests.Count > 1 || assemblies.Length > 1)
            throw new PackageRefusedException("A package with a manifest must carry exactly one plugin assembly.");

        var (path, read) = manifests[0];
        if (read.Status != PluginManifestStatus.Valid || read.Manifest is null)
            throw new PackageRefusedException($"The plugin manifest is refused: {read.Error}");

        if (_approvals is null)
            throw new PackageRefusedException("This server cannot approve plugins with a manifest.");

        var packageSha256 = PluginPackageDigest.Compute(directory, out var problem)
                            ?? throw new PackageRefusedException($"The package cannot be digested: {problem}");

        var (_, trustedPublishers) = await ReadSignaturePolicyAsync();
        var signature = _signatureVerifier.Verify(path);
        var trusted = PluginSignatureVerifier.IsTrusted(signature, trustedPublishers);

        return await _approvals.RegisterAsync(new PluginPackageCandidate(read.Manifest, read.ManifestJson!, read.ManifestSha256!,
            packageSha256, trusted, signature.IsSigned ? signature.Thumbprint : null, directoryName), actor);
    }

    /// <summary>
    /// The plugin names the loaded assemblies in <paramref name="directory"/> provide. Used after a
    /// reload to say what an installation actually produced.
    /// </summary>
    private List<string> PluginNamesInDirectory(string directory)
    {
        var names = new List<string>();

        foreach (var loaded in _pluginLoaders)
        {
            if (!SameDirectory(loaded.Directory, directory)) continue;

            foreach (var pluginType in LoadableTypes(loaded.Loader)
                         .Where(t => typeof(INetriskPlugin).IsAssignableFrom(t)))
            {
                if (Activator.CreateInstance(pluginType) is not INetriskPlugin plugin) continue;
                if (!names.Contains(plugin.PluginName)) names.Add(plugin.PluginName);
            }
        }

        return names;
    }

    private static bool SameDirectory(string? left, string? right)
    {
        if (string.IsNullOrEmpty(left) || string.IsNullOrEmpty(right)) return false;

        return string.Equals(
            Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar),
            Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// What to tell the operator about a completed installation.
    /// </summary>
    private static string DescribeInstall(string packageName, bool replaced, List<string> loaded,
        List<string> removedDirectories)
    {
        if (loaded.Count == 0)
            return $"Installed {packageName}, but no plugin was discovered in it. Check the server log: " +
                   "the assembly may be refused by the signature policy or may not implement INetriskPlugin.";

        var what = string.Join(", ", loaded);

        var message = replaced || removedDirectories.Count > 0
            ? $"Updated {what} from {packageName}. Its enabled setting was kept."
            : $"Installed {what} from {packageName}. A new plugin is disabled until you switch it on.";

        if (removedDirectories.Count > 0)
            message += $" Replaced earlier installation(s): {string.Join(", ", removedDirectories)}.";

        return message;
    }

    /// <summary>
    /// Removes staging directories left in <paramref name="pluginsRoot"/> by an installation that
    /// did not finish — a host killed between staging the previous version and extracting the new
    /// one. They are cleared when the next installation starts rather than on a load pass, so a
    /// host that dies in that window still has the previous version on disk to recover by hand.
    /// </summary>
    private static void ClearStagingDirectories(string pluginsRoot)
    {
        foreach (var directory in SafeEnumerate(pluginsRoot, Directory.GetDirectories))
        {
            if (!PluginPackageInstaller.IsStagingDirectory(directory)) continue;

            Log.Warning("Removing plugin staging directory {Directory} left by an unfinished install",
                directory);

            TryDelete(directory);
        }
    }

    /// <summary>
    /// The plugin directories under <paramref name="pluginsRoot"/>, other than
    /// <paramref name="targetDirectory"/>, that carry one of <paramref name="assemblyNames"/> and are
    /// therefore an older installation of the same plugin.
    /// </summary>
    private static List<string> SupersededDirectories(string pluginsRoot, string targetDirectory,
        IReadOnlyCollection<string> assemblyNames)
    {
        try
        {
            var installed = Directory.GetDirectories(pluginsRoot)
                .Where(d => !PluginPackageInstaller.IsStagingDirectory(d))
                .Select(d => (Directory: new DirectoryInfo(d).Name,
                    Assemblies: (IReadOnlyCollection<string>)Directory
                        .GetFiles(d, "*" + PluginPackageInstaller.PluginAssemblySuffix)
                        .Select(Path.GetFileName)
                        .Where(f => f is not null)
                        .Select(f => f!)
                        .ToList()))
                .ToList();

            return PluginPackageInstaller
                .FindSupersededDirectories(targetDirectory, assemblyNames, installed)
                .Select(d => Path.Combine(pluginsRoot, d))
                .ToList();
        }
        catch (Exception ex)
        {
            // Failing to enumerate the plugins root must not fail the install: the target directory
            // is still replaced correctly, and the worst case is a duplicate that was already there.
            Log.Warning("Could not look for superseded plugin directories in {Root}: {Message}",
                pluginsRoot, ex.Message);
            return [];
        }
    }

    /// <summary>
    /// Removes as much of an uninstalled plugin directory as the operating system allows, and the
    /// directory itself once nothing is left in it.
    /// </summary>
    /// <remarks>
    /// The marker is deleted last, and only together with the directory. A plain recursive delete
    /// will not do: it removes the files it can reach before it hits the locked assembly, and the
    /// marker is one of them -- so the pass after that saw a directory with a plugin assembly in it
    /// and no marker, and loaded the plugin the operator had deleted straight back.
    /// </remarks>
    internal static void SweepUninstalled(string directory)
    {
        var marker = Path.Combine(directory, PluginPackageInstaller.UninstalledMarkerFile);

        foreach (var file in SafeEnumerate(directory, Directory.GetFiles))
        {
            if (string.Equals(file, marker, StringComparison.OrdinalIgnoreCase)) continue;

            try
            {
                File.Delete(file);
            }
            catch (Exception ex)
            {
                Log.Debug("Uninstalled plugin file {File} is still in use: {Message}", file, ex.Message);
            }
        }

        foreach (var child in SafeEnumerate(directory, Directory.GetDirectories))
            TryDelete(child);

        var remaining = SafeEnumerate(directory, Directory.GetFileSystemEntries)
            .Where(e => !string.Equals(e, marker, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (remaining.Count > 0) return;

        try
        {
            File.Delete(marker);
            Directory.Delete(directory);
        }
        catch (Exception ex)
        {
            Log.Warning("Could not remove the uninstalled plugin directory {Directory}: {Message}",
                directory, ex.Message);
        }
    }

    private static string[] SafeEnumerate(string directory, Func<string, string[]> enumerate)
    {
        try
        {
            return enumerate(directory);
        }
        catch (Exception ex)
        {
            Log.Warning("Could not read {Directory}: {Message}", directory, ex.Message);
            return [];
        }
    }

    /// <summary>
    /// Marks a directory whose files could not be deleted, so the next load pass skips it and tries
    /// again. Best effort: a marker that cannot be written leaves the directory loading, which the
    /// caller reports.
    /// </summary>
    internal static bool MarkUninstalled(string directory)
    {
        try
        {
            File.WriteAllText(Path.Combine(directory, PluginPackageInstaller.UninstalledMarkerFile),
                $"Uninstalled at {DateTime.UtcNow:O}. NetRisk deletes this directory on a start when " +
                "nothing holds its files.");
            return true;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not mark {Directory} as uninstalled", directory);
            return false;
        }
    }

    public IReadOnlyList<LoadedPluginDirectory> GetLoadedDirectories() => Volatile.Read(ref _loadedDirectories);

    public long CatalogueGeneration => Interlocked.Read(ref _catalogueGeneration);

    public async Task<PluginUninstallResult> UninstallPluginAsync(string pluginName)
    {
        if (!IsInitialized()) await LoadPluginsAsync();

        var directories = DirectoriesProviding(pluginName);

        if (directories.Count == 0)
            return new PluginUninstallResult
            {
                Success = false,
                PluginName = pluginName,
                Message = $"Plugin {pluginName} is not installed."
            };

        // Switched off first, and before anything is deleted. A plugin whose files are still locked
        // stays loaded in this process until it restarts, so the setting is what actually stops it
        // being used in the meantime; doing it first also means a failed delete cannot leave an
        // enabled plugin the operator believes is gone.
        await SetPluginEnabledStatusAsync(pluginName, false);

        var pending = false;

        foreach (var directory in directories)
        {
            TryDelete(directory);

            if (!Directory.Exists(directory)) continue;

            if (!MarkUninstalled(directory))
                return new PluginUninstallResult
                {
                    Success = false,
                    PluginName = pluginName,
                    PackageName = new DirectoryInfo(directory).Name,
                    Message = $"Plugin {pluginName} was disabled, but {directory} could neither be " +
                              "deleted nor marked for removal. Check the server's permissions on its " +
                              "Plugins directory."
                };

            pending = true;
        }

        var packageNames = directories.Select(d => new DirectoryInfo(d).Name).ToList();

        await LoadPluginsAsync();

        Log.Information("Plugin {Name} uninstalled from {Directories} (removal pending: {Pending})",
            pluginName, string.Join(", ", packageNames), pending);

        return new PluginUninstallResult
        {
            Success = true,
            PluginName = pluginName,
            PackageName = string.Join(", ", packageNames),
            RemovalPending = pending,
            Message = pending
                ? $"Plugin {pluginName} was disabled and removed from the list. Its files are still in " +
                  "use by the server and will be deleted when it next restarts."
                : $"Plugin {pluginName} was removed."
        };
    }

    /// <summary>
    /// Every loaded directory whose assemblies provide <paramref name="pluginName"/> (plural,
    /// because a duplicate installation is exactly the state this has to be able to clean up).
    /// </summary>
    private List<string> DirectoriesProviding(string pluginName)
    {
        var directories = new List<string>();

        foreach (var loaded in _pluginLoaders)
        {
            if (string.IsNullOrEmpty(loaded.Directory)) continue;

            foreach (var pluginType in LoadableTypes(loaded.Loader)
                         .Where(t => typeof(INetriskPlugin).IsAssignableFrom(t)))
            {
                if (Activator.CreateInstance(pluginType) is not INetriskPlugin plugin) continue;
                if (!string.Equals(plugin.PluginName, pluginName, StringComparison.Ordinal)) continue;

                if (!directories.Contains(loaded.Directory, StringComparer.OrdinalIgnoreCase))
                    directories.Add(loaded.Directory);

                break;
            }
        }

        return directories;
    }

    private static PluginInstallResult Failure(string packageName, string message)
    {
        Log.Warning("Refused plugin package {Package}: {Message}", packageName, message);
        return new PluginInstallResult { Success = false, PackageName = packageName, Message = message };
    }

    /// <summary>
    /// Copies at most <paramref name="limit"/> bytes and returns null when the source has more.
    /// </summary>
    private static async Task<long?> CopyBoundedAsync(Stream source, Stream destination, long limit)
    {
        var buffer = new byte[81920];
        long total = 0;
        int read;

        while ((read = await source.ReadAsync(buffer)) > 0)
        {
            total += read;
            if (total > limit) return null;

            await destination.WriteAsync(buffer.AsMemory(0, read));
        }

        return total;
    }

    private static ZipArchive? OpenArchive(string path, out string? error)
    {
        try
        {
            error = null;
            return ZipFile.OpenRead(path);
        }
        catch (InvalidDataException)
        {
            error = "The uploaded file is not a valid zip archive.";
            return null;
        }
    }

    private static void TryDelete(string directory)
    {
        try
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
        catch (Exception ex)
        {
            Log.Warning("Could not clean up {Directory}: {Message}", directory, ex.Message);
        }
    }

    private static void TryDeleteFile(string file)
    {
        try
        {
            if (File.Exists(file)) File.Delete(file);
        }
        catch (Exception ex)
        {
            Log.Warning("Could not remove the temporary upload {File}: {Message}", file, ex.Message);
        }
    }

    /// <summary>
    /// The concrete, instantiable plugin types in a loaded assembly.
    ///
    /// Filtering out interfaces and abstract types matters here in a way it did not for the original
    /// callers: <c>typeof(T).IsAssignableFrom</c> is true for T itself, so without this an assembly
    /// that ships its own interface extending the capability makes Activator.CreateInstance throw.
    /// </summary>
    private static IEnumerable<Type> LoadableTypes(PluginLoader loader)
    {
        Type[] types;

        try
        {
            types = loader.LoadDefaultAssembly().GetTypes();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not enumerate the types of a loaded plugin assembly");
            return [];
        }

        return types.Where(t => t is { IsInterface: false, IsAbstract: false, IsClass: true });
    }
}