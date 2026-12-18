using System.Collections.Generic;
using GUIClient.Tools.Dashboard;
using JetBrains.Annotations;
using Xunit;

namespace GUIClient.Tests.Tools.Dashboard;

/// <summary>T455 (S61 §6.4): "Risks over time" reads the window its entry names, 90 days when it names none.</summary>
[TestSubject(typeof(RisksOverTimeWindow))]
public class RisksOverTimeWindowTest
{
    [Theory]
    [InlineData("30", 30)]
    [InlineData("90", 90)]
    [InlineData("365", 365)]
    [InlineData(null, 90)]
    [InlineData("", 90)]
    [InlineData("0", 90)]
    [InlineData("-30", 90)]
    [InlineData("a month", 90)]
    public void TestTheWindowIsTheSettingOrNinetyDays(string? value, int days)
    {
        var settings = new Dictionary<string, string?> { ["windowDays"] = value };

        Assert.Equal(days, RisksOverTimeWindow.Days(settings));
    }

    [Fact]
    public void TestWithoutTheSettingTheWindowIsTodaysNinetyDays()
    {
        Assert.Equal(RisksOverTimeWindow.DefaultDays, RisksOverTimeWindow.Days(new Dictionary<string, string?>()));
        Assert.Equal(90, RisksOverTimeWindow.DefaultDays);
    }

    /// <summary>Today's chart opened its date axis past the first 20 days; another window shows every day it reads.</summary>
    [Theory]
    [InlineData(90, 20)]
    [InlineData(30, 0)]
    [InlineData(365, 0)]
    public void TestTheAxisStartsWhereTodaysChartDidOnlyForTodaysWindow(int days, int start)
    {
        Assert.Equal(start, RisksOverTimeWindow.AxisStart(days));
    }
}
