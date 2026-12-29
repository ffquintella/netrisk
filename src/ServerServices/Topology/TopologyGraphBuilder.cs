using DAL.Enums;
using Model.Topology;
using Tools.Network;

namespace ServerServices.Topology;

/// <summary>A host as the builder reads it: only what the map shows, so the builder needs no database.</summary>
public sealed record TopologyHostInput(int Id, string? HostName, string? Fqdn, string? Ip, int? Criticality, bool InternetFacing,
    int Severity, int OpenFindings);

/// <summary>A declared subnet as the builder reads it.</summary>
public sealed record TopologySegmentInput(int Id, string Name, string Cidr, int? LocationId, NetworkSegmentKind Kind, int? ParentId);

/// <summary>
/// Builds the topology graph (S83, M112, T711 and T717): places each host in the most specific declared subnet containing its
/// address, falls back to an automatic /24 (IPv4) or /64 (IPv6) group, rolls the worst severity up through the nesting, and
/// orders everything so the same input always gives the same graph. Pure: no database, no clock.
/// </summary>
public static class TopologyGraphBuilder
{
    public const string UnplacedKey = "unplaced";

    public static string SegmentKey(int id) => $"seg:{id}";

    public static string AutomaticKey(string cidr) => $"auto:{cidr}";

    public static TopologyGraph Build(IReadOnlyCollection<TopologyHostInput> hosts,
        IReadOnlyCollection<TopologySegmentInput> segments, IReadOnlyCollection<NetworkLocationDto> locations)
    {
        ArgumentNullException.ThrowIfNull(hosts);
        ArgumentNullException.ThrowIfNull(segments);
        ArgumentNullException.ThrowIfNull(locations);

        var locator = new NetworkSegmentLocator(segments.Select(s => new SegmentRef(s.Id, s.Cidr)));
        var containers = new Dictionary<string, TopologyContainer>(StringComparer.Ordinal);

        foreach (var s in segments.OrderBy(s => s.Id))
        {
            containers[SegmentKey(s.Id)] = new TopologyContainer
            {
                Key = SegmentKey(s.Id), Name = s.Name, Cidr = s.Cidr, Kind = (int)s.Kind, SegmentId = s.Id,
                LocationId = s.LocationId, ParentKey = s.ParentId is { } p ? SegmentKey(p) : null
            };
        }

        var nodes = new List<TopologyHostNode>(hosts.Count);
        foreach (var h in hosts.OrderBy(h => h.Id))
        {
            string key;
            if (locator.Locate(h.Ip) is { } segmentId) key = SegmentKey(segmentId);
            else if (NetworkSegmentLocator.AutomaticGroup(h.Ip) is { } group)
            {
                key = AutomaticKey(group);
                containers.TryAdd(key, new TopologyContainer
                    { Key = key, Name = group, Cidr = group, Kind = (int)NetworkSegmentKind.Other, Automatic = true });
            }
            else
            {
                key = UnplacedKey;
                containers.TryAdd(key, new TopologyContainer { Key = key, Name = string.Empty, Kind = (int)NetworkSegmentKind.Other, Automatic = true });
            }

            nodes.Add(new TopologyHostNode
            {
                HostId = h.Id, Name = FirstText(h.HostName, h.Fqdn, h.Ip) ?? string.Empty, Ip = h.Ip, ContainerKey = key,
                Severity = Math.Clamp(h.Severity, 0, 4), OpenFindings = Math.Max(0, h.OpenFindings), Criticality = h.Criticality,
                InternetFacing = h.InternetFacing
            });
        }

        // A box's own hosts first, then the worst of its children, from the leaves up. A dangling or cyclic parent link is
        // ignored rather than followed, so bad data cannot hang the read.
        foreach (var c in containers.Values)
        {
            c.HostCount = nodes.Count(n => n.ContainerKey == c.Key);
            c.WorstSeverity = nodes.Where(n => n.ContainerKey == c.Key).Select(n => n.Severity).DefaultIfEmpty(0).Max();
            if (c.ParentKey is not null && !containers.ContainsKey(c.ParentKey)) c.ParentKey = null;
        }

        foreach (var c in containers.Values.ToList())
        {
            var seen = new HashSet<string> { c.Key };
            for (var up = c.ParentKey; up is not null && seen.Add(up); up = containers[up].ParentKey)
                containers[up].WorstSeverity = Math.Max(containers[up].WorstSeverity, c.WorstSeverity);
        }

        return new TopologyGraph
        {
            Locations = locations.OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase).ThenBy(l => l.Id).ToList(),
            Containers = containers.Values.OrderBy(c => c.Automatic).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(c => c.Key, StringComparer.Ordinal).ToList(),
            Hosts = nodes,
            RoutesCollected = false
        };
    }

    private static string? FirstText(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
}
