using Contracts.Data;
using DAL.Context;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Model.Plugins;
using ServerServices.Plugins.Manifest;
using ServerServices.Security;

namespace ServerServices.Plugins.Data;

/// <summary>
/// The host's <see cref="IPluginDataReader"/> (S79 D3.3, T611). It holds no authority of its own: the session decides,
/// counts and records every call, and this only says what to read.
/// </summary>
internal sealed class PluginDataReader(PluginDataSession session) : IPluginDataReader
{
    public Task<PluginPage<PluginRiskRecord>> ListRisksAsync(PluginRiskQuery query, CancellationToken ct = default) =>
        ListAsync(PluginCapabilityIds.RisksRead, query ??= new PluginRiskQuery(),
            (db, detail, take, token) => PluginRecordQueries.RisksAsync(db, query, detail, take, token), r => r.Id, ct);

    public Task<PluginRiskRecord?> GetRiskAsync(int id, CancellationToken ct = default) =>
        GetAsync(PluginCapabilityIds.RisksRead, (db, detail, token) => PluginRecordQueries.RiskAsync(db, id, detail, token), ct);

    public Task<PluginPage<PluginVulnerabilityRecord>> ListVulnerabilitiesAsync(PluginVulnerabilityQuery query,
        CancellationToken ct = default) =>
        ListAsync(PluginCapabilityIds.VulnerabilitiesRead, query ??= new PluginVulnerabilityQuery(),
            (db, detail, take, token) => PluginRecordQueries.VulnerabilitiesAsync(db, query, detail, take, token), v => v.Id, ct);

    public Task<PluginVulnerabilityRecord?> GetVulnerabilityAsync(int id, CancellationToken ct = default) =>
        GetAsync(PluginCapabilityIds.VulnerabilitiesRead,
            (db, detail, token) => PluginRecordQueries.VulnerabilityAsync(db, id, detail, token), ct);

    public Task<PluginPage<PluginIncidentRecord>> ListIncidentsAsync(PluginIncidentQuery query, CancellationToken ct = default) =>
        ListAsync(PluginCapabilityIds.IncidentsRead, query ??= new PluginIncidentQuery(),
            (db, detail, take, token) => PluginRecordQueries.IncidentsAsync(db, query, detail, take, token), i => i.Id, ct);

    public Task<PluginIncidentRecord?> GetIncidentAsync(int id, CancellationToken ct = default) =>
        GetAsync(PluginCapabilityIds.IncidentsRead,
            (db, detail, token) => PluginRecordQueries.IncidentAsync(db, id, detail, token), ct);

    public Task<PluginPage<PluginHostRecord>> ListHostsAsync(PluginHostQuery query, CancellationToken ct = default) =>
        ListAsync(PluginCapabilityIds.HostsRead, query ??= new PluginHostQuery(),
            (db, detail, take, token) => PluginRecordQueries.HostsAsync(db, query, detail, take, token), h => h.Id, ct);

    public Task<PluginHostRecord?> GetHostAsync(int id, CancellationToken ct = default) =>
        GetAsync(PluginCapabilityIds.HostsRead, (db, detail, token) => PluginRecordQueries.HostAsync(db, id, detail, token), ct);

    public Task<PluginCallerPermissions> GetCallerPermissionsAsync(CancellationToken ct = default) =>
        session.ReadAsync(PluginCapabilityIds.PermissionsRead, PluginDataAccessOperation.CallerPermissions,
            async (authority, token) =>
            {
                var principal = session.Principal;
                var held = principal.User.FindAll("Permission").Select(c => c.Value).Distinct(StringComparer.Ordinal).ToList();

                // The documented keys only: a claim no permission row describes says something about this installation.
                await using var db = session.OpenUnder(authority.Grant);
                var keys = await db.Permissions.AsNoTracking().Where(p => held.Contains(p.Key)).Select(p => p.Key).ToListAsync(token);

                var scope = principal.Scope;
                return (new PluginCallerPermissions
                {
                    PermissionKeys = keys.Order(StringComparer.Ordinal).ToList(),
                    IsAdministrator = principal.IsAdministrator,
                    HasUnrestrictedScope = scope.IsUnrestricted,
                    EntityIds = scope.IsUnrestricted ? [] : scope.ClaimedEntityIds.Order().ToList(),
                    CanReadRisks = await session.CanReadAsync(PluginCapabilityIds.RisksRead),
                    CanReadVulnerabilities = await session.CanReadAsync(PluginCapabilityIds.VulnerabilitiesRead),
                    CanReadIncidents = await session.CanReadAsync(PluginCapabilityIds.IncidentsRead),
                    CanReadHosts = await session.CanReadAsync(PluginCapabilityIds.HostsRead)
                }, 0);
            }, ct);

    private Task<PluginPage<T>> ListAsync<T>(string capability, PluginRecordQuery query,
        Func<AuditableContext, bool, int, CancellationToken, Task<List<T>>> read, Func<T, int> idOf, CancellationToken ct) =>
        session.ReadAsync(capability, PluginDataAccessOperation.List, async (authority, token) =>
        {
            var cap = Math.Clamp(authority.Grant.MaxRows ?? PluginCapabilityRules.DefaultMaxRows, 1, PluginCapabilityRules.HostMaxRows);
            var limit = Math.Min(Math.Min(Math.Max(1, query.Limit), cap), authority.RemainingRows);

            await using var db = session.OpenUnder(authority.Grant);
            // One more than wanted, to know whether there is a next page; it is never handed out.
            var records = await read(db, GrantsDetail(authority.Grant), limit + 1, token);
            var more = records.Count > limit;
            if (more) records.RemoveRange(limit, records.Count - limit);

            return (new PluginPage<T> { Items = records, NextAfterId = more ? idOf(records[^1]) : null }, records.Count);
        }, ct);

    private Task<T?> GetAsync<T>(string capability, Func<AuditableContext, bool, CancellationToken, Task<T?>> read,
        CancellationToken ct) where T : class =>
        session.ReadAsync(capability, PluginDataAccessOperation.Get, async (authority, token) =>
        {
            await using var db = session.OpenUnder(authority.Grant);
            var record = await read(db, GrantsDetail(authority.Grant), token);
            return (record, record is null ? 0 : 1);
        }, ct);

    /// <summary>Only the exact word: a grant that says anything else, or nothing, is a summary.</summary>
    private static bool GrantsDetail(PluginCapabilityParameters grant) => grant.FieldSet == PluginCapabilityRules.DetailFieldSet;
}
