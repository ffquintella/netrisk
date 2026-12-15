using System;
using System.Collections.Generic;
using System.Linq;

namespace GUIClient.Tools.Filtering;

/// <summary>
/// One clause of a list filter (M81, T525, S69): a field, an operator and the values it is any of — or, when the
/// clause could not be mapped to a known field and operator, the clause's text kept verbatim as a <em>raw</em> term.
/// A raw term is never dropped (S69 §Decisions taken). It is sent as typed when it is Sieve; one with no Sieve operator
/// at all (<see cref="IsInert"/>) is kept on screen but never sent, because the server drops such a clause silently and
/// would answer with the unfiltered list.
/// </summary>
public sealed class FilterTerm : IEquatable<FilterTerm>
{
    private FilterTerm(string field, FilterOperator op, IReadOnlyList<string?> values, string? raw, bool rawIsSieve)
    {
        Field = field;
        Operator = op;
        Values = values;
        RawText = raw;
        RawIsSieve = rawIsSieve;
    }

    /// <summary>A mapped term. Values are wire values (invariant); a null value is Sieve's <c>null</c>.</summary>
    public static FilterTerm Of(string field, FilterOperator op, params string?[] values)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(field);
        if (values.Length == 0) throw new ArgumentException("A term needs at least one value.", nameof(values));
        return new FilterTerm(field, op, values.ToArray(), null, false);
    }

    /// <summary>A term kept verbatim: <paramref name="isSieve"/> when the clause has a Sieve operator, so it can be sent.</summary>
    public static FilterTerm Raw(string text, bool isSieve)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new FilterTerm(string.Empty, FilterOperator.Equals, [], text, isSieve);
    }

    /// <summary>The invariant field name; empty for a raw term.</summary>
    public string Field { get; }

    public FilterOperator Operator { get; }

    public IReadOnlyList<string?> Values { get; }

    /// <summary>The clause as written, for a raw term; null otherwise.</summary>
    public string? RawText { get; }

    private bool RawIsSieve { get; }

    public bool IsRaw => RawText is not null;

    /// <summary>A raw clause the server would drop: shown, never sent.</summary>
    public bool IsInert => IsRaw && !RawIsSieve;

    public bool Equals(FilterTerm? other) =>
        other is not null
        && string.Equals(RawText, other.RawText, StringComparison.Ordinal)
        && RawIsSieve == other.RawIsSieve
        && string.Equals(Field, other.Field, StringComparison.Ordinal)
        && (IsRaw || Operator == other.Operator)
        && Values.SequenceEqual(other.Values, StringComparer.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as FilterTerm);

    public override int GetHashCode() => HashCode.Combine(Field, IsRaw ? 0 : (int)Operator, RawText, Values.Count);

    public override string ToString() => IsRaw ? $"raw:{RawText}" : SieveFilterSyntax.Clause(this);
}
