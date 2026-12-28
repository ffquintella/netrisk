using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using GUIClient.Tools.Plugins;
using JetBrains.Annotations;
using Model.Plugins;
using Xunit;

namespace GUIClient.Tests.Tools.Plugins;

/// <summary>T618 (S79 D4.2): how a plugin's series become a chart in the host's palette.</summary>
[TestSubject(typeof(PluginChartData))]
public class PluginChartDataTest
{
    private static PluginSeriesView Series(string name, params (string Label, double Value)[] points) => new()
    {
        Name = name, Points = points.Select(p => new PluginPointView { Label = p.Label, Value = p.Value }).ToList()
    };

    private static string Tokens([CallerFilePath] string thisFile = "") => File.ReadAllText(Path.GetFullPath(
        Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "..", "..", "GUIClient", "Styles", "Tokens.axaml")));

    [Fact]
    public void SeriesShareTheirLabelsAndAMissingPointIsAGap()
    {
        var chart = PluginChartData.Build(PluginUiChartKind.Line, [Series("a", ("jan", 1), ("feb", 2)), Series("b", ("feb", 5), ("mar", 6))],
            "Other");

        Assert.Equal(["jan", "feb", "mar"], chart.Labels);
        Assert.Equal([1d, 2d, null], chart.Series[0].Values);
        Assert.Equal([null, 5d, 6d], chart.Series[1].Values);
        Assert.False(chart.IsEmpty);
    }

    [Fact]
    public void APieDrawsItsFirstSeriesLargestSliceFirst()
    {
        var chart = PluginChartData.Build(PluginUiChartKind.Pie,
            [Series("a", ("small", 1), ("large", 9), ("none", 0), ("below", -4)), Series("ignored", ("x", 5))], "Other");

        Assert.Equal(["large", "small"], chart.Series.Select(s => s.Name));
        Assert.All(chart.Series, s => Assert.Single(s.Values));
    }

    [Fact]
    public void SlicesThePaletteHasNoColourForBecomeOne()
    {
        var chart = PluginChartData.Build(PluginUiChartKind.Pie,
            [Series("a", Enumerable.Range(1, 9).Select(i => ($"s{i}", (double)i)).ToArray())], "Other");

        Assert.Equal(["s9", "s8", "s7", "s6", "s5", "Other"], chart.Series.Select(s => s.Name));
        Assert.Equal(1 + 2 + 3 + 4, chart.Series[^1].Values.Single());
    }

    [Fact]
    public void EveryColourIsATokenOfTheTheme()
    {
        var tokens = Tokens();
        var chart = PluginChartData.Build(PluginUiChartKind.Bar, Enumerable.Range(1, 9).Select(i => Series($"s{i}", ("x", i))).ToList(),
            "Other");

        Assert.Equal(PluginChartData.MaxColors, chart.Series.Count);
        Assert.Equal(6, chart.Series.Select(s => s.ColorToken).Distinct(StringComparer.Ordinal).Count());
        Assert.All(chart.Series, s => Assert.Contains($"x:Key=\"{s.ColorToken}\"", tokens));
    }

    [Fact]
    public void NoSeriesOrNoPointIsAnEmptyChart()
    {
        Assert.True(PluginChartData.Build(PluginUiChartKind.Bar, null, "Other").IsEmpty);
        Assert.True(PluginChartData.Build(PluginUiChartKind.Line, [Series("a")], "Other").IsEmpty);
        Assert.True(PluginChartData.Build(PluginUiChartKind.Pie, [Series("a", ("none", 0))], "Other").IsEmpty);
    }

    [Fact]
    public void ALabelGivenTwiceKeepsItsLastPoint()
    {
        var chart = PluginChartData.Build(PluginUiChartKind.Bar, [Series("a", ("jan", 1), ("jan", 3))], "Other");

        Assert.Equal([3d], chart.Series.Single().Values);
    }
}
