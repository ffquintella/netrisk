namespace Model.Plugins;

/// <summary>
/// The permission behind plugin sync, where the background-job host downloads the plugins the API loaded (S57, M67).
/// </summary>
public static class PluginSyncPermissions
{
    /// <summary>
    /// Download the installed plugins for another NetRisk server host. Seeded by <c>Data/118.sql</c> and granted to
    /// nobody: the Admin role passes it by construction, and the auto-provisioned sync service user (T402) holds it alone.
    /// </summary>
    public const string Sync = "plugins_sync";
}
