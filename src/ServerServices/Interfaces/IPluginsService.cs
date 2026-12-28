using Contracts;
using Model.Plugins;
using Model.Services;

namespace ServerServices.Interfaces;

public interface IPluginsService
{
    
    /// <summary>
    /// Loads the plugins from the disk.
    /// </summary>
    /// <returns></returns>
    public Task LoadPluginsAsync();
    
    /// <summary>
    /// Checks if the plugin exists.
    /// </summary>
    /// <param name="pluginName"></param>
    /// <returns></returns>
    public Task<bool> PluginExistsAsync(string pluginName);
    
    /// <summary>
    /// Checks if the plugin is enabled.
    /// </summary>
    /// <param name="pluginName"></param>
    /// <returns></returns>
    public Task<bool> PluginIsEnabledAsync(string pluginName);
    
    /// <summary>
    /// Checks if the service is initialized.
    /// </summary>
    /// <returns></returns>
    public bool IsInitialized();
    
    /// <summary>
    /// Returns the information about the service.
    /// </summary>
    /// <returns></returns>
    public Task<ServiceInformation> GetInfoAsync();
    
    /// <summary>
    /// Sets the plugin enabled status.
    /// </summary>
    /// <param name="pluginName"></param>
    /// <param name="enabled"></param>
    /// <returns></returns>
    public Task SetPluginEnabledStatusAsync(string pluginName, bool enabled);
    
    /// <summary>
    /// Lists the plugins and gets the information about them.
    /// </summary>
    /// <returns></returns>
    public Task<List<PluginInfo>> GetPluginsAsync();
    
    /// <summary>
    /// Gets the plugin by name.
    /// </summary>
    /// <param name="pluginName"></param>
    /// <typeparam name="T"></typeparam>
    /// <returns></returns>
    public Task<T> GetPluginAsync<T>(string pluginName) where T : INetriskPlugin;

    /// <summary>
    /// The plugin whose <c>PluginName</c> is <paramref name="pluginName"/> and which implements
    /// <typeparamref name="T"/>, or null when no plugin matches both.
    ///
    /// Differs from <see cref="GetPluginAsync{T}"/> in two ways that matter to a caller holding a
    /// stored plugin name: the name is actually matched against the instance rather than merely
    /// checked for existence, and a miss is a null rather than an exception — "the vault plugin this
    /// connection needs is not installed" is a state to report to an operator, not a fault.
    /// </summary>
    public Task<T?> GetPluginByNameAsync<T>(string pluginName) where T : INetriskPlugin;

    /// <summary>
    /// Every loaded plugin implementing <typeparamref name="T"/> that is switched on. Used to answer
    /// "which vaults can this installation talk to" for the connection editor.
    /// </summary>
    public Task<List<T>> GetEnabledPluginsAsync<T>() where T : INetriskPlugin;

    /// <summary>
    /// A new instance of the extension plugin loaded for <paramref name="pluginKey"/> at exactly
    /// <paramref name="version"/>, or null (S79, T614). Looked up by the key of its approved manifest, so a plugin without
    /// one is never found here whatever it calls itself. The caller initialises and disposes it.
    /// </summary>
    public Task<Contracts.Extensions.INetriskUiExtensionPlugin?> CreateUiExtensionAsync(string pluginKey, string version);

    /// <summary>
    /// The integration-connector plugin called <paramref name="pluginName"/>. Null plugin and null
    /// refusal: not installed. Null plugin and a refusal: installed but built for a contract
    /// version this host will not run, with the sentence an operator needs.
    /// </summary>
    public Task<ServerServices.Plugins.ConnectorResolution> ResolveConnectorAsync(string pluginName);

    /// <summary>
    /// Every loaded integration-connector plugin, newest version per name, enabled or not, each with the
    /// refusal (contract version or kind collision) that stops it from running. A returned instance has
    /// been initialised with no logger.
    /// </summary>
    public Task<IReadOnlyList<ServerServices.Plugins.ConnectorCandidate>> GetConnectorsAsync();

    /// <summary>
    /// Installs an uploaded plugin package (a .zip) into the host's <c>Plugins</c> directory and
    /// reloads, so the plugin becomes available without a redeploy.
    /// </summary>
    /// <param name="package">The uploaded archive.</param>
    /// <param name="fileName">The uploaded file's name; the directory name is derived from it.</param>
    /// <returns>
    /// A result rather than an exception for every rejection an operator can act on — a package
    /// that is not a zip, has no plugin assembly, or carries an unwritable entry name. The newly
    /// installed plugin still arrives <em>disabled</em>: installing is not switching on.
    /// </returns>
    public Task<PluginInstallResult> InstallPluginPackageAsync(Stream package, string fileName);

    /// <summary>
    /// The upload as <paramref name="actor"/> (S79 D2.5): a package with a manifest is registered for approval and does not
    /// load until it is approved, unless it is an upgrade with no delta, which <paramref name="actor"/> carries over.
    /// </summary>
    public Task<PluginInstallResult> InstallPluginPackageAsync(Stream package, string fileName,
        ServerServices.Plugins.Approval.PluginApprovalActor actor);

    /// <summary>The file side of an approval decision: removes what it rejected or superseded, switches off a revoked plugin, reloads.</summary>
    public Task ApplyApprovalOutcomeAsync(ServerServices.Plugins.Approval.PluginApprovalOutcome outcome);

    /// <summary>"Verify again" (S79 D2.8): re-hashes a <c>BindingBroken</c> installation's files and restores it if they match.</summary>
    public Task<ServerServices.Plugins.Approval.PluginApprovalOutcome> VerifyInstallationAsync(int installationId,
        ServerServices.Plugins.Approval.PluginApprovalActor actor);

    /// <summary>
    /// Removes an installed plugin: switches it off, deletes the directory it was loaded from, and
    /// reloads.
    /// </summary>
    /// <remarks>
    /// A result rather than an exception, like the install. Two outcomes are both successes and the
    /// caller has to be able to tell them apart: the files are gone, or the files are still locked by
    /// this process and will be deleted on the next start (<c>RemovalPending</c>). In both cases the
    /// plugin is disabled and no longer listed.
    /// </remarks>
    public Task<PluginUninstallResult> UninstallPluginAsync(string pluginName);

    /// <summary>
    /// The directories whose plugin assembly the last load pass loaded: signature policy passed and every plugin type
    /// instantiated. A refused, failed, uninstalled-marked or staging directory is never in it (S57 Q2).
    /// </summary>
    public IReadOnlyList<ServerServices.Plugins.LoadedPluginDirectory> GetLoadedDirectories();

    /// <summary>
    /// The plugins without a manifest the last load pass met, and whether <c>plugins_require_manifest</c> is on (T619):
    /// what the setting would refuse, or did. A plugin the signature policy refused is not among them.
    /// </summary>
    public Task<PluginsWithoutManifestView> GetPluginsWithoutManifestAsync();

    /// <summary>
    /// Moves on every load pass, install, uninstall and enable or disable, so the plugin sync catalogue knows when its
    /// cached copy is stale (T395).
    /// </summary>
    public long CatalogueGeneration { get; }
}