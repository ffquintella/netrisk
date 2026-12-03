using System.Text.Json;
using DAL.Context;
using DAL.Entities;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Model.Integrations;
using ServerServices.Integrations.EntityMappings;

namespace ServerServices.Integrations.Tenable;

public partial class TenableService
{
    /// <summary>Assets applied per <c>SaveChanges</c>, the Vision One inventory's batch size for its reason.</summary>
    private const int AssetChunkSize = 500;

    /// <summary>
    /// T267 with T268: the asset export onto hosts by the identity chain, the tag rules of the connection (rule, then the
    /// default entity, then unassigned; the restamp policy for an attributed host), the asset's identity and tags in
    /// <c>host_external_ids</c>, and ACR and AES in <c>vendor_scores</c> when the connection collects them. Never writes
    /// <c>hosts.criticality</c> (S40 §6.8).
    /// </summary>
    private async Task SyncAssetsAsync(TenableConnection connection, TenableCredentials credentials, IntegrationSyncRun run,
        TenableSyncResult result, CancellationToken ct)
    {
        var requestedAt = DateTime.UtcNow;
        await run.StepAsync("assets", connection.AssetsCursor is { } since
            ? $"Requesting the asset export updated since {since:yyyy-MM-dd HH:mm} UTC."
            : "Requesting the full asset export.", ct: ct);

        var assets = new List<TenableAsset>();
        await client.ExportAssetsAsync(connection, credentials, connection.AssetsCursor,
            chunk =>
            {
                assets.AddRange(TenableNormalizer.ParseAssets(chunk));
                return Task.CompletedTask;
            },
            message => run.StepAsync("assets", Redact(message, credentials), ct: ct), ct);

        result.AssetsReceived += assets.Count;
        await run.StepAsync("assets", "Asset records received.", assets.Count, ct);

        var rules = await LoadRulesAsync(connection, run, ct);
        await ApplyAssetsAsync(connection, assets.Where(a => !a.Gone).ToList(), rules, result, ct);

        if ((connection.CollectAcr || connection.CollectAes) && assets.Count > 0 &&
            !assets.Any(a => (connection.CollectAcr && a.Acr is not null) || (connection.CollectAes && a.Aes is not null)))
        {
            const string missing = "ACR/AES missing: check the licence (Tenable One or Lumin).";
            result.Messages.Add(missing);
            await run.StepAsync("scores", missing, ct: ct);
        }

        await using (var db = DalService.GetContext())
        {
            var stored = await db.TenableConnections.FirstAsync(c => c.Id == connection.Id, ct);
            stored.AssetsCursor = requestedAt;
            await db.SaveChangesAsync(ct);
        }

        await run.StepAsync("assets",
            $"{result.HostsCreated} host(s) created, {result.HostsUpdated} updated; {result.HostsAssignedByRule} attributed and "
            + $"{result.HostsReassignedByRule} reattributed by rule; {result.ScoresWritten} reading(s) opened.", ct: ct);
    }

    /// <summary>The connection's enabled tag rules in the order they are tried (S40 §6.6), and a trail line naming them.</summary>
    private async Task<IReadOnlyList<MappingRule>> LoadRulesAsync(TenableConnection connection, IntegrationSyncRun run,
        CancellationToken ct)
    {
        await using var db = DalService.GetContext();
        var rules = await db.VendorEntityMappings.AsNoTracking()
            .Where(m => m.Provider == IntegrationKind.Tenable && m.ConnectionId == connection.Id && m.Enabled)
            .Select(m => new MappingRule(m.Id, m.MatchKind, m.MatchValue, m.EntityId, m.Priority, m.RestampPolicy))
            .ToListAsync(ct);

        var ordered = VendorEntityMappingRules.Order(rules);
        await run.StepAsync("entity-mapping", $"{ordered.Count} tag rule(s) will be applied.", ct: ct);
        return ordered;
    }

    private async Task ApplyAssetsAsync(TenableConnection connection, List<TenableAsset> assets,
        IReadOnlyList<MappingRule> rules, TenableSyncResult result, CancellationToken ct)
    {
        if (assets.Count == 0) return;

        await using var db = DalService.GetContext();
        db.AuditActor = ImportAuditActor;

        var index = await HostIdentityIndex.LoadAsync(db, ct);
        var identities = await db.HostExternalIds
            .Where(x => x.Provider == ProviderName)
            .ToDictionaryAsync(x => x.ExternalId, StringComparer.OrdinalIgnoreCase, ct);

        foreach (var chunk in assets.Chunk(AssetChunkSize))
        {
            var applied = new List<(TenableAsset Asset, Host Host, bool Created, MappingOutcome? Rule)>();

            foreach (var asset in chunk)
            {
                var identity = Identity(asset);
                var host = index.Match(identity, identities);
                var created = host is null;
                MappingOutcome? outcome;

                if (host is null)
                {
                    host = VendorAssetHosts.NewHost(identity, ProviderName, connection.EntityId);
                    var winner = VendorEntityMappingRules.Winner(rules, asset.Tags);
                    outcome = winner is null ? null : MappingOutcome.Assign;
                    if (winner is not null)
                    {
                        host.EntityId = winner.EntityId;
                        host.EntitySource = EntitySources.Rule;
                    }
                    db.Hosts.Add(host);
                    index.Add(host);
                }
                else
                {
                    VendorAssetHosts.Refresh(host, identity, ProviderName);
                    var winner = VendorEntityMappingRules.Winner(rules, asset.Tags);
                    // Never over a manual or CMDB assignment (M58, T282, S39 D-20).
                    outcome = winner is null ? null : VendorEntityMappingRules.ApplyTo(host, winner);
                }

                applied.Add((asset, host, created, outcome));
            }

            // Hosts first: a new host's id is what its identity row and its readings point at.
            await db.SaveChangesAsync(ct);

            var now = DateTime.UtcNow;
            var readings = new List<VendorScoreReading>();
            foreach (var (asset, host, created, rule) in applied)
            {
                if (created) index.Add(host); // now with its id, so a later chunk naming the same asset finds it
                VendorAssetHosts.RecordIdentity(db, identities, ProviderName, connection.Id, Identity(asset), host, now);

                var details = asset.LastAssessedAt is { } at
                    ? JsonSerializer.Serialize(new { lastAssessedAt = at.ToString("O") })
                    : null;
                if (connection.CollectAes && asset.Aes is { } aes)
                    readings.Add(new VendorScoreReading(VendorScoreSource.TenableAes, connection.Id, host.Id, asset.Id,
                        host.EntityId, aes, 1000, details));
                if (connection.CollectAcr && asset.Acr is { } acr)
                    readings.Add(new VendorScoreReading(VendorScoreSource.TenableAcr, connection.Id, host.Id, asset.Id,
                        host.EntityId, acr, 10, details));

                if (created) result.HostsCreated++;
                else result.HostsUpdated++;
                if (rule == MappingOutcome.Assign) result.HostsAssignedByRule++;
                else if (rule == MappingOutcome.Reassign) result.HostsReassignedByRule++;
            }

            result.ScoresWritten += await VendorScoreStore.ApplyAsync(db, readings, now, ct);
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>The asset as the shared matching chain reads it (<see cref="VendorAssetHosts"/>).</summary>
    private static VendorAssetIdentity Identity(TenableAsset asset) =>
        new(asset.Id, asset.DisplayName, asset.HostNames, asset.Fqdns, asset.Ipv4s, asset.MacAddresses, asset.OperatingSystem,
            asset.Tags);
}
