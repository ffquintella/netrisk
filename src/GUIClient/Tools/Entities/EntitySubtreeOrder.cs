using System.Collections.Generic;
using System.Linq;

namespace GUIClient.Tools.Entities;

/// <summary>Delete order for a subtree: deepest level first, the root last, so each entity is its own audited DELETE.</summary>
public static class EntitySubtreeOrder
{
    /// <summary>One children lookup, linear in the subtree; a cycle in the stored map is walked once.</summary>
    public static IReadOnlyList<int> DeepestFirst(IEnumerable<(int Id, int? Parent)> entities, int rootId)
    {
        var children = entities
            .Where(e => e.Parent is not null)
            .ToLookup(e => e.Parent!.Value, e => e.Id);

        var seen = new HashSet<int> { rootId };
        var frontier = new List<int> { rootId };
        var depthOrder = new List<List<int>>();

        while (frontier.Count > 0)
        {
            depthOrder.Add(frontier);
            var next = new List<int>();
            foreach (var id in frontier)
                foreach (var child in children[id])
                    if (seen.Add(child)) next.Add(child);
            frontier = next;
        }

        var order = new List<int>();
        for (var depth = depthOrder.Count - 1; depth >= 0; depth--) order.AddRange(depthOrder[depth]);
        return order;
    }
}
