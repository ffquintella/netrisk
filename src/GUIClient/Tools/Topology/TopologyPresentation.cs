using System;
using System.Collections.Generic;
using System.Linq;
using GUIClient.Tools.Severity;
using Model.Topology;

namespace GUIClient.Tools.Topology;

/// <summary>What a box holds, nested boxes included: the numbers the per-subnet panel shows.</summary>
public sealed record TopologyBoxSummary(int Hosts, int OpenFindings, int WorstSeverity);

/// <summary>What the map shows from a graph the server sent (S83, M112, T715, T718): the severity filter, collapsed boxes and the per-box summary.</summary>
public static class TopologyPresentation
{
    /// <summary>
    /// The graph the user sees: hosts below the severity filter are dropped (routers stay, they carry no risk), and so are the
    /// hosts and the nested boxes of a collapsed box. Edges whose end disappeared are dropped by the layout. The input is not changed.
    /// </summary>
    public static TopologyGraph Visible(TopologyGraph graph, SeverityFilterState filter, ISet<string> collapsed)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(collapsed);

        // Automatic groups nest by address first, so collapsing a /16 hides the /24s inside it.
        graph = TopologyHierarchy.Group(graph);
        var hidden = collapsed.Count == 0 ? collapsed : Descendants(graph, collapsed);
        return new TopologyGraph
        {
            Locations = graph.Locations,
            Containers = collapsed.Count == 0 ? graph.Containers : graph.Containers.Where(c => collapsed.Contains(c.Key) || !hidden.Contains(c.Key)).ToList(),
            Edges = graph.Edges,
            RoutesCollected = graph.RoutesCollected,
            Hosts = graph.Hosts.Where(h => TopologyAppearance.Visible(h, filter) && !hidden.Contains(h.ContainerKey)).ToList(),
        };
    }

    /// <summary>The collapsed boxes and every box inside them: a collapsed box hides what it contains.</summary>
    private static HashSet<string> Descendants(TopologyGraph graph, ISet<string> roots)
    {
        var all = new HashSet<string>(roots, StringComparer.Ordinal);
        bool grew;
        do
        {
            grew = false;
            foreach (var c in graph.Containers)
                if (c.ParentKey is not null && all.Contains(c.ParentKey) && all.Add(c.Key)) grew = true;
        } while (grew);

        return all;
    }

    /// <summary>Hosts, open findings and worst severity inside a box and the boxes nested in it. Routers are not hosts.</summary>
    public static TopologyBoxSummary Summarize(TopologyGraph graph, string containerKey)
    {
        var keys = Descendants(graph, new HashSet<string>(StringComparer.Ordinal) { containerKey });
        var hosts = graph.Hosts.Where(h => !h.InferredRouter && keys.Contains(h.ContainerKey)).ToList();
        return new TopologyBoxSummary(hosts.Count, hosts.Sum(h => h.OpenFindings), hosts.Select(h => h.Severity).DefaultIfEmpty(0).Max());
    }
}
