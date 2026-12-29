using DAL.Enums;
using Model.Topology;
using Tools.Network;

namespace ServerServices.Topology;

/// <summary>A host as the builder reads it: only what the map shows, so the builder needs no database.</summary>
public sealed record TopologyHostInput(int Id, string? HostName, string? Fqdn, string? Ip, int? Criticality, bool InternetFacing,
    int Severity, int OpenFindings);

/// <summary>The addresses a scanner's traceroute passed on the way to a host, scanner side first (T716).</summary>
public sealed record TopologyRouteInput(int HostId, string Source, IReadOnlyList<string> Hops);

/// <summary>A link two declared subnets were joined by hand (T718).</summary>
public sealed record TopologyLinkInput(int FromSegmentId, int ToSegmentId);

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
        IReadOnlyCollection<TopologySegmentInput> segments, IReadOnlyCollection<NetworkLocationDto> locations,
        IReadOnlyCollection<TopologyRouteInput>? routes = null, IReadOnlyCollection<TopologyLinkInput>? links = null)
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

        string Place(string? ip)
        {
            string key;
            if (locator.Locate(ip) is { } segmentId) key = SegmentKey(segmentId);
            else if (NetworkSegmentLocator.AutomaticGroup(ip) is { } group)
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

            return key;
        }

        var nodes = new List<TopologyHostNode>(hosts.Count);
        foreach (var h in hosts.OrderBy(h => h.Id))
        {
            var key = Place(h.Ip);

            nodes.Add(new TopologyHostNode
            {
                HostId = h.Id, Name = FirstText(h.HostName, h.Fqdn, h.Ip) ?? string.Empty, Ip = h.Ip, ContainerKey = key,
                Severity = Math.Clamp(h.Severity, 0, 4), OpenFindings = Math.Max(0, h.OpenFindings), Criticality = h.Criticality,
                InternetFacing = h.InternetFacing
            });
        }

        // A box's own hosts first, then the worst of its children, from the leaves up. A dangling or cyclic parent link is
        // ignored rather than followed, so bad data cannot hang the read.
        var (edges, routers) = BuildRoutes(routes, nodes, Place);
        nodes.AddRange(routers);

        // A hand-drawn link joins the two boxes; one whose subnet is not on the map (out of scope) is not drawn.
        foreach (var l in (links ?? []).OrderBy(l => l.FromSegmentId).ThenBy(l => l.ToSegmentId))
            if (containers.ContainsKey(SegmentKey(l.FromSegmentId)) && containers.ContainsKey(SegmentKey(l.ToSegmentId)))
                edges.Add(new TopologyEdge { From = SegmentKey(l.FromSegmentId), To = SegmentKey(l.ToSegmentId), Kind = "manual" });

        foreach (var c in containers.Values)
        {
            c.HostCount = nodes.Count(n => n.ContainerKey == c.Key && !n.InferredRouter);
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
            Edges = edges,
            RoutesCollected = routes is { Count: > 0 }
        };
    }

    /// <summary>
    /// One edge per pair of consecutive hops. A hop address that is a known host's address is that host; any other becomes
    /// one inferred router per address, numbered -1, -2, … in address order so the result does not depend on input order.
    /// Self links and the same pair seen twice (in either direction) are dropped.
    /// </summary>
    private static (List<TopologyEdge> Edges, List<TopologyHostNode> Routers) BuildRoutes(
        IReadOnlyCollection<TopologyRouteInput>? routes, List<TopologyHostNode> hosts, Func<string?, string> place)
    {
        var edges = new List<TopologyEdge>();
        var routers = new List<TopologyHostNode>();
        if (routes is null || routes.Count == 0) return (edges, routers);

        var byIp = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var h in hosts.Where(h => h.Ip is not null).OrderBy(h => h.HostId))
            if (TryIp(h.Ip, out var canonical)) byIp.TryAdd(canonical, NodeKey(h.HostId));

        var ordered = routes.OrderBy(r => r.HostId).ThenBy(r => r.Source, StringComparer.Ordinal).ToList();
        var unknown = ordered.SelectMany(r => r.Hops)
            .Select(ip => TryIp(ip, out var c) ? c : null)
            .Where(c => c is not null && !byIp.ContainsKey(c!))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToList();

        var next = -1;
        foreach (var ip in unknown)
        {
            byIp[ip!] = NodeKey(next);
            routers.Add(new TopologyHostNode { HostId = next, Name = ip!, Ip = ip, ContainerKey = place(ip), InferredRouter = true });
            next--;
        }

        var seen = new HashSet<(string, string)>();
        foreach (var r in ordered)
        {
            string? prev = null;
            foreach (var hop in r.Hops)
            {
                if (!TryIp(hop, out var c) || !byIp.TryGetValue(c, out var key)) continue;
                if (prev is not null && prev != key
                    && seen.Add(string.CompareOrdinal(prev, key) <= 0 ? (prev, key) : (key, prev)))
                    edges.Add(new TopologyEdge { From = prev, To = key, Kind = "route" });
                prev = key;
            }
        }

        return (edges, routers);
    }

    private static bool TryIp(string? text, out string canonical)
    {
        canonical = string.Empty;
        if (!System.Net.IPAddress.TryParse(text?.Trim(), out var ip)) return false;
        canonical = ip.ToString();
        return true;
    }

    private static string NodeKey(int hostId) => $"host:{hostId}";

    private static string? FirstText(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
}
