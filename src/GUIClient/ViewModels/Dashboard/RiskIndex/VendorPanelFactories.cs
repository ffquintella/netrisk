using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using ClientServices.Interfaces;
using GUIClient.Tools.Dashboard;
using GUIClient.Tools.RiskIndex;
using GUIClient.ViewModels.RiskOverview;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using ReactiveUI;

namespace GUIClient.ViewModels.Dashboard.RiskIndex;

/// <summary>
/// The <c>vendor.v1cri</c> panel with its chart: the CRI's series as one line on the vendor's own scale, a day without a
/// reading left as a gap (never interpolated, §5.2). The colour is the token palette's vendor marker (T257) — the hue the
/// trend gives a vendor annotation — never the ICR's line or bands, and the panel draws no ICR beside it (§6.3, §13.4).
/// </summary>
public sealed class VisionOneCriChartPanelViewModel : VisionOneCriPanelViewModel
{
    private ISeries[] _chartSeries = [];
    private Axis[] _xAxes = [];
    private Axis[] _yAxes = [];
    private ReferenceSeries? _drawn;

    public VisionOneCriChartPanelViewModel(IRiskIndexService service, TextLookup text, CultureInfo culture)
        : base(service, text, culture)
    {
        ChartPalette.Current.Changed += OnThemeChanged;
    }

    public ISeries[] ChartSeries
    {
        get => _chartSeries;
        private set => this.RaiseAndSetIfChanged(ref _chartSeries, value);
    }

    public Axis[] XAxes
    {
        get => _xAxes;
        private set => this.RaiseAndSetIfChanged(ref _xAxes, value);
    }

    public Axis[] YAxes
    {
        get => _yAxes;
        private set => this.RaiseAndSetIfChanged(ref _yAxes, value);
    }

    protected override void OnSeriesChanged(ReferenceSeries? series)
    {
        _drawn = series;
        Draw();
    }

    private void Draw()
    {
        if (_drawn is not { HasChart: true } series)
        {
            ChartSeries = [];
            return;
        }

        var culture = CultureInfo.CurrentCulture;
        var palette = ChartPalette.Current;
        var line = new SolidColorPaint(palette.Marker, 2);
        ChartSeries =
        [
            new LineSeries<DateTimePoint>
            {
                Values = series.Points.Select(p => new DateTimePoint(p.Date.ToDateTime(TimeOnly.MinValue), p.Value)).ToList(),
                Stroke = line, Fill = null, LineSmoothness = 0,
                // A reading between two gaps is a point, not an invisible segment.
                GeometrySize = 4, GeometryStroke = line, GeometryFill = null
            }
        ];
        XAxes = [new DateTimeAxis(TimeSpan.FromDays(1), d => d.ToString("dd/MM", culture))
        {
            LabelsPaint = new SolidColorPaint(palette.Axis), SeparatorsPaint = new SolidColorPaint(palette.Grid, 1)
        }];
        YAxes = [new Axis
        {
            MinLimit = 0, MaxLimit = series.ScaleMax is > 0 ? series.ScaleMax : null,
            LabelsPaint = new SolidColorPaint(palette.Axis), SeparatorsPaint = new SolidColorPaint(palette.Grid, 1)
        }];
    }

    private void OnThemeChanged(object? sender, EventArgs e) => Draw();

    public override void Dispose()
    {
        ChartPalette.Current.Changed -= OnThemeChanged;
        base.Dispose();
    }
}

/// <summary>The vendor panel types this version draws, and their view-models (the registry's vendor half, §9.1).</summary>
public static class VendorPanelFactories
{
    public static IReadOnlyDictionary<string, Func<IDashboardPanelContent>> All { get; } =
        new Dictionary<string, Func<IDashboardPanelContent>>(StringComparer.Ordinal)
        {
            [DashboardPanelCatalog.VendorV1Cri] = () =>
                new VisionOneCriChartPanelViewModel(Service(), RiskHeadlineViewModel.Text, CultureInfo.CurrentCulture),
            [DashboardPanelCatalog.VendorIndicators] = () =>
                new ReferenceIndicatorsPanelViewModel(Service(), RiskHeadlineViewModel.Text, CultureInfo.CurrentCulture,
                    TimeZoneInfo.Local)
        };

    private static IRiskIndexService Service() => DashboardVendorReads.Service(Program.ServiceProvider);
}
