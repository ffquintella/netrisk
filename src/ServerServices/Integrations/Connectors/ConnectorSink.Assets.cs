using System.Globalization;
using System.Text.Json;
using Contracts.Connectors;
using DAL.Context;
using DAL.Entities;
using Microsoft.EntityFrameworkCore;
using Model.Integrations;
using ServerServices.Integrations.EntityMappings;

namespace ServerServices.Integrations.Connectors;

public sealed partial class ConnectorSink
{
    /// <summary>Assets applied per <c>SaveChanges</c>, the built-in connector's batch size.</summary>
    private const int AssetChunkSize = 500;

    private AuditableContext? _assetDb;
    private HostIdentityIndex? _index;
    private Dictionary<string, HostExternalId>? _identities;
    private IReadOnlyList<MappingRule>? _rules;

    /// <summary>
    /// Applied immediately (S4 §4 sink table): the identity chain of the built-in connector, fill-only-empty refresh,
    /// <c>host_external_ids</c>, the connection's tag rules and the score readings. Never writes a host's criticality.
    /// </summary>
    public async Task WriteAssetsAsync(IReadOnlyList<ConnectorAsset> assets, CancellationToken ct = default)
    {
        Enter(nameof(WriteAssetsAsync), dataWrite: true);
        using var live = Live(ct);
        try
        {
            CheckBatch(assets, nameof(WriteAssetsAsync));
            AssetsWritten += assets.Count;

            var accepted = new List<(VendorAssetIdentity Identity, ConnectorAsset Asset)>(assets.Count);
            foreach (var asset in assets.Where(a => !a.Gone))
                if (Identity(asset) is { } identity)
                    accepted.Add((identity, asset));

            await ApplyAsync(accepted, live.Token);
        }
        catch (OperationCanceledException) when (EndedUnder(ct))
        {
            throw new ConnectorSinkInvalidatedException();
        }
        catch (Exception ex) when (ex is not ConnectorSinkException and not ConnectorSinkInvalidatedException
                                       and not OperationCanceledException)
        {
            throw Failed("Writing the assets", ex);
        }
        finally
        {
            Exit();
        }
    }

    /// <summary>The asset as the matching chain reads it, bounded and redacted; null (with a skipped warning) when it has no usable id.</summary>
    private VendorAssetIdentity? Identity(ConnectorAsset asset)
    {
        var id = Redact(asset.ExternalId?.Trim());
        if (string.IsNullOrEmpty(id))
        {
            Warning(ConnectorHostMessages.AssetWithoutId, null, asset.DisplayName, skipped: true);
            return null;
        }

        if (id.Length > ConnectorSinkLimits.MaxIdentityLength)
        {
            Warning(ConnectorHostMessages.AssetIdTooLong, [Invariant(ConnectorSinkLimits.MaxIdentityLength)], id, skipped: true);
            return null;
        }

        var hostNames = Identities(asset.Hostnames, "hostnames", id);
        var fqdns = Identities(asset.Fqdns, "fqdns", id);
        var ipv4s = Identities(asset.Ipv4s, "ipv4s", id);
        var macs = Identities(asset.MacAddresses, "macAddresses", id);
        var display = Bounded("displayName", asset.DisplayName?.Trim(), ConnectorSinkLimits.MaxIdentityLength, id);
        var os = Bounded("operatingSystem", asset.OperatingSystem?.Trim(), ConnectorSinkLimits.MaxIdentityLength, id);

        return new VendorAssetIdentity(id,
            string.IsNullOrEmpty(display) ? hostNames.FirstOrDefault() ?? fqdns.FirstOrDefault() ?? ipv4s.FirstOrDefault() : display,
            hostNames, fqdns, ipv4s, macs, string.IsNullOrEmpty(os) ? null : os, Tags(asset.Tags, id));
    }

    /// <summary>An identity value that does not fit its column cannot be truncated into a different identity: it is dropped.</summary>
    private List<string> Identities(IReadOnlyList<string>? values, string field, string reference)
    {
        var result = new List<string>();
        var dropped = false;

        foreach (var raw in values ?? [])
        {
            var value = Redact(raw?.Trim());
            if (string.IsNullOrEmpty(value) || result.Contains(value, StringComparer.OrdinalIgnoreCase)) continue;
            if (value.Length > ConnectorSinkLimits.MaxIdentityLength || result.Count >= ConnectorSinkLimits.MaxIdentitiesPerKind)
            {
                dropped = true;
                continue;
            }

            result.Add(value);
        }

        if (dropped) Warning(ConnectorHostMessages.IdentityDropped, [field], reference, skipped: false);
        return result;
    }

    /// <summary>Raw pairs canonicalised, bounded and de-duplicated case-insensitively by the host (D12).</summary>
    private List<string> Tags(IReadOnlyList<ConnectorTag>? tags, string reference)
    {
        var result = new List<string>();
        bool truncated = false, dropped = false;

        foreach (var tag in tags ?? [])
        {
            if (tag is null) continue;
            var text = VendorTagText.FromKeyValue(Redact(tag.Category), Redact(tag.Value));
            if (text is null) continue;
            if (text.Length > VendorTagText.MaxLength)
            {
                text = text[..VendorTagText.MaxLength].TrimEnd();
                truncated = true;
            }

            if (result.Contains(text, StringComparer.OrdinalIgnoreCase)) continue;
            if (result.Count >= ConnectorSinkLimits.MaxTagsPerAsset)
            {
                dropped = true;
                continue;
            }

            result.Add(text);
        }

        if (truncated)
            Warning(ConnectorHostMessages.FieldTruncated, ["tag", Invariant(VendorTagText.MaxLength)], reference, skipped: false);
        if (dropped)
            Warning(ConnectorHostMessages.FieldTruncated, ["tags", Invariant(ConnectorSinkLimits.MaxTagsPerAsset)], reference,
                skipped: false);
        return result;
    }

    /// <summary>Redacted, then truncated to <paramref name="cap"/> with a non-skipping warning (S2 §2.7).</summary>
    private string? Bounded(string field, string? value, int cap, string? reference)
    {
        var text = Redact(value);
        if (text is null || text.Length <= cap) return text;

        Warning(ConnectorHostMessages.FieldTruncated, [field, Invariant(cap)], reference, skipped: false);
        return text[..cap];
    }

    private async Task ApplyAsync(List<(VendorAssetIdentity Identity, ConnectorAsset Asset)> accepted, CancellationToken ct)
    {
        if (accepted.Count == 0) return;

        var db = await AssetStateAsync(ct);
        var index = _index!;
        var identities = _identities!;
        var rules = _rules!;
        var provider = _profile.IdentityProvider;

        foreach (var chunk in accepted.Chunk(AssetChunkSize))
        {
            var applied = new List<(VendorAssetIdentity Identity, ConnectorAsset Asset, Host Host, bool Created, MappingOutcome? Rule)>();

            foreach (var (identity, asset) in chunk)
            {
                var host = index.Match(identity, identities);
                var created = host is null;
                MappingOutcome? outcome;

                if (host is null)
                {
                    host = VendorAssetHosts.NewHost(identity, provider, _connection.EntityId);
                    var winner = VendorEntityMappingRules.Winner(rules, identity.Tags);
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
                    VendorAssetHosts.Refresh(host, identity, provider);
                    var winner = VendorEntityMappingRules.Winner(rules, identity.Tags);
                    // Never over a manual or CMDB assignment (M58, T282, S39 D-20).
                    outcome = winner is null ? null : VendorEntityMappingRules.ApplyTo(host, winner);
                }

                applied.Add((identity, asset, host, created, outcome));
            }

            // Hosts first: a new host's id is what its identity row and its readings point at.
            ThrowIfEnded();
            await db.SaveChangesAsync(ct);

            var now = Now();
            var readings = new List<VendorScoreReading>();
            foreach (var (identity, asset, host, created, rule) in applied)
            {
                if (created) index.Add(host);
                VendorAssetHosts.RecordIdentity(db, identities, provider, _connection.Id, identity, host, now);
                readings.AddRange(Readings(identity, asset, host));

                if (created) HostsCreated++;
                else HostsUpdated++;
                if (rule == MappingOutcome.Assign) HostsAssignedByRule++;
                else if (rule == MappingOutcome.Reassign) HostsReassignedByRule++;
            }

            ThrowIfEnded();
            ScoresWritten += await VendorScoreStore.ApplyAsync(db, readings, now, ct);
            ThrowIfEnded();
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>
    /// The asset's scores as readings only (S3 §3: nothing a connector sends is a criticality), under the kind's host source
    /// and scale. An unknown kind or a value outside the scale is a skipped warning (S2 §2.3).
    /// </summary>
    private List<VendorScoreReading> Readings(VendorAssetIdentity identity, ConnectorAsset asset, Host host)
    {
        var readings = new List<VendorScoreReading>();
        if (asset.Scores is not { Count: > 0 }) return readings;

        var details = asset.LastAssessedAt is { } at
            ? JsonSerializer.Serialize(new { lastAssessedAt = Utc(at).ToString("O") })
            : null;
        var sources = new HashSet<DAL.Enums.VendorScoreSource>();

        foreach (var score in asset.Scores.Where(s => s is not null))
        {
            var kind = Clip(Redact(score.Kind?.Trim()), 64);
            if (!_profile.Scores.TryGetValue(kind, out var mapped))
            {
                Warning(ConnectorHostMessages.UnknownScoreKind, [kind], identity.ExternalId, skipped: true);
                continue;
            }

            if (!double.IsFinite(score.Value) || score.Value < 0 || score.Value > mapped.ScaleMax)
            {
                Warning(ConnectorHostMessages.ScoreOutOfRange, [kind, score.Value.ToString(CultureInfo.InvariantCulture)],
                    identity.ExternalId, skipped: true);
                continue;
            }

            if (!sources.Add(mapped.Source)) continue;

            readings.Add(new VendorScoreReading(mapped.Source, _connection.Id, host.Id, identity.ExternalId, host.EntityId,
                score.Value, mapped.ScaleMax,
                details ?? Bounded("score.details", score.Details, ConnectorSinkLimits.MaxDetailLength, identity.ExternalId)));
        }

        return readings;
    }

    /// <summary>The host index, the provider's identities and the tag rules, read once per run (as the built-in sync does).</summary>
    private async Task<AuditableContext> AssetStateAsync(CancellationToken ct)
    {
        if (_assetDb is not null) return _assetDb;

        var db = _services.DalService.GetContext();
        db.AuditActor = _profile.AuditActor;
        try
        {
            _index = await HostIdentityIndex.LoadAsync(db, ct);
            _identities = await db.HostExternalIds
                .Where(x => x.Provider == _profile.IdentityProvider)
                .ToDictionaryAsync(x => x.ExternalId, StringComparer.OrdinalIgnoreCase, ct);

            var rules = await db.VendorEntityMappings.AsNoTracking()
                .Where(m => m.Provider == _profile.Integration && m.ConnectionId == _connection.Id && m.Enabled)
                .Select(m => new MappingRule(m.Id, m.MatchKind, m.MatchValue, m.EntityId, m.Priority, m.RestampPolicy))
                .ToListAsync(ct);
            _rules = VendorEntityMappingRules.Order(rules);
        }
        catch
        {
            await db.DisposeAsync();
            throw;
        }

        _assetDb = db;
        await TrailAsync("entity-mapping", $"{_rules.Count} tag rule(s) will be applied.", null, ct);
        return db;
    }
}
