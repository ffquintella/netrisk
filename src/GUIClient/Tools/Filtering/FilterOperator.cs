using System;
using System.Collections.Generic;
using System.Linq;

namespace GUIClient.Tools.Filtering;

/// <summary>
/// A Sieve filter operator (M81, T525, S69). The list endpoint's <c>filters</c> parameter is Sieve — the server's
/// <c>SieveSyntaxTranslator</c> turns it into Gridify — so these are the only operators the filter helper writes.
/// </summary>
public enum FilterOperator
{
    Equals,
    NotEquals,
    EqualsIgnoreCase,
    NotEqualsIgnoreCase,
    Contains,
    ContainsIgnoreCase,
    NotContains,
    NotContainsIgnoreCase,
    StartsWith,
    StartsWithIgnoreCase,
    NotStartsWith,
    NotStartsWithIgnoreCase,
    GreaterOrEqual,
    LessOrEqual,
    GreaterThan,
    LessThan
}

/// <summary>The Sieve spelling of each <see cref="FilterOperator"/> and the rule that finds one in a clause.</summary>
public static class SieveOperators
{
    /// <summary>
    /// Every operator with its token, longest first where one token starts another (<c>@=*</c> before <c>@=</c>), in
    /// the order the server's translator tries them at one position.
    /// </summary>
    public static readonly IReadOnlyList<(string Token, FilterOperator Operator)> All =
    [
        ("!@=*", FilterOperator.NotContainsIgnoreCase),
        ("!_=*", FilterOperator.NotStartsWithIgnoreCase),
        ("!@=", FilterOperator.NotContains),
        ("!_=", FilterOperator.NotStartsWith),
        ("!=*", FilterOperator.NotEqualsIgnoreCase),
        ("@=*", FilterOperator.ContainsIgnoreCase),
        ("_=*", FilterOperator.StartsWithIgnoreCase),
        ("==*", FilterOperator.EqualsIgnoreCase),
        ("@=", FilterOperator.Contains),
        ("_=", FilterOperator.StartsWith),
        ("==", FilterOperator.Equals),
        ("!=", FilterOperator.NotEquals),
        (">=", FilterOperator.GreaterOrEqual),
        ("<=", FilterOperator.LessOrEqual),
        (">", FilterOperator.GreaterThan),
        ("<", FilterOperator.LessThan)
    ];

    public static string Token(FilterOperator op) => All.First(o => o.Operator == op).Token;

    /// <summary>
    /// The operator of a clause: the one that occurs first, and at that position the longest — the server's rule
    /// (<c>SieveSyntaxTranslator.Split</c>). A field name never holds an operator character, so the first occurrence is
    /// the real operator and a value carrying operator text (<c>title==a_=b</c>) stays a value. Null when the clause
    /// has none, or only at its very start (no name).
    /// </summary>
    public static (int Index, string Token, FilterOperator Operator)? Find(string clause)
    {
        ArgumentNullException.ThrowIfNull(clause);

        for (var at = 1; at < clause.Length; at++)
            foreach (var (token, op) in All)
                if (clause.AsSpan(at).StartsWith(token, StringComparison.Ordinal))
                    return (at, token, op);

        return null;
    }

    /// <summary>Whether two operators are the same comparison, one of them ignoring case.</summary>
    public static bool IsCaseInsensitive(FilterOperator op) => op is FilterOperator.EqualsIgnoreCase
        or FilterOperator.NotEqualsIgnoreCase or FilterOperator.ContainsIgnoreCase
        or FilterOperator.NotContainsIgnoreCase or FilterOperator.StartsWithIgnoreCase
        or FilterOperator.NotStartsWithIgnoreCase;
}
