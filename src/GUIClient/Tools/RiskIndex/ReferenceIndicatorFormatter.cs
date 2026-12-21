using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using Material.Icons;
using Model.Exceptions;
using Model.RiskIndex;
using static Model.RiskIndex.RiskIndexReferenceIndicatorKeys;

namespace GUIClient.Tools.RiskIndex;

/// <summary>
/// One reference indicator as a reader sees it (S40 §5.2.4, S61 §5.1, §5.3): who measured it and what (<see cref="Title"/>),
/// the vendor's value on the vendor's own scale, the level the vendor sent — translated when it is a word the client knows,
/// never recomputed from the index's bands — and the date of the reading. <see cref="PartsText"/> is the line under the value
/// (the Vision One CRI's categories, the attack intensity's severities); the parts of a long list go to <see cref="Hint"/>.
/// </summary>
public sealed record ReferenceIndicatorItem(string Key, string Title, string ValueText, string? LevelText, string? PartsText,
    string ReadAtText, bool HasReading, bool IsStale, string Hint)
{
    public bool HasLevel => !string.IsNullOrEmpty(LevelText);
    public bool HasParts => !string.IsNullOrEmpty(PartsText);
}

/// <summary>What the strip shows (S61 §6.6 applied to the overview's strip). "Not official" qualifies content: it is a flag.</summary>
public enum ReferenceStripState
{
    /// <summary>Nothing read yet, or the page was cleared: the strip is not on screen.</summary>
    Hidden = 0,

    /// <summary>A read is running: the title and the busy ring, no reading of an earlier node or day.</summary>
    Loading = 1,

    /// <summary>The indicators, each with its source and the date of its reading.</summary>
    Ready = 2,

    /// <summary>No indicator at this node (no connection placed here, or one outside the scope), or an older server.</summary>
    Empty = 3,

    /// <summary>A 403 for permission or scope: the reason, never a value.</summary>
    NoAccess = 4,

    /// <summary>A network failure or a 5xx: a short message and "try again"; the last good reading is not kept.</summary>
    Error = 5,

    /// <summary>"Meu escopo": indicators are read per node, so the strip asks to open an entity.</summary>
    MyScope = 6
}

/// <summary>What a failed read of <c>GET /RiskIndex/Indicators</c> means for the strip (S61 §6.6, §8.3).</summary>
public enum ReferenceStripFailure
{
    /// <summary>A 403 (permission, scope) or <c>node_not_found</c>.</summary>
    NoAccess = 1,

    /// <summary>A 404 naming no code: the server predates the route, so the strip is empty with that reason (§8.3).</summary>
    Unsupported = 2,

    /// <summary>Anything else: no answer, a 5xx, a timeout, an unreadable body.</summary>
    Error = 3
}

/// <summary>
/// The strip's whole state, immutable so its rules are tested without a window. <see cref="IsUnofficial"/> is the fixed
/// "not yet official" alert of S61 §5.1 (P-1): shown over the values while the index is in its shadow pilot, never
/// dismissable, and gone by itself once the index is published.
/// </summary>
public sealed record ReferenceStripView(ReferenceStripState State, IReadOnlyList<ReferenceIndicatorItem> Items,
    bool IsUnofficial = false, string? Message = null)
{
    public static ReferenceStripView Hidden { get; } = new(ReferenceStripState.Hidden, []);

    public static ReferenceStripView Loading { get; } = new(ReferenceStripState.Loading, []);

    public bool IsVisible => State != ReferenceStripState.Hidden;
    public bool IsLoading => State == ReferenceStripState.Loading;
    public bool ShowsItems => State == ReferenceStripState.Ready && Items.Count > 0;
    public bool ShowsUnofficialAlert => ShowsItems && IsUnofficial;
    public bool HasMessage => !string.IsNullOrEmpty(Message) && State != ReferenceStripState.Error;
    public bool HasError => State == ReferenceStripState.Error;
}

// ----------------------------------------------------------------------------------------------------------------------
// The main dashboard's vendor panels (S61 §5.1, §5.2, §6.3; T459): vendor.v1cri and vendor.indicators.
// ----------------------------------------------------------------------------------------------------------------------

/// <summary>
/// A level as the vendor sent it (S61 §5.1): the localized word and its glyph for the four levels the client knows
/// (<see cref="ReferenceIndicatorFormatter.KnownLevels"/>), or the vendor's own text with no glyph (a SecurityScorecard
/// grade, a level this version does not know). Never a band recomputed from the ICR's profile: the shape is the only cue,
/// the colour stays neutral.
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
/// The reference-indicator strip of the Cyber Risk Overview (S40 §5.2.4, S61 §5.3; T448): vendor readings beside the index,
/// never part of it — no band pill, no subtraction, no ratio, no shared axis. Pure, so <c>GUIClient.Tests</c> checks it
/// against the real <c>.resx</c> text. Neutral on purpose (no view-model type): the main dashboard's vendor panels may
/// format a reading with <see cref="Item"/> as well.
/// </summary>
public static class ReferenceIndicatorFormatter
{
    private const string Dash = "—";
    private const string Separator = " · ";

    /// <summary>The resource that names an indicator: <c>RiskReferenceName_‹key›</c>.</summary>
    public const string IndicatorNamePrefix = "RiskReferenceName_";

    /// <summary>The resource that names a Vision One CRI part: <c>RiskReferencePart_‹part›</c>.</summary>
    public const string PartNamePrefix = "RiskReferencePart_";

    /// <summary>"Read on {0}": the day of a reading.</summary>
    public const string ReadFormat = "RiskReferenceReadAtFMT";

    /// <summary>A configured source with no reading yet (also the empty reason of a <c>vendor.v1cri</c> without one).</summary>
    public const string NoReading = "RiskReferenceNoReading";

    /// <summary>The short mark beside a stale reading.</summary>
    public const string Stale = "RiskReferenceStale";

    /// <summary>The vendor series' note before it has two readings: the day it started, and that the vendor keeps no history.</summary>
    public const string SeriesStartedFormat = "DashboardVendorSeriesStartedFMT";

    /// <summary>The same note when not even a first reading has a date.</summary>
    public const string NoHistory = "DashboardVendorNoHistoryMSG";

    /// <summary>The Vision One CRI parts, in the vendor's order.</summary>
    private static readonly IReadOnlyList<string> CriParts = [PartExposure, PartAttack, PartSecurityConfiguration];

    /// <summary>The vendor of each indicator: product names, never translated.</summary>
    public static string Source(string key) => key switch
    {
        V1Cri or V1AssetGroup or V1SecurityConfig or V1AttackIntensity => "Vision One",
        TenableCes => "Tenable",
        SscRating => "SecurityScorecard",
        _ => ""
    };

    /// <summary>The levels the client translates (<c>RiskReference_Level_‹word›</c>); any other spelling reads as the vendor sent it.</summary>
    public static readonly IReadOnlyList<string> KnownLevels = ["low", "medium", "high", "critical"];

    /// <summary>The Workbench severities the client translates (<c>RiskReference_Severity_‹word›</c>).</summary>
    public static readonly IReadOnlyList<string> KnownSeverities = ["critical", "high", "medium", "low", "info", "unknown"];

    // ------------------------------------------------------------------------------------------------------------------
    // States
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>The strip for an answer: the indicators in the server's order, or the empty state that says what is missing.</summary>
    public static ReferenceStripView FromResponse(RiskIndexReferenceIndicatorsDto response, TextLookup text, CultureInfo culture,
        TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(response);
        var unofficial = IsUnofficial(response.Publication);
        if (response.Indicators.Count == 0)
            return new ReferenceStripView(ReferenceStripState.Empty, [], unofficial, RiskText.Get(text, "RiskReferenceEmptyMSG"));

        return new ReferenceStripView(ReferenceStripState.Ready,
            response.Indicators.Select(i => Item(i, text, culture, zone)).ToList(), unofficial);
    }

    /// <summary>"Meu escopo" (§5.1): the server places readings at a node, so the strip asks to open an entity.</summary>
    public static ReferenceStripView MyScope(TextLookup text) =>
        new(ReferenceStripState.MyScope, [], false, RiskText.Get(text, "RiskReferenceMyScopeMSG"));

    /// <summary>
    /// The strip for a failed read. A refusal's code reads as its <c>RiskApi_‹code›MSG</c> when one exists; otherwise the
    /// strip's own sentence — the exception text is logged by the caller, never shown (NRM §5.3.5). Nothing of an earlier
    /// reading survives.
    /// </summary>
    public static ReferenceStripView FromFailure(Exception failure, TextLookup text)
    {
        var code = Refusal(failure)?.ErrorCode;
        return Classify(failure) switch
        {
            ReferenceStripFailure.NoAccess => new ReferenceStripView(ReferenceStripState.NoAccess, [], false,
                Translated(code, text) ?? RiskText.Get(text, "RiskReferenceNoAccessMSG")),
            ReferenceStripFailure.Unsupported => new ReferenceStripView(ReferenceStripState.Empty, [], false,
                RiskText.Get(text, "RiskReferenceUnsupportedMSG")),
            _ => new ReferenceStripView(ReferenceStripState.Error, [], false,
                Translated(code, text) ?? RiskText.Get(text, "RiskReferenceLoadErrorMSG"))
        };
    }

    /// <summary>
    /// The kind of <paramref name="failure"/>, read along the whole exception chain (the REST layer wraps the transport's
    /// exception); the first status found decides.
    /// </summary>
    public static ReferenceStripFailure Classify(Exception failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        for (var current = failure; current is not null; current = current.InnerException)
        {
            switch (current)
            {
                case PermissionInvalidException:
                    return ReferenceStripFailure.NoAccess;
                case InvalidHttpRequestException { ErrorCode: RiskApiCodes.NodeNotFound }:
                    return ReferenceStripFailure.NoAccess;
                case DataNotFoundException:
                    return ReferenceStripFailure.Unsupported;
                case InvalidHttpRequestException { StatusCode: HttpStatusCode.Forbidden }:
                    return ReferenceStripFailure.NoAccess;
                case InvalidHttpRequestException { StatusCode: HttpStatusCode.NotFound, ErrorCode: null }:
                    return ReferenceStripFailure.Unsupported;
                case InvalidHttpRequestException { StatusCode: not null }:
                    return ReferenceStripFailure.Error;
            }
        }

        return ReferenceStripFailure.Error;
    }

    private static InvalidHttpRequestException? Refusal(Exception failure)
    {
        for (var current = failure; current is not null; current = current.InnerException)
            if (current is InvalidHttpRequestException refusal) return refusal;
        return null;
    }

    private static string? Translated(string? code, TextLookup text) =>
        string.IsNullOrWhiteSpace(code) ? null : text(RiskApiErrorText.ResourceKey(code)) is { Length: > 0 } t ? t : null;

    // ------------------------------------------------------------------------------------------------------------------
    // One indicator
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>One indicator, as the strip writes it. A key this client does not know still shows, named by its key.</summary>
    public static ReferenceIndicatorItem Item(RiskIndexReferenceIndicatorDto indicator, TextLookup text, CultureInfo culture,
        TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(indicator);
        var hasReading = indicator.Value is not null;
        var readAt = indicator.ReadAtUtc is { } read
            ? RiskText.Format(text, ReadFormat, culture, LocalDate(read, zone).ToString("d", culture))
            : RiskText.Get(text, NoReading);

        return new ReferenceIndicatorItem(indicator.Key, Title(indicator, text, culture), Value(indicator, text, culture),
            Level(indicator, text, culture), InlineParts(indicator, text, culture), readAt, hasReading, indicator.IsStale,
            Hint(indicator, text, culture));
    }

    /// <summary>"Vision One · Cyber Risk Index (CRI)", "Vision One · Subíndice do grupo de ativos Servidores".</summary>
    public static string Title(RiskIndexReferenceIndicatorDto indicator, TextLookup text, CultureInfo culture)
    {
        var name = indicator.Key == V1AssetGroup && GroupName(indicator) is { } group
            ? RiskText.Format(text, "RiskReferenceAssetGroupFMT", culture, group)
            : text(IndicatorNameKey(indicator.Key)) ?? indicator.Key;
        var source = Source(indicator.Key);
        return source.Length == 0 ? name : source + Separator + name;
    }

    /// <summary>The value on the vendor's own scale; "—" for a configured source with no reading yet.</summary>
    public static string Value(RiskIndexReferenceIndicatorDto indicator, TextLookup text, CultureInfo culture)
    {
        if (indicator.Value is not { } value) return Dash;
        return indicator.Key switch
        {
            // One decimal since the CRI's version 3 (S61 §2.1); the asset-group subindex is on the same scale.
            V1Cri or V1AssetGroup => value.ToString("0.0", culture) + Scale(indicator.ScaleMax, culture),
            // Mean adoption, 0–1.
            V1SecurityConfig => HeadlineFormatter.Percent(value, culture) + "%",
            // A count of distinct alerts has no top.
            V1AttackIntensity => RiskText.Format(text, "RiskReferenceAlertsFMT", culture, value.ToString("N0", culture)),
            _ => value.ToString("0.#", culture) + Scale(indicator.ScaleMax, culture)
        };
    }

    /// <summary>
    /// The level the vendor sent: "Médio" for a word the client knows, the vendor's own spelling otherwise, and the
    /// SecurityScorecard grade as "Nota C". Never derived from the value.
    /// </summary>
    public static string? Level(RiskIndexReferenceIndicatorDto indicator, TextLookup text, CultureInfo culture)
    {
        if (string.IsNullOrWhiteSpace(indicator.Level)) return null;
        return indicator.Key == SscRating
            ? RiskText.Format(text, "RiskReferenceGradeFMT", culture, indicator.Level.Trim())
            : LevelWord(indicator.Level, text);
    }

    /// <summary>A vendor level word in the interface's language when known (case-insensitive), as sent otherwise.</summary>
    public static string LevelWord(string level, TextLookup text)
    {
        var trimmed = level.Trim();
        var known = KnownLevels.FirstOrDefault(k => string.Equals(k, trimmed, StringComparison.OrdinalIgnoreCase));
        return known is not null && text("RiskReference_Level_" + known) is { Length: > 0 } word ? word : trimmed;
    }

    /// <summary>
    /// The line under the value: the CRI's Exposure, Attack and Security Configuration levels, and the attack intensity by
    /// severity. Null for the indicators whose parts are a long list (they go to the hint) and when the vendor sent none.
    /// </summary>
    public static string? InlineParts(RiskIndexReferenceIndicatorDto indicator, TextLookup text, CultureInfo culture)
    {
        if (indicator.Parts.Count == 0) return null;
        return indicator.Key switch
        {
            V1Cri => string.Join(Separator, indicator.Parts.Select(p => CriPart(p, text, culture))),
            V1AttackIntensity => string.Join(Separator, indicator.Parts.Select(p =>
                Severity(p.Key, text) + " " + (p.Value is { } v ? v.ToString("N0", culture) : Dash))),
            _ => null
        };
    }

    /// <summary>
    /// The tooltip: the connection the reading came from, why it is stale when it is, and the parts too long for the strip —
    /// a SecurityScorecard factor list, the Vision One adoption per feature.
    /// </summary>
    public static string Hint(RiskIndexReferenceIndicatorDto indicator, TextLookup text, CultureInfo culture)
    {
        var lines = new List<string> { RiskText.Get(text, "RiskReferenceOutsideHint") };
        if (!string.IsNullOrWhiteSpace(indicator.ConnectionName))
            lines.Add(RiskText.Format(text, "RiskReferenceConnectionFMT", culture, indicator.ConnectionName.Trim()));
        if (indicator.IsStale) lines.Add(RiskText.Get(text, "RiskReferenceStaleHint"));

        lines.AddRange(indicator.Key switch
        {
            // On the strip already: the CRI's categories and the severities under the value, the group's name in the title.
            V1Cri or V1AttackIntensity or V1AssetGroup => Enumerable.Empty<string>(),
            V1SecurityConfig => indicator.Parts.Select(p =>
                p.Key + ": " + (p.Value is { } v ? HeadlineFormatter.Percent(v, culture) + "%" : Dash)),
            // A SecurityScorecard factor with its grade; any part of a key this client does not know yet.
            _ => indicator.Parts.Select(p =>
                p.Key + ": " + Number(p.Value, culture) + (string.IsNullOrWhiteSpace(p.Level) ? "" : " (" + p.Level.Trim() + ")"))
        });

        return string.Join(Environment.NewLine, lines);
    }

    private static string CriPart(RiskIndexReferenceIndicatorPartDto part, TextLookup text, CultureInfo culture)
    {
        var label = CriPartName(part.Key, text);
        var level = string.IsNullOrWhiteSpace(part.Level) ? null : LevelWord(part.Level, text);
        var value = part.Value is { } v ? v.ToString("0.0", culture) : null;
        var reading = (level, value) switch
        {
            ({ } l, { } n) => l + " (" + n + ")",
            ({ } l, null) => l,
            (null, { } n) => n,
            _ => Dash
        };
        return label + ": " + reading;
    }

    private static string Severity(string key, TextLookup text)
    {
        var known = KnownSeverities.FirstOrDefault(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
        return known is not null && text("RiskReference_Severity_" + known) is { Length: > 0 } word ? word : key;
    }

    private static string? GroupName(RiskIndexReferenceIndicatorDto indicator) =>
        indicator.Parts.FirstOrDefault(p => p.Key == PartName)?.Level is { Length: > 0 } name ? name.Trim() : null;

    private static string Scale(double? max, CultureInfo culture) => max is { } top and > 0 ? " /" + top.ToString("0.#", culture) : "";

    private static string Number(double? value, CultureInfo culture) => value is { } v ? v.ToString("0.#", culture) : Dash;

    /// <summary>The reading's day where the user is. A time without a zone is the server's UTC.</summary>
    public static DateOnly LocalDate(DateTime readAtUtc, TimeZoneInfo zone)
    {
        var utc = readAtUtc.Kind == DateTimeKind.Utc ? readAtUtc : DateTime.SpecifyKind(readAtUtc, DateTimeKind.Utc);
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, zone));
    }

    /// <summary>Every resource key the strip builds at run time, so a coverage test can hold all three files to it.</summary>
    public static IEnumerable<string> ComputedKeys() =>
        All.Select(IndicatorNameKey)
            .Concat(CriParts.Select(PartNameKey))
            .Concat(KnownLevels.Select(l => "RiskReference_Level_" + l))
            .Concat(KnownSeverities.Select(s => "RiskReference_Severity_" + s))
            .Concat(
            [
                "RiskReferenceAssetGroupFMT", "RiskReferenceAlertsFMT", "RiskReferenceGradeFMT", ReadFormat,
                NoReading, "RiskReferenceConnectionFMT", "RiskReferenceStaleHint", "RiskReferenceOutsideHint",
                "RiskReferenceEmptyMSG", "RiskReferenceMyScopeMSG", "RiskReferenceNoAccessMSG", "RiskReferenceUnsupportedMSG",
                "RiskReferenceLoadErrorMSG"
            ]);

    // ------------------------------------------------------------------------------------------------------------------
    // The main dashboard's vendor panels (S61 §5.1, §5.2, §6.3; T459): the strip's names, levels and dates, laid out per panel
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>A vendor reading is shown under the fixed "not yet official" alert while the index is in shadow (P-1).</summary>
    public static bool IsUnofficial(RiskIndexPublicationState publication) => publication == RiskIndexPublicationState.Shadow;

    /// <summary>The resource that names an indicator (<c>RiskReferenceName_‹key›</c>), on the strip and on the panels.</summary>
    public static string IndicatorNameKey(string key) => IndicatorNamePrefix + key;

    /// <summary>The resource that names a Vision One CRI part (<c>RiskReferencePart_‹part›</c>).</summary>
    public static string PartNameKey(string part) => PartNamePrefix + part;

    /// <summary>
    /// The vendor's level as a mark: one of <see cref="KnownLevels"/> in the interface's language (<see cref="LevelWord"/>)
    /// with its glyph, else the vendor's own text with none; null when it sent none. Never derived from the value.
    /// </summary>
    public static ReferenceLevel? VendorLevel(string? level, TextLookup text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (string.IsNullOrWhiteSpace(level)) return null;
        var trimmed = level.Trim();
        for (var position = 0; position < KnownLevels.Count; position++)
            if (string.Equals(KnownLevels[position], trimmed, StringComparison.OrdinalIgnoreCase))
                return new ReferenceLevel(LevelWord(trimmed, text), BandGlyph.ForBand(position, KnownLevels.Count));
        return new ReferenceLevel(trimmed, null);
    }

    /// <summary>
    /// A value on the vendor's scale, read from the scale alone: one decimal at most on a scale with a top above one, a
    /// whole percentage on a 0–1 one, a count when the scale has no top; a dash when there is no value. The strip's
    /// <see cref="Value(RiskIndexReferenceIndicatorDto, TextLookup, CultureInfo)"/> words a reading by its indicator instead.
    /// </summary>
    public static string VendorValue(double? value, double? scaleMax, CultureInfo culture)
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

    /// <summary>The Vision One CRI card of one connection's reading: its parts in the vendor's order, one it does not know last.</summary>
    public static VisionOneCriCard VisionOneCri(RiskIndexReferenceIndicatorDto indicator, TextLookup text, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(indicator);
        ArgumentNullException.ThrowIfNull(text);
        var parts = indicator.Parts
            .OrderBy(p => PositionOf(CriParts, p.Key))
            .Select(p => new ReferencePartRow(CriPartName(p.Key, text),
                p.Value is null ? null : VendorValue(p.Value, indicator.ScaleMax, culture), VendorLevel(p.Level, text)))
            .ToList();
        return new VisionOneCriCard(VendorValue(indicator.Value, indicator.ScaleMax, culture),
            indicator.Value is null ? null : ScaleText(indicator.ScaleMax, culture), VendorLevel(indicator.Level, text),
            indicator.IsStale, indicator.IsStale ? RiskText.Get(text, Stale) : null, indicator.ConnectionName, parts);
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
            .Where(i => i.Key != V1Cri)
            .OrderBy(i => PositionOf(All, i.Key))
            .ThenBy(RowSource, StringComparer.CurrentCultureIgnoreCase)
            .Select(i => Row(i, text, culture, zone))
            .ToList();
    }

    private static ReferenceIndicatorRow Row(RiskIndexReferenceIndicatorDto indicator, TextLookup text, CultureInfo culture,
        TimeZoneInfo zone)
    {
        var value = VendorValue(indicator.Value, indicator.ScaleMax, culture);
        if (indicator.Value is not null && ScaleText(indicator.ScaleMax, culture) is { } scale) value += " " + scale;

        string? read = indicator.Value is null
            ? RiskText.Get(text, NoReading)
            : indicator.ReadAtUtc is { } at
                ? RiskText.Format(text, ReadFormat, culture, LocalDate(at, zone).ToString("d", culture))
                : null;

        var parts = indicator.Parts
            .Where(p => p.Key != PartName)
            .Select(p => RowPart(p, indicator.ScaleMax, text, culture))
            .ToList();

        return new ReferenceIndicatorRow(indicator.Key, text(IndicatorNameKey(indicator.Key)) ?? indicator.Key, RowSource(indicator),
            value, VendorLevel(indicator.Level, text), read, indicator.IsStale, indicator.IsStale ? RiskText.Get(text, Stale) : null,
            parts.Count == 0 ? null : string.Join(Separator, parts));
    }

    // A part of a row: a severity by its word, a vendor feature or factor by the vendor's own name, then its value and level.
    private static string RowPart(RiskIndexReferenceIndicatorPartDto part, double? scaleMax, TextLookup text, CultureInfo culture)
    {
        var value = part.Value is null ? null : VendorValue(part.Value, scaleMax, culture);
        var level = string.IsNullOrWhiteSpace(part.Level) ? null : "(" + LevelWord(part.Level, text) + ")";
        return string.Join(" ", new[] { Severity(part.Key, text), value, level }.Where(s => s is not null));
    }

    // Where a row's reading is from: the asset group's name (S61 §5.1: it is not a connection name), else the connection's.
    private static string? RowSource(RiskIndexReferenceIndicatorDto indicator) =>
        GroupName(indicator) is { Length: > 0 } group ? group
        : string.IsNullOrWhiteSpace(indicator.ConnectionName) ? null : indicator.ConnectionName.Trim();

    private static string CriPartName(string part, TextLookup text) => text(PartNameKey(part)) ?? part;

    // Where a key stands in a fixed order; a key this version does not know goes last.
    private static int PositionOf(IReadOnlyList<string> order, string key)
    {
        for (var i = 0; i < order.Count; i++)
            if (string.Equals(order[i], key, StringComparison.Ordinal)) return i;
        return int.MaxValue;
    }

    /// <summary>Every resource key this formatter reads: the strip's <see cref="ComputedKeys"/> and the vendor panels' own.</summary>
    public static IReadOnlyList<string> AllKeys { get; } =
        ComputedKeys().Concat([Stale, SeriesStartedFormat, NoHistory]).Distinct(StringComparer.Ordinal).ToList();
}
