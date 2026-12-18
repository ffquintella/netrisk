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

    // --- T456: where a dragged panel would land -------------------------------------------------------------------

    private static DashboardInsertionTarget? At(DashboardGridArrangement grid, double width, double x, double y) =>
        DashboardGridGeometry.InsertionAt(grid, width, 10, x, y);

    [Fact]
    public void TestOnAWideScreenTheSideOfThePanelUnderThePointerIsTheInsertionPoint()
    {
        var grid = DashboardGridGeometry.Arrange([Half, Half, Half, Half], 1190, 180, 10);

        // Left half of the first panel: before it; the mark is kept inside the grid.
        Assert.Equal(new DashboardInsertionTarget(0, new DashboardCellRect(0, 0, 4, 370)), At(grid, 1190, 100, 100));
        // Right half of the first and left half of the second: the same place, the same mark in the gap between them.
        var between = new DashboardInsertionTarget(1, new DashboardCellRect(593, 0, 4, 370));
        Assert.Equal(between, At(grid, 1190, 500, 100));
        Assert.Equal(between, At(grid, 1190, 650, 100));
        Assert.Equal(between, At(grid, 1190, 595, 100)); // in the gap: a tie keeps the earlier panel, after it
        // Right half of the last panel: the end of the layout.
        Assert.Equal(new DashboardInsertionTarget(4, new DashboardCellRect(1186, 380, 4, 370)), At(grid, 1190, 1100, 500));
        Assert.Equal(2, At(grid, 1190, 100, 500)!.InsertionIndex);
    }

    [Fact]
    public void TestTheEmptyEndOfARowIsAfterItsLastPanel()
    {
        // Twelve columns of 90: a 6 and a 4 on the first row, two columns empty, and the next 6 wraps.
        var grid = DashboardGridGeometry.Arrange([new DashboardPanelSize(6, 1), new DashboardPanelSize(4, 1), new DashboardPanelSize(6, 1)],
            1190, 180, 10);

        Assert.Equal(new DashboardInsertionTarget(2, new DashboardCellRect(993, 0, 4, 180)), At(grid, 1190, 1100, 90));
        Assert.Equal(2, At(grid, 1190, 100, 280)!.InsertionIndex);
    }

    [Fact]
    public void TestOnAMediumScreenAPanelThatFillsItsRowTakesTheMarkAboveOrBelow()
    {
        // Six columns: the 12-wide panel fills the first row; two 3-wide share the second.
        var grid = DashboardGridGeometry.Arrange([new DashboardPanelSize(12, 1), new DashboardPanelSize(3, 1), new DashboardPanelSize(3, 1)],
            800, 100, 10);

        Assert.Equal(6, grid.Columns);
        Assert.Equal(new DashboardInsertionTarget(0, new DashboardCellRect(0, 0, 800, 4)), At(grid, 800, 400, 30));
        Assert.Equal(new DashboardInsertionTarget(1, new DashboardCellRect(0, 103, 800, 4)), At(grid, 800, 400, 80));
        Assert.Equal(new DashboardInsertionTarget(2, new DashboardCellRect(398, 110, 4, 100)), At(grid, 800, 500, 150));
    }

    [Fact]
    public void TestOnANarrowScreenTheHeightDecidesAndTheWidthDoesNot()
    {
        var grid = DashboardGridGeometry.Arrange([Half, new DashboardPanelSize(4, 1), new DashboardPanelSize(6, 1)], 400, 100, 10);

        Assert.Equal(1, grid.Columns);
        Assert.Equal(0, At(grid, 400, 390, 50)!.InsertionIndex);
        Assert.Equal(new DashboardInsertionTarget(2, new DashboardCellRect(0, 323, 400, 4)), At(grid, 400, 10, 300));
        Assert.Equal(new DashboardInsertionTarget(3, new DashboardCellRect(0, 426, 400, 4)), At(grid, 400, 200, 425));
    }

    [Theory]
    [InlineData(-1, 10)]
    [InlineData(10, -1)]
    [InlineData(1191, 10)]
    [InlineData(10, 751)]
    [InlineData(double.NaN, 10)]
    [InlineData(10, double.PositiveInfinity)]
    public void TestOutsideTheGridThereIsNoInsertionPoint(double x, double y)
    {
        var grid = DashboardGridGeometry.Arrange([Half, Half, Half, Half], 1190, 180, 10);

        Assert.Null(At(grid, 1190, x, y));
    }

    [Fact]
    public void TestAnEmptyGridHasNoInsertionPointAndBadArgumentsAreRefused()
    {
        var grid = DashboardGridGeometry.Arrange([Half], 1190, 180, 10);

        Assert.Null(At(DashboardGridGeometry.Arrange([], 1190, 180, 10), 1190, 0, 0));
        Assert.Throws<ArgumentNullException>(() => DashboardGridGeometry.InsertionAt(null!, 1190, 10, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => DashboardGridGeometry.InsertionAt(grid, 1190, -1, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => DashboardGridGeometry.InsertionAt(grid, 1190, 10, 0, 0, -1));
    }

    [Fact]
    public void TestAnUnboundedWidthEndsAtTheWidestRow()
    {
        var grid = DashboardGridGeometry.Arrange([Half], 1190, 180, 10);

        // The one panel is then the whole row, so its lower half is after it.
        Assert.Equal(1, At(grid, double.PositiveInfinity, 590, 300)!.InsertionIndex);
        Assert.Null(At(grid, double.PositiveInfinity, 591, 10));
    }
}
