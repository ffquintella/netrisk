using Model.Plugins;

namespace ClientServices.Interfaces;

public interface IPluginsService
{
    public Task<List<PluginInfo>> GetPluginsAsync();
    
    public Task SetPluginEnabledAsync(string pluginName, bool enabled);
    
    public Task RequestPluginsReloadAsync();

    /// <summary>
    /// Uploads a plugin package (.zip) for the server to unpack into its plugins directory.
    /// </summary>
    /// <param name="filePath">The local archive to send.</param>
    /// <returns>
    /// The server's verdict. A refused package comes back with <c>Success == false</c> and the
    /// reason in <c>Message</c> — the caller shows it rather than translating it, because the
    /// reasons are specific ("no *Plugin.dll at the top level") and a generic failure message would
    /// leave the operator with nothing to fix.
    /// </returns>
    public Task<PluginInstallResult> UploadPluginAsync(string filePath);

    /// <summary>
    /// Asks the server to remove an installed plugin.
    /// </summary>
    /// <returns>
    /// The server's verdict, with its own message. A success whose <c>RemovalPending</c> is true
    /// means the plugin is disabled and delisted but its files wait for a server restart, which the
    /// operator needs to be told rather than left to discover.
    /// </returns>
    public Task<PluginUninstallResult> UninstallPluginAsync(string pluginName);

    // ---- S79 D2 (T608): install-time approval of manifest plugins ----

    /// <summary>The manifest plugins waiting for an administrator's decision.</summary>
    public Task<List<PluginApprovalRequestView>> GetPendingApprovalsAsync();

    /// <summary>Decides every requested capability of a pending installation; a refusal carries the server's sentence.</summary>
    public Task<PluginApprovalResponse> DecideApprovalAsync(int installationId, PluginApprovalDecision decision);

    public Task<PluginApprovalResponse> RejectApprovalAsync(int installationId);

    /// <summary>Revokes one granted capability, or every one with <see cref="PluginRevokeRequest.All"/>.</summary>
    public Task<PluginApprovalResponse> RevokeApprovalAsync(int installationId, string capability);

    /// <summary>"Verify again": the server re-hashes a broken installation and restores it if the files match.</summary>
    public Task<PluginApprovalResponse> VerifyApprovalAsync(int installationId);

    /// <summary>One page of a plugin's approval history, newest first.</summary>
    public Task<PluginGrantEventPage> GetApprovalHistoryAsync(string pluginKey, int page = 1, int pageSize = 50);

    /// <summary>One page of what a plugin read or was refused, newest first (S79 D3.7, T612).</summary>
    public Task<PluginDataAccessPage> GetAccessLogAsync(string pluginKey, int page = 1, int pageSize = 50);
}