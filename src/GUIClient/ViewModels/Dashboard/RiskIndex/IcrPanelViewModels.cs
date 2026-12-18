using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Enums;
using GUIClient.Tools.Dashboard;
using GUIClient.Tools.RiskIndex;
using GUIClient.ViewModels.RiskOverview;
using Model.RiskIndex;
using ReactiveUI;

namespace GUIClient.ViewModels.Dashboard.RiskIndex;

/// <summary>
/// An ICR panel of the main dashboard (S61 §6.3; T457): the Cyber Risk Overview's own view-model in its compact
/// density, fed by <see cref="DashboardIcrReads"/> through the dashboard's cache. The module's view draws it — one
/// control per concept, never a copy — and the host's frame shows the title and the states around it (§6.6).
/// </summary>
public abstract class IcrPanelViewModel : ViewModelBase, IDashboardPanelContent
{
    protected IRiskIndexService RiskIndex { get; } = GetService<IRiskIndexService>();

    public abstract Task<DashboardPanelData> LoadAsync(DashboardPanelLoad load, CancellationToken cancellationToken);
}

/// <summary><c>icr.headline</c>: the headline card — value, band, change and quality.</summary>
public sealed class IcrHeadlinePanelViewModel : IcrPanelViewModel
{
    public RiskHeadlineViewModel Headline { get; } = new(() => { }) { IsCompact = true };

    public override async Task<DashboardPanelData> LoadAsync(DashboardPanelLoad load, CancellationToken cancellationToken)
    {
        var read = await DashboardIcrReads.SummaryPanelAsync(load, RiskIndex, s => s.Headline is not null, cancellationToken);
        if (read.Value is { } summary) Headline.Apply(summary);
        return read.Data;
    }

    public override void Dispose()
    {
        Headline.Dispose();
        base.Dispose();
    }
}

/// <summary><c>icr.trend</c>: the trend chart of the configured series and window.</summary>
public sealed class IcrTrendPanelViewModel : IcrPanelViewModel
{
    public RiskTrendViewModel Trend { get; } = new(_ => { }) { IsCompact = true };

    public override async Task<DashboardPanelData> LoadAsync(DashboardPanelLoad load, CancellationToken cancellationToken)
    {
        var read = await DashboardIcrReads.TrendAsync(load, RiskIndex, cancellationToken);
        if (read.Value is { } trend) Trend.Show(trend);
        return read.Data;
    }

    public override void Dispose()
    {
        Trend.Dispose();
        base.Dispose();
    }
}

/// <summary><c>icr.categories</c>: the contributing categories with value, band and meter.</summary>
public sealed class IcrCategoriesPanelViewModel : IcrPanelViewModel
{
    public RiskCategoriesViewModel Categories { get; } = new(_ => { }) { IsCompact = true };

    public override async Task<DashboardPanelData> LoadAsync(DashboardPanelLoad load, CancellationToken cancellationToken)
    {
        var read = await DashboardIcrReads.SummaryPanelAsync(load, RiskIndex,
            s => s.Categories.Any(c => c.State != RiskIndexCategoryState.Disabled), cancellationToken);
        if (read.Value is { } summary) Categories.Apply(summary.Categories, summary.Bands);
        return read.Data;
    }

    public override void Dispose()
    {
        Categories.Dispose();
        base.Dispose();
    }
}

/// <summary><c>icr.assetclasses</c>: one module header per asset class, each with its level of node ∩ class.</summary>
public sealed class IcrAssetClassesPanelViewModel : IcrPanelViewModel
{
    public ObservableCollection<RiskAssetClassTabViewModel> Classes { get; } = [];

    public override async Task<DashboardPanelData> LoadAsync(DashboardPanelLoad load, CancellationToken cancellationToken)
    {
        var read = await DashboardIcrReads.SummaryPanelAsync(load, RiskIndex, s => s.AssetClasses.Count > 0, cancellationToken);
        if (read.Value is { } summary)
        {
            Clear();
            foreach (var band in summary.AssetClasses.OrderBy(c => c.TabGroup))
            {
                var row = new RiskAssetClassTabViewModel(band.TabGroup, null) { IsCompact = true };
                row.ApplyLevel(AssetTabFormatter.Level(band, summary.Bands, RiskHeadlineViewModel.Text, CultureInfo.CurrentUICulture));
                Classes.Add(row);
            }
        }

        return read.Data;
    }

    private void Clear()
    {
        foreach (var row in Classes) row.Dispose();
        Classes.Clear();
    }

    public override void Dispose()
    {
        Clear();
        base.Dispose();
    }
}

/// <summary><c>icr.monthly</c>: the monthly category summary of the node, or of node ∩ the configured class.</summary>
public sealed class IcrMonthlyPanelViewModel : IcrPanelViewModel
{
    public RiskMonthlySummaryViewModel Monthly { get; } = new() { IsCompact = true };

    public override async Task<DashboardPanelData> LoadAsync(DashboardPanelLoad load, CancellationToken cancellationToken)
    {
        var read = await DashboardIcrReads.MonthlyAsync(load, RiskIndex, cancellationToken);
        if (read.Value is { } monthly) Monthly.Show(monthly);
        return read.Data;
    }

    public override void Dispose()
    {
        Monthly.Dispose();
        base.Dispose();
    }
}

/// <summary>
/// The panels showing one asset class of the module (risk factors, inventory): the class's view-model, made again when
/// the configured class changes.
/// </summary>
public abstract class IcrClassPanelViewModel : IcrPanelViewModel
{
    private RiskAssetClassTabViewModel? _tab;

    public RiskAssetClassTabViewModel? Tab
    {
        get => _tab;
        private set => this.RaiseAndSetIfChanged(ref _tab, value);
    }

    protected RiskAssetClassTabViewModel TabFor(RiskIndexTabGroup group)
    {
        if (Tab is { } current && current.Tab == group) return current;
        var previous = Tab;
        Tab = new RiskAssetClassTabViewModel(group, null) { IsCompact = true };
        previous?.Dispose();
        return Tab;
    }

    public override void Dispose()
    {
        Tab?.Dispose();
        base.Dispose();
    }
}

/// <summary><c>icr.riskfactors</c>: the risk factors of node ∩ the configured class.</summary>
public sealed class IcrRiskFactorsPanelViewModel : IcrClassPanelViewModel
{
    public override async Task<DashboardPanelData> LoadAsync(DashboardPanelLoad load, CancellationToken cancellationToken)
    {
        var read = await DashboardIcrReads.RiskFactorsAsync(load, RiskIndex, cancellationToken);
        if (read.Value is { } factors)
            TabFor(DashboardIcrReads.Class(load) ?? RiskIndexTabGroup.Devices).ShowFactors(factors);
        return read.Data;
    }
}

/// <summary><c>icr.inventory</c>: the inventory visibility of node ∩ the configured class.</summary>
public sealed class IcrInventoryPanelViewModel : IcrClassPanelViewModel
{
    public override async Task<DashboardPanelData> LoadAsync(DashboardPanelLoad load, CancellationToken cancellationToken)
    {
        var read = await DashboardIcrReads.InventoryAsync(load, RiskIndex, cancellationToken);
        if (read is { Value: { } inventory, Summary: { } summary })
            TabFor(inventory.Tab).ShowInventory(inventory, summary.Bands);
        return read.Data;
    }
}

/// <summary><c>icr.quality</c>: the always-visible data-quality strip.</summary>
public sealed class IcrQualityPanelViewModel : IcrPanelViewModel
{
    public RiskQualityStripViewModel Quality { get; } =
        new(_ => Task.CompletedTask, (_, _) => Task.CompletedTask) { IsCompact = true };

    public override async Task<DashboardPanelData> LoadAsync(DashboardPanelLoad load, CancellationToken cancellationToken)
    {
        var read = await DashboardIcrReads.QualityAsync(load, RiskIndex, cancellationToken);
        if (read is { Value: { } quality, Summary: { } summary }) Quality.Show(quality, summary.Node.Key, summary.Provenance);
        return read.Data;
    }

    public override void Dispose()
    {
        Quality.Dispose();
        base.Dispose();
    }
}

/// <summary><c>icr.toprisks</c>: the Top Risks of the node, or the module's "unavailable in interim mode".</summary>
public sealed class IcrTopRisksPanelViewModel : IcrPanelViewModel
{
    public RiskTopRisksPlaceholderViewModel TopRisks { get; } = new() { IsCompact = true };

    public override async Task<DashboardPanelData> LoadAsync(DashboardPanelLoad load, CancellationToken cancellationToken)
    {
        var read = await DashboardIcrReads.TopRisksAsync(load, RiskIndex, cancellationToken);
        if (read.Value is { } top) TopRisks.Show(top);
        return read.Data;
    }

    public override void Dispose()
    {
        TopRisks.Dispose();
        base.Dispose();
    }
}

/// <summary><c>icr.governance</c>: the governance indicators — volume, not risk.</summary>
public sealed class IcrGovernancePanelViewModel : IcrPanelViewModel
{
    public RiskGovernanceIndicatorsViewModel Governance { get; } = new(_ => { }) { IsCompact = true };

    public override async Task<DashboardPanelData> LoadAsync(DashboardPanelLoad load, CancellationToken cancellationToken)
    {
        var read = await DashboardIcrReads.GovernanceAsync(load, RiskIndex, cancellationToken);
        if (read is { Value: { } indicators, Summary: { } summary }) Governance.Show(indicators, summary.Provenance);
        return read.Data;
    }

    public override void Dispose()
    {
        Governance.Dispose();
        base.Dispose();
    }
}

/// <summary>The ICR panel types this version draws, and their view-models (the registry's index half, §9.1).</summary>
public static class IcrPanelFactories
{
    public static IReadOnlyDictionary<string, System.Func<IDashboardPanelContent>> All { get; } =
        new Dictionary<string, System.Func<IDashboardPanelContent>>(System.StringComparer.Ordinal)
        {
            [DashboardPanelCatalog.IcrHeadline] = () => new IcrHeadlinePanelViewModel(),
            [DashboardPanelCatalog.IcrTrend] = () => new IcrTrendPanelViewModel(),
            [DashboardPanelCatalog.IcrCategories] = () => new IcrCategoriesPanelViewModel(),
            [DashboardPanelCatalog.IcrAssetClasses] = () => new IcrAssetClassesPanelViewModel(),
            [DashboardPanelCatalog.IcrMonthly] = () => new IcrMonthlyPanelViewModel(),
            [DashboardPanelCatalog.IcrRiskFactors] = () => new IcrRiskFactorsPanelViewModel(),
            [DashboardPanelCatalog.IcrInventory] = () => new IcrInventoryPanelViewModel(),
            [DashboardPanelCatalog.IcrQuality] = () => new IcrQualityPanelViewModel(),
            [DashboardPanelCatalog.IcrTopRisks] = () => new IcrTopRisksPanelViewModel(),
            [DashboardPanelCatalog.IcrGovernance] = () => new IcrGovernancePanelViewModel()
        };
}
