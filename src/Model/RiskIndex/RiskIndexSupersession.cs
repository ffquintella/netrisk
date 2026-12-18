using System;
using System.Collections.Generic;
using System.Linq;

namespace Model.RiskIndex;

/// <summary>
/// T624 (S39 §3.4 rule 9): which sources <c>fontes_substituidas</c> retires on one object. A source is superseded where a
/// replacement — direct, or further down its chain — reads the same object; a source on a cycle is never superseded.
/// </summary>
public static class RiskIndexSupersession
{
    /// <summary>The replacements of a source, nearest first, stopping before any source would repeat.</summary>
    public static IReadOnlyList<string> Successors(IReadOnlyDictionary<string, string> map, string source)
    {
        var chain = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal) { source };
        var current = source;
        while (map.TryGetValue(current, out var next) && seen.Add(next))
        {
            chain.Add(next);
            current = next;
        }

        return chain;
    }

    /// <summary>Whether following the replacements of a source leads back to it.</summary>
    public static bool OnCycle(IReadOnlyDictionary<string, string> map, string source) =>
        map.TryGetValue(source, out var next) && next != source && Successors(map, next).Contains(source);

    /// <summary>The sources superseded on an object whose readings come from <paramref name="present"/> (enabled sources only).</summary>
    public static IReadOnlySet<string> On(IReadOnlyDictionary<string, string> map, IReadOnlySet<string> present) =>
        map.Count == 0
            ? new HashSet<string>(StringComparer.Ordinal)
            : map.Keys.Where(s => present.Contains(s) && !OnCycle(map, s) && Successors(map, s).Any(present.Contains))
                .ToHashSet(StringComparer.Ordinal);
}
