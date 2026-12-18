using System;
using System.Collections.Generic;
using DAL.Enums;

namespace Model.RiskIndex;

// The reference indicators and the main dashboard's summary read (S61 §5.1, §5.2, §5.5; M71, T448, T449, T451). Positional
// records like the rest of the index's contracts (S40 §8.3): collections never null, enums as numbers.

/// <summary>
/// <c>GET /RiskIndex/Indicators</c> (S61 §5.1): the vendor readings beside the index — never part of it — wrapped with the
/// publication state, so the client shows the fixed "not yet official" alert while the index is in its shadow pilot (P-1).
/// </summary>
public record RiskIndexReferenceIndicatorsDto(RiskIndexPublicationState Publication,
    IReadOnlyList<RiskIndexReferenceIndicatorDto> Indicators);

/// <summary>
/// One reference indicator: the vendor's own value on the vendor's own scale (<see cref="ScaleMax"/> null for a count with no
/// top), the level the vendor sent — never one recomputed from the ICR's bands — and the date of the reading. A configured
/// connection with no reading yet has a null <see cref="Value"/>. Never the raw <c>details</c>, a credential or a URL.
/// </summary>
public record RiskIndexReferenceIndicatorDto(string Key, double? Value, double? ScaleMax, string? Level,
    DateTime? ReadAtUtc, bool IsStale, int? ConnectionId, string? ConnectionName, int? EntityId,
    IReadOnlyList<RiskIndexReferenceIndicatorPartDto> Parts);

/// <summary>A part of an indicator: a Vision One category, an adoption per feature, a severity, a SecurityScorecard factor.</summary>
public record RiskIndexReferenceIndicatorPartDto(string Key, double? Value, string? Level);

/// <summary>
/// <c>GET /RiskIndex/Indicators/History</c> (S61 §5.2): one indicator's daily series over 30, 90 or 365 days, expanded from
/// the piecewise-constant vendor readings. A day outside every reading is a gap, never interpolated.
/// </summary>
public record RiskIndexReferenceIndicatorHistoryDto(string Key, double? ScaleMax, int WindowDays,
    RiskIndexPublicationState Publication, IReadOnlyList<RiskIndexReferenceIndicatorPointDto> Points);

/// <summary>One day of an indicator's series; <see cref="IsGap"/> when no reading covers the day (no value either).</summary>
public record RiskIndexReferenceIndicatorPointDto(DateOnly Date, double? Value, string? Level, bool IsGap);

/// <summary>
/// <c>GET /RiskIndex/Summary</c> (S61 §5.5): what the main dashboard's index panels read in one call — a composition of the
/// overview, the 90-day trend (without its top movers) and the asset-class tabs, under their scope, shadow and redaction
/// rules. <see cref="Sparkline"/> is empty for a partial view, which has no trend.
/// </summary>
public record RiskIndexSummaryDto(RiskIndexNodeRef Node, DateOnly SnapshotDate, RiskIndexProvenance Provenance,
    RiskIndexHeadlineDto? Headline, IReadOnlyList<RiskIndexCategoryDto> Categories,
    IReadOnlyList<RiskIndexClassBandDto> AssetClasses, IReadOnlyList<RiskIndexTrendPointDto> Sparkline,
    IReadOnlyList<RiskIndexBandDto> Bands, RiskIndexQualitySummaryDto Quality);

/// <summary>
/// One asset-class tab's level (S40 §5.5): the displayed value and band of node ∩ tab, as the tab header reads it.
/// <see cref="RiskIndexCategoryState.NotApplicable"/> when the intersection has no visible object,
/// <see cref="RiskIndexCategoryState.Unavailable"/> when it has objects but no value.
/// </summary>
public record RiskIndexClassBandDto(RiskIndexTabGroup TabGroup, int? Displayed, string? BandKey,
    RiskIndexCategoryState State, int VisibleObjects);

/// <summary>The keys of the reference indicators (S61 §5.1), in the order the strip lists them. Stable: only ever appended.</summary>
public static class RiskIndexReferenceIndicatorKeys
{
    /// <summary>The Vision One Cyber Risk Index of the tenant (0–100), with the Exposure, Attack and Security Configuration parts.</summary>
    public const string V1Cri = "v1_cri";

    /// <summary>A Vision One asset group's risk (0–100), at the node its entity mapping names.</summary>
    public const string V1AssetGroup = "v1_asset_group";

    /// <summary>The Vision One mean agent-feature adoption (0–1), one part per feature.</summary>
    public const string V1SecurityConfig = "v1_security_config";

    /// <summary>The distinct Workbench alerts of the last 30 days (a count, no top), one part per severity.</summary>
    public const string V1AttackIntensity = "v1_attack_intensity";

    /// <summary>The Tenable Cyber Exposure Score of the connection.</summary>
    public const string TenableCes = "tenable_ces";

    /// <summary>The latest SecurityScorecard overall rating of the connection (0–100, with its grade), one part per factor.</summary>
    public const string SscRating = "ssc_rating";

    public static readonly IReadOnlyList<string> All = [V1Cri, V1AssetGroup, V1SecurityConfig, V1AttackIntensity, TenableCes, SscRating];

    /// <summary>The Vision One CRI parts, in the order the vendor's screen shows them.</summary>
    public const string PartExposure = "exposure", PartAttack = "attack", PartSecurityConfiguration = "security_configuration";

    /// <summary>The asset group's name, carried as the level of a part (S61 §5.1: it is not a connection name).</summary>
    public const string PartName = "name";
}
