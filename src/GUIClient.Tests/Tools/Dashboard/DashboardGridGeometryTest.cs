using System;
using GUIClient.Models.Dashboard;
using GUIClient.Tools.Dashboard;
using JetBrains.Annotations;
using Xunit;

namespace GUIClient.Tests.Tools.Dashboard;

/// <summary>T454 (S61 §6.1, §9.1): the rectangles the dashboard grid gives its panels for a width.</summary>
[TestSubject(typeof(DashboardGridGeometry))]
public class DashboardGridGeometryTest
{
    private static readonly DashboardPanelSize Half = new(6, 2);

    [Fact]
    public void TestOnAWideScreenTodaysFourPanelsAreTwoByTwo()
    {
        // 1190 wide, 10 between panels: twelve columns of 90.
        var grid = DashboardGridGeometry.Arrange([Half, Half, Half, Half], 1190, 180, 10);

        Assert.Equal(12, grid.Columns);
        Assert.Equal(new DashboardCellRect(0, 0, 590, 370), grid.Cells[0]);
        Assert.Equal(new DashboardCellRect(600, 0, 590, 370), grid.Cells[1]);
        Assert.Equal(new DashboardCellRect(0, 380, 590, 370), grid.Cells[2]);
        Assert.Equal(new DashboardCellRect(600, 380, 590, 370), grid.Cells[3]);
        Assert.Equal(750, grid.Height);
    }

    [Fact]
    public void TestOnAMediumScreenAWidePanelTakesTheWholeRow()
    {
        // 800 wide: six columns of 125.
        var grid = DashboardGridGeometry.Arrange([new DashboardPanelSize(12, 1), new DashboardPanelSize(3, 1)], 800, 100, 10);

        Assert.Equal(6, grid.Columns);
        Assert.Equal(new DashboardCellRect(0, 0, 800, 100), grid.Cells[0]);
        Assert.Equal(new DashboardCellRect(0, 110, 395, 100), grid.Cells[1]);
        Assert.Equal(210, grid.Height);
    }

    [Fact]
    public void TestOnANarrowScreenPanelsStackInLayoutOrder()
    {
        var grid = DashboardGridGeometry.Arrange([Half, new DashboardPanelSize(4, 1)], 400, 100, 10);

        Assert.Equal(1, grid.Columns);
        Assert.Equal(new DashboardCellRect(0, 0, 400, 210), grid.Cells[0]);
        Assert.Equal(new DashboardCellRect(0, 220, 400, 100), grid.Cells[1]);
        Assert.Equal(320, grid.Height);
    }

    [Fact]
    public void TestAnUnboundedWidthUsesTheFallbackColumn()
    {
        var grid = DashboardGridGeometry.Arrange([Half], double.PositiveInfinity, 100, 0);

        Assert.Equal(12, grid.Columns);
        Assert.Equal(6 * DashboardGridGeometry.FallbackColumnWidth, grid.Cells[0].Width);
    }

    [Fact]
    public void TestNoPanelsHaveNoHeightAndBadSizesAreRefused()
    {
        var grid = DashboardGridGeometry.Arrange([], 1200, 180, 6);

        Assert.Empty(grid.Cells);
        Assert.Equal(0, grid.Height);
        Assert.Throws<ArgumentOutOfRangeException>(() => DashboardGridGeometry.Arrange([Half], 1200, -1, 6));
        Assert.Throws<ArgumentOutOfRangeException>(() => DashboardGridGeometry.Arrange([Half], 1200, 180, -1));
        Assert.Throws<ArgumentNullException>(() => DashboardGridGeometry.Arrange(null!, 1200, 180, 6));
    }
}
