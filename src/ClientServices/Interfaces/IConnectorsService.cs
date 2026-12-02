using System.Collections.Generic;
using System.Threading.Tasks;
using DAL.Entities;
using Model.Integrations;

namespace ClientServices.Interfaces;

/// <summary>
/// The desktop client of <c>/Connectors</c>, the plugin-hosted integration connectors (connector spec S4 §6; T30).
/// Write-only for secrets: a view carries only whether a secret field is set and, for a vault-backed one, its
/// reference. There is no member that returns a secret value, and none may be added.
/// </summary>
public interface IConnectorsService
{
    /// <summary>The connector plugins installed on the server, each with its declared connection editor.</summary>
    Task<List<ConnectorKindView>> GetKindsAsync();

    Task<List<ConnectorConnectionView>> GetConnectionsAsync(string? kind = null);

    Task<ConnectorConnectionView> GetConnectionAsync(int id);

    Task<ConnectorConnectionView> CreateConnectionAsync(ConnectorConnectionUpsert connection);

    Task<ConnectorConnectionView> UpdateConnectionAsync(int id, ConnectorConnectionUpsert connection);

    Task DeleteConnectionAsync(int id);

    /// <summary>Probes the stored connection; the server never tests unsaved values (S2 §2.4).</summary>
    Task<ConnectorTestResultView> TestConnectionAsync(int id);

    /// <summary>Queues a manual sync (the server answers 202); the job host runs it.</summary>
    Task<ConnectorSyncQueuedDto> QueueSyncAsync(int id);

    Task<List<IntegrationSyncLog>> GetSyncLogAsync(string? kind = null, int limit = 50);
}
