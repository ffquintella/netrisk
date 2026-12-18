using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Tools.Dashboard;
using Model.Findings;
using ReactiveUI;

namespace GUIClient.ViewModels.Dashboard.Panels;

/// <summary>
/// <c>vulnerabilities.sla</c> (S61 §6.3, §9.3; Track 3 milestone 3.4.2): SLA compliance by severity, today's quadrant
/// inside the common frame. A table rather than a chart: "how many criticals are past their deadline" is a number, and
/// four numbers read faster than four bars. A server that predates Track 3 has no such route: the host shows the panel
/// as empty with that reason instead of the blank table of before.
/// </summary>
public class SlaCompliancePanelViewModel : ViewModelBase, IDashboardPanelContent
{
    public const string Route = "/Vulnerabilities/sla/compliance";

    private readonly IVulnerabilitiesService _vulnerabilitiesService = GetService<IVulnerabilitiesService>();
    private string _summary = "";

    public string StrSeverity { get; } = Localizer["Severity"];
    public string StrWithinSla { get; } = Localizer["WithinSla"];
    public string StrBreached { get; } = Localizer["Breached"];

    public ObservableCollection<SlaComplianceRow> Rows { get; } = [];

    /// <summary>The one-line headline: how many open findings are past their deadline overall.</summary>
    public string Summary
    {
        get => _summary;
        set => this.RaiseAndSetIfChanged(ref _summary, value);
    }

    public async Task<DashboardPanelData> LoadAsync(DashboardPanelLoad load, CancellationToken cancellationToken)
    {
        var buckets = await load.ReadAsync(Route, _ => _vulnerabilitiesService.GetSlaComplianceAsync(), cancellationToken)
                      ?? new List<SlaComplianceView>();

        Rows.Clear();
        // Descending, so Critical is the first thing read.
        foreach (var bucket in buckets.OrderByDescending(b => b.Severity))
            Rows.Add(new SlaComplianceRow
            {
                SeverityName = SeverityName(bucket.Severity),
                Total = bucket.Total,
                WithinSla = bucket.WithinSla,
                Breached = bucket.Breached,
                // An empty band shows a dash rather than 100%: no findings is an absence of data, not a perfect score.
                Compliance = bucket.CompliancePercent == null ? "—" : $"{bucket.CompliancePercent.Value:0.#}%"
            });

        var total = buckets.Sum(b => b.Total);
        Summary = total == 0 ? Localizer["NoDataMSG"] : $"{buckets.Sum(b => b.Breached)} / {total}";
        return buckets.Count == 0 ? load.NoData() : load.Loaded();
    }

    private static string SeverityName(int severity) => severity switch
    {
        4 => "Critical",
        3 => "High",
        2 => "Medium",
        1 => "Low",
        _ => "None"
    };
}

/// <summary>One severity band's row in the panel.</summary>
public class SlaComplianceRow
{
    public string SeverityName { get; set; } = "";

    public int Total { get; set; }

    public int WithinSla { get; set; }

    public int Breached { get; set; }

    public string Compliance { get; set; } = "";
}
