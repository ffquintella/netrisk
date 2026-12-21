using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DAL.Enums;
using Material.Icons;
using Model.RiskIndex;

namespace GUIClient.Tools.RiskIndex;

/// <summary>
/// A level as the vendor sent it (S61 §5.1): the localized word and its glyph for the four levels every vendor of the
/// strip uses, or the vendor's own text with no glyph (a SecurityScorecard grade, a level this version does not know).
/// Never a band recomputed from the ICR's profile: the shape is the only cue, the colour stays neutral.
/// </summary>
public sealed record ReferenceLevel(string Text, MaterialIconKind? Glyph)
{
    public bool HasGlyph => Glyph is not null;
}

/// <summary>One part of an indicator (a Vision One CRI category): its name, its value when the vendor sent one, its level.</summary>
public sealed record ReferencePartRow(string Name, string? ValueText, ReferenceLevel? Level)
{
    public bool HasValue => ValueText is not null;

    public bool HasLevel => Level is not null;
}

/// <summary>The Vision One CRI card (S61 §6.3 <c>vendor.v1cri</c>): the vendor's value on its own scale, level, parts.</summary>
public sealed record VisionOneCriCard(string ValueText, string? ScaleText, ReferenceLevel? Level, bool IsStale, string? StaleText,
    string? ConnectionName, IReadOnlyList<ReferencePartRow> Parts)
{
    public bool HasLevel => Level is not null;
}

/// <summary>One day of a vendor series: null on a day no reading covers (a gap, never interpolated).</summary>
public sealed record ReferenceSeriesPoint(DateOnly Date, double? Value);

/// <summary>
/// The vendor's own series (S61 §5.2): drawn once it has two readings; before that, <see cref="StartedNote"/> says when it
/// started and that the vendor keeps no history (T461 found no history route, so the series is NetRisk's own record).
/// </summary>
public sealed record ReferenceSeries(IReadOnlyList<ReferenceSeriesPoint> Points, double? ScaleMax, string? StartedNote)
{
    public bool HasChart => StartedNote is null;
}

/// <summary>One row of the other reference indicators (<c>vendor.indicators</c>).</summary>
public sealed record ReferenceIndicatorRow(string Key, string Name, string? Source, string ValueText, ReferenceLevel? Level,
    string? ReadText, bool IsStale, string? StaleText, string? PartsText)
{
    public bool HasSource => Source is not null;

    public bool HasLevel => Level is not null;

    public bool HasReadText => ReadText is not null;

    public bool HasParts => PartsText is not null;
}

/// <summary>
/// The reference indicators beside the index (S61 §5.1, §6.3; T459): each vendor's reading on the vendor's own scale,
/// with the vendor's level, the reading's date and whether it is stale. Pure. Display only: a reference indicator never
/// enters the index, orders nothing and decides nothing (S39 §1.3).
/// </summary>
public static class ReferenceIndicatorFormatter
{
    public const string Dash = "—";

    public const string SeriesStartedFormat = "DashboardVendorSeriesStartedFMT";
    public const string NoHistory = "DashboardVendorNoHistoryMSG";
    public const string Stale = "DashboardVendorStaleMSG";
    public const string ReadFormat = "DashboardVendorReadFMT";
    public const string NoReading = "DashboardVendorNoReadingMSG";
    public const string IndicatorNamePrefix = "DashboardVendorIndicator_";
    public const string PartNamePrefix = "DashboardVendorPart_";

    /// <summary>The levels the vendors send, lowest first: the resource that names each and its place among four glyphs.</summary>
    private static readonly IReadOnlyList<(string Level, string Key)> Levels =
        [("low", "Low"), ("medium", "Medium"), ("high", "High"), ("critical", "Critical")];

    /// <summary>The Vision One CRI parts, in the vendor's order.</summary>
    private static readonly IReadOnlyList<string> CriParts =
    [
        RiskIndexReferenceIndicatorKeys.PartExposure, RiskIndexReferenceIndicatorKeys.PartAttack,
        RiskIndexReferenceIndicatorKeys.PartSecurityConfiguration
    ];

    /// <summary>The resource that names an indicator (<c>DashboardVendorIndicator_‹key›</c>).</summary>
    public static string IndicatorNameKey(string key) => IndicatorNamePrefix + key;

    /// <summary>The resource that names a Vision One CRI part (<c>DashboardVendorPart_‹part›</c>).</summary>
    public static string PartNameKey(string part) => PartNamePrefix + part;

    /// <summary>Every resource key this formatter reads, for the resource-file tests.</summary>
    public static IReadOnlyList<string> AllKeys { get; } =
        new[] { SeriesStartedFormat, NoHistory, Stale, ReadFormat, NoReading }
            .Concat(Levels.Select(l => l.Key))
            .Concat(RiskIndexReferenceIndicatorKeys.All.Select(IndicatorNameKey))
            .Concat(CriParts.Select(PartNameKey))
            .ToList();

    /// <summary>A vendor reading is shown under the fixed "not yet official" alert while the index is in shadow (P-1).</summary>
    public static bool IsUnofficial(RiskIndexPublicationState publication) => publication == RiskIndexPublicationState.Shadow;

    /// <summary>The vendor's level: one of the four known words with its glyph, else its own text; null when it sent none.</summary>
    public static ReferenceLevel? Level(string? level, TextLookup text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (string.IsNullOrWhiteSpace(level)) return null;
        var normalized = level.Trim();
        for (var position = 0; position < Levels.Count; position++)
            if (string.Equals(Levels[position].Level, normalized, StringComparison.OrdinalIgnoreCase))
                return new ReferenceLevel(RiskText.Get(text, Levels[position].Key), BandGlyph.ForBand(position, Levels.Count));
        return new ReferenceLevel(normalized, null);
    }

    /// <summary>
    /// A value on the vendor's scale: one decimal on a 0–100 scale, a whole percentage on a 0–1 one, a count when the
    /// scale has no top; a dash when there is no value.
    /// </summary>
    public static string Value(double? value, double? scaleMax, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        if (value is not { } v) return Dash;
        return scaleMax switch
        {
            null => Math.Round(v, MidpointRounding.AwayFromZero).ToString("N0", culture),
            1d => HeadlineFormatter.Percent(v, culture) + "%",
            _ => v.ToString("0.#", culture)
        };
    }

    /// <summary>"/100" after a value on a scale with a top above one; null for a percentage or a count.</summary>
    public static string? ScaleText(double? scaleMax, CultureInfo culture) =>
        scaleMax is { } max && max > 1 ? "/" + max.ToString("0.#", culture) : null;

    /// <summary>The Vision One CRI card of one connection's reading.</summary>
    public static VisionOneCriCard VisionOneCri(RiskIndexReferenceIndicatorDto indicator, TextLookup text, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(indicator);
        ArgumentNullException.ThrowIfNull(text);
        var parts = indicator.Parts
            .OrderBy(p => PositionOf(CriParts, p.Key))
            .Select(p => new ReferencePartRow(PartName(p.Key, text),
                p.Value is null ? null : Value(p.Value, indicator.ScaleMax, culture), Level(p.Level, text)))
            .ToList();
        return new VisionOneCriCard(Value(indicator.Value, indicator.ScaleMax, culture),
            indicator.Value is null ? null : ScaleText(indicator.ScaleMax, culture), Level(indicator.Level, text), indicator.IsStale,
            indicator.IsStale ? RiskText.Get(text, Stale) : null, indicator.ConnectionName, parts);
    }

    /// <summary>
    /// The series to draw: every day of the window, gaps as nulls, once at least two days carry a reading. Before that
    /// the note says when the series started — the first reading's day, else the reading's own — and that the vendor
    /// keeps no history; with no date at all, only the latter.
    /// </summary>
    public static ReferenceSeries Series(RiskIndexReferenceIndicatorHistoryDto? history, DateTime? readAtUtc, TextLookup text,
        CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(text);
        var points = history?.Points.OrderBy(p => p.Date)
            .Select(p => new ReferenceSeriesPoint(p.Date, p.IsGap ? null : p.Value))
            .ToList() ?? [];
        var readings = points.Where(p => p.Value is not null).ToList();
        if (readings.Count >= 2) return new ReferenceSeries(points, history!.ScaleMax, null);

        DateOnly? started = readings.Count > 0 ? readings[0].Date
            : readAtUtc is { } read ? DateOnly.FromDateTime(read) : null;
        var note = started is { } day
            ? RiskText.Format(text, SeriesStartedFormat, culture, day.ToString("d", culture))
            : RiskText.Get(text, NoHistory);
        return new ReferenceSeries(points, history?.ScaleMax, note);
    }

    /// <summary>
    /// The other reference indicators, in the strip's order (<see cref="RiskIndexReferenceIndicatorKeys.All"/>), each named
    /// by its source: the asset group's name, else the connection's. The Vision One CRI has a panel of its own.
    /// </summary>
    public static IReadOnlyList<ReferenceIndicatorRow> Rows(IEnumerable<RiskIndexReferenceIndicatorDto> indicators, TextLookup text,
        CultureInfo culture, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(indicators);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(zone);
        return indicators
            .Where(i => i.Key != RiskIndexReferenceIndicatorKeys.V1Cri)
            .OrderBy(i => PositionOf(RiskIndexReferenceIndicatorKeys.All, i.Key))
            .ThenBy(Source, StringComparer.CurrentCultureIgnoreCase)
            .Select(i => Row(i, text, culture, zone))
            .ToList();
    }

    private static ReferenceIndicatorRow Row(RiskIndexReferenceIndicatorDto indicator, TextLookup text, CultureInfo culture,
        TimeZoneInfo zone)
    {
        var value = Value(indicator.Value, indicator.ScaleMax, culture);
        if (indicator.Value is not null && ScaleText(indicator.ScaleMax, culture) is { } scale) value += " " + scale;

        string? read = indicator.Value is null
            ? RiskText.Get(text, NoReading)
            : indicator.ReadAtUtc is { } at
                ? RiskText.Format(text, ReadFormat, culture,
                    TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(at, DateTimeKind.Utc), zone).ToString("d", culture))
                : null;

        var parts = indicator.Parts
            .Where(p => p.Key != RiskIndexReferenceIndicatorKeys.PartName)
            .Select(p => Part(p, indicator.ScaleMax, text, culture))
            .ToList();

        return new ReferenceIndicatorRow(indicator.Key, text(IndicatorNameKey(indicator.Key)) ?? indicator.Key, Source(indicator), value, Level(indicator.Level, text), read, indicator.IsStale,
            indicator.IsStale ? RiskText.Get(text, Stale) : null, parts.Count == 0 ? null : string.Join(" · ", parts));
    }

    // A part of a strip row: a severity by its word, a vendor feature or factor by the vendor's own name.
    private static string Part(RiskIndexReferenceIndicatorPartDto part, double? scaleMax, TextLookup text, CultureInfo culture)
    {
        var name = Level(part.Key, text) is { HasGlyph: true } known ? known.Text : part.Key;
        var value = part.Value is null ? null : Value(part.Value, scaleMax, culture);
        var level = string.IsNullOrWhiteSpace(part.Level) ? null : Level(part.Level, text)!.Text;
        return string.Join(" ", new[] { name, value, level is null ? null : "(" + level + ")" }.Where(s => s is not null));
    }

    // The asset group's name for a group's reading (S61 §5.1: it is not a connection name), else the connection's.
    private static string? Source(RiskIndexReferenceIndicatorDto indicator) =>
        indicator.Parts.FirstOrDefault(p => p.Key == RiskIndexReferenceIndicatorKeys.PartName)?.Level is { Length: > 0 } group
            ? group
            : string.IsNullOrWhiteSpace(indicator.ConnectionName) ? null : indicator.ConnectionName;

    private static string PartName(string part, TextLookup text) =>
        text(PartNameKey(part)) ?? part;

    // Where a key stands in a fixed order; a key this version does not know goes last.
    private static int PositionOf(IReadOnlyList<string> order, string key)
    {
        for (var i = 0; i < order.Count; i++)
            if (string.Equals(order[i], key, StringComparison.Ordinal)) return i;
        return int.MaxValue;
    }
}
