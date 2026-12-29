using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using Model.Topology;

namespace GUIClient.Tools.Topology;

/// <summary>
/// Nests the automatic groups the way addresses nest (S83, M112): an IPv4 /24 sits in its /16 and that in its /8, an IPv6 /64 in
/// its /48 and that in its /32, so the map reads "what is inside what". A level is drawn only where it gathers at least two
/// groups, so a lone /24 is not wrapped in two boxes that say nothing. Declared subnets keep the parents the user gave them.
/// Pure: the input graph is not changed.
/// </summary>
public static class TopologyHierarchy
{
    private static readonly int[] IPv4Levels = [8, 16];
    private static readonly int[] IPv6Levels = [32, 48];

    /// <summary>The key of the synthetic box that holds the groups of <paramref name="cidr"/>.</summary>
    public static string GroupKey(string cidr) => $"auto:{cidr}";

    public static TopologyGraph Group(TopologyGraph graph)
    {
        ArgumentNullException.ThrowIfNull(graph);

        var roots = graph.Containers
            .Where(c => c.Automatic && c.ParentKey is null && TryParse(c.Cidr, out _, out _))
            .ToList();
        if (roots.Count < 2) return graph;

        var added = new List<TopologyContainer>();
        foreach (var family in new[] { AddressFamily.InterNetwork, AddressFamily.InterNetworkV6 })
        {
            var members = roots.Where(c => { TryParse(c.Cidr, out var a, out _); return a!.AddressFamily == family; }).ToList();
            if (members.Count < 2) continue;

            var levels = family == AddressFamily.InterNetwork ? IPv4Levels : IPv6Levels;

            // From the finest level up: a level survives only if it joins two or more distinct boxes of the level below.
            var current = members.ToDictionary(c => c.Key, c => c, StringComparer.Ordinal);
            foreach (var prefix in levels.OrderByDescending(l => l))
            {
                var buckets = current.Values
                    .GroupBy(c => Mask(c.Cidr!, prefix), StringComparer.Ordinal)
                    .Where(g => g.Count() >= 2)
                    .ToList();
                foreach (var bucket in buckets)
                {
                    var cidr = bucket.Key;
                    var box = new TopologyContainer
                    {
                        Key = GroupKey(cidr), Name = cidr, Cidr = cidr, Kind = bucket.First().Kind, Automatic = true,
                        HostCount = bucket.Sum(c => c.HostCount), WorstSeverity = bucket.Max(c => c.WorstSeverity)
                    };
                    added.Add(box);
                    foreach (var c in bucket) current.Remove(c.Key);
                    current[box.Key] = box;
                }
            }
        }

        if (added.Count == 0) return graph;

        // The parent of every box is the most specific synthetic box whose network contains it.
        var allBoxes = roots.Concat(added).ToList();
        var parents = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var c in allBoxes)
        {
            var best = added.Where(a => a.Key != c.Key && Contains(a.Cidr!, c.Cidr!))
                .OrderByDescending(a => PrefixOf(a.Cidr!)).FirstOrDefault();
            if (best is not null) parents[c.Key] = best.Key;
        }

        TopologyContainer Reparent(TopologyContainer c) => parents.TryGetValue(c.Key, out var p) ? Clone(c, p) : c;

        return new TopologyGraph
        {
            Locations = graph.Locations,
            Hosts = graph.Hosts,
            Edges = graph.Edges,
            RoutesCollected = graph.RoutesCollected,
            Containers = graph.Containers.Select(Reparent).Concat(added.Select(Reparent)).ToList()
        };
    }

    private static TopologyContainer Clone(TopologyContainer c, string? parentKey) => new()
    {
        Key = c.Key, Name = c.Name, Cidr = c.Cidr, Kind = c.Kind, SegmentId = c.SegmentId, LocationId = c.LocationId,
        ParentKey = parentKey, Automatic = c.Automatic, HostCount = c.HostCount, WorstSeverity = c.WorstSeverity
    };

    private static bool TryParse(string? cidr, out IPAddress? address, out int prefix)
    {
        address = null;
        prefix = 0;
        var parts = cidr?.Split('/');
        return parts is { Length: 2 } && IPAddress.TryParse(parts[0], out address) && int.TryParse(parts[1], out prefix);
    }

    private static int PrefixOf(string cidr) => TryParse(cidr, out _, out var p) ? p : 0;

    private static string Mask(string cidr, int prefix)
    {
        TryParse(cidr, out var address, out _);
        var bytes = address!.GetAddressBytes();
        for (var i = 0; i < bytes.Length; i++)
        {
            var bits = Math.Clamp(prefix - i * 8, 0, 8);
            bytes[i] &= (byte)(0xFF << (8 - bits));
        }

        return $"{new IPAddress(bytes)}/{prefix}";
    }

    private static bool Contains(string outer, string inner)
    {
        if (!TryParse(outer, out var oa, out var op) || !TryParse(inner, out var ia, out var ip)) return false;
        return oa!.AddressFamily == ia!.AddressFamily && op < ip && Mask(inner, op) == Mask(outer, op);
    }
}
