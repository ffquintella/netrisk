using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace GUIClient.Tools.Entities;

/// <summary>One entity of the tree with its ordered children.</summary>
public sealed record EntityTreeBranch(EntityTreeItem Item, IReadOnlyList<EntityTreeBranch> Children);

/// <summary>
/// Builds the ordered entity forest from the flat list (S64 §3). Roots are the entities with no parent, as before
/// S64: an entity whose parent the user cannot read is not reachable from the tree. A repeated id or a cycle is cut
/// rather than followed.
/// </summary>
public static class EntityTreeBuilder
{
    public static IReadOnlyList<EntityTreeBranch> Build(IEnumerable<EntityTreeItem> items, EntityTypeOrder order,
        EntityTreeSortMode mode, CultureInfo? culture = null)
    {
        var all = items.ToList();
        var byParent = all.Where(i => i.ParentId is not null).ToLookup(i => i.ParentId!.Value);
        var placed = new HashSet<int>();

        IReadOnlyList<EntityTreeBranch> Level(IEnumerable<EntityTreeItem> siblings, string? parentType)
        {
            var level = new List<EntityTreeBranch>();
            foreach (var item in EntityTreeOrdering.OrderSiblings(siblings, parentType, order, mode, culture))
            {
                if (!placed.Add(item.Id)) continue;
                level.Add(new EntityTreeBranch(item, Level(byParent[item.Id], item.Type)));
            }

            return level;
        }

        return Level(all.Where(i => i.ParentId is null), null);
    }

    /// <summary>Every branch of the forest, parents before children, in display order.</summary>
    public static IEnumerable<EntityTreeBranch> Flatten(IEnumerable<EntityTreeBranch> forest)
    {
        foreach (var branch in forest)
        {
            yield return branch;
            foreach (var descendant in Flatten(branch.Children)) yield return descendant;
        }
    }
}
