using System;
using System.Collections.Generic;
using System.Linq;
using GUIClient.Models.Dashboard;
using GUIClient.Tools.Dashboard;
using JetBrains.Annotations;
using Xunit;
using static GUIClient.Tests.Tools.Dashboard.DashboardTestSupport;

namespace GUIClient.Tests.Tools.Dashboard;

/// <summary>
/// T453 (S61 §6.1): panels flow left to right in layout order and wrap when the next one does not fit; 12 columns from
/// 1100 px, 6 from 700 px (spans limited to 6), one below. The stored layout never changes with the width.
/// </summary>
[TestSubject(typeof(DashboardFlowLayout))]
public class DashboardFlowLayoutTest
{
    private static DashboardFlow Pack(int columns, params (int Col, int Row)[] sizes) =>
        DashboardFlowLayout.Pack(sizes.Select(s => new DashboardPanelSize(s.Col, s.Row)).ToList(), columns);

    private static (int Row, int Column, int ColSpan, int RowSpan)[] Cells(DashboardFlow flow) =>
        flow.Placements.Select(p => (p.Row, p.Column, p.ColSpan, p.RowSpan)).ToArray();

    [Theory]
    [InlineData(1920, 12)]
    [InlineData(1100, 12)]
    [InlineData(1099.9, 6)]
    [InlineData(700, 6)]
    [InlineData(699.9, 1)]
    [InlineData(320, 1)]
    [InlineData(0, 1)]
    [InlineData(-10, 1)]
    [InlineData(double.PositiveInfinity, 12)]
    [InlineData(double.NaN, 1)]
    public void TestTheColumnCountFollowsTheUsableWidth(double width, int columns)
    {
        Assert.Equal(columns, DashboardFlowLayout.ColumnsForWidth(width));
    }

    [Theory]
    [InlineData(3, 12, 3)]
    [InlineData(12, 12, 12)]
    [InlineData(3, 6, 3)]
    [InlineData(4, 6, 4)]
    [InlineData(6, 6, 6)]
    [InlineData(8, 6, 6)]
    [InlineData(12, 6, 6)]
    [InlineData(12, 1, 1)]
    [InlineData(3, 1, 1)]
    [InlineData(0, 12, 1)]
    public void TestASpanIsLimitedToTheGrid(int colSpan, int columns, int effective)
    {
        Assert.Equal(effective, DashboardFlowLayout.EffectiveColSpan(colSpan, columns));
    }

    [Fact]
    public void TestTodaysFourPanelsMakeTheTwoByTwoGridAtTwelveColumns()
    {
        var flow = DashboardFlowLayout.Pack(DefaultDashboardLayout.Factory(Global(ModulesOnly())), 12);

        Assert.Equal([(0, 0, 6, 2), (0, 6, 6, 2), (2, 0, 6, 2), (2, 6, 6, 2)], Cells(flow));
        Assert.Equal(4, flow.RowCount);
        Assert.Equal(12, flow.Columns);
    }

    [Fact]
    public void TestAPanelWrapsOnlyWhenItDoesNotFit()
    {
        var flow = Pack(12, (3, 1), (6, 1), (3, 1), (6, 1), (8, 1), (4, 1), (4, 1));

        Assert.Equal([(0, 0, 3, 1), (0, 3, 6, 1), (0, 9, 3, 1), (1, 0, 6, 1), (2, 0, 8, 1), (2, 8, 4, 1), (3, 0, 4, 1)], Cells(flow));
        Assert.Equal(4, flow.RowCount);
    }

    [Fact]
    public void TestALineIsAsTallAsItsTallestPanel()
    {
        var flow = Pack(12, (6, 2), (6, 1), (12, 1), (4, 3), (4, 1), (4, 2));

        Assert.Equal([(0, 0, 6, 2), (0, 6, 6, 1), (2, 0, 12, 1), (3, 0, 4, 3), (3, 4, 4, 1), (3, 8, 4, 2)], Cells(flow));
        Assert.Equal(6, flow.RowCount);
    }

    [Fact]
    public void TestAtSixColumnsWideSpansAreLimitedAndTheLinesReflow()
    {
        var flow = Pack(6, (3, 1), (6, 1), (3, 1), (12, 2), (8, 1), (4, 1));

        Assert.Equal([(0, 0, 3, 1), (1, 0, 6, 1), (2, 0, 3, 1), (3, 0, 6, 2), (5, 0, 6, 1), (6, 0, 4, 1)], Cells(flow));
        Assert.Equal(7, flow.RowCount);
    }

    [Fact]
    public void TestAtOneColumnEveryPanelHasItsOwnLineAndKeepsItsHeight()
    {
        var flow = Pack(1, (6, 2), (3, 1), (12, 3));

        Assert.Equal([(0, 0, 1, 2), (2, 0, 1, 1), (3, 0, 1, 3)], Cells(flow));
        Assert.Equal(6, flow.RowCount);
    }

    [Fact]
    public void TestTheFactoryHighlightsFillTheFirstLineAtTwelveAndSplitAtSix()
    {
        var layout = DefaultDashboardLayout.Factory(Global(Everything(), connection: "3"));

        var wide = DashboardFlowLayout.PackForWidth(layout, 1280);
        var medium = DashboardFlowLayout.PackForWidth(layout, 900);

        Assert.Equal([(0, 0), (0, 3), (0, 9), (1, 0), (1, 6), (2, 0), (2, 6), (4, 0), (4, 6)],
            wide.Placements.Select(p => (p.Row, p.Column)));
        Assert.Equal([(0, 0), (1, 0), (2, 0), (3, 0), (4, 0), (5, 0), (7, 0), (9, 0), (11, 0)],
            medium.Placements.Select(p => (p.Row, p.Column)).Take(9));
        Assert.Equal((0, 3), (medium.Placements[0].Column, medium.Placements[0].ColSpan));
        Assert.Equal((2, 3), (medium.Placements[2].Row, medium.Placements[2].ColSpan));
    }

    [Fact]
    public void TestPackingAtAnyWidthLeavesTheStoredLayoutAsItWas()
    {
        var layout = DefaultDashboardLayout.Factory(Global(Everything(), connection: "3"));
        var copy = layout with { };

        foreach (var width in new[] { 1600.0, 900, 400 })
            DashboardFlowLayout.PackForWidth(layout, width);

        Assert.Equal(copy, layout);
        Assert.Equal([3, 6, 3, 6, 6, 6, 6, 6, 6], layout.Panels.Select(p => p.ColSpan));
    }

    [Fact]
    public void TestAnEmptyLayoutHasNoHeight()
    {
        var flow = DashboardFlowLayout.Pack(DashboardLayout.Empty, 12);

        Assert.Empty(flow.Placements);
        Assert.Equal(0, flow.RowCount);
    }

    [Fact]
    public void TestSpansOutsideTheRulesArePackedWithinTheGrid()
    {
        var flow = Pack(12, (0, 0), (99, 9));

        Assert.Equal([(0, 0, 1, 1), (1, 0, 12, 3)], Cells(flow));
        Assert.Equal(4, flow.RowCount);
    }

    [Fact]
    public void TestAGridNeedsAtLeastOneColumn()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => DashboardFlowLayout.Pack([new DashboardPanelSize(3, 1)], 0));
    }

    public static TheoryData<int> ColumnCounts => new() { 12, 6, 1 };

    /// <summary>At every width: no overlap, inside the grid, reading order is layout order, and a wrap only when needed.</summary>
    [Theory]
    [MemberData(nameof(ColumnCounts))]
    public void TestThePackingInvariantsHoldForManyLayouts(int columns)
    {
        var generator = new Lcg(9001 + columns);
        for (var round = 0; round < 300; round++)
        {
            var sizes = Enumerable.Range(0, generator.Next(25))
                .Select(_ => new DashboardPanelSize(DashboardLayoutRules.ColSpans[generator.Next(5)], 1 + generator.Next(3)))
                .ToList();

            var flow = DashboardFlowLayout.Pack(sizes, columns);

            Assert.Equal(sizes.Count, flow.Placements.Count);
            for (var i = 0; i < flow.Placements.Count; i++)
            {
                var placement = flow.Placements[i];
                Assert.Equal(i, placement.Index);
                Assert.InRange(placement.Column, 0, columns - 1);
                Assert.True(placement.ColumnEnd <= columns);
                Assert.Equal(Math.Min(sizes[i].ColSpan, columns), placement.ColSpan);
                Assert.Equal(sizes[i].RowSpan, placement.RowSpan);
                Assert.True(placement.RowEnd <= flow.RowCount);
                for (var j = 0; j < i; j++) Assert.False(placement.Overlaps(flow.Placements[j]));

                if (i == 0) continue;
                var previous = flow.Placements[i - 1];
                if (placement.Row == previous.Row)
                    Assert.Equal(previous.ColumnEnd, placement.Column);
                else
                {
                    Assert.True(placement.Row > previous.Row);
                    Assert.Equal(0, placement.Column);
                    Assert.True(previous.ColumnEnd + placement.ColSpan > columns, "wrapped although the panel fitted");
                }
            }
        }
    }

    /// <summary>A small deterministic generator, so a failing round is reproducible.</summary>
    internal sealed class Lcg(int seed)
    {
        private ulong _state = (ulong)seed * 6364136223846793005UL + 1442695040888963407UL;

        public int Next(int bound)
        {
            _state = _state * 6364136223846793005UL + 1442695040888963407UL;
            return bound <= 0 ? 0 : (int)((_state >> 33) % (ulong)bound);
        }
    }
}
