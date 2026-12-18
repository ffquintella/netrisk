using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Tools.Dashboard;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using Model.Statistics;
using ReactiveUI;

namespace GUIClient.ViewModels.Dashboard.Panels;

/// <summary>
/// <c>risks.overtime</c> (S61 §6.3, §9.3): today's "Risks over time" quadrant inside the common frame, unchanged — the
/// 90 days the REST service reads, the axis opening past the first 20. The type's <c>windowDays</c> setting is not
/// applied yet: its default (30) would change what the panel shows today, and configuring a panel is T455's.
/// </summary>
public class RisksOverTimePanelViewModel : ViewModelBase, IDashboardPanelContent
{
    public const string Route = "/Statistics/RisksOverTime";

    private readonly IStatisticsService _statisticsService = GetService<IStatisticsService>();
    private ObservableCollection<ISeries> _risksOverTime = [];
    private List<Axis> _risksOverTimeXAxis = [new Axis()];

    public string StrRisksOverTime { get; } = Localizer["RisksOverTime"];

    public ObservableCollection<ISeries> RisksOverTime
    {
        get => _risksOverTime;
        set => this.RaiseAndSetIfChanged(ref _risksOverTime, value);
    }

    public List<Axis> RisksOverTimeXAxis
    {
        get => _risksOverTimeXAxis;
        set => this.RaiseAndSetIfChanged(ref _risksOverTimeXAxis, value);
    }

    public async Task<DashboardPanelData> LoadAsync(DashboardPanelLoad load, CancellationToken cancellationToken)
    {
        var days = await load.ReadAsync(Route, _ => _statisticsService.GetRisksOverTimeAsync(), cancellationToken,
            ("daysSpan", "90")) ?? new List<RisksOnDay>();
        if (days.Count == 0) return load.NoData();

        var labels = days.Select(d => d.Day.ToShortDateString()).ToList();
        RisksOverTime =
        [
            new LineSeries<int>
            {
                Name = StrRisksOverTime,
                Values = days.Select(d => d.TotalRisks).ToList()
            }
        ];
        RisksOverTimeXAxis =
        [
            new Axis
            {
                Labels = labels,
                TextSize = 8,
                LabelsRotation = -45,
                MinLimit = 20,
                MaxLimit = labels.Count
            }
        ];
        return load.Loaded();
    }
}
