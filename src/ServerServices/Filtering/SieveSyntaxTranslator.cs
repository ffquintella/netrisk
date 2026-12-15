using System.Text;
using Gridify;

namespace ServerServices.Filtering;

/// <summary>
/// Rewrites a Sieve filter or sort expression into Gridify's syntax. Users type filters into the
/// findings screen and the client persists them per user, so the expressions outlive the library
/// that parsed them. See CHANGELOG.md, [NEXT].
/// </summary>
public static class SieveSyntaxTranslator
{
    /// <summary>
    /// Sieve operator to Gridify operator. Order matters: longest match wins, or <c>@=*</c> reads
    /// as <c>@=</c> followed by a stray <c>*</c>.
    /// </summary>
    private static readonly (string Sieve, string Gridify, bool CaseInsensitive)[] Operators =
    [
        ("!@=*", "!*", true),
        ("!_=*", "!^", true),
        ("!@=",  "!*", false),
        ("!_=",  "!^", false),
        ("!=*",  "!=", true),
        ("@=*",  "=*", true),
        ("_=*",  "^",  true),
        ("==*",  "=",  true),
        ("@=",   "=*", false),
        ("_=",   "^",  false),
        ("==",   "=",  false),
        ("!=",   "!=", false),
        (">=",   ">=", false),
        ("<=",   "<=", false),
        (">",    ">",  false),
        ("<",    "<",  false),
    ];

    /// <summary>
    /// Characters Gridify treats as syntax inside a value. The backslash is its escape, so a literal one must be doubled
    /// (Gridify 2.20 reads <c>a\b</c> as <c>ab</c>); the case-insensitivity marker <c>/i</c> is handled in
    /// <see cref="Escape"/>, because it is two characters and syntax wherever it appears in a value.
    /// </summary>
    private const string GridifyReserved = ",|()\\";

    /// <summary>
    /// The most Gridify conditions one filter may expand to, across all its clauses (so also the most one clause may).
    /// A value list and a name list multiply (<c>(a|b)==x|y</c> is four conditions), and Gridify and EF Core walk the
    /// resulting chain recursively: about a thousand conditions overflowed a 1 MB stack in EF Core's query-cache hashing,
    /// which kills the process rather than failing the request (M81 review, observed 2026-12-15). A hundred is the
    /// findings list's page size, so naming every host of a page by id still fits.
    /// </summary>
    public const int MaxConditions = 100;

    /// <summary>
    /// Translate a Sieve <c>filters</c> expression. Null for blank input, which Gridify reads as
    /// "no filter". A filter that would expand beyond <see cref="MaxConditions"/> is refused with a
    /// <see cref="GridifyQueryException"/>, which the list endpoints answer with 400.
    /// </summary>
    public static string? TranslateFilter(string? sieveFilter)
    {
        if (string.IsNullOrWhiteSpace(sieveFilter)) return null;

        var translated = new List<string>();
        var budget = MaxConditions;

        foreach (var clause in SplitUnescaped(sieveFilter, ','))
        {
            var condition = TranslateSingleFilter(clause, ref budget);
            if (!string.IsNullOrEmpty(condition)) translated.Add(condition);
        }

        return translated.Count == 0 ? null : string.Join(",", translated);
    }

    /// <summary>
    /// The first clause the translator would drop because it has no Sieve operator (<c>title=foo</c>, Gridify's spelling),
    /// or null when there is none. Blank clauses are not counted: dropping them loses nothing. A caller that stores a
    /// filter refuses one with such a clause, which would otherwise filter less than it says without a word.
    /// </summary>
    public static string? FirstClauseWithoutOperator(string? sieveFilter)
    {
        if (string.IsNullOrWhiteSpace(sieveFilter)) return null;

        return SplitUnescaped(sieveFilter, ',')
            .Select(clause => clause.Trim())
            .FirstOrDefault(clause => clause.Length > 0 && Split(clause).Op is null);
    }

    /// <summary>
    /// The filter without the clauses that name any of <paramref name="fieldNames"/> (compared case-insensitively, as
    /// the mapper compares them) — the facet rule of S69: a field's counts are taken under the filter minus that field's
    /// own terms. A clause names one field (Sieve's OR is inside the value, <c>impact==High|Low</c>), so dropping whole
    /// clauses removes exactly that field's terms. The others are kept verbatim, escapes included. Null when nothing is left.
    /// </summary>
    public static string? WithoutFields(string? sieveFilter, IReadOnlyCollection<string> fieldNames)
    {
        if (string.IsNullOrWhiteSpace(sieveFilter)) return null;

        var kept = SplitUnescaped(sieveFilter, ',')
            .Where(clause =>
            {
                var (name, op, _) = Split(clause);
                return op is null || !fieldNames.Contains(name, StringComparer.OrdinalIgnoreCase);
            })
            .ToList();

        var result = string.Join(",", kept);
        return string.IsNullOrWhiteSpace(result) ? null : result;
    }

    /// <summary>
    /// Translate a Sieve <c>sorts</c> expression. Sieve marks descending with a leading <c>-</c>;
    /// Gridify uses a trailing <c>desc</c>.
    /// </summary>
    public static string? TranslateSort(string? sieveSort)
    {
        if (string.IsNullOrWhiteSpace(sieveSort)) return null;

        var terms = sieveSort.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(term => term.Trim())
            .Where(term => term.Length > 0)
            .Select(term => term.StartsWith('-') ? $"{term[1..].Trim()} desc" : term)
            .Where(term => term != "desc" && term != " desc")
            .ToList();

        return terms.Count == 0 ? null : string.Join(",", terms);
    }

    private static string TranslateSingleFilter(string clause, ref int budget)
    {
        var (name, op, value) = Split(clause);
        if (op is null) return string.Empty;

        // Sieve's `field==a|b|c` means "field is any of a, b, c". Gridify has no value list, so it
        // becomes an OR of whole conditions, parenthesised to stay atomic against a sibling AND.
        // A repeated value adds nothing but a condition, so it is dropped.
        var values = SplitUnescaped(value, '|').Select(Unescape).Distinct(StringComparer.Ordinal).ToList();

        // Sieve's `(a|b)@=x` means "a or b contains x" (M81, S69: the findings search box). Every name meets every
        // value, in the same parenthesised OR; each name still goes through the mapper, so the whitelist holds. Names
        // are matched case-insensitively by the mapper, so a repeated one is dropped the same way.
        var names = NameList(name);

        // Counted before a single condition is built: the refused clause is never expanded.
        var count = (long)names.Count * values.Count;
        if (count > budget)
            throw new GridifyQueryException(
                $"The filter expands to more than {MaxConditions} conditions (each value of a list, for each name, is " +
                "one); narrow it.");
        budget -= (int)count;

        var suffix = op.Value.CaseInsensitive ? "/i" : string.Empty;
        var conditions = names
            .SelectMany(n => values.Select(v => $"{Escape(n)}{op.Value.Gridify}{Escape(v)}{suffix}"))
            .ToList();

        // A negated clause is the negation of its positive form: `impact!=4|3` is "impact is none of 4, 3", so its
        // conditions are ANDed. ORed, as they were before (M81 review), `impact!=4 | impact!=3` held for every row and
        // the list came back unfiltered under a chip that said otherwise. Parenthesised like the OR, for symmetry.
        var separator = op.Value.Gridify.StartsWith('!') ? "," : "|";
        return conditions.Count == 1 ? conditions[0] : $"({string.Join(separator, conditions)})";
    }

    /// <summary>
    /// The names of a clause: one, or Sieve's parenthesised alternatives <c>(a|b|c)</c>, each once (compared
    /// case-insensitively, as the mapper compares them). A list with an empty member is kept whole, so it reaches the
    /// mapper as an unknown name and is refused rather than half-applied.
    /// </summary>
    private static IReadOnlyList<string> NameList(string name)
    {
        if (name.Length < 2 || name[0] != '(' || name[^1] != ')') return [name];

        var members = name[1..^1].Split('|').Select(n => n.Trim()).ToList();
        return members.Count > 0 && members.All(n => n.Length > 0)
            ? members.Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            : [name];
    }

    /// <summary>
    /// Name, operator and value, splitting at the operator that occurs first in the clause; where several start at that
    /// position, the longest (the list's order). Names hold no operator characters, so the first occurrence is always
    /// the real operator, and a value carrying operator text (<c>title==a_=b</c>) stays a value. The previous rule —
    /// the first operator of the list found anywhere — cut that clause at <c>_=</c> (M81 regression).
    /// </summary>
    private static (string Name, (string Sieve, string Gridify, bool CaseInsensitive)? Op, string Value)
        Split(string clause)
    {
        for (var at = 1; at < clause.Length; at++)
        {
            foreach (var op in Operators)
            {
                if (!clause.AsSpan(at).StartsWith(op.Sieve, StringComparison.Ordinal)) continue;

                return (clause[..at].Trim(), op, clause[(at + op.Sieve.Length)..]);
            }
        }

        return (clause, null, string.Empty);
    }

    /// <summary>Split on a separator, honouring Sieve's backslash escape.</summary>
    private static IEnumerable<string> SplitUnescaped(string input, char separator)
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

    /// <summary>Drop Sieve's escaping so the raw value can be re-escaped for Gridify.</summary>
    private static string Unescape(string value)
    {
        var result = new StringBuilder();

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

    /// <summary>
    /// Escape what Gridify would otherwise read as syntax: <see cref="GridifyReserved"/>, and <c>/i</c> wherever it
    /// occurs — Gridify 2.20 lexes it as the case-insensitivity marker even mid-value (<c>title=x/iy</c> is a parse
    /// error, <c>title=abc/i</c> matches "ABC"), while <c>\/i</c> is the literal text. <c>/I</c> is not syntax.
    /// </summary>
    private static string Escape(string value)
    {
        var result = new StringBuilder(value.Length + 2);

        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (GridifyReserved.Contains(c) || (c == '/' && i + 1 < value.Length && value[i + 1] == 'i'))
                result.Append('\\');
            result.Append(c);
        }

        return result.ToString();
    }
}
