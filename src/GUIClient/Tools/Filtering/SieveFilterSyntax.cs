using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace GUIClient.Tools.Filtering;

/// <summary>What a filter text parsed into: every clause as a term, the ones that did not map kept raw.</summary>
public sealed class FilterParseResult(IReadOnlyList<FilterTerm> terms)
{
    public IReadOnlyList<FilterTerm> Terms { get; } = terms;

    /// <summary>Every clause mapped to a known field and operator: the text can be shown as chips (T527).</summary>
    public bool IsFullyStructured => Terms.All(t => !t.IsRaw);

    /// <summary>A clause the server would drop is present: sending the text would silently filter less than it says.</summary>
    public bool HasInert => Terms.Any(t => t.IsInert);

    public FilterTerm? FirstRaw => Terms.FirstOrDefault(t => t.IsRaw);
}

/// <summary>
/// The filter helper's serializer (M81, T525, S69): terms to the Sieve text the list endpoint's <c>filters</c>
/// parameter takes, and back. <c>,</c> is AND; <c>|</c> inside a value list is "any of"; <c>\</c> escapes. It writes
/// nothing but Sieve — Gridify-looking text (<c>lifecycle=Active</c>) has no Sieve operator, the server's translator
/// drops such a clause without a word, and the list would come back unfiltered — and it writes field names and values
/// invariantly, so a filter saved under pt-BR reads the same under en-US.
/// </summary>
public static class SieveFilterSyntax
{
    /// <summary>The terms as one Sieve filter; inert raw terms are left out, every other raw term is written verbatim.</summary>
    public static string ToSieve(IEnumerable<FilterTerm> terms) =>
        string.Join(",", terms.Where(t => !t.IsInert).Select(Clause));

    /// <summary>One term as a Sieve clause.</summary>
    public static string Clause(FilterTerm term)
    {
        ArgumentNullException.ThrowIfNull(term);
        if (term.IsRaw) return term.RawText!;

        return term.Field + SieveOperators.Token(term.Operator) + string.Join("|", term.Values.Select(EscapeValue));
    }

    /// <summary>
    /// A value as Sieve carries it: <c>null</c> for none; <c>\</c>, <c>,</c> and <c>|</c> backslash-escaped (the server
    /// splits on them before reading a value); a leading <c>*</c> or <c>=</c> escaped too, or it would fuse with the
    /// operator before it (<c>title==*x</c> reads as the case-insensitive <c>==*</c>).
    /// </summary>
    public static string EscapeValue(string? value)
    {
        if (value is null) return "null";

        var result = new StringBuilder(value.Length + 2);
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c is '\\' or ',' or '|' || (i == 0 && c is '*' or '=')) result.Append('\\');
            result.Append(c);
        }

        return result.ToString();
    }

    /// <summary>
    /// Parses a Sieve filter the way the server reads it: clauses split on unescaped commas, each at its first operator.
    /// A clause whose field is not in <paramref name="catalog"/>, whose operator that field does not take, or whose
    /// value is not one of that field's, becomes a raw term with its text intact; a clause with no Sieve operator at all
    /// becomes an inert raw term. Nothing is dropped but blank clauses, which the server ignores too.
    /// </summary>
    public static FilterParseResult Parse(string? text, FilterFieldCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (string.IsNullOrWhiteSpace(text)) return new FilterParseResult([]);

        var terms = SplitUnescaped(text, ',')
            .Where(clause => clause.Trim().Length > 0)
            .Select(clause => ParseClause(clause, catalog))
            .ToList();

        return new FilterParseResult(terms);
    }

    /// <summary>One clause; see <see cref="Parse"/>.</summary>
    public static FilterTerm ParseClause(string clause, FilterFieldCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(clause);
        ArgumentNullException.ThrowIfNull(catalog);

        if (SieveOperators.Find(clause) is not { } found) return FilterTerm.Raw(clause, isSieve: false);

        var name = clause[..found.Index].Trim();
        var value = clause[(found.Index + found.Token.Length)..];

        if (catalog.Find(name) is not { } field || !field.Operators.Contains(found.Operator))
            return FilterTerm.Raw(clause, isSieve: true);

        var values = new List<string?>();
        foreach (var piece in SplitUnescaped(value, '|'))
        {
            var candidate = piece == "null" ? null : Unescape(piece);
            if (!field.TryNormalize(candidate, found.Operator, out var canonical))
                return FilterTerm.Raw(clause, isSieve: true);

            values.Add(canonical);
        }

        return FilterTerm.Of(field.Name, found.Operator, values.ToArray());
    }

    /// <summary>Splits on a separator, honouring the backslash escape — the server's <c>SplitUnescaped</c>.</summary>
    public static IEnumerable<string> SplitUnescaped(string input, char separator)
    {
        var current = new StringBuilder();

        for (var i = 0; i < input.Length; i++)
        {
            if (input[i] == '\\' && i + 1 < input.Length)
            {
                current.Append(input[i]).Append(input[i + 1]);
                i++;
                continue;
            }

            if (input[i] == separator)
            {
                yield return current.ToString();
                current.Clear();
                continue;
            }

            current.Append(input[i]);
        }

        yield return current.ToString();
    }

    /// <summary>Drops the backslash escape — the server's <c>Unescape</c>.</summary>
    public static string Unescape(string value)
    {
        var result = new StringBuilder(value.Length);

        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\' && i + 1 < value.Length)
            {
                result.Append(value[i + 1]);
                i++;
                continue;
            }

            result.Append(value[i]);
        }

        return result.ToString();
    }
}
