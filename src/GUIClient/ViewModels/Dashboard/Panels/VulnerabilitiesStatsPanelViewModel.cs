using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Tools.Dashboard;
using GUIClient.ViewModels.Reports.Graphs;
using Model.Statistics;

namespace GUIClient.ViewModels.Dashboard.Panels;

/// <summary>
/// <c>vulnerabilities.stats</c> (S61 §6.3, §9.3): today's "Vulnerabilities" quadrant — open and closed numbers, the
/// verified gauge and the imports — inside the common frame. The three graphs used to load themselves on sign-in and
/// never again; the panel now reads for them on the <c>/Statistics</c> cadence and hands the data over.
/// </summary>
public class VulnerabilitiesStatsPanelViewModel : ViewModelBase, IDashboardPanelContent
{
    private readonly IStatisticsService _statisticsService = GetService<IStatisticsService>();

    public VulnerabilityNumbersViewModel VulnerabilityNumbersViewModel { get; } = new();

    public VulnerabilitiesVerifiedViewModel VulnerabilitiesVerifiedViewModel { get; } = new();

    public VulnerabilityImportsViewModel VulnerabilityImportsViewModel { get; } = new();

    public async Task<DashboardPanelData> LoadAsync(DashboardPanelLoad load, CancellationToken cancellationToken)
    {
        var numbers = load.ReadAsync("/Statistics/Vulnerabilities/NumbersByStatus",
            _ => _statisticsService.GetVulnerabilitiesNumbersByStatusAsync(), cancellationToken);
        var verified = load.ReadAsync("/Statistics/Vulnerabilities/VerifiedPercentage",
            _ => _statisticsService.GetVulnerabilitiesVerifiedPercentageAsync(), cancellationToken);
        var imports = load.ReadAsync("/Statistics/VulnerabilitiesSeverityByImport",
            _ => _statisticsService.GetVulnerabilitiesServerityByImportAsync(), cancellationToken);
        await Task.WhenAll(numbers, verified, imports);

        VulnerabilityNumbersViewModel.Initialize(await numbers ?? new VulnerabilityNumbersByStatus());
        VulnerabilitiesVerifiedViewModel.Initialize(await verified);
        await VulnerabilityImportsViewModel.InitializeAsync(await imports ?? new List<ImportSeverity>());
        return load.Loaded();
    }
}
