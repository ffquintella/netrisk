using System;
using System.Globalization;
using System.Linq;
using GUIClient.Tools.Plugins;
using JetBrains.Annotations;
using Model.Plugins;
using Xunit;

namespace GUIClient.Tests.Tools.Plugins;

/// <summary>T618 (S79 D4.2): a plugin sends typed values; the host writes them, in the user's culture and time zone.</summary>
[TestSubject(typeof(PluginCellFormatter))]
public class PluginCellFormatterTest
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(-3), "test", "test");

    private static PluginTextContext Context(string culture = "en-US") => new(key => $"[{key}]", new CultureInfo(culture, false), Zone);

    private static string Text(PluginUiFormat format, PluginValueView? value, string culture = "en-US") =>
        PluginCellFormatter.Format(format, value, Context(culture)).Text;

    [Theory]
    [InlineData("en-US", "1,234.5", "40%", "1/2/2026")]
    [InlineData("pt-BR", "1.234,5", "40%", "02/01/2026")]
    public void NumbersAndDatesFollowTheUsersCulture(string culture, string number, string percent, string date)
    {
        Assert.Equal(number, Text(PluginUiFormat.Number, new PluginValueView { Number = 1234.5 }, culture));
        Assert.Equal(percent, Text(PluginUiFormat.Percent, new PluginValueView { Number = 40 }, culture));
        Assert.Equal(date, Text(PluginUiFormat.Date, new PluginValueView { Date = new DateTime(2026, 1, 2) }, culture));
    }

    /// <summary>A date is the day the plugin meant wherever the user is; a time is told in the user's zone.</summary>
    [Fact]
    public void OnlyATimeMovesToTheUsersZone()
    {
        var midnight = new PluginValueView { Date = new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc) };

        Assert.Equal("02/01/2026", Text(PluginUiFormat.Date, midnight, "pt-BR"));
        Assert.Equal("01/01/2026 21:00", Text(PluginUiFormat.DateTime, midnight, "pt-BR"));
    }

    [Fact]
    public void ABooleanAndASeverityAreTheHostsWords()
    {
        Assert.Equal("[Yes]", Text(PluginUiFormat.Boolean, new PluginValueView { Flag = true }));
        Assert.Equal("[No]", Text(PluginUiFormat.Boolean, new PluginValueView { Flag = false }));

        var critical = PluginCellFormatter.Format(PluginUiFormat.Severity, new PluginValueView { Severity = 4 }, Context());
        Assert.Equal(("[FilterHelperSeverityCritical]", "s4", true), (critical.Text, critical.SeverityClass, critical.IsSeverity));
    }

    [Fact]
    public void AStatusCarriesItsToneAndNothingElseDoes()
    {
        var toned = new PluginValueView { Text = "Late", Tone = PluginUiTone.Danger };

        Assert.Equal("danger", PluginCellFormatter.Format(PluginUiFormat.Status, toned, Context()).IconClass);
        Assert.False(PluginCellFormatter.Format(PluginUiFormat.Text, toned, Context()).HasIcon);
        Assert.False(PluginCellFormatter.Format(PluginUiFormat.Status, new PluginValueView { Text = "On time" }, Context()).HasIcon);
    }

    /// <summary>What reads like a format string or markup is shown as it came.</summary>
    [Theory]
    [InlineData("{0:C} %s <b>x</b>")]
    [InlineData("[url](https://app.example.com)")]
    public void TextIsShownAsItCame(string text) => Assert.Equal(text, Text(PluginUiFormat.Text, new PluginValueView { Text = text }));

    [Fact]
    public void AValueOfAnotherKindOrNoneDrawsEmpty()
    {
        Assert.All(Enum.GetValues<PluginUiFormat>(), format =>
        {
            Assert.Equal(string.Empty, Text(format, null));
            Assert.Equal(string.Empty, Text(format, new PluginValueView()));
        });
        Assert.Equal(string.Empty, Text(PluginUiFormat.Number, new PluginValueView { Text = "12" }));
        Assert.Equal(string.Empty, Text(PluginUiFormat.Severity, new PluginValueView { Severity = 9 }));
        Assert.Equal(string.Empty, Text((PluginUiFormat)99, new PluginValueView { Text = "x" }));
    }

    [Fact]
    public void AColumnSortsByItsValueAndNotByItsText()
    {
        PluginTableRow Row(double? value) => new([PluginCellFormatter.Format(PluginUiFormat.Number,
            new PluginValueView { Number = value }, Context())], null);
        var rows = new[] { Row(10), Row(null), Row(9), Row(100) };

        var sorted = rows.OrderBy(r => r, new PluginRowComparer(0, CultureInfo.InvariantCulture)).Select(r => r.Cells[0].Text);

        Assert.Equal(["", "9", "10", "100"], sorted);
    }

    [Fact]
    public void TextSortsWithoutRegardToCase()
    {
        PluginTableRow Row(string value) => new([PluginCellFormatter.Format(PluginUiFormat.Text,
            new PluginValueView { Text = value }, Context())], null);
        var comparer = new PluginRowComparer(0, CultureInfo.InvariantCulture);

        Assert.True(comparer.Compare(Row("alpha"), Row("Beta")) < 0);
        Assert.Equal(0, comparer.Compare(Row("alpha"), Row("ALPHA")));
    }
}
