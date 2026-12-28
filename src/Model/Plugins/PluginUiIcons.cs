using System;
using System.Collections.Generic;

namespace Model.Plugins;

/// <summary>
/// The icons a plugin's navigation item may use (S79 D4.3), as <c>MaterialIconKind</c> names. No icon the host itself uses
/// is here, so a plugin cannot dress up as a host module; <c>PluginIconAllowlistTest</c> checks that against the desktop's
/// own views, and that every name exists. Anything else is drawn as <see cref="Fallback"/>.
/// </summary>
public static class PluginUiIcons
{
    public const string Fallback = "Puzzle";

    public static readonly IReadOnlySet<string> Allowed = new HashSet<string>(StringComparer.Ordinal)
    {
        "ViewDashboard", "ViewDashboardVariant", "ViewList", "ViewGrid", "ChartPie", "ChartDonut", "ChartAreaspline",
        "ChartBubble", "ChartTimeline", "ChartScatterPlot", "Finance", "TrendingUp", "Radar", "Server", "ServerNetwork",
        "Sitemap", "GraphOutline", "MapMarker", "Map", "Factory", "TruckDelivery", "CubeOutline", "Layers", "Tag",
        "TagMultiple", "Flag", "Bookmark", "Target", "Crosshairs", "Telescope", "Binoculars", "Fingerprint", "Fire",
        "Lightbulb", "PackageVariant", "Cellphone", "Cloud", "School", "Handshake", "HeartPulse", "Pulse", "Memory"
    };

    public static string Resolve(string? requested) =>
        requested is not null && Allowed.Contains(requested) ? requested : Fallback;
}
