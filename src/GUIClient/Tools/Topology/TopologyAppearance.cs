using System.Collections.Generic;
using System.Linq;
using GUIClient.Tools.Severity;
using Model.Topology;

namespace GUIClient.Tools.Topology;

/// <summary>One row of the map's legend: the style class a severity takes and the localisation key naming it.</summary>
public sealed record LegendEntry(int Severity, string StyleClass, string LabelKey);

/// <summary>
/// How the map colours things (S83, M112, T714). Colour is a style class, never a hex: the canvas resolves
/// <c>s0</c>..<c>s4</c> against the same <c>NrCriticality*</c> brushes the pills and row edges use, so the map and the
/// registers cannot disagree about what "critical" looks like. Hosts are coloured by the worst open finding on them;
/// a box by the worst one inside it. An inferred router has no findings of its own and is grey, not risk-coloured.
/// </summary>
public static class TopologyAppearance
{
    public const string RouterClass = "router";

    public static string HostClass(TopologyHostNode host) => SeverityScale.SeverityClass(host.Severity);

    public static string ContainerClass(TopologyContainer container) => SeverityScale.SeverityClass(container.WorstSeverity);

    /// <summary>The legend, in the order the filter bar shows severities, least to most severe.</summary>
    public static IReadOnlyList<LegendEntry> Legend { get; } = Enumerable.Range(SeverityScale.Min, SeverityScale.Max + 1)
        .Select(s => new LegendEntry(s, SeverityScale.SeverityClass(s), "TopologyLegendS" + s))
        .ToList();

    /// <summary>
    /// Whether a host passes the shell's severity filter. A host with no finding (s0) is shown only when the filter
    /// lets s0 through, which keeps "High and above" from burying the map in clean hosts.
    /// </summary>
    public static bool Visible(TopologyHostNode host, SeverityFilterState filter) => filter.Matches(host.Severity);
}
