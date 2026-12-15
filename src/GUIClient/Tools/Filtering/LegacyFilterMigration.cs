using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace GUIClient.Tools.Filtering;

/// <summary>
/// Reads the filter text stored before the helper (M81, T529, S69) under <c>vulnerabilityFilter</c>, so nobody loses their
/// last filter. The server reads only Sieve: a Gridify-looking clause (<c>lifecycle=Active</c>, <c>host=12</c>) was dropped
/// silently. A text that is Sieve throughout opens as the server read it; otherwise each clause with a plain Gridify
/// equivalent is converted, and the rest becomes one inert raw chip — kept, never sent.
/// </summary>
public static partial class LegacyFilterMigration
{
    /// <summary>Gridify operator → Sieve (case-sensitive, ignoring case). Two-character tokens first.</summary>
    private static readonly (string Gridify, string Sieve, string SieveIgnoreCase)[] GridifyOperators =
    [
        ("!=", "!=", "!=*"),
        ("<=", "<=", "<="),
        (">=", ">=", ">="),
        ("=*", "@=", "@=*"),
        ("!*", "!@=", "!@=*"),
        ("!^", "!_=", "!_=*"),
        ("=", "==", "==*"),
        ("<", "<", "<"),
        (">", ">", ">"),
        ("^", "_=", "_=*")
    ];

    [GeneratedRegex(@"^\s*(?<name>[A-Za-z_][A-Za-z0-9_]*)")]
    private static partial Regex LeadingName();

    [GeneratedRegex(@"^(?:[A-Za-z_][A-Za-z0-9_]*|\([A-Za-z_][A-Za-z0-9_]*(?:\|[A-Za-z_][A-Za-z0-9_]*)+\))$")]
    private static partial Regex SieveName();

    public static IReadOnlyList<FilterTerm> Read(string? stored, FilterFieldCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (string.IsNullOrWhiteSpace(stored)) return [];

        var asSieve = SieveFilterSyntax.Parse(stored, catalog);
        if (!asSieve.HasInert) return asSieve.Terms;

        if (SplitUnescapedTopLevel(stored, ',') is not { } clauses) return [FilterTerm.Raw(stored.Trim(), isSieve: false)];

        var terms = new List<FilterTerm>();
        var leftovers = new List<string>();

        foreach (var clause in clauses.Select(c => c.Trim()).Where(c => c.Length > 0))
        {
            if (IsSieveClause(clause))
                terms.Add(SieveFilterSyntax.ParseClause(clause, catalog));
            else if (ConvertGridify(clause) is { } converted)
                terms.Add(SieveFilterSyntax.ParseClause(converted, catalog));
            else
                leftovers.Add(clause);
        }

        if (leftovers.Count > 0) terms.Add(FilterTerm.Raw(string.Join(",", leftovers), isSieve: false));
        return terms;
    }

    /// <summary>A clause with a Sieve operator after a plain name (or a parenthesised name list).</summary>
    private static bool IsSieveClause(string clause) =>
        SieveOperators.Find(clause) is { } found && SieveName().IsMatch(clause[..found.Index].Trim());

    /// <summary>
    /// The Sieve form of a Gridify clause — <c>name op value[/i]</c>, or a parenthesised OR of such clauses over one
    /// name and one operator, which Sieve writes as a value list. Null when there is no plain equivalent (ends-with,
    /// mixed names or operators, nested groups, an OR of negations).
    /// </summary>
    public static string? ConvertGridify(string clause)
    {
        var text = clause.Trim();

        if (text.Length >= 2 && text[0] == '(' && text[^1] == ')')
        {
            if (SplitUnescapedTopLevel(text[1..^1], '|') is not { } members) return null;

            var parsed = members.Select(m => ParseGridify(m.Trim())).ToList();
            if (parsed.Any(p => p is null)) return null;

            var first = parsed[0]!.Value;
            if (parsed.Any(p => !string.Equals(p!.Value.Name, first.Name, StringComparison.Ordinal)
                                || p.Value.Operator != first.Operator))
                return null;

            // A negated Sieve value list means "none of" (the server ANDs it); Gridify's OR of negations
            // (a!=x|a!=y) holds for every row. Not the same filter, so it is kept as it was written.
            if (parsed.Count > 1 && first.Operator.StartsWith('!')) return null;

            return first.Name + first.Operator + string.Join("|", parsed.Select(p => p!.Value.Value));
        }

        return ParseGridify(text) is { } single ? single.Name + single.Operator + single.Value : null;
    }

    /// <summary>One Gridify condition as Sieve parts, the value already Sieve-escaped.</summary>
    private static (string Name, string Operator, string Value)? ParseGridify(string condition)
    {
        if (LeadingName().Match(condition) is not { Success: true } name) return null;

        var rest = condition[name.Length..];
        foreach (var (gridify, sieve, sieveIgnoreCase) in GridifyOperators)
        {
            if (!rest.StartsWith(gridify, StringComparison.Ordinal)) continue;

            var value = rest[gridify.Length..];
            var ignoreCase = value.EndsWith("/i", StringComparison.Ordinal);
            if (ignoreCase) value = value[..^2];
            if (value.Length == 0 || HasUnescaped(value, '(') || HasUnescaped(value, ')')) return null;

            var raw = SieveFilterSyntax.Unescape(value);
            var sieveValue = raw == "null" ? "null" : SieveFilterSyntax.EscapeValue(raw);
            return (name.Groups["name"].Value, ignoreCase ? sieveIgnoreCase : sieve, sieveValue);
        }

        return null;
    }

    private static bool HasUnescaped(string text, char c)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\') { i++; continue; }
            if (text[i] == c) return true;
        }

        return false;
    }

    /// <summary>Gridify's grouping: separators outside parentheses, honouring the escape. Null when parentheses do not balance.</summary>
    private static IReadOnlyList<string>? SplitUnescapedTopLevel(string text, char separator)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        var depth = 0;

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\\' && i + 1 < text.Length)
            {
                current.Append(c).Append(text[i + 1]);
                i++;
                continue;
            }

            if (c == '(') depth++;
            else if (c == ')' && --depth < 0) return null;

            if (c == separator && depth == 0)
            {
                parts.Add(current.ToString());
                current.Clear();
                continue;
            }

            current.Append(c);
        }

        if (depth != 0) return null;
        parts.Add(current.ToString());
        return parts;
    }
}
