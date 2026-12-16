using System;
using System.Globalization;
using System.Text.Json;

namespace Model.Assessments;

/// <summary>
/// How a typed answer is read and written in <c>assessment_run_answers.answer_content_json</c> (M85, T534, S71 D3, D4):
/// always a JSON string holding the canonical, culture-free form. The server enforces it; the desktop uses the same
/// rules so the assessor is told at once instead of by a refused save.
/// </summary>
public static class AssessmentAnswerValue
{
    /// <summary>Longest free-text answer, in characters after trimming — the comment's bound (S44).</summary>
    public const int MaxTextLength = 4000;

    /// <summary>Most digits after the decimal point a number answer may carry: the scale of <c>decimal(18,6)</c>.</summary>
    public const int MaxNumberScale = 6;

    /// <summary>The largest magnitude a number answer or bound may have: what <c>decimal(18,6)</c> holds.</summary>
    public const decimal MaxNumberMagnitude = 999_999_999_999.999999m;

    /// <summary>The one date format stored: an ISO calendar date, no time and no time zone.</summary>
    public const string DateFormat = "yyyy-MM-dd";

    // No exponent, no thousands separator, no currency: "1.5" and "-2" only, a dot whatever the culture.
    private const NumberStyles NumberParseStyle =
        NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingWhite |
        NumberStyles.AllowTrailingWhite;

    /// <summary>A value as stored: a JSON string. Empty for no answer.</summary>
    public static string Encode(string? value) => JsonSerializer.Serialize(value ?? string.Empty);

    /// <summary>The trimmed text, or false when it is longer than <see cref="MaxTextLength"/>. Empty is no answer.</summary>
    public static bool TryNormalizeText(string? raw, out string text)
    {
        text = (raw ?? string.Empty).Trim();
        return text.Length <= MaxTextLength;
    }

    /// <summary>The date of a <c>yyyy-MM-dd</c> string, exactly that format and nothing around it.</summary>
    public static bool TryParseDate(string? raw, out DateOnly date) =>
        DateOnly.TryParseExact(raw?.Trim(), DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    public static string FormatDate(DateOnly date) => date.ToString(DateFormat, CultureInfo.InvariantCulture);

    /// <summary>
    /// The number a culture-free decimal string holds (a dot separator, an optional sign), within
    /// <see cref="MaxNumberMagnitude"/> and <see cref="MaxNumberScale"/>. "NaN" and "Infinity" are not numbers here.
    /// </summary>
    public static bool TryParseNumber(string? raw, out decimal value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        if (!decimal.TryParse(raw, NumberParseStyle, CultureInfo.InvariantCulture, out var parsed)) return false;
        if (!IsWithinNumberLimits(parsed)) return false;

        value = Normalize(parsed);
        return true;
    }

    /// <summary>Whether a number fits the column: magnitude and digits after the point.</summary>
    public static bool IsWithinNumberLimits(decimal value) =>
        Math.Abs(value) <= MaxNumberMagnitude && Normalize(value).Scale <= MaxNumberScale;

    /// <summary>The canonical text of a number: invariant, no trailing zeros, no exponent.</summary>
    public static string FormatNumber(decimal value) =>
        Normalize(value).ToString("0.######", CultureInfo.InvariantCulture);

    /// <summary>Whether a range is usable: each bound within the limits and the lower not above the upper.</summary>
    public static bool IsValidRange(decimal? min, decimal? max) =>
        (min is null || IsWithinNumberLimits(min.Value)) &&
        (max is null || IsWithinNumberLimits(max.Value)) &&
        (min is null || max is null || min.Value <= max.Value);

    public static bool IsInRange(decimal value, decimal? min, decimal? max) =>
        (min is null || value >= min.Value) && (max is null || value <= max.Value);

    /// <summary>The label an entity answer records, readable after the entity is gone (S71 D9).</summary>
    public static string EntityLabel(int entityId, string? name) =>
        string.IsNullOrWhiteSpace(name)
            ? "#" + entityId.ToString(CultureInfo.InvariantCulture)
            : name.Trim() + " (#" + entityId.ToString(CultureInfo.InvariantCulture) + ")";

    // Drops trailing zeros: 1.500 and 1.5 are one value with one spelling.
    private static decimal Normalize(decimal value) => value / 1.0000000000000000000000000000m;
}
