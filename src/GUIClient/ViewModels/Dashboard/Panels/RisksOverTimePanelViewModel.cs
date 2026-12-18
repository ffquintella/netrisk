using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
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
/// <c>risks.overtime</c> (S61 §6.3, §9.3): the "Risks over time" chart inside the common frame, over the window its
/// <c>windowDays</c> setting picks (T455, §6.4). The default, 90 days, is the chart the dashboard showed before panels
/// were configurable, axis included (<see cref="RisksOverTimeWindow"/>).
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
        var window = RisksOverTimeWindow.Days(load.Settings);
        var days = await load.ReadAsync(Route, _ => _statisticsService.GetRisksOverTimeAsync(window), cancellationToken,
            ("daysSpan", window.ToString(CultureInfo.InvariantCulture))) ?? new List<RisksOnDay>();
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
                MinLimit = RisksOverTimeWindow.AxisStart(window),
                MaxLimit = labels.Count
            }
        ];
        return load.Loaded();
    }
}
