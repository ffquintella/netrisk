using DAL.Context;
using DAL.Entities;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using ServerServices.Integrations.Connectors;

namespace ServerServices.Integrations.Tenable;

/// <summary>
/// A Tenable connection as the readers outside the two engines need it (connector spec S6 §5). <see cref="Name"/> and
/// <see cref="EntityId"/> place a tenant reading on its node (S61 §5.1).
/// </summary>
public sealed record TenableConnectionSummary(int Id, bool Enabled, bool SyncFindings, bool SyncAssets, bool CollectAes,
    bool CollectAcr, DateTime? LastSyncAt, IntegrationSyncStatus? LastSyncStatus, string? Name = null, int? EntityId = null);

/// <summary>
/// The Tenable connections read from the store the <c>tenable-vm</c> engine switch makes authoritative (S6 §5, §8; T36):
/// <c>tenable_connections</c> under <c>builtin</c>, the generic store under <c>plugin</c>. Adoption keeps ids, so under
/// <c>paused</c> each id is read once — the built-in row while it is enabled (adoption disables it in the transaction that
/// writes the generic row; rollback re-enables it in the one that refreshes it), else the generic row of that id.
/// </summary>
public static class TenableConnectionStore
{
    public static async Task<List<TenableConnectionSummary>> ListAsync(NRDbContext db, CancellationToken ct = default)
    {
        var engine = await SettingsConnectorEngineSwitch.ReadAsync(db, ConnectorIntegrationKinds.TenableVm, ct);
        var builtin = engine == ConnectorEngine.Plugin ? [] : await BuiltinAsync(db, ct);
        var generic = engine == ConnectorEngine.Builtin ? [] : await GenericAsync(db, ct);

        if (engine == ConnectorEngine.Builtin) return builtin;
        if (engine == ConnectorEngine.Plugin) return generic;

        var byId = generic.ToDictionary(c => c.Id);
        foreach (var row in builtin.Where(row => row.Enabled || !byId.ContainsKey(row.Id))) byId[row.Id] = row;
        return byId.Values.OrderBy(c => c.Id).ToList();
    }

    /// <summary>Whether <paramref name="id"/> is a Tenable connection in the authoritative store (either, while paused).</summary>
    public static async Task<bool> ExistsAsync(NRDbContext db, int id, CancellationToken ct = default)
    {
        var engine = await SettingsConnectorEngineSwitch.ReadAsync(db, ConnectorIntegrationKinds.TenableVm, ct);
        if (engine != ConnectorEngine.Plugin &&
            await db.TenableConnections.AsNoTracking().AnyAsync(c => c.Id == id, ct))
            return true;
        return engine != ConnectorEngine.Builtin && await db.IntegrationConnections.AsNoTracking()
            .AnyAsync(c => c.Id == id && c.Kind == ConnectorIntegrationKinds.TenableVm, ct);
    }

    private static async Task<List<TenableConnectionSummary>> BuiltinAsync(NRDbContext db, CancellationToken ct) =>
        await db.TenableConnections.AsNoTracking()
            .OrderBy(c => c.Id)
            .Select(c => new TenableConnectionSummary(c.Id, c.Enabled, c.SyncFindings, c.SyncAssets, c.CollectAes,
                c.CollectAcr, c.LastSyncAt, c.LastSyncStatus, c.Name, c.EntityId))
            .ToListAsync(ct);

    /// <summary>Settings that do not parse read as the defaults: such a connection still counts, and its sync fails visibly.</summary>
    private static async Task<List<TenableConnectionSummary>> GenericAsync(NRDbContext db, CancellationToken ct)
    {
        var rows = await db.IntegrationConnections.AsNoTracking()
            .Where(c => c.Kind == ConnectorIntegrationKinds.TenableVm)
            .OrderBy(c => c.Id)
            .Select(c => new { c.Id, c.Enabled, c.SettingsJson, c.LastSyncAt, c.LastSyncStatus, c.Name, c.EntityId })
            .ToListAsync(ct);

        return rows.Select(c =>
        {
            var s = ConnectorDeclaration.ParseSettings(c.SettingsJson) ?? new Dictionary<string, string>();
            return new TenableConnectionSummary(c.Id, c.Enabled,
                TenableConnectorShim.Bool(s, TenableConnectorShim.SyncFindings, TenableConnectorShim.DefaultSyncFindings),
                TenableConnectorShim.Bool(s, TenableConnectorShim.SyncAssets, TenableConnectorShim.DefaultSyncAssets),
                TenableConnectorShim.Bool(s, TenableConnectorShim.CollectAes, TenableConnectorShim.DefaultCollectAes),
                TenableConnectorShim.Bool(s, TenableConnectorShim.CollectAcr, TenableConnectorShim.DefaultCollectAcr),
                c.LastSyncAt, c.LastSyncStatus, c.Name, c.EntityId);
        }).ToList();
    }
}
