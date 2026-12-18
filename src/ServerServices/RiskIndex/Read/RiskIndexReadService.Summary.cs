using DAL.Enums;
using Model.RiskIndex;

namespace ServerServices.RiskIndex.Read;

public sealed partial class RiskIndexReadService
{
    // ------------------------------------------------------------------------------------------------------------------
    // The main dashboard's summary (S61 §5.5; M71, T451)
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>The sparkline's window: the trend's 90 days (S61 §5.5).</summary>
    public const int SummarySparklineDays = 90;

    /// <summary>
    /// The main dashboard's default node (S61 §6.4) for a blank <paramref name="node"/>: the organization for global scope, the
    /// one entity a scoped caller's claims name, else the organization — which the value reads then refuse to a scoped caller.
    /// </summary>
    internal string DefaultNode(string? node)
    {
        if (!string.IsNullOrWhiteSpace(node)) return node;
        var scope = dalService.GetCurrentEntityScope();
        if (scope.IsUnrestricted) return RiskIndexNodeKey.Organization;
        var claimed = scope.ClaimedEntityIds.Distinct().ToList();
        return claimed.Count == 1 ? RiskIndexNodeKey.ForEntity(claimed[0]).ToString() : RiskIndexNodeKey.Organization;
    }

    /// <summary>
    /// A composition of <see cref="GetOverviewAsync"/>, <see cref="GetTrendAsync"/> and the tab overviews for one node and
    /// day, with no query or rule of its own: each part applies the shadow, scope, partial-view and redaction rules and the
    /// cache exactly as its own route does. The day is pinned to the overview's, so every part reads the same snapshot.
    /// </summary>
    public async Task<RiskIndexSummaryDto> GetSummaryAsync(string? node, DateOnly? date, RiskIndexCaller caller,
        CancellationToken ct = default)
    {
        await EnsureNotInShadowAsync(caller, ct);
        var key = ParseKey(DefaultNode(node));
        if (key.IsScopeRoot)
            throw RiskIndexException.BadRequest(RiskIndexErrors.InvalidNode, "The summary is of one node; 'scope' lists the entities of your claims.");

        var text = key.ToString();
        var overview = await GetOverviewAsync(text, date, caller, ct);
        var day = overview.SnapshotDate;

        // A partial view has no trend (S40 §11.3); the trend's top movers name objects the panel does not show.
        IReadOnlyList<RiskIndexTrendPointDto> sparkline = overview.Provenance == RiskIndexProvenance.PartialRestricted
            ? []
            : (await GetTrendAsync(text, SummarySparklineDays, RiskIndexCategory.Icr, day, caller, ct)).Points
            .Select(p => p with { TopMovers = [] }).ToList();

        var classes = new List<RiskIndexClassBandDto>();
        foreach (var (tab, intersection) in SummaryTabs(key))
            classes.Add(ClassBand(tab, await GetOverviewAsync(intersection, day, caller, ct)));

        return new RiskIndexSummaryDto(overview.Node, day, overview.Provenance, overview.Headline, overview.Categories, classes,
            sparkline, overview.Bands, overview.Quality);
    }

    /// <summary>
    /// The tabs of the node and the key of node ∩ tab (S40 §5.5, the desktop's <c>AssetTabFormatter</c>): a node already cut
    /// by a class or a tab has only that tab, whose intersection is the node itself.
    /// </summary>
    internal static IEnumerable<(RiskIndexTabGroup Tab, string Key)> SummaryTabs(RiskIndexNodeKey key)
    {
        if (key.AssetClass is { } assetClass) return [(RiskIndexTabMap.Of(assetClass), key.ToString())];
        if (key.TabGroup is { } tab) return [(tab, key.ToString())];
        return RiskIndexTabMap.All.Select(t => (t, key.WithTabGroup(t).ToString()));
    }

    /// <summary>A tab's level as its header reads it: no visible object, no value, or the displayed value and band.</summary>
    internal static RiskIndexClassBandDto ClassBand(RiskIndexTabGroup tab, RiskIndexOverviewDto overview)
    {
        if (overview.ObjectCount == 0) return new RiskIndexClassBandDto(tab, null, null, RiskIndexCategoryState.NotApplicable, 0);
        if (overview.Headline is not { } headline || headline.DisplayState == RiskIndexDisplayState.NoData)
            return new RiskIndexClassBandDto(tab, null, null, RiskIndexCategoryState.Unavailable, overview.ObjectCount);
        return new RiskIndexClassBandDto(tab, headline.Displayed, headline.BandKey, RiskIndexCategoryState.Available,
            overview.ObjectCount);
    }
}
