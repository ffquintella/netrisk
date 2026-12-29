using System;
using System.Collections.Generic;
using System.Linq;
using Model.Topology;

namespace GUIClient.Tools.Topology;

/// <summary>A rectangle on the map's canvas, in canvas units (before zoom).</summary>
public readonly record struct MapRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public (double X, double Y) Center => (X + Width / 2, Y + Height / 2);
    public bool Contains(double x, double y) => x >= X && x <= Right && y >= Y && y <= Bottom;
}

/// <summary>One box drawn on the map: a subnet, an automatic group, or the box of unplaced hosts.</summary>
public sealed record PlacedContainer(TopologyContainer Container, MapRect Rect, int Depth);

/// <summary>One host drawn on the map, a disc of <paramref name="Radius"/> centred on <paramref name="Center"/>.</summary>
public sealed record PlacedHost(TopologyHostNode Host, (double X, double Y) Center, double Radius);

/// <summary>A link between two placed things, as the straight line between their centres.</summary>
public sealed record PlacedEdge(TopologyEdge Edge, (double X, double Y) From, (double X, double Y) To);

/// <summary>A named location's group frame drawn around the boxes that sit in it.</summary>
public sealed record PlacedLocation(NetworkLocationDto Location, MapRect Rect);

/// <summary>Everything the canvas needs to draw one graph. Pure data: no Avalonia type.</summary>
public sealed record TopologyLayoutResult(
    IReadOnlyList<PlacedContainer> Containers,
    IReadOnlyList<PlacedHost> Hosts,
    IReadOnlyList<PlacedEdge> Edges,
    IReadOnlyList<PlacedLocation> Locations,
    double Width,
    double Height);

/// <summary>
/// Lays a <see cref="TopologyGraph"/> out on a canvas (S83, M112, T714). Deterministic: the same graph always gives the same
/// picture, whatever order its lists arrive in. Top-level boxes flow left to right and wrap; a box holds its hosts in a grid and
/// the boxes declared inside it below them; boxes of one location sit together under that location's frame. A host's radius
/// grows with the square root of its open findings, with a floor so a clean host stays visible.
/// </summary>
public static class TopologyLayout
{
    public const double HostCell = 28;
    public const double HeaderHeight = 26;
    public const double Pad = 8;
    public const double Gap = 14;
    public const double LocationHeader = 22;
    public const double MinRadius = 6;
    public const double MaxRadius = 13;
    public const double WrapWidth = 1100;
    public const int MaxColumns = 8;

    public static string HostKey(int hostId) => $"host:{hostId}";

    /// <summary>The radius of a host's disc: <see cref="MinRadius"/> for a clean host, growing with the square root of its open findings, capped.</summary>
    public static double RadiusFor(int openFindings) =>
        Math.Min(MaxRadius, MinRadius + 1.5 * Math.Sqrt(Math.Max(0, openFindings)));

    public static TopologyLayoutResult Layout(TopologyGraph graph)
    {
        ArgumentNullException.ThrowIfNull(graph);

        var byKey = graph.Containers.ToDictionary(c => c.Key, StringComparer.Ordinal);
        var children = graph.Containers.Where(c => c.ParentKey is not null && byKey.ContainsKey(c.ParentKey))
            .GroupBy(c => c.ParentKey!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.OrderBy(Order, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Key, StringComparer.Ordinal).ToList(),
                StringComparer.Ordinal);
        var hostsIn = graph.Hosts.GroupBy(h => h.ContainerKey, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.OrderBy(h => h.HostId).ToList(), StringComparer.Ordinal);
        var locationsById = graph.Locations.ToDictionary(l => l.Id);

        // Sizes first, from the leaves up, so a parent knows how much room its children need.
        var sizes = new Dictionary<string, (double W, double H)>(StringComparer.Ordinal);
        foreach (var c in graph.Containers)
            Measure(c, children, hostsIn, sizes, new HashSet<string>(StringComparer.Ordinal));

        var roots = graph.Containers.Where(c => c.ParentKey is null || !byKey.ContainsKey(c.ParentKey)).ToList();

        // Group roots by location (declared order of the location's name), the unlocated last.
        var groups = roots.GroupBy(c => c.LocationId is { } l && locationsById.ContainsKey(l) ? l : (int?)null)
            .OrderBy(g => g.Key is null ? 1 : 0)
            .ThenBy(g => g.Key is { } id ? locationsById[id].Name : string.Empty, StringComparer.OrdinalIgnoreCase)
            .ThenBy(g => g.Key ?? 0)
            .ToList();

        var placedContainers = new List<PlacedContainer>();
        var placedLocations = new List<PlacedLocation>();
        var origins = new Dictionary<string, MapRect>(StringComparer.Ordinal);

        double y = Gap, maxRight = 0;
        foreach (var group in groups)
        {
            var ordered = group.OrderBy(c => c.Automatic).ThenBy(Order, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Key, StringComparer.Ordinal).ToList();
            var framed = group.Key is not null;
            var top = y;
            var innerX = Gap + (framed ? Pad : 0);
            var x = innerX;
            var rowTop = y + (framed ? LocationHeader + Pad : 0);
            double rowHeight = 0, groupRight = innerX;

            foreach (var c in ordered)
            {
                var (w, h) = sizes[c.Key];
                if (x > innerX && x + w > WrapWidth)
                {
                    x = innerX;
                    rowTop += rowHeight + Gap;
                    rowHeight = 0;
                }

                Place(c, x, rowTop, 0, sizes, children, placedContainers, origins, new HashSet<string>(StringComparer.Ordinal));
                x += w + Gap;
                rowHeight = Math.Max(rowHeight, h);
                groupRight = Math.Max(groupRight, x - Gap);
            }

            var bottom = rowTop + rowHeight + (framed ? Pad : 0);
            if (framed)
                placedLocations.Add(new PlacedLocation(locationsById[group.Key!.Value],
                    new MapRect(Gap, top, groupRight - Gap + Pad, bottom - top)));

            maxRight = Math.Max(maxRight, groupRight + (framed ? Pad : 0));
            y = bottom + Gap;
        }

        var placedHosts = new List<PlacedHost>();
        var centres = new Dictionary<string, (double X, double Y)>(StringComparer.Ordinal);
        foreach (var pc in placedContainers)
        {
            centres[pc.Container.Key] = pc.Rect.Center;
            if (!hostsIn.TryGetValue(pc.Container.Key, out var hs)) continue;

            var columns = ColumnsFor(hs.Count);
            for (var i = 0; i < hs.Count; i++)
            {
                var cx = pc.Rect.X + Pad + HostCell / 2 + (i % columns) * HostCell;
                var cy = pc.Rect.Y + HeaderHeight + Pad + HostCell / 2 + (i / columns) * HostCell;
                var host = hs[i];
                placedHosts.Add(new PlacedHost(host, (cx, cy), RadiusFor(host.OpenFindings)));
                centres[HostKey(host.HostId)] = (cx, cy);
            }
        }

        var placedEdges = graph.Edges
            .Where(e => centres.ContainsKey(e.From) && centres.ContainsKey(e.To))
            .OrderBy(e => e.From, StringComparer.Ordinal).ThenBy(e => e.To, StringComparer.Ordinal).ThenBy(e => e.Kind, StringComparer.Ordinal)
            .Select(e => new PlacedEdge(e, centres[e.From], centres[e.To]))
            .ToList();

        return new TopologyLayoutResult(placedContainers, placedHosts, placedEdges, placedLocations,
            Math.Max(maxRight + Gap, 2 * Gap), Math.Max(y, 2 * Gap));
    }

    private static string Order(TopologyContainer c) => c.Name;

    private static int ColumnsFor(int hostCount) => Math.Clamp((int)Math.Ceiling(Math.Sqrt(Math.Max(1, hostCount))), 1, MaxColumns);

    private static (double W, double H) Measure(TopologyContainer c, Dictionary<string, List<TopologyContainer>> children,
        Dictionary<string, List<TopologyHostNode>> hostsIn, Dictionary<string, (double W, double H)> sizes, HashSet<string> path)
    {
        if (sizes.TryGetValue(c.Key, out var known)) return known;

        // A cycle in the parent links would loop forever; a box met again on its own path is measured as a leaf.
        if (!path.Add(c.Key)) return (2 * Pad + HostCell, HeaderHeight + 2 * Pad);

        var hostCount = hostsIn.TryGetValue(c.Key, out var hs) ? hs.Count : 0;
        var columns = ColumnsFor(hostCount);
        var rows = hostCount == 0 ? 0 : (int)Math.Ceiling(hostCount / (double)columns);
        var width = Math.Max(2 * Pad + columns * HostCell, 120);
        var height = HeaderHeight + 2 * Pad + rows * HostCell;

        if (children.TryGetValue(c.Key, out var kids))
        {
            // Nested boxes stack under the hosts, each as wide as its own content.
            foreach (var kid in kids)
            {
                var (kw, kh) = Measure(kid, children, hostsIn, sizes, path);
                width = Math.Max(width, kw + 2 * Pad);
                height += kh + Gap / 2;
            }
        }

        path.Remove(c.Key);
        return sizes[c.Key] = (width, height);
    }

    private static void Place(TopologyContainer c, double x, double y, int depth, Dictionary<string, (double W, double H)> sizes,
        Dictionary<string, List<TopologyContainer>> children, List<PlacedContainer> placed, Dictionary<string, MapRect> origins,
        HashSet<string> path)
    {
        if (!path.Add(c.Key)) return;

        var (w, h) = sizes[c.Key];
        var rect = new MapRect(x, y, w, h);
        placed.Add(new PlacedContainer(c, rect, depth));
        origins[c.Key] = rect;

        if (children.TryGetValue(c.Key, out var kids))
        {
            var hostRows = 0;
            // Hosts take the top of the box; children start under them.
            var own = sizes[c.Key];
            var kidsHeight = kids.Sum(k => sizes[k.Key].H + Gap / 2);
            var childTop = y + own.H - kidsHeight;
            foreach (var kid in kids)
            {
                Place(kid, x + Pad, childTop, depth + 1, sizes, children, placed, origins, path);
                childTop += sizes[kid.Key].H + Gap / 2;
            }
            _ = hostRows;
        }

        path.Remove(c.Key);
    }
}
