using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Enums;
using GUIClient.Tools.Dashboard;
using GUIClient.Tools.RiskIndex;
using Model.Exceptions;
using Model.RiskIndex;

namespace GUIClient.ViewModels.Dashboard.RiskIndex;

/// <summary>
/// What an index panel read (S61 §6.3): the value its module control shows, the summary that pinned its node and day,
/// and the state the host shows around it. <see cref="Value"/> is null when the panel shows the empty state instead.
/// </summary>
public sealed record IcrPanelRead<T>(T? Value, RiskIndexSummaryDto? Summary, DashboardPanelData Data) where T : class;

/// <summary>
/// The reads of the ICR panels (S61 §6.3, §6.4, §6.7; T457). Each panel reads the node's summary through the cache
/// first, then its own route pinned to the node and day that summary answered: two panels never show two snapshots.
/// A null node is the server's default (§6.4). Display only: nothing here orders or decides by the index (S39 §1.3).
/// </summary>
public static class DashboardIcrReads
{
    public const string SummaryRoute = "/RiskIndex/Summary";
    public const string TrendRoute = "/RiskIndex/Trend";
    public const string MonthlyRoute = "/RiskIndex/MonthlySummary";
    public const string RiskFactorsRoute = "/RiskIndex/RiskFactors";
    public const string InventoryRoute = "/RiskIndex/Inventory";
    public const string QualityRoute = "/RiskIndex/Quality";
    public const string TopRisksRoute = "/RiskIndex/TopRisks";
    public const string GovernanceRoute = "/RiskIndex/GovernanceIndicators";

    /// <summary>The Top Risks the panel lists: the module's own limit.</summary>
    public const int TopRisksLimit = 10;

    /// <summary>Shown when the panel names no node and the user's scope has no single default (§6.4).</summary>
    public const string ChooseNodeKey = "DashboardIcrChooseNodeMSG";

    /// <summary>The months the monthly panel reads: the module's first option.</summary>
    public static int MonthlyMonths => MonthlySummaryFormatter.MonthOptions[0];

    // Refusals that mean "nothing to show here" rather than a failure: the module's text, no retry (§6.6).
    private static readonly HashSet<string> EmptyCodes = new(StringComparer.Ordinal)
    {
        RiskApiCodes.NoSnapshot, RiskApiCodes.TrendUnavailablePartial, RiskApiCodes.WindowRequiresPrecomputedNode,
        RiskApiCodes.InvalidTab, RiskApiCodes.SnapshotMembershipMissing
    };

    /// <summary>The node the panel is configured with, or null for the server's default.</summary>
    public static string? Node(DashboardPanelLoad load) =>
        load.Settings.TryGetValue(DashboardPanelSetting.NodeKey, out var node) && !string.IsNullOrEmpty(node) ? node : null;

    /// <summary>The asset class of the <c>class</c> setting, or null for "every class".</summary>
    public static RiskIndexTabGroup? Class(DashboardPanelLoad load) =>
        load.Settings.TryGetValue(DashboardPanelSetting.ClassKey, out var term) && term is not null &&
        RiskIndexNodeKey.TabTerms.TryGetValue(term, out var tab)
            ? tab
            : null;

    /// <summary>The trend's series: the configured category when the node offers it (§5.3), otherwise the ICR.</summary>
    public static RiskIndexCategory Series(DashboardPanelLoad load, RiskIndexSummaryDto summary)
    {
        if (!load.Settings.TryGetValue(DashboardPanelSetting.SeriesKey, out var value) || value is null ||
            !Enum.TryParse<RiskIndexCategory>(value, ignoreCase: true, out var series))
            return RiskIndexCategory.Icr;
        return TrendFormatter.SeriesOptions(summary.Categories, _ => null).Any(o => o.Series == series)
            ? series
            : RiskIndexCategory.Icr;
    }

    /// <summary>The trend's window: the configured one when the node allows it (365 days only pre-computed, §5.3).</summary>
    public static int Window(DashboardPanelLoad load, RiskIndexSummaryDto summary)
    {
        var requested = load.Settings.TryGetValue(DashboardPanelSetting.WindowDaysKey, out var value) &&
                        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var days)
            ? days
            : TrendFormatter.DefaultWindow;
        return TrendFormatter.EffectiveWindow(requested, summary.Provenance);
    }

    /// <summary>The node's summary on its latest snapshot, through the cache: the context of every index panel.</summary>
    public static Task<RiskIndexSummaryDto> SummaryAsync(DashboardPanelLoad load, IRiskIndexService service,
        CancellationToken cancellationToken)
    {
        var node = Node(load);
        return load.ReadAsync(SummaryRoute, t => service.GetSummaryAsync(node, null, t), cancellationToken, ("node", node));
    }

    /// <summary>Data shown, qualified by the summary's provenance: partial and not official are flags (§6.6).</summary>
    public static DashboardPanelData Shown(DashboardPanelLoad load, RiskIndexSummaryDto summary) =>
        new(true, load.Now, summary.SnapshotDate, IsPartial: summary.Provenance == RiskIndexProvenance.PartialRestricted,
            IsUnofficial: summary.Provenance == RiskIndexProvenance.UnofficialPreview);

    /// <summary>Nothing to show on the node's snapshot, with the module's reason.</summary>
    public static DashboardPanelData Nothing(DashboardPanelLoad load, RiskIndexSummaryDto? summary, string? reasonKey) =>
        new(false, load.Now, summary?.SnapshotDate, IsPartial: summary?.Provenance == RiskIndexProvenance.PartialRestricted,
            EmptyReasonKey: reasonKey);

    /// <summary>The headline, the contributing categories and the asset-class bands: the summary alone (§6.3).</summary>
    public static Task<IcrPanelRead<RiskIndexSummaryDto>> SummaryPanelAsync(DashboardPanelLoad load, IRiskIndexService service,
        Func<RiskIndexSummaryDto, bool> hasContent, CancellationToken cancellationToken) =>
        Guarded(load, async () =>
        {
            var summary = await SummaryAsync(load, service, cancellationToken);
            return hasContent(summary)
                ? new IcrPanelRead<RiskIndexSummaryDto>(summary, summary, Shown(load, summary))
                : new IcrPanelRead<RiskIndexSummaryDto>(null, summary, Nothing(load, summary, null));
        });

    /// <summary>The trend of the configured series and window; a partial view has no trend (§5.0) and reads nothing.</summary>
    public static Task<IcrPanelRead<RiskIndexTrendDto>> TrendAsync(DashboardPanelLoad load, IRiskIndexService service,
        CancellationToken cancellationToken) =>
        Guarded(load, async () =>
        {
            var summary = await SummaryAsync(load, service, cancellationToken);
            if (!TrendFormatter.HasTrend(summary.Provenance))
                return new IcrPanelRead<RiskIndexTrendDto>(null, summary,
                    Nothing(load, summary, RiskApiErrorText.ResourceKey(RiskApiCodes.TrendUnavailablePartial)));

            var node = summary.Node.Key;
            var window = Window(load, summary);
            var series = Series(load, summary);
            var trend = await load.ReadAsync(TrendRoute,
                t => service.GetTrendAsync(node, window, series, summary.SnapshotDate, t), cancellationToken,
                ("node", node), ("date", Day(summary)), ("window", window.ToString(CultureInfo.InvariantCulture)),
                ("series", series.ToString()));
            return trend.Points.Count > 0
                ? new IcrPanelRead<RiskIndexTrendDto>(trend, summary, Shown(load, summary))
                : new IcrPanelRead<RiskIndexTrendDto>(null, summary, Nothing(load, summary, "RiskTrendNoPoints"));
        });

    /// <summary>The monthly summary of the node, or of the node ∩ the configured class.</summary>
    public static Task<IcrPanelRead<RiskIndexMonthlySummaryDto>> MonthlyAsync(DashboardPanelLoad load,
        IRiskIndexService service, CancellationToken cancellationToken) =>
        Guarded(load, async () =>
        {
            var summary = await SummaryAsync(load, service, cancellationToken);
            var node = summary.Node.Key;
            var tab = Class(load);
            var months = MonthlyMonths;
            var monthly = await load.ReadAsync(MonthlyRoute,
                t => service.GetMonthlySummaryAsync(node, tab, months, summary.SnapshotDate, t), cancellationToken,
                ("node", node), ("date", Day(summary)), ("tab", tab?.ToString()),
                ("months", months.ToString(CultureInfo.InvariantCulture)));
            return MonthlySummaryFormatter.HasValues(monthly)
                ? new IcrPanelRead<RiskIndexMonthlySummaryDto>(monthly, summary, Shown(load, summary))
                : new IcrPanelRead<RiskIndexMonthlySummaryDto>(null, summary, Nothing(load, summary, "RiskMonthlyEmpty"));
        });

    /// <summary>The risk factors of the node ∩ the configured class (§5.5.1); the route reads one class at a time.</summary>
    public static Task<IcrPanelRead<IReadOnlyList<RiskIndexRiskFactorDto>>> RiskFactorsAsync(DashboardPanelLoad load,
        IRiskIndexService service, CancellationToken cancellationToken) =>
        Guarded(load, async () =>
        {
            var summary = await SummaryAsync(load, service, cancellationToken);
            var node = summary.Node.Key;
            var tab = Class(load) ?? RiskIndexTabGroup.Devices;
            var factors = await load.ReadAsync(RiskFactorsRoute,
                t => service.GetRiskFactorsAsync(node, tab, summary.SnapshotDate, t), cancellationToken,
                ("node", node), ("date", Day(summary)), ("tab", tab.ToString()));
            return factors.Count > 0
                ? new IcrPanelRead<IReadOnlyList<RiskIndexRiskFactorDto>>(factors, summary, Shown(load, summary))
                : new IcrPanelRead<IReadOnlyList<RiskIndexRiskFactorDto>>(null, summary,
                    Nothing(load, summary, "RiskFactorsNone"));
        });

    /// <summary>The inventory visibility of the node ∩ the configured class (§5.5.2).</summary>
    public static Task<IcrPanelRead<RiskIndexInventoryDto>> InventoryAsync(DashboardPanelLoad load, IRiskIndexService service,
        CancellationToken cancellationToken) =>
        Guarded(load, async () =>
        {
            var summary = await SummaryAsync(load, service, cancellationToken);
            var node = summary.Node.Key;
            var tab = Class(load) ?? RiskIndexTabGroup.Devices;
            var inventory = await load.ReadAsync(InventoryRoute,
                t => service.GetInventoryAsync(node, tab, summary.SnapshotDate, t), cancellationToken,
                ("node", node), ("date", Day(summary)), ("tab", tab.ToString()));
            return inventory.InventoryCount > 0 || inventory.Sources.Count > 0
                ? new IcrPanelRead<RiskIndexInventoryDto>(inventory, summary, Shown(load, summary))
                : new IcrPanelRead<RiskIndexInventoryDto>(null, summary, Nothing(load, summary, "RiskVisibilityNoSources"));
        });

    /// <summary>The data-quality strip of the node: always shown, it qualifies every other number (§5.7).</summary>
    public static Task<IcrPanelRead<RiskIndexQualityDto>> QualityAsync(DashboardPanelLoad load, IRiskIndexService service,
        CancellationToken cancellationToken) =>
        Guarded(load, async () =>
        {
            var summary = await SummaryAsync(load, service, cancellationToken);
            var node = summary.Node.Key;
            var quality = await load.ReadAsync(QualityRoute, t => service.GetQualityAsync(node, summary.SnapshotDate, t),
                cancellationToken, ("node", node), ("date", Day(summary)));
            return new IcrPanelRead<RiskIndexQualityDto>(quality, summary, Shown(load, summary));
        });

    /// <summary>The Top Risks of the node; in interim mode the module's own "unavailable" text is what it shows.</summary>
    public static Task<IcrPanelRead<RiskIndexTopRisksDto>> TopRisksAsync(DashboardPanelLoad load, IRiskIndexService service,
        CancellationToken cancellationToken) =>
        Guarded(load, async () =>
        {
            var summary = await SummaryAsync(load, service, cancellationToken);
            var node = summary.Node.Key;
            var top = await load.ReadAsync(TopRisksRoute,
                t => service.GetTopRisksAsync(node, summary.SnapshotDate, TopRisksLimit, t), cancellationToken,
                ("node", node), ("date", Day(summary)), ("limit", TopRisksLimit.ToString(CultureInfo.InvariantCulture)));
            return new IcrPanelRead<RiskIndexTopRisksDto>(top, summary, Shown(load, summary));
        });

    /// <summary>The governance indicators of the node (S61 §5.2).</summary>
    public static Task<IcrPanelRead<RiskIndexGovernanceIndicatorsDto>> GovernanceAsync(DashboardPanelLoad load,
        IRiskIndexService service, CancellationToken cancellationToken) =>
        Guarded(load, async () =>
        {
            var summary = await SummaryAsync(load, service, cancellationToken);
            var node = summary.Node.Key;
            var indicators = await load.ReadAsync(GovernanceRoute,
                t => service.GetGovernanceIndicatorsAsync(node, summary.SnapshotDate, t), cancellationToken,
                ("node", node), ("date", Day(summary)));
            return new IcrPanelRead<RiskIndexGovernanceIndicatorsDto>(indicators, summary, Shown(load, summary));
        });

    // The refusals of EmptyCodes become the module's text; a 403 org_requires_global_scope on a panel naming no node
    // becomes "choose a unit". Shadow, no access, a vanished node and a missing route stay the host's to classify.
    private static async Task<IcrPanelRead<T>> Guarded<T>(DashboardPanelLoad load, Func<Task<IcrPanelRead<T>>> read)
        where T : class
    {
        try
        {
            return await read();
        }
        catch (InvalidHttpRequestException refusal) when (refusal.ErrorCode is { } code && (EmptyCodes.Contains(code) ||
            (code == RiskApiCodes.OrgRequiresGlobalScope && refusal.StatusCode == HttpStatusCode.Forbidden && Node(load) is null)))
        {
            var reason = code == RiskApiCodes.OrgRequiresGlobalScope ? ChooseNodeKey : RiskApiErrorText.ResourceKey(code);
            return new IcrPanelRead<T>(null, null, Nothing(load, null, reason));
        }
    }

    private static string Day(RiskIndexSummaryDto summary) =>
        summary.SnapshotDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
