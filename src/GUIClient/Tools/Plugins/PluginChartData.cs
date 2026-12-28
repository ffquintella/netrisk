using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Model.Plugins;

namespace GUIClient.Tools.Plugins;

/// <param name="ColorToken">A theme token of the host's chart palette. A plugin names no colour.</param>
/// <param name="Values">One per label of the chart, null where the series has no point; a slice has exactly one.</param>
public sealed record PluginChartSeries(string Name, string ColorToken, IReadOnlyList<double?> Values);

/// <summary>
/// A chart as the host draws it (S79 D4.2, T618): the plugin's points lined up under shared labels and coloured from the
/// host's palette. A pie draws its first series, largest slice first, and folds what the palette has no colour for into
/// one "other" slice. Pure; proven by <c>PluginChartDataTest</c>.
/// </summary>
public sealed record PluginChartData(PluginUiChartKind Kind, IReadOnlyList<string> Labels, IReadOnlyList<PluginChartSeries> Series)
{
    /// <summary>The colours of the host's palette, <c>NrChartSeries1</c> to <c>NrChartSeries6</c>.</summary>
    public const int MaxColors = 6;

    public bool IsEmpty => Series.Count == 0 || Series.All(s => s.Values.All(v => v is null));

    public static PluginChartData Build(PluginUiChartKind kind, IReadOnlyList<PluginSeriesView>? series, string other)
    {
        var drawn = (series ?? []).Take(MaxColors).ToList();
        return kind == PluginUiChartKind.Pie ? Pie(drawn.FirstOrDefault(), other) : Lines(kind, drawn);
    }

    private static PluginChartData Lines(PluginUiChartKind kind, List<PluginSeriesView> series)
    {
        var labels = series.SelectMany(s => s.Points).Select(p => p.Label).Distinct(StringComparer.Ordinal).ToList();

        return new PluginChartData(kind, labels, series.Select((s, i) =>
        {
            var byLabel = s.Points.GroupBy(p => p.Label, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Last().Value, StringComparer.Ordinal);
            return new PluginChartSeries(s.Name, Token(i),
                labels.Select(l => byLabel.TryGetValue(l, out var value) ? value : (double?)null).ToList());
        }).ToList());
    }

    private static PluginChartData Pie(PluginSeriesView? series, string other)
    {
        // A slice cannot be zero or negative; drawing one would misstate the others.
        var slices = (series?.Points ?? []).Where(p => p.Value > 0).OrderByDescending(p => p.Value)
            .Select(p => (p.Label, p.Value)).ToList();
        if (slices.Count > MaxColors)
            slices = [.. slices.Take(MaxColors - 1), (other, slices.Skip(MaxColors - 1).Sum(p => p.Value))];

        return new PluginChartData(PluginUiChartKind.Pie, slices.Select(s => s.Label).ToList(),
            slices.Select((s, i) => new PluginChartSeries(s.Label, Token(i), [s.Value])).ToList());
    }

    private static string Token(int index) => "NrChartSeries" + (index + 1).ToString(CultureInfo.InvariantCulture);
}
