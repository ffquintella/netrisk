using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Contracts.Extensions;
using Contracts.Importers;
using JetBrains.Annotations;
using Model.Plugins;
using ServerServices.Plugins.Extensions;
using ServerServices.Plugins.Manifest;
using Xunit;

namespace ServerServices.Tests.Plugins;

/// <summary>T616 (S79 D4.2, D4.6 step 5): what the host keeps of a plugin's answer.</summary>
[TestSubject(typeof(PluginQueryResultProjection))]
public class PluginQueryResultProjectionTest
{
    private static readonly DateTime Day = new(2026, 3, 1, 12, 0, 0, DateTimeKind.Utc);

    private static PluginLocalizedText Label(string text, string? portuguese = null) =>
        new(text, portuguese is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["pt-BR"] = portuguese });

    private static PluginManifestComponent Component(string kind, IReadOnlyList<PluginManifestColumn>? columns = null,
        IReadOnlyList<PluginManifestMetric>? metrics = null, bool opens = false) =>
        new("c", kind, null, "s", null, [], columns ?? [], metrics ?? [], opens ? new PluginManifestRowAction("w", "id") : null,
            kind == "chart" ? "bar" : null, null, null);

    private static PluginManifestComponent Table(string format, bool opens = false) =>
        Component("table", [new PluginManifestColumn("k", Label("K"), format)], opens: opens);

    private static PluginQueryResultView Project(PluginQueryResult result, params PluginManifestComponent[] components) =>
        PluginQueryResultProjection.Project(result, components, CultureInfo.GetCultureInfo("pt-BR"));

    private static PluginRow Row(PluginValue value, string? action = null) =>
        new() { Values = new Dictionary<string, PluginValue> { ["k"] = value }, ActionValue = action };

    private static readonly PluginQueryResult Everything = new()
    {
        Rows = [Row("a")], Row = [new PluginDetailField { Label = "L", Value = "v" }],
        Metrics = [new PluginMetric { Key = "m", Label = "M", Value = 1 }],
        Series = [new PluginSeries { Name = "S", Points = [new PluginPoint { Label = "p", Value = 1 }] }]
    };

    [Theory]
    [InlineData("table", true, false, false, false)]
    [InlineData("detail", false, true, false, false)]
    [InlineData("metrics", false, false, true, false)]
    [InlineData("chart", false, false, false, true)]
    public void OnlyThePartTheComponentDrawsIsKept(string kind, bool rows, bool row, bool metrics, bool series)
    {
        var view = Project(Everything, kind == "table" ? Table("text") : Component(kind));

        Assert.Equal((rows, row, metrics, series), (view.Rows is not null, view.Row is not null, view.Metrics is not null, view.Series is not null));
    }

    [Fact]
    public void ASourceTwoComponentsDrawKeepsBothParts()
    {
        var view = Project(Everything, Table("text"), Component("metrics"));

        Assert.Single(view.Rows!);
        Assert.Single(view.Metrics!);
    }

    /// <summary>What the source draws and the plugin did not answer is empty, not missing: the window says "nothing found".</summary>
    [Fact]
    public void APartThatWasNotAnsweredIsEmpty() => Assert.Empty(Project(new PluginQueryResult(), Table("text")).Rows!);

    public static TheoryData<string> Formats => new(Enum.GetNames<PluginUiFormat>().Select(n => n.ToLowerInvariant()));

    /// <summary>Each format reads its own member; a value of every other kind is left out and never converted.</summary>
    [Theory]
    [MemberData(nameof(Formats))]
    public void EachFormatReadsOnlyItsOwnKindOfValue(string format)
    {
        PluginValue[] values = ["a text", 40, Day, true, NormalizedSeverity.High];
        var expected = format switch
        {
            "text" or "status" => 0,
            "number" or "percent" => 1,
            "date" or "datetime" => 2,
            "boolean" => 3,
            _ => 4
        };

        for (var i = 0; i < values.Length; i++)
        {
            var value = Project(new PluginQueryResult { Rows = [Row(values[i])] }, Table(format)).Rows!.Single().Values.GetValueOrDefault("k");
            if (i != expected)
            {
                Assert.Null(value);
                continue;
            }

            Assert.NotNull(value);
            Assert.Equal(1, new object?[] { value.Text, value.Number, value.Date, value.Flag, value.Severity }.Count(m => m is not null));
        }
    }

    [Fact]
    public void AStatusHasAToneAndNothingElseDoes()
    {
        var toned = new PluginValue { Text = "Open", Tone = PluginTone.Danger };

        Assert.Equal(PluginUiTone.Danger, PluginQueryResultProjection.Value(toned, PluginUiFormat.Status)!.Tone);
        Assert.Equal(PluginUiTone.Neutral, PluginQueryResultProjection.Value("Open", PluginUiFormat.Status)!.Tone);
        Assert.Null(PluginQueryResultProjection.Value(toned, PluginUiFormat.Text)!.Tone);
        Assert.Equal(PluginUiTone.Neutral,
            PluginQueryResultProjection.Value(new PluginValue { Text = "Open", Tone = (PluginTone)99 }, PluginUiFormat.Status)!.Tone);
    }

    [Fact]
    public void AValueOutsideItsRangeIsLeftOut()
    {
        Assert.Null(PluginQueryResultProjection.Value(double.NaN, PluginUiFormat.Number));
        Assert.Null(PluginQueryResultProjection.Value(double.PositiveInfinity, PluginUiFormat.Percent));
        Assert.Null(PluginQueryResultProjection.Value((NormalizedSeverity)9, PluginUiFormat.Severity));
        Assert.Null(PluginQueryResultProjection.Value("\u200B\u202E", PluginUiFormat.Text));
        Assert.Null(PluginQueryResultProjection.Value(null, PluginUiFormat.Text));
    }

    [Fact]
    public void ADateIsUtc()
    {
        var unspecified = DateTime.SpecifyKind(Day, DateTimeKind.Unspecified);

        Assert.Equal((Day, DateTimeKind.Utc), Read(unspecified));
        Assert.Equal((Day, DateTimeKind.Utc), Read(Day.ToLocalTime()));

        static (DateTime, DateTimeKind) Read(DateTime value)
        {
            var date = PluginQueryResultProjection.Value(value, PluginUiFormat.DateTime)!.Date!.Value;
            return (date, date.Kind);
        }
    }

    [Fact]
    public void EveryTextIsCleanedAndCut()
    {
        const string dirty = "a\u202Eb\r\nc";
        var view = Project(new PluginQueryResult
        {
            Message = dirty + new string('m', 1000), Rows = [Row(dirty)],
            Row = [new PluginDetailField { Label = dirty, Value = dirty }, new PluginDetailField { Label = "\u200B", Value = "dropped" }],
            Metrics = [new PluginMetric { Key = "m", Label = dirty, Value = 1 }],
            Series = [new PluginSeries { Name = dirty, Points = [new PluginPoint { Label = dirty, Value = 1 }] }]
        }, Table("text"), Component("detail"), Component("metrics"), Component("chart"));

        Assert.Equal(PluginManifestReader.HelpCap, view.Message!.Length);
        Assert.StartsWith("ab c", view.Message);
        Assert.Equal("ab c", view.Rows![0].Values["k"].Text);
        Assert.Equal(("ab c", "ab c"), (Assert.Single(view.Row!).Label, view.Row![0].Value!.Text));
        Assert.Equal("ab c", view.Metrics![0].Label);
        Assert.Equal(("ab c", "ab c"), (view.Series![0].Name, view.Series[0].Points[0].Label));
    }

    /// <summary>An id is passed on as it is or not at all: cut or cleaned, it would name another record.</summary>
    [Fact]
    public void ARowsActionValueIsKeptWholeOrDropped()
    {
        Assert.Equal("42", Action("42", opens: true));
        Assert.Null(Action("42", opens: false));
        Assert.Null(Action("4\u200B2", opens: true));
        Assert.Null(Action(new string('4', PluginQueryInput.MaxValueLength + 1), opens: true));
        Assert.Null(Action("", opens: true));

        static string? Action(string value, bool opens) =>
            Project(new PluginQueryResult { Rows = [Row("a", value)] }, Table("text", opens)).Rows![0].ActionValue;
    }

    /// <summary>The administrator approved the declared labels, so the plugin does not rename them while running.</summary>
    [Fact]
    public void DeclaredMetricsKeepTheirLabelOrderAndToneAndAdmitNoOther()
    {
        var component = Component("metrics", metrics:
        [
            new PluginManifestMetric("first", Label("First", "Primeira"), "warning"), new PluginManifestMetric("second", Label("Second"), null),
            new PluginManifestMetric("silent", Label("Silent"), null)
        ]);

        var metrics = Project(new PluginQueryResult
        {
            Metrics =
            [
                new PluginMetric { Key = "second", Label = "Renamed", Value = 2, Tone = PluginTone.Danger },
                new PluginMetric { Key = "first", Label = "Renamed", Value = 40, IsPercent = true },
                new PluginMetric { Key = "other", Label = "Not declared", Value = 3 }
            ]
        }, component).Metrics!;

        Assert.Equal(["Primeira", "Second"], metrics.Select(m => m.Label));
        Assert.Equal([PluginUiTone.Warning, PluginUiTone.Danger], metrics.Select(m => m.Tone));
        Assert.Equal((40d, true), (metrics[0].Value, metrics[0].IsPercent));
    }

    [Fact]
    public void UndeclaredMetricsAreNamedByThePluginUpToTheCap()
    {
        var view = Project(new PluginQueryResult
        {
            Metrics = Enumerable.Range(0, 9).Select(i => new PluginMetric { Key = $"m{i}", Label = i == 0 ? null : $"M{i}", Value = i }).ToList()
        }, Component("metrics"));

        // The first has no label, so there is nothing to call it; the ninth is over the cap.
        Assert.Equal(["M1", "M2", "M3", "M4", "M5", "M6", "M7"], view.Metrics!.Select(m => m.Label));
        Assert.True(view.Truncated);
    }

    [Fact]
    public void AnAnswerOverTheSizeCapIsCut()
    {
        var long500 = new string('x', PluginManifestReader.DescriptionCap);
        var columns = Enumerable.Range(0, 12).Select(i => new PluginManifestColumn($"k{i}", Label("K"), "text")).ToList();
        var values = columns.ToDictionary(c => c.Key, _ => (PluginValue)long500);

        var view = Project(new PluginQueryResult { Rows = Enumerable.Repeat(new PluginRow { Values = values }, 1000).ToList() },
            Component("table", columns));

        Assert.True(view.Truncated);
        Assert.InRange(view.Rows!.Count, 100, 999);
        Assert.True(JsonSerializer.SerializeToUtf8Bytes(view, JsonSerializerOptions.Web).Length <= PluginQueryResultProjection.MaxBytes + 1024);
    }

    [Fact]
    public void ChartsAndDetailsAreCappedToo()
    {
        var point = new PluginPoint { Label = "p", Value = 1 };
        var view = Project(new PluginQueryResult
        {
            Series = Enumerable.Range(0, 7).Select(i => new PluginSeries { Name = $"S{i}", Points = Enumerable.Repeat(point, 400).ToList() }).ToList(),
            Row = Enumerable.Range(0, 41).Select(i => new PluginDetailField { Label = $"L{i}", Value = i }).ToList()
        }, Component("chart"), Component("detail"));

        Assert.True(view.Truncated);
        Assert.Equal(PluginQueryResultProjection.MaxSeries, view.Series!.Count);
        Assert.Equal(PluginQueryResultProjection.MaxRows, view.Series.Sum(s => s.Points.Count));
        Assert.Equal(PluginQueryResultProjection.MaxDetailFields, view.Row!.Count);
    }

    [Fact]
    public void ANumberThatIsNoneIsNotAPoint()
    {
        var view = Project(new PluginQueryResult
        {
            Series = [new PluginSeries { Name = "S", Points = [new PluginPoint { Label = "a", Value = double.NaN }, new PluginPoint { Label = "b", Value = 2 }] }]
        }, Component("chart"));

        Assert.Equal(["b"], view.Series![0].Points.Select(p => p.Label));
    }
}
