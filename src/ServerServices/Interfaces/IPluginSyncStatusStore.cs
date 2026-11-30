using Model.Plugins;

namespace ServerServices.Interfaces;

/// <summary>
/// Where a plugin sync receiver keeps its last status (S57 Q6): the <c>settings</c> row
/// <c>plugins_sync_status_&lt;hostId&gt;</c>, read back by the status endpoint (T401).
/// </summary>
public interface IPluginSyncStatusStore
{
    Task WriteAsync(PluginSyncStatus status, CancellationToken ct = default);

    /// <summary>The last status written for <paramref name="hostId"/>, or null when there is none or it is unreadable.</summary>
    Task<PluginSyncStatus?> ReadAsync(string hostId, CancellationToken ct = default);

    /// <summary>Every receiver's last status, by host id; unreadable rows are left out (T401).</summary>
    Task<List<PluginSyncStatus>> ListAsync(CancellationToken ct = default);
}
