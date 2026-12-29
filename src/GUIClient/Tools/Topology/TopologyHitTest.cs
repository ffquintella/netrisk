using System;

namespace GUIClient.Tools.Topology;

/// <summary>What is under a point of the map, in canvas units. Pure, so the canvas's click rules are tested without a window.</summary>
public static class TopologyHitTest
{
    /// <summary>The nearest host disc (ring included) holding the point, else null.</summary>
    public static PlacedHost? HostAt(TopologyLayoutResult layout, double x, double y)
    {
        PlacedHost? best = null;
        var bestDistance = double.MaxValue;
        foreach (var h in layout.Hosts)
        {
            var d = Math.Sqrt(Math.Pow(h.Center.X - x, 2) + Math.Pow(h.Center.Y - y, 2));
            if (d <= h.Radius + 3 && d < bestDistance) { best = h; bestDistance = d; }
        }

        return best;
    }

    /// <summary>The box whose title strip holds the point, else null; the innermost box wins.</summary>
    public static PlacedContainer? TitleAt(TopologyLayoutResult layout, double x, double y)
    {
        PlacedContainer? best = null;
        foreach (var c in layout.Containers)
            if (x >= c.Rect.X && x <= c.Rect.Right && y >= c.Rect.Y && y <= c.Rect.Y + TopologyLayout.HeaderHeight
                && (best is null || c.Depth >= best.Depth))
                best = c;
        return best;
    }
}
