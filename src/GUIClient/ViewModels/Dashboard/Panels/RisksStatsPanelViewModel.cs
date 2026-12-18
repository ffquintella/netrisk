using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Tools.Dashboard;
using GUIClient.ViewModels.Reports.Graphs;
using Model.Statistics;

namespace GUIClient.ViewModels.Dashboard.Panels;

/// <summary>
/// <c>risks.panel</c> (S61 §6.3, §9.3): today's "Risk panel" quadrant — the numbers, the top groups and the riskiest
/// business processes — inside the common frame. It loaded once per sign-in; it now follows the <c>/Statistics</c> cadence.
/// </summary>
public class RisksStatsPanelViewModel : ViewModelBase, IDashboardPanelContent
{
    private readonly IStatisticsService _statisticsService = GetService<IStatisticsService>();

    public RisksNumbersViewModel RisksNumbersViewModel { get; } = new();

    public RisksGroupsViewModel RisksGroupsViewModel { get; } = new();

    public BusinessProcessRisksViewModel BusinessProcessRisksViewModel { get; } = new();

    public async Task<DashboardPanelData> LoadAsync(DashboardPanelLoad load, CancellationToken cancellationToken)
    {
        var numbers = load.ReadAsync("/Statistics/Risks/Numbers", _ => _statisticsService.GetRisksNumbersAsync(),
            cancellationToken);
        var groups = load.ReadAsync("/Statistics/Risks/TopGroups", _ => _statisticsService.GetRisksTopGroupsAsync(),
            cancellationToken);
        var processes = load.ReadAsync("/Statistics/Risks/TopEntities",
            _ => _statisticsService.GetRisksTopEntitiesAsync(10, "businessProcess"), cancellationToken,
            ("count", "10"), ("entityType", "businessProcess"));
        await Task.WhenAll(numbers, groups, processes);

        RisksNumbersViewModel.Initialize(await numbers ?? new RisksNumbers());
        RisksGroupsViewModel.Initialize(await groups ?? new List<RiskGroup>());
        BusinessProcessRisksViewModel.Initialize(await processes ?? new List<RiskEntity>());
        return load.Loaded();
    }
}
