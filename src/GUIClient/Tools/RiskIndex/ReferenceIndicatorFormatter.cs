using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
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
        var unofficial = response.Publication == RiskIndexPublicationState.Shadow;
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
            ? RiskText.Format(text, "RiskReferenceReadAtFMT", culture, LocalDate(read, zone).ToString("d", culture))
            : RiskText.Get(text, "RiskReferenceNoReading");

        return new ReferenceIndicatorItem(indicator.Key, Title(indicator, text, culture), Value(indicator, text, culture),
            Level(indicator, text, culture), InlineParts(indicator, text, culture), readAt, hasReading, indicator.IsStale,
            Hint(indicator, text, culture));
    }

    /// <summary>"Vision One · Cyber Risk Index (CRI)", "Vision One · Subíndice do grupo de ativos Servidores".</summary>
    public static string Title(RiskIndexReferenceIndicatorDto indicator, TextLookup text, CultureInfo culture)
    {
        var name = indicator.Key == V1AssetGroup && GroupName(indicator) is { } group
            ? RiskText.Format(text, "RiskReferenceAssetGroupFMT", culture, group)
            : text(NameKey(indicator.Key)) ?? indicator.Key;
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
        var label = text("RiskReferencePart_" + part.Key) ?? part.Key;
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

    private static string NameKey(string key) => "RiskReferenceName_" + key;

    /// <summary>Every resource key the strip builds at run time, so a coverage test can hold all three files to it.</summary>
    public static IEnumerable<string> ComputedKeys() =>
        All.Select(NameKey)
            .Concat(new[] { PartExposure, PartAttack, PartSecurityConfiguration }.Select(p => "RiskReferencePart_" + p))
            .Concat(KnownLevels.Select(l => "RiskReference_Level_" + l))
            .Concat(KnownSeverities.Select(s => "RiskReference_Severity_" + s))
            .Concat(
            [
                "RiskReferenceAssetGroupFMT", "RiskReferenceAlertsFMT", "RiskReferenceGradeFMT", "RiskReferenceReadAtFMT",
                "RiskReferenceNoReading", "RiskReferenceConnectionFMT", "RiskReferenceStaleHint", "RiskReferenceOutsideHint",
                "RiskReferenceEmptyMSG", "RiskReferenceMyScopeMSG", "RiskReferenceNoAccessMSG", "RiskReferenceUnsupportedMSG",
                "RiskReferenceLoadErrorMSG"
            ]);
}
