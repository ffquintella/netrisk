using System;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using GUIClient.Tools.Plugins;
using GUIClient.Tools.RiskIndex;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Avalonia;
using LiveChartsCore.SkiaSharpView.Painting;
using Model.Plugins;

namespace GUIClient.Views.Plugins;

/// <summary>
/// A plugin's chart (S79 D4.2, T618): turns <see cref="PluginChartData"/> into LiveCharts series, whose colours are theme
/// tokens only <see cref="ChartPalette"/> resolves, and repaints when the answer or the theme changes.
/// </summary>
public partial class PluginChartView : UserControl
{
    private readonly CartesianChart _lines;
    private readonly PieChart _slices;
    private PluginChartState? _shown;

    public PluginChartView()
    {
        AvaloniaXamlLoader.Load(this);
        _lines = this.FindControl<CartesianChart>("Lines")!;
        _slices = this.FindControl<PieChart>("Slices")!;
        DataContextChanged += (_, _) => Follow(DataContext as PluginChartState);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ChartPalette.Current.Changed += OnThemeChanged;
        Follow(DataContext as PluginChartState);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ChartPalette.Current.Changed -= OnThemeChanged;
        Follow(null);
        base.OnDetachedFromVisualTree(e);
    }

    private void Follow(PluginChartState? chart)
    {
        if (_shown is not null) _shown.PropertyChanged -= OnChartChanged;
        _shown = chart;
        if (_shown is null) return;

        _shown.PropertyChanged += OnChartChanged;
        Draw(_shown.Data);
    }

    private void OnChartChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PluginChartState.Data) && _shown is { } chart) Draw(chart.Data);
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        if (_shown is { } chart) Draw(chart.Data);
    }

    private void Draw(PluginChartData data)
    {
        var palette = ChartPalette.Current;
        var text = new SolidColorPaint(palette.Axis);
        var pie = data.Kind == PluginUiChartKind.Pie;
        _slices.IsVisible = pie;
        _lines.IsVisible = !pie;

        if (pie)
        {
            _slices.LegendTextPaint = text;
            _slices.Series = data.Series.Select(ISeries (s) => new PieSeries<double?>
            {
                Name = s.Name, Values = s.Values, Fill = new SolidColorPaint(palette.Resolve(s.ColorToken))
            }).ToArray();
            return;
        }

        _lines.LegendTextPaint = text;
        _lines.Series = data.Series.Select(ISeries (s) => data.Kind == PluginUiChartKind.Line
            ? new LineSeries<double?>
            {
                Name = s.Name, Values = s.Values, Fill = null, LineSmoothness = 0, GeometrySize = 5,
                Stroke = new SolidColorPaint(palette.Resolve(s.ColorToken), 2),
                GeometryStroke = new SolidColorPaint(palette.Resolve(s.ColorToken), 2),
                GeometryFill = new SolidColorPaint(palette.Resolve(s.ColorToken))
            }
            : new ColumnSeries<double?>
            {
                Name = s.Name, Values = s.Values, Fill = new SolidColorPaint(palette.Resolve(s.ColorToken))
            }).ToArray();
        _lines.XAxes = [new Axis { Labels = data.Labels.ToList(), LabelsPaint = text, TextSize = 11, MinStep = 1 }];
        _lines.YAxes = [new Axis { LabelsPaint = text, TextSize = 11, SeparatorsPaint = new SolidColorPaint(palette.Grid, 1) }];
    }
}
