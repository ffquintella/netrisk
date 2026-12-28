using Contracts;
using Model.Plugins;
using Model.Services;
using ServerServices.Interfaces;

namespace ServerServices.Plugins;

/// <summary>
/// The job host's <see cref="IPluginsService"/> (T462): the process's one <c>PluginsService</c>, except that a by-name
/// lookup that misses asks <see cref="IMissingPluginRecovery"/> for one plugin sync pass and looks again before answering
/// "not installed". Everything else is passed through unchanged. The API does not use it.
/// </summary>
public sealed class RecoveringPluginsService(IPluginsService inner, IMissingPluginRecovery recovery) : IPluginsService
{
    public async Task<T?> GetPluginByNameAsync<T>(string pluginName) where T : INetriskPlugin
    {
        var found = await inner.GetPluginByNameAsync<T>(pluginName);
        if (found is not null || !await recovery.TryRecoverAsync(pluginName)) return found;

        return await inner.GetPluginByNameAsync<T>(pluginName);
    }

    /// <summary>Only "not installed" is retried: an installed plugin that is refused stays refused after a sync.</summary>
    public async Task<ConnectorResolution> ResolveConnectorAsync(string pluginName)
    {
        var resolution = await inner.ResolveConnectorAsync(pluginName);
        if (!IsNotInstalled(resolution) || !await recovery.TryRecoverAsync(pluginName)) return resolution;

        return await inner.ResolveConnectorAsync(pluginName);
    }

    private static bool IsNotInstalled(ConnectorResolution resolution) =>
        resolution is { Plugin: null, Refusal: null, Broken: false };

    // --- passed through ----------------------------------------------------------------------------------------------

    public Task LoadPluginsAsync() => inner.LoadPluginsAsync();

    public Task<bool> PluginExistsAsync(string pluginName) => inner.PluginExistsAsync(pluginName);

    public Task<bool> PluginIsEnabledAsync(string pluginName) => inner.PluginIsEnabledAsync(pluginName);

    public bool IsInitialized() => inner.IsInitialized();

    public Task<ServiceInformation> GetInfoAsync() => inner.GetInfoAsync();

    public Task SetPluginEnabledStatusAsync(string pluginName, bool enabled) =>
        inner.SetPluginEnabledStatusAsync(pluginName, enabled);

    public Task<List<PluginInfo>> GetPluginsAsync() => inner.GetPluginsAsync();

    public Task<T> GetPluginAsync<T>(string pluginName) where T : INetriskPlugin => inner.GetPluginAsync<T>(pluginName);

    public Task<List<T>> GetEnabledPluginsAsync<T>() where T : INetriskPlugin => inner.GetEnabledPluginsAsync<T>();

    public Task<IReadOnlyList<ConnectorCandidate>> GetConnectorsAsync() => inner.GetConnectorsAsync();

    public Task<Contracts.Extensions.INetriskUiExtensionPlugin?> CreateUiExtensionAsync(string pluginKey, string version) =>
        inner.CreateUiExtensionAsync(pluginKey, version);

    public Task<PluginInstallResult> InstallPluginPackageAsync(Stream package, string fileName) =>
        inner.InstallPluginPackageAsync(package, fileName);

    public Task<PluginInstallResult> InstallPluginPackageAsync(Stream package, string fileName,
        Approval.PluginApprovalActor actor) => inner.InstallPluginPackageAsync(package, fileName, actor);

    public Task ApplyApprovalOutcomeAsync(Approval.PluginApprovalOutcome outcome) => inner.ApplyApprovalOutcomeAsync(outcome);

    public Task<Approval.PluginApprovalOutcome> VerifyInstallationAsync(int installationId, Approval.PluginApprovalActor actor) =>
        inner.VerifyInstallationAsync(installationId, actor);

    public Task<PluginUninstallResult> UninstallPluginAsync(string pluginName) => inner.UninstallPluginAsync(pluginName);

    public IReadOnlyList<LoadedPluginDirectory> GetLoadedDirectories() => inner.GetLoadedDirectories();

    public Task<PluginsWithoutManifestView> GetPluginsWithoutManifestAsync() => inner.GetPluginsWithoutManifestAsync();

    public long CatalogueGeneration => inner.CatalogueGeneration;
}
