using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace GUIClient.Tools.Entities;

/// <summary>
/// The Entities screen's filter (S64 §4): definition keys (none = every type), a name fragment, and whether inactive
/// entities are shown (the default).
/// </summary>
public sealed record EntityTreeFilter
{
    public static EntityTreeFilter None { get; } = new();

    public IReadOnlySet<string> Types { get; init; } = new HashSet<string>(StringComparer.Ordinal);
    public string Text { get; init; } = "";
    public bool ShowInactive { get; init; } = true;

    public bool HasText => !string.IsNullOrWhiteSpace(Text);
    public bool HasTypes => Types.Count > 0;

    /// <summary>The name or type criterion is set: the tree auto-expands the path to each match.</summary>
    public bool IsNarrowing => HasText || HasTypes;

    /// <summary>Any criterion is set, the inactive toggle included.</summary>
    public bool IsActive => IsNarrowing || !ShowInactive;

    public bool Matches(EntityTreeItem item)
    {
        if (!ShowInactive && !item.IsActive) return false;
        if (HasTypes && !Types.Contains(item.Type)) return false;
        return !HasText || EntityTreeFiltering.Normalize(item.Name)
            .Contains(EntityTreeFiltering.Normalize(Text.Trim()), StringComparison.Ordinal);
    }
}

/// <summary>What a filter leaves of the forest.</summary>
public sealed class EntityTreeFilterResult
{
    public required IReadOnlySet<int> Visible { get; init; }
    public required IReadOnlySet<int> Matches { get; init; }

    /// <summary>Ancestors of a match, expanded while a narrowing filter is set (never saved as the user's expansion).</summary>
    public required IReadOnlySet<int> AutoExpand { get; init; }

    /// <summary>Every entity reachable in the tree, the M of "N of M entities".</summary>
    public required int Total { get; init; }

    public int MatchCount => Matches.Count;
    public bool IsVisible(int id) => Visible.Contains(id);
}

public static class EntityTreeFiltering
{
    /// <summary>
    /// A node is visible when it matches or any descendant matches, so the path to each match stays (S64 §4). With
    /// no criterion set every node is visible and nothing is auto-expanded.
    /// </summary>
    public static EntityTreeFilterResult Apply(IReadOnlyList<EntityTreeBranch> forest, EntityTreeFilter filter)
    {
        var visible = new HashSet<int>();
        var matches = new HashSet<int>();
        var autoExpand = new HashSet<int>();
        var total = 0;

        bool Visit(EntityTreeBranch branch)
        {
            total++;
            var descendantMatches = false;
            foreach (var child in branch.Children) descendantMatches |= Visit(child);

            var id = branch.Item.Id;
            var isMatch = !filter.IsActive || filter.Matches(branch.Item);
            if (isMatch) matches.Add(id);
            if (isMatch || descendantMatches) visible.Add(id);
            if (descendantMatches && filter.IsNarrowing) autoExpand.Add(id);
            return isMatch || descendantMatches;
        }

        foreach (var root in forest) Visit(root);

        return new EntityTreeFilterResult { Visible = visible, Matches = matches, AutoExpand = autoExpand, Total = total };
    }

    /// <summary>Lower case without combining marks, so "Gestão" and "GESTAO" compare equal.</summary>
    public static string Normalize(string text)
    {
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark))
            builder.Append(char.ToLowerInvariant(c));
        return builder.ToString().Normalize(NormalizationForm.FormC);
    }
}
