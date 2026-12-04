using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Model.Entities;

namespace GUIClient.Tools.Entities;

/// <summary>How the Entities screen orders siblings (S64 §3). Persisted by name, so the members keep their names.</summary>
public enum EntityTreeSortMode
{
    /// <summary>By type rank, then by name: siblings of one type sit together.</summary>
    TypeThenName = 0,

    /// <summary>By name only, as the screen did before S64.</summary>
    Name = 1
}

/// <summary>
/// The rank of an entity type among its siblings (S64 §3): its position in the parent definition's
/// <c>allowedChildren</c>; a type the parent does not list comes after those, in the order of
/// <see cref="EntitiesConfiguration.Definitions"/> (the YAML order); roots use the YAML order; an undefined type
/// goes last.
/// </summary>
public sealed class EntityTypeOrder
{
    private readonly Dictionary<string, int> _yamlOrder = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _allowedChildren = new(StringComparer.Ordinal);

    public EntityTypeOrder(EntitiesConfiguration configuration)
    {
        var index = 0;
        foreach (var (key, definition) in configuration.Definitions)
        {
            _yamlOrder[key] = index++;
            if (definition.AllowedChildren is { Count: > 0 } allowed) _allowedChildren[key] = allowed;
        }
    }

    /// <summary>The definition keys in YAML order.</summary>
    public IEnumerable<string> Types => _yamlOrder.OrderBy(t => t.Value).Select(t => t.Key);

    public int Rank(string? parentType, string type)
    {
        var global = _yamlOrder.TryGetValue(type, out var position) ? position : _yamlOrder.Count;
        if (parentType is null || !_allowedChildren.TryGetValue(parentType, out var allowed)) return global;

        var local = allowed.IndexOf(type);
        return local >= 0 ? local : allowed.Count + global;
    }
}

public static class EntityTreeOrdering
{
    /// <summary>Names compare in the user's culture, without case (S64 §3).</summary>
    public static StringComparer NameComparer(CultureInfo? culture = null) =>
        StringComparer.Create(culture ?? CultureInfo.CurrentCulture, ignoreCase: true);

    /// <summary>
    /// Orders one level of siblings: by type rank under <paramref name="parentType"/> then name, or by name only; the
    /// id breaks every remaining tie so the order is stable across reloads.
    /// </summary>
    public static IReadOnlyList<EntityTreeItem> OrderSiblings(IEnumerable<EntityTreeItem> siblings, string? parentType,
        EntityTypeOrder order, EntityTreeSortMode mode, CultureInfo? culture = null)
    {
        var names = NameComparer(culture);

        var sorted = mode == EntityTreeSortMode.TypeThenName
            ? siblings.OrderBy(s => order.Rank(parentType, s.Type))
                .ThenBy(s => s.Type, StringComparer.Ordinal)
                .ThenBy(s => s.Name, names)
            : siblings.OrderBy(s => s.Name, names);

        return sorted.ThenBy(s => s.Id).ToList();
    }
}
