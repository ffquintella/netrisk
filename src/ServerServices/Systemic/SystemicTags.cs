using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using SharedServices.DataPolicy;

namespace ServerServices.Systemic;

/// <summary>
/// T689 (S82 D6): the rules of an entity's tags wherever a <c>/Systemic/v1</c> request names them — the body field
/// <c>tags</c> (400 <c>invalid_field</c>) and the repeated <c>tag</c> filter (400 <c>invalid_parameter</c>, before any
/// lookup). A name is lower case, one line, 1 to 64 characters: a letter or digit, then letters, digits, '.', '_' or '-'.
/// Taken exactly as sent: never trimmed or case-folded, so what is read back is what was sent.
/// </summary>
public static class SystemicTags
{
    public const string Field = "tags";
    public const string QueryParameter = "tag";
    public const int MaxPerEntity = 10;
    public const int MaxInFilter = 5;
    public const int MaxLength = 64;

    /// <summary>The setting holding how many tags the systemic API may create in any 24 hours, across every caller.</summary>
    public const string MaxNewPerDaySetting = "systemic_api_max_new_tags_per_day";

    public const int DefaultMaxNewPerDay = 100;

    /// <summary>The highest value the setting is read as; a guard, not a recommendation.</summary>
    public const int MaxNewPerDayCeiling = 10_000;

    /// <summary>The window the cap counts over: the tags created in the last 24 hours, not since midnight.</summary>
    public static readonly TimeSpan NewTagWindow = TimeSpan.FromHours(24);

    // \z, not $: $ also matches before a final line break, which would let "prod\n" through.
    private static readonly Regex Pattern = new(@"^[a-z0-9][a-z0-9._-]{0,63}\z", RegexOptions.CultureInvariant);

    private const string NameRule =
        "1 to 64 lower-case letters, digits, '.', '_' or '-', starting with a letter or a digit";

    /// <summary>Whether <paramref name="name"/> is a tag name a caller may send.</summary>
    public static bool IsValid(string? name) => name is not null && Pattern.IsMatch(name);

    /// <summary>
    /// The tags a body names, distinct and in ordinal order, or null when it names none (the stored set is then left as it
    /// is). At most <see cref="MaxPerEntity"/>, counted as sent (T686's rule): duplicates are collapsed after the count.
    /// <c>[]</c> clears the set; JSON null is refused, so a clear is always explicit.
    /// </summary>
    public static IReadOnlyList<string>? FromBody(SystemicBody fields)
    {
        var names = fields.Strings(Field, MaxPerEntity,
            $"must be an array of at most {MaxPerEntity} tag names, each a string ([] clears them)");
        if (names is null) return null;
        if (names.FirstOrDefault(n => !IsValid(n)) is not null)
            throw SystemicRequestException.InvalidField(Field, $"must hold names of {NameRule}");
        if (names.Any(EntityPropertyPolicy.LooksLikeSecretValue))
            throw SystemicRequestException.InvalidField(Field, "holds a name that reads like a credential, which this API never stores");
        return Normalised(names);
    }

    /// <summary>
    /// The repeated <c>tag</c> values of a list filter, distinct and in ordinal order; empty when none is given. More than
    /// <see cref="MaxInFilter"/> values, counted as sent, or one outside the name rule is 400 <c>invalid_parameter</c>.
    /// </summary>
    public static IReadOnlyList<string> FromQuery(IReadOnlyList<string>? values)
    {
        if (values is null || values.Count == 0) return [];
        if (values.Count > MaxInFilter)
            throw SystemicRequestException.InvalidParameter(QueryParameter,
                $"may be given at most {MaxInFilter.ToString(CultureInfo.InvariantCulture)} times");
        if (values.Any(v => !IsValid(v)))
            throw SystemicRequestException.InvalidParameter(QueryParameter, $"must be {NameRule}");
        return Normalised(values);
    }

    /// <summary>
    /// How a stored tag is read: trimmed and in lower case. Every tag this API writes already is; a legacy row it reuses
    /// because the database's case-insensitive collation calls it equal (<c>PCI</c> for <c>pci</c>) reads as the name sent.
    /// </summary>
    public static string Canonical(string stored) => stored.Trim().ToLowerInvariant();

    /// <summary>Distinct, in ordinal order: the shape every list of tag names has in this API, so a tag hashes one way.</summary>
    public static List<string> Normalised(IEnumerable<string> names) =>
        names.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

    /// <summary>The cap as the setting holds it: a whole number from 0 to <see cref="MaxNewPerDayCeiling"/>, else the default.</summary>
    public static int MaxNewPerDay(string? value) =>
        int.TryParse(value?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var cap)
            ? Math.Clamp(cap, 0, MaxNewPerDayCeiling)
            : DefaultMaxNewPerDay;
}
