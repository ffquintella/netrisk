using System;
using System.Collections.Generic;
using GUIClient.Models.Dashboard;
using GUIClient.Tools.Dashboard;
using JetBrains.Annotations;
using Xunit;

namespace GUIClient.Tests.Tools.Dashboard;

/// <summary>
/// T456 (S61 §6.2): dragging a panel by its title band — a press only in the mode, a start distance so a click stays a
/// click, the mark following the pointer, exactly one editor move per drop, and nothing on Escape or outside the grid.
/// </summary>
[TestSubject(typeof(DashboardPanelDrag))]
public class DashboardPanelDragTest
{
    private const double Width = 1190;
    private const double Spacing = 10;

    private sealed class RecordingTarget : IDashboardPanelDragTarget
    {
        public bool CanDrag { get; set; } = true;

        public List<(string PanelId, int InsertionIndex)> Moves { get; } = [];

        public void MoveToInsertionPoint(string panelId, int insertionIndex) => Moves.Add((panelId, insertionIndex));
    }

    /// <summary>Today's four panels on a wide screen: two rows of two, 590 × 370 each, 10 apart.</summary>
    private static readonly DashboardGridArrangement Grid =
        DashboardGridGeometry.Arrange([new DashboardPanelSize(6, 2), new DashboardPanelSize(6, 2), new DashboardPanelSize(6, 2),
            new DashboardPanelSize(6, 2)], Width, 180, Spacing);

    private static (RecordingTarget Target, DashboardPanelDrag Drag) Create()
    {
        var target = new RecordingTarget();
        return (target, new DashboardPanelDrag(target));
    }

    private static void Move(DashboardPanelDrag drag, double x, double y) => drag.Move(Grid, Width, Spacing, x, y);

    private static bool Release(DashboardPanelDrag drag, double x, double y) => drag.Release(Grid, Width, Spacing, x, y);

    [Fact]
    public void TestOutsideTheModeAPressStartsNothing()
    {
        var (target, drag) = Create();
        target.CanDrag = false;

        Assert.False(drag.Press("p1", 100, 10));
        Move(drag, 900, 500);

        Assert.False(drag.IsPressed);
        Assert.False(drag.IsDragging);
        Assert.False(Release(drag, 900, 500));
        Assert.Empty(target.Moves);
        Assert.Throws<ArgumentException>(() => drag.Press("", 0, 0));
    }

    [Fact]
    public void TestAClickOnTheTitleStaysAClick()
    {
        var (target, drag) = Create();

        Assert.True(drag.Press("p1", 100, 10));
        Move(drag, 102, 12); // under the start distance

        Assert.True(drag.IsPressed);
        Assert.Equal("p1", drag.PanelId);
        Assert.False(drag.IsDragging);
        Assert.False(drag.ShowsMark);
        Assert.False(Release(drag, 102, 12));
        Assert.Empty(target.Moves);
        Assert.False(drag.IsPressed);
    }

    [Fact]
    public void TestTheMarkFollowsThePointerAndTheDropAsksForExactlyOneMove()
    {
        var (target, drag) = Create();
        drag.Press("p1", 100, 10);

        Move(drag, 650, 100); // left half of the second panel
        Assert.True(drag.IsDragging);
        Assert.True(drag.ShowsMark);
        Assert.Equal(1, drag.Insertion!.InsertionIndex);
        Assert.Equal((593d, 0d, 4d, 370d), (drag.MarkX, drag.MarkY, drag.MarkWidth, drag.MarkHeight));

        Move(drag, 1100, 100); // right half of the second panel
        Move(drag, 1100, 500); // right half of the last one
        Assert.Equal(4, drag.Insertion!.InsertionIndex);
        Assert.Empty(target.Moves); // moving never edits

        Assert.True(Release(drag, 1100, 100));
        Assert.Equal([("p1", 2)], target.Moves); // where it was released, not where it last moved
        Assert.False(drag.IsPressed);
        Assert.False(drag.IsDragging);
        Assert.False(drag.ShowsMark);
        Assert.Null(drag.Insertion);
    }

    [Fact]
    public void TestADropOutsideTheGridMovesNothing()
    {
        var (target, drag) = Create();
        drag.Press("p2", 700, 10);

        Move(drag, 700, 900);
        Assert.True(drag.IsDragging);
        Assert.False(drag.ShowsMark);

        Assert.False(Release(drag, 700, 900));
        Assert.Empty(target.Moves);
        Assert.False(drag.IsPressed);
    }

    [Fact]
    public void TestEscapeCancelsAndTheReleaseThatFollowsMovesNothing()
    {
        var (target, drag) = Create();
        Assert.False(drag.Cancel()); // nothing to cancel: Escape goes on to whoever else wants it

        drag.Press("p1", 100, 10);
        Move(drag, 1100, 500);
        var changed = new List<string?>();
        drag.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        Assert.True(drag.Cancel());
        Assert.False(drag.IsPressed);
        Assert.False(drag.ShowsMark);
        Assert.Contains(nameof(DashboardPanelDrag.IsPressed), changed); // the view stops tracking on this
        Assert.Contains(nameof(DashboardPanelDrag.ShowsMark), changed);

        Assert.False(Release(drag, 1100, 500));
        Assert.Empty(target.Moves);
    }

    [Fact]
    public void TestAModeThatEndsUnderTheDragCancelsIt()
    {
        var (target, drag) = Create();
        drag.Press("p1", 100, 10);
        Move(drag, 1100, 500);

        target.CanDrag = false; // saved, cancelled or signed out meanwhile
        Move(drag, 1100, 520);
        Assert.False(drag.IsPressed);

        target.CanDrag = true;
        Assert.True(drag.Press("p1", 100, 10));
        Move(drag, 1100, 500);
        Assert.True(drag.IsDragging);
        target.CanDrag = false;
        Assert.False(Release(drag, 1100, 500));
        Assert.Empty(target.Moves);
    }

    [Fact]
    public void TestTheDraggedFlagIsAnnouncedWhenTheDragStarts()
    {
        var (_, drag) = Create();
        var changed = new List<string?>();
        drag.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        drag.Press("p1", 100, 10);
        Move(drag, 650, 100);

        Assert.Contains(nameof(DashboardPanelDrag.IsDragging), changed); // the view dims the panel on this
        Assert.Contains(nameof(DashboardPanelDrag.MarkX), changed);
        Assert.Throws<ArgumentNullException>(() => new DashboardPanelDrag(null!));
    }
}
