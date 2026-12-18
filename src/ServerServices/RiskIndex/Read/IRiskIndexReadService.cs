using DAL.Enums;
using Model.RiskIndex;

namespace ServerServices.RiskIndex.Read;

/// <summary>The query of <c>GET /RiskIndex/Objects</c>: simple <c>key=value</c> filters, sorts and a page (S40 §8.2).</summary>
public sealed record RiskIndexObjectQuery(string? Filters = null, string? Sorts = null, int Page = 1, int PageSize = 50)
{
    public const int MaxPageSize = 500;
}

/// <summary>
/// The dashboard's read API (S40 §8.1–§8.3, §11.3; M53, T249). Every value endpoint applies, in order: the shadow pilot
/// (<c>risk_index_in_shadow</c> unless explicit <c>risk_index_approve</c> or Admin), the node's scope rule (official only
/// when the claims cover its members; partial otherwise), the derived-computation budget, and the per-module redaction of
/// every object it names. Responses are cached by node, date, profile, expanded scope and module permissions.
/// </summary>
public interface IRiskIndexReadService
{
    Task<RiskIndexLatestDto?> GetLatestAsync(CancellationToken ct = default);

    Task<IReadOnlyList<DateOnly>> GetSnapshotDatesAsync(DateOnly? from, DateOnly? to, CancellationToken ct = default);

    Task<RiskIndexPublicationDto> GetPublicationAsync(CancellationToken ct = default);

    Task<RiskIndexPublicationDto> SetPublicationAsync(RiskIndexPublicationState state, RiskIndexCaller caller,
        CancellationToken ct = default);

    Task<RiskIndexOverviewDto> GetOverviewAsync(string? node, DateOnly? date, RiskIndexCaller caller, CancellationToken ct = default);

    Task<IReadOnlyList<RiskIndexCategoryDto>> GetCategoriesAsync(string? node, DateOnly? date, RiskIndexCaller caller,
        CancellationToken ct = default);

    Task<RiskIndexTrendDto> GetTrendAsync(string? node, int window, RiskIndexCategory series, DateOnly? date,
        RiskIndexCaller caller, CancellationToken ct = default);

    Task<RiskIndexNodeChildrenDto> GetNodesAsync(string? parent, RiskIndexDimension dimension, string? filters, DateOnly? date,
        RiskIndexCaller caller, CancellationToken ct = default);

    Task<(IReadOnlyList<RiskIndexObjectRowDto> Rows, int Total)> GetObjectsAsync(string? node, DateOnly? date,
        RiskIndexObjectQuery query, RiskIndexCaller caller, CancellationToken ct = default);

    Task<RiskIndexObjectDetailDto> GetObjectAsync(RiskIndexObjectKind kind, string reference, string? node, DateOnly? date,
        RiskIndexCaller caller, CancellationToken ct = default);

    Task<RiskIndexInventoryDto> GetInventoryAsync(string? node, RiskIndexTabGroup? tab, DateOnly? date, RiskIndexCaller caller,
        CancellationToken ct = default);

    /// <summary>
    /// The monthly mean of the daily <c>C_k</c> of the node, or of the node ∩ an asset-class tab, over 6 or 12 months (S40
    /// §5.5.1, §8.2; T253). Pre-computed nodes read their stored days (<c>risk_index_snapshots</c>, <c>risk_index_class_days</c>)
    /// without touching the object rows; any other node is recomposed day by day under the derived budget.
    /// </summary>
    Task<RiskIndexMonthlySummaryDto> GetMonthlySummaryAsync(string? node, RiskIndexTabGroup? tab, int months, DateOnly? date,
        RiskIndexCaller caller, CancellationToken ct = default);

    /// <summary>The risk factors of the node ∩ an asset-class tab: volume and Euler points by dominant factor (S40 §5.5.1; T253).</summary>
    Task<IReadOnlyList<RiskIndexRiskFactorDto>> GetRiskFactorsAsync(string? node, RiskIndexTabGroup? tab, DateOnly? date,
        RiskIndexCaller caller, CancellationToken ct = default);

    /// <summary>
    /// The classes, sources, criticalities and environments present in the node (S40 §8.2 <c>GET /RiskIndex/Dimensions</c>;
    /// T254), counted over the caller's visible objects only: what the Explore panel's "+ Filtro" offers.
    /// </summary>
    Task<RiskIndexDimensionsDto> GetDimensionsAsync(string? node, DateOnly? date, RiskIndexCaller caller,
        CancellationToken ct = default);

    Task<RiskIndexChangesDto> GetChangesAsync(string? node, DateOnly? from, DateOnly? to, RiskIndexCaller caller,
        CancellationToken ct = default);

    Task<RiskIndexContributionsDto> GetContributionsAsync(string? node, DateOnly? date, RiskIndexCategory? category,
        RiskIndexCaller caller, CancellationToken ct = default);

    Task<RiskIndexGovernanceIndicatorsDto> GetGovernanceIndicatorsAsync(string? node, DateOnly? date, RiskIndexCaller caller,
        CancellationToken ct = default);

    /// <summary>
    /// The node's data quality (S40 §5.12, §8.2 <c>GET /RiskIndex/Quality</c>; T256): coverage and freshness as the overview,
    /// the Unassigned and default-criticality fractions by weight, stale sources and the counts, over the visible objects.
    /// </summary>
    Task<RiskIndexQualityDto> GetQualityAsync(string? node, DateOnly? date, RiskIndexCaller caller, CancellationToken ct = default);

    /// <summary>
    /// M43's Top Risks list hosted for the node (S40 §5.11; M59, T286): M43's own ranking over the node's open scenarios the
    /// caller can see, in full mode; unavailable in interim mode, never approximated.
    /// </summary>
    Task<RiskIndexTopRisksDto> GetTopRisksAsync(string? node, DateOnly? date, int limit, RiskIndexCaller caller,
        CancellationToken ct = default);

    /// <summary>
    /// The monetary panel (S40 §5.10; M59, T287): Σ E[L] residual and inherent with "n of N", and in full mode M45's portfolio
    /// P95/CVaR over the node's quantified scenarios the caller can see, with Gate B on the portfolio.
    /// </summary>
    Task<RiskIndexMonetaryDto> GetMonetaryAsync(string? node, DateOnly? date, RiskIndexCaller caller, CancellationToken ct = default);

    /// <summary>
    /// The reference indicators of the node (S61 §5.1; T448): each configured vendor reading on or before
    /// <paramref name="date"/>, with the publication state. Exempt from the shadow rule (P-1). Out of scope: an empty list.
    /// </summary>
    Task<RiskIndexReferenceIndicatorsDto> GetIndicatorsAsync(string? node, DateOnly? date, RiskIndexCaller caller,
        CancellationToken ct = default);

    /// <summary>
    /// One indicator's daily series over 30, 90 or 365 days to today (S61 §5.2; T449), gaps never interpolated. Exempt
    /// from the shadow rule (P-1). Out of scope: no points.
    /// </summary>
    Task<RiskIndexReferenceIndicatorHistoryDto> GetIndicatorHistoryAsync(string? key, string? node, int days, int? connectionId,
        RiskIndexCaller caller, CancellationToken ct = default);

    /// <summary>
    /// The main dashboard's one read of the index (S61 §5.5; T451): the overview, the 90-day trend and the asset-class tabs
    /// of one node and day, composed from those reads with their scope, shadow and redaction rules.
    /// </summary>
    Task<RiskIndexSummaryDto> GetSummaryAsync(string? node, DateOnly? date, RiskIndexCaller caller, CancellationToken ct = default);

    /// <summary>
    /// The Sources tab's operational columns (S40 §6.5, §8.2; T263): every catalogue source with its connections and last sync
    /// or import, for every reader; the organization's object count and stale share on the latest snapshot for global scope
    /// only. Not an index value, so the shadow rule does not apply.
    /// </summary>
    Task<IReadOnlyList<RiskIndexSourceDto>> GetSourcesAsync(RiskIndexCaller caller, CancellationToken ct = default);

    /// <summary>
    /// The latest runs of one kind (S40 §6.5, §8.2; T263), newest first: global scope only (<c>runs_require_global_scope</c>),
    /// since a run carries the organization's row counts. The retention pass records no runs yet (<c>run_kind_not_recorded</c>).
    /// </summary>
    Task<IReadOnlyList<DAL.Entities.IntegrationSyncLog>> GetRunsAsync(RiskIndexRunKind kind, int limit, RiskIndexCaller caller,
        CancellationToken ct = default);
}
