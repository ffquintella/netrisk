using System.Text.Json;
using DAL.Context;
using DAL.Entities;
using Microsoft.EntityFrameworkCore;

namespace ServerServices.Integrations;

/// <summary>
/// One vendor asset as the host-matching chain reads it: the built-in Tenable sync and the connector sink (connector spec
/// S4 §4) both reduce their asset records to this, so the two match, create and refresh hosts the same way.
/// </summary>
/// <param name="Tags">Canonical tags (<c>VendorTagText</c>), de-duplicated case-insensitively.</param>
public sealed record VendorAssetIdentity(
    string ExternalId,
    string? DisplayName,
    IReadOnlyList<string> HostNames,
    IReadOnlyList<string> Fqdns,
    IReadOnlyList<string> Ipv4s,
    IReadOnlyList<string> MacAddresses,
    string? OperatingSystem,
    IReadOnlyList<string> Tags);

/// <summary>
/// The identity chain of S40 §9.4 over one read of <c>hosts</c>: the vendor asset id in <c>host_external_ids</c>, then
/// any MAC, FQDN, hostname and IPv4 the asset reports, in that order (external id before IP, D-14). Keys compare
/// case-insensitively, as the database collation does, and each keeps its lowest-id host.
/// </summary>
internal sealed class HostIdentityIndex
{
    private readonly Dictionary<int, Host> _byId = new();
    private readonly Dictionary<string, Host> _byMac = New(), _byFqdn = New(), _byName = New(), _byIp = New();

    private static Dictionary<string, Host> New() => new(StringComparer.OrdinalIgnoreCase);

    public static async Task<HostIdentityIndex> LoadAsync(NRDbContext db, CancellationToken ct)
    {
        var index = new HostIdentityIndex();
        foreach (var host in await db.Hosts.OrderBy(h => h.Id).ToListAsync(ct)) index.Add(host);
        return index;
    }

    public void Add(Host host)
    {
        if (host.Id != 0) _byId.TryAdd(host.Id, host);
        if (!string.IsNullOrWhiteSpace(host.MacAddress)) _byMac.TryAdd(host.MacAddress, host);
        if (!string.IsNullOrWhiteSpace(host.Fqdn)) _byFqdn.TryAdd(host.Fqdn, host);
        if (!string.IsNullOrWhiteSpace(host.HostName)) _byName.TryAdd(host.HostName, host);
        if (!string.IsNullOrWhiteSpace(host.Ip)) _byIp.TryAdd(host.Ip, host);
    }

    public Host? Match(VendorAssetIdentity asset, IReadOnlyDictionary<string, HostExternalId> identities)
    {
        if (identities.TryGetValue(asset.ExternalId, out var identity) && _byId.TryGetValue(identity.HostId, out var known))
            return known;
        return First(_byMac, asset.MacAddresses) ?? First(_byFqdn, asset.Fqdns) ?? First(_byName, asset.HostNames)
            ?? First(_byIp, asset.Ipv4s);
    }

    private static Host? First(Dictionary<string, Host> map, IEnumerable<string> keys)
    {
        foreach (var key in keys)
            if (map.TryGetValue(key, out var host)) return host;
        return null;
    }
}

/// <summary>
/// What an asset sync does to the host it matched or created (S40 §6.8, §9.4), shared by the built-in Tenable sync and the
/// connector sink. Never writes <c>hosts.criticality</c>: a vendor rating is a reading in <c>vendor_scores</c>.
/// </summary>
internal static class VendorAssetHosts
{
    /// <summary>The name a host shows: the FQDN first, then the vendor's display name; never the vendor's own id (that lives in <c>ExternalId</c>).</summary>
    public static string? PreferredName(VendorAssetIdentity asset)
    {
        var fqdn = asset.Fqdns.FirstOrDefault(f => !string.IsNullOrWhiteSpace(f));
        if (fqdn is not null) return fqdn;
        var display = asset.DisplayName;
        return string.IsNullOrWhiteSpace(display) || string.Equals(display, asset.ExternalId, StringComparison.OrdinalIgnoreCase)
            ? null
            : display;
    }

    /// <summary>A host for an asset NetRisk has never seen, under the connection's default entity (a rule may override).</summary>
    public static Host NewHost(VendorAssetIdentity asset, string provider, int? entityId) => new()
    {
        HostName = PreferredName(asset) ?? asset.ExternalId,
        Fqdn = asset.Fqdns.FirstOrDefault(),
        Ip = asset.Ipv4s.FirstOrDefault(),
        MacAddress = asset.MacAddresses.FirstOrDefault(),
        Os = asset.OperatingSystem,
        Source = provider,
        Status = 1,
        RegistrationDate = DateTime.UtcNow,
        LastVerificationDate = DateTime.UtcNow,
        EntityId = entityId,
        ExternalId = asset.ExternalId,
        ExternalProvider = provider
    };

    /// <summary>
    /// Fills only what the host lacks — a name a person typed beats one a scanner guessed — and never touches the external
    /// id another provider owns: the vendor's identity lives in <c>host_external_ids</c>. Criticality is never written.
    /// </summary>
    public static void Refresh(Host host, VendorAssetIdentity asset, string provider)
    {
        if (string.IsNullOrWhiteSpace(host.ExternalProvider))
        {
            host.ExternalProvider = provider;
            host.ExternalId = asset.ExternalId;
        }

        // A host named after the vendor's own id (an earlier sync, before the FQDN was preferred) is renamed; a name a person typed is kept.
        var preferred = PreferredName(asset);
        if (string.IsNullOrWhiteSpace(host.HostName)
            || (preferred is not null && string.Equals(host.HostName, asset.ExternalId, StringComparison.OrdinalIgnoreCase)))
            host.HostName = preferred ?? host.HostName;
        host.Fqdn ??= asset.Fqdns.FirstOrDefault();
        host.Ip ??= asset.Ipv4s.FirstOrDefault();
        host.MacAddress ??= asset.MacAddresses.FirstOrDefault();
        host.Os ??= asset.OperatingSystem;
        host.LastVerificationDate = DateTime.UtcNow;
    }

    /// <summary>The asset's identity and tags in <c>host_external_ids</c>, pointed at the host it landed on.</summary>
    public static void RecordIdentity(NRDbContext db, Dictionary<string, HostExternalId> identities, string provider,
        int connectionId, VendorAssetIdentity asset, Host host, DateTime now)
    {
        var tags = asset.Tags.Count == 0
            ? null
            : JsonSerializer.Serialize(asset.Tags.Order(StringComparer.OrdinalIgnoreCase).ToList());

        if (identities.TryGetValue(asset.ExternalId, out var row))
        {
            row.HostId = host.Id;
            row.ConnectionId = connectionId;
            row.Tags = tags;
            row.LastSeenAt = now;
            row.UpdatedAt = now;
            return;
        }

        row = new HostExternalId
        {
            HostId = host.Id, Provider = provider, ConnectionId = connectionId, ExternalId = asset.ExternalId, Tags = tags,
            FirstSeenAt = now, LastSeenAt = now, CreatedAt = now
        };
        db.HostExternalIds.Add(row);
        identities[asset.ExternalId] = row;
    }
}
