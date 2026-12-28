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

    /// <summary>The plugins without a manifest, and whether the server's <c>plugins_require_manifest</c> refuses them (S79, T619).</summary>
    public Task<PluginsWithoutManifestView> GetPluginsWithoutManifestAsync();

    // ---- S79 D2 (T608): install-time approval of manifest plugins ----

    /// <summary>The manifest plugins waiting for an administrator's decision.</summary>
    public Task<List<PluginApprovalRequestView>> GetPendingApprovalsAsync();

    /// <summary>
    /// Asks the server for the security-key challenge of a decision (T620). The server checks the decision first, so a
    /// refusal here is the one the decision itself would get. Not required for a decision that ends in a rejection.
    /// </summary>
    public Task<PluginApprovalProofResponse> BeginApprovalProofAsync(int installationId, PluginApprovalDecision decision);

    /// <summary>
    /// Decides every requested capability of a pending installation; a refusal carries the server's sentence. A decision
    /// that approves carries the answer to its <see cref="BeginApprovalProofAsync"/> challenge.
    /// </summary>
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

    // ---- S79 D4 (T617, T618): plugin navigation items and windows ----

    /// <summary>The plugins' navigation items and windows this user is offered, in the app's language.</summary>
    public Task<PluginUiCatalogView> GetUiCatalogAsync();

    /// <summary>
    /// The data of one source of a plugin window. A refusal (not offered any more, invalid value, too many queries) comes
    /// back as <see cref="PluginQueryResponse.Error"/>; only an expired session and an unreachable server throw.
    /// </summary>
    public Task<PluginQueryResponse> QueryPluginAsync(string pluginKey, string windowId, string sourceId,
        PluginQueryInput input, CancellationToken cancellationToken = default);
}