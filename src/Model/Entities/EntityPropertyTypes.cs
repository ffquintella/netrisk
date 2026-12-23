using System.Globalization;

namespace Model.Entities;

/// <summary>
/// The value types an <see cref="EntityType"/> may declare in <c>EntitiesConfiguration.yaml</c>, and the rules the
/// server's validation and the desktop form share for the two that carry more than a parse: <c>Choice</c> (a fixed
/// list) and <c>Date</c>, plus <see cref="EntityType.OnlyWhen"/>. Kept here so both tiers read one rule.
/// <c>Definition(type)</c> references are matched by prefix and are not listed.
/// </summary>
public static class EntityPropertyTypes
{
    public const string String = "String";
    public const string Boolean = "Boolean";
    public const string Integer = "Integer";

    /// <summary>One value from <see cref="EntityType.Options"/>, compared ordinally.</summary>
    public const string Choice = "Choice";

    /// <summary>A calendar date with no time or zone, stored as <see cref="DateFormat"/>.</summary>
    public const string Date = "Date";

    public const string DateFormat = "yyyy-MM-dd";

    /// <summary>
    /// The one <see cref="EntityType.Format"/> of a <c>String</c> (T692): an absolute <c>http</c>/<c>https</c> URL. A format,
    /// not a type, so every reader of the type — the desktop form, its validation — keeps treating it as text.
    /// </summary>
    public const string UrlFormat = "Url";

    /// <summary>
    /// How far past today (UTC) a date that may not be in the future is still accepted: one day, so a user east of UTC
    /// entering their own today is not refused while the server's UTC date is still yesterday.
    /// </summary>
    public const int FutureToleranceDays = 1;

    public static bool TryParseDate(string? value, out DateOnly date) =>
        DateOnly.TryParseExact(value ?? "", DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    public static string FormatDate(DateOnly date) => date.ToString(DateFormat, CultureInfo.InvariantCulture);

    /// <summary>The latest date a property with <see cref="EntityType.AllowFuture"/> false accepts.</summary>
    public static DateOnly LatestAllowedDate(DateTime utcNow) =>
        DateOnly.FromDateTime(utcNow).AddDays(FutureToleranceDays);

    public static bool IsAllowedChoice(EntityType type, string? value) =>
        value is not null && type.Options is { } options
                          && options.Any(o => string.Equals(o.Value, value, StringComparison.Ordinal));

    /// <summary>
    /// The value a property counts as holding when an entity carries none: its default, when that is a value it may
    /// hold (an option of a <c>Choice</c>; any non-empty text otherwise), else null.
    /// </summary>
    public static string? DefaultOf(EntityType type)
    {
        if (string.IsNullOrEmpty(type.DefaultValue)) return null;
        if (type.Type == Choice) return IsAllowedChoice(type, type.DefaultValue) ? type.DefaultValue : null;
        return type.DefaultValue;
    }

    /// <summary>
    /// Whether <paramref name="dependent"/> applies to an entity of <paramref name="definition"/>: true when it has no
    /// <see cref="EntityType.OnlyWhen"/>; otherwise when the controlling property's value — what
    /// <paramref name="valueOf"/> returns, else the controlling property's default — equals the condition's value.
    /// A condition naming a property the definition does not declare is never met.
    /// </summary>
    public static bool IsConditionMet(EntityDefinition definition, EntityType dependent, Func<string, string?> valueOf)
    {
        if (dependent.OnlyWhen is not { } condition) return true;
        if (!definition.Properties.TryGetValue(condition.Property, out var controlling)) return false;

        var value = valueOf(condition.Property);
        if (string.IsNullOrEmpty(value)) value = DefaultOf(controlling);
        return string.Equals(value, condition.Value, StringComparison.Ordinal);
    }
}
