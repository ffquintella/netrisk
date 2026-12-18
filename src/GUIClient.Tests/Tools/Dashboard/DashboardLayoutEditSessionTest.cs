using System.Linq;
using GUIClient.Models.Dashboard;
using GUIClient.Tools.Dashboard;
using JetBrains.Annotations;
using Xunit;
using static GUIClient.Tests.Tools.Dashboard.DashboardTestSupport;
using C = GUIClient.Tools.Dashboard.DashboardPanelCatalog;
using K = GUIClient.Tools.Dashboard.DashboardEditKey;
using Cmd = GUIClient.Tools.Dashboard.DashboardEditCommand;

namespace GUIClient.Tests.Tools.Dashboard;

/// <summary>
/// T453 (S61 §6.2, acceptance criterion 12): every customise operation is reachable from the keyboard — Alt+←/→ moves,
/// Alt+↑/↓ resizes, Delete removes with undo until saved — and the session knows whether leaving would lose changes.
/// </summary>
[TestSubject(typeof(DashboardLayoutEditSession))]
public class DashboardLayoutEditSessionTest
{
    private static string[] Ids(DashboardLayout layout) => layout.Panels.Select(p => p.Id).ToArray();

    [Theory]
    [InlineData(K.Left, true, false, false, Cmd.MoveBefore)]
    [InlineData(K.Right, true, false, false, Cmd.MoveAfter)]
    [InlineData(K.Up, true, false, false, Cmd.Larger)]
    [InlineData(K.Down, true, false, false, Cmd.Smaller)]
    [InlineData(K.Delete, false, false, false, Cmd.Remove)]
    [InlineData(K.Backspace, false, false, false, Cmd.Remove)]
    [InlineData(K.Z, false, true, false, Cmd.Undo)]
    [InlineData(K.Left, false, false, false, Cmd.None)]
    [InlineData(K.Up, false, false, false, Cmd.None)]
    [InlineData(K.Left, true, false, true, Cmd.None)]
    [InlineData(K.Left, true, true, false, Cmd.None)]
    [InlineData(K.Delete, true, false, false, Cmd.None)]
    [InlineData(K.Delete, false, true, false, Cmd.None)]
    [InlineData(K.Z, false, false, false, Cmd.None)]
    [InlineData(K.Z, false, true, true, Cmd.None)]
    [InlineData(K.Other, true, true, true, Cmd.None)]
    public void TestTheKeyboardMapsOnlyItsGestures(K key, bool alt, bool command, bool shift, Cmd expected)
    {
        Assert.Equal(expected, DashboardEditKeys.Command(key, alt, command, shift));
    }

    [Fact]
    public void TestAltLeftWalksThePanelToTheFrontAndFocusFollowsIt()
    {
        var session = new DashboardLayoutEditSession(Five(), Everything());
        var gesture = DashboardEditKeys.Command(K.Left, alt: true, command: false);
        DashboardEditResult result = null!;

        for (var i = 0; i < 6; i++) result = session.Execute(gesture, "d");

        Assert.Equal(["d", "a", "b", "c", "e"], Ids(session.Current));
        Assert.Equal((DashboardEditOutcome.Unchanged, "d"), (result.Outcome, result.FocusPanelId));
    }

    [Fact]
    public void TestAltUpAndDownResizeThroughTheTypesSizes()
    {
        var session = new DashboardLayoutEditSession(Five(), Everything());

        session.Execute(Cmd.Larger, "e");
        session.Execute(Cmd.Larger, "e");
        Assert.Equal(new DashboardPanelSize(6, 1), session.Current.Find("e")!.Size);

        session.Execute(Cmd.Smaller, "e");
        Assert.Equal(new DashboardPanelSize(4, 1), session.Current.Find("e")!.Size);
    }

    [Fact]
    public void TestDeleteThenUndoPutsThePanelBackWhereItWasAndFocusesIt()
    {
        var session = new DashboardLayoutEditSession(Five(), Everything());

        var removed = session.Execute(Cmd.Remove, "c");
        Assert.Equal("d", removed.FocusPanelId);
        Assert.True(session.CanUndo);

        var undone = session.Execute(DashboardEditKeys.Command(K.Z, alt: false, command: true), "d");

        Assert.Equal(Five(), session.Current);
        Assert.Equal((DashboardEditOutcome.Changed, "c"), (undone.Outcome, undone.FocusPanelId));
        Assert.False(session.CanUndo);
        Assert.False(session.IsDirty);
    }

    [Fact]
    public void TestUndoStepsBackOneChangeAtATime()
    {
        var session = new DashboardLayoutEditSession(Five(), Everything());
        var added = session.Add(C.IcrHeadline).FocusPanelId!;
        session.MoveTo(added, 0);
        session.StepSize(added, 1);
        session.Configure(added, "node", "e:9");

        var states = Enumerable.Range(0, 4).Select(_ =>
        {
            var result = session.Undo();
            return (Ids(session.Current).First(), session.Current.Find(added)?.Setting("node"), result.FocusPanelId);
        }).ToList();

        Assert.Equal([("p1", null, "p1"), ("p1", null, "p1"), ("a", null, "p1"), ("a", null, null)], states);
        Assert.Equal(Five(), session.Current);
        Assert.Equal(DashboardEditOutcome.Unchanged, session.Undo().Outcome);
    }

    [Fact]
    public void TestARefusalOrANoOpIsNotRecordedForUndo()
    {
        var session = new DashboardLayoutEditSession(Five(), Everything());

        session.Add(C.RisksPanel);
        session.MoveBy("a", -1);
        session.Resize("e", new DashboardPanelSize(12, 3));
        session.Execute(Cmd.None, "a");

        Assert.False(session.CanUndo);
        Assert.False(session.IsDirty);
    }

    [Fact]
    public void TestACommandWithoutAFocusedPanelChangesNothing()
    {
        var session = new DashboardLayoutEditSession(Five(), Everything());

        Assert.Equal(DashboardEditOutcome.PanelNotFound, session.Execute(Cmd.Remove, null).Outcome);
        Assert.Equal(DashboardEditOutcome.PanelNotFound, session.Execute(Cmd.MoveAfter, "gone").Outcome);
        Assert.Equal(Five(), session.Current);
    }

    [Fact]
    public void TestASessionIsDirtyOnlyWhileTheLayoutDiffersFromTheOneItOpenedWith()
    {
        var session = new DashboardLayoutEditSession(Five(), Everything());

        session.MoveBy("b", 1);
        Assert.True(session.IsDirty);

        session.MoveBy("b", -1);
        Assert.False(session.IsDirty);
        Assert.True(session.CanUndo);
    }

    [Fact]
    public void TestCancelDiscardsEveryChange()
    {
        var session = new DashboardLayoutEditSession(Five(), Everything());
        session.Remove("a");
        session.Add(C.IcrTrend);

        session.Discard();

        Assert.Equal(Five(), session.Current);
        Assert.False(session.CanUndo);
        Assert.False(session.IsDirty);
    }

    /// <summary>After a save, or a confirmed [Restore default], the history starts again from the new layout.</summary>
    [Fact]
    public void TestResetStartsFromTheSavedOrRestoredLayout()
    {
        var session = new DashboardLayoutEditSession(Five(), Everything());
        session.Remove("a");

        var restored = DefaultDashboardLayout.Resolve(null, Global(Everything()));
        session.Reset(restored);

        Assert.Same(restored, session.Original);
        Assert.Same(restored, session.Current);
        Assert.False(session.CanUndo);
        Assert.False(session.IsDirty);
        Assert.True(DashboardLayoutRules.IsValid(session.Current));
    }

    [Fact]
    public void TestTheSessionAddsWithItsOwnUsersPermissions()
    {
        var session = new DashboardLayoutEditSession(DashboardLayout.Empty, ModulesOnly());

        Assert.Equal(DashboardEditOutcome.PermissionMissing, session.Add(C.IcrHeadline).Outcome);
        Assert.Equal(DashboardEditOutcome.Changed, session.Add(C.RisksOverTime).Outcome);
    }
}
