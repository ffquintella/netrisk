using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reactive.Linq;
using System.Threading.Tasks;
using GUIClient.Models.Dashboard;
using GUIClient.Tools.Dashboard;
using JetBrains.Annotations;
using Model.Exceptions;
using Model.Layouts;
using NSubstitute;
using Xunit;
using static GUIClient.Tests.Tools.Dashboard.CustomisationFixture;
using static GUIClient.Tests.Tools.Dashboard.DashboardTestSupport;
using C = GUIClient.Tools.Dashboard.DashboardPanelCatalog;
using LayoutCodes = Model.Layouts.DashboardLayoutRules;

namespace GUIClient.Tests.Tools.Dashboard;

/// <summary>
/// T455 (S61 §6.2, §8.3, §9.2): the main dashboard's customise mode — the user's layout read at sign-in, edited by
/// button and by key, saved with its revision, cancelled or restored to the default — and every refusal degrading to a
/// sentence on screen: 404 disables [Customise], 409 offers reload or overwrite, 403 is the role that cannot save.
/// </summary>
[TestSubject(typeof(DashboardCustomisation))]
public class DashboardCustomisationTest
{
    private static readonly string[] TodaysFourIds = ["p1", "p2", "p3", "p4"];

    private static DashboardPanel Quality(string id = "q1") => Panel(id, C.IcrQuality, 4, 1, ("node", "org"));

    private static InvalidHttpRequestException Forbidden() =>
        new("forbidden", "/DashboardLayouts/main", "PUT") { StatusCode = HttpStatusCode.Forbidden };

    // --- Reading the layout at sign-in ---------------------------------------------------------------------------------

    [Fact]
    public async Task TestWithoutASavedLayoutTheDefaultIsShownAndCanBeCustomised()
    {
        using var f = new CustomisationFixture();

        await f.Customisation.StartAsync(ModulesOnly());

        Assert.Equal(TodaysFourIds, f.Ids());
        Assert.Equal("90", f.Host.Layout.Find("p1")!.Setting("windowDays"));
        Assert.Equal(DashboardCustomiseAvailability.Available, f.Customisation.Availability);
        Assert.Null(f.Customisation.Revision);
        Assert.False(f.Customisation.HasOwnLayout);
        Assert.False(f.Customisation.HasNotice);
        Assert.True(f.Customisation.IsCustomiseEnabled);
        Assert.Equal(E(DashboardCustomiseTexts.CustomiseHint), f.Customisation.CustomiseToolTip);
        Assert.Equal(E(DashboardCustomiseTexts.Customise), f.Customisation.StrCustomise);
    }

    [Fact]
    public async Task TestASavedLayoutIsShownInItsOrderWithItsSettingsAndRevision()
    {
        using var f = new CustomisationFixture();
        f.Saved(4, Panel("p2", C.VulnerabilitiesStats, 6, 2), Panel("p1", C.RisksOverTime, 12, 2, ("windowDays", "365")));

        await f.Customisation.StartAsync(ModulesOnly());

        Assert.Equal(["p2", "p1"], f.Ids());
        Assert.Equal(12, f.Slot("p1").ColSpan);
        Assert.Equal("365", f.Host.Layout.Find("p1")!.Setting("windowDays"));
        Assert.Equal(4, f.Customisation.Revision);
        Assert.True(f.Customisation.HasOwnLayout);
        Assert.False(f.Customisation.HasNotice);
    }

    [Fact]
    public async Task TestAServerWithoutLayoutsShowsTheDefaultAndDisablesCustomiseWithTheReason()
    {
        using var f = new CustomisationFixture();
        f.Layouts.GetAsync(Arg.Any<string>()).Returns(Task.FromResult(DashboardLayoutLookup.Unsupported));

        await f.Customisation.StartAsync(ModulesOnly());
        await f.Customisation.BeginEditAsync();

        Assert.Equal(TodaysFourIds, f.Ids());
        Assert.Equal(DashboardCustomiseAvailability.ServerUnsupported, f.Customisation.Availability);
        Assert.False(f.Customisation.IsCustomiseEnabled);
        Assert.Equal(E(DashboardCustomiseTexts.ServerUnsupported), f.Customisation.CustomiseToolTip);
        Assert.False(f.Customisation.IsEditing);
        Assert.All(f.Host.Slots, s => Assert.False(s.Edit!.IsCustomisable));
    }

    [Fact]
    public async Task TestALayoutThatCouldNotBeLoadedShowsTheDefaultWithANoticeAndTryAgain()
    {
        using var f = new CustomisationFixture();
        f.Layouts.GetAsync(Arg.Any<string>()).Returns(Task.FromException<DashboardLayoutLookup>(new HttpRequestException("down")));

        await f.Customisation.StartAsync(ModulesOnly());

        Assert.Equal(TodaysFourIds, f.Ids());
        Assert.Equal(DashboardCustomiseAvailability.LoadFailed, f.Customisation.Availability);
        Assert.Equal(E(DashboardCustomiseTexts.LoadFailed), f.Customisation.NoticeText);
        Assert.True(f.Customisation.ShowsRetryLoad);
        Assert.False(f.Customisation.IsCustomiseEnabled);
        Assert.Single(f.Failures);

        f.Saved(2, Panel("p3", C.RisksPanel, 6, 2));
        await f.Customisation.BtRetryLoadClicked.Execute();

        Assert.Equal(["p3"], f.Ids());
        Assert.Equal(DashboardCustomiseAvailability.Available, f.Customisation.Availability);
        Assert.False(f.Customisation.HasNotice);
        Assert.True(f.Contents["p3"].Loads > 0); // try again also reads the panels shown
    }

    [Fact]
    public async Task TestASavedLayoutThisVersionCannotReadFallsBackToTheDefaultAndKeepsItsRevision()
    {
        using var f = new CustomisationFixture();
        f.Saved(Dto(6, Panel("p1", C.RisksOverTime, 6, 2)) with { Schema = 2 });

        await f.StartEditingAsync(ModulesOnly());

        Assert.Equal(TodaysFourIds, f.Ids());
        Assert.Equal(E(DashboardCustomiseTexts.SavedLayoutUnreadable), f.Customisation.NoticeText);
        Assert.Equal(6, f.Customisation.Revision);
        Assert.True(f.Customisation.HasOwnLayout);
        Assert.True(f.Customisation.IsRestoreDefaultEnabled); // replacing the unreadable one needs no change first
    }

    [Fact]
    public async Task TestAPanelOfATypeThisVersionDoesNotKnowIsKeptAndSavedBackAsItCame()
    {
        using var f = new CustomisationFixture();
        f.Saved(3, Panel("p1", C.RisksOverTime, 6, 2), Panel("x", FutureType, 4, 2, ("mode", "dense")));

        await f.StartEditingAsync(ModulesOnly());
        Assert.Equal(DashboardPanelState.Unavailable, f.Slot("x").Status.State);
        Assert.False(f.Slot("x").Edit!.CanResize);
        Assert.Equal("4 × 2", f.Slot("x").Edit!.SizeText);

        f.Customisation.MoveBy("p1", 1);
        await f.Customisation.SaveAsync();

        var saved = Assert.Single(f.Saves);
        Assert.Equal(["x", "p1"], saved.Panels.Select(p => p.Id));
        Assert.Equal((FutureType, 4, 2, "dense"), (saved.Panels[0].Type, saved.Panels[0].ColSpan, saved.Panels[0].RowSpan, saved.Panels[0].Settings["mode"]));
        Assert.Equal(3, saved.Revision);
    }

    /// <summary>A sign-in that answers late must not replace the layout of the one that followed it.</summary>
    [Fact]
    public async Task TestASecondSignInWinsOverALateAnswerToTheFirstAndNothingLingersMeanwhile()
    {
        using var f = new CustomisationFixture();
        var late = new TaskCompletionSource<DashboardLayoutLookup>();
        f.Layouts.GetAsync(Arg.Any<string>()).Returns(late.Task);
        var first = f.Customisation.StartAsync(ModulesOnly());

        Assert.Empty(f.Host.Slots);
        Assert.Equal(DashboardCustomiseAvailability.Pending, f.Customisation.Availability);
        Assert.False(f.Customisation.ShowsNoPanels);

        f.Saved(8, Panel("p4", C.VulnerabilitiesSla, 6, 2));
        await f.Customisation.StartAsync(ModulesOnly());
        late.SetResult(DashboardLayoutLookup.Found(Dto(1, Panel("p3", C.RisksPanel, 6, 2))));
        await first;

        Assert.Equal(["p4"], f.Ids());
        Assert.Equal(8, f.Customisation.Revision);
    }

    // --- Editing -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestCustomiseStartsTheModeOnTheFirstPanelAndSuspendsReloading()
    {
        using var f = new CustomisationFixture();
        await f.Customisation.StartAsync(ModulesOnly());
        await f.Host.RefreshAsync();
        var loads = f.Contents.Values.Sum(c => c.Loads);

        await f.Customisation.BtCustomiseClicked.Execute();
        f.Clock.Advance(TimeSpan.FromMinutes(5));
        await f.Host.RefreshAsync();

        Assert.True(f.Customisation.IsEditing);
        Assert.True(f.Host.IsEditing);
        Assert.False(f.Customisation.IsCustomiseVisible);
        Assert.Equal(new DashboardFocusRequest(DashboardFocusTarget.Panel, "p1"), f.Focus[^1]);
        Assert.Equal(loads, f.Contents.Values.Sum(c => c.Loads));
        Assert.All(f.Host.Slots, s => Assert.True(s.Edit!.IsEditing));
        Assert.False(f.Customisation.IsSaveEnabled);
        Assert.Equal(E(DashboardCustomiseTexts.NothingToSave), f.Customisation.SaveToolTip);
        Assert.False(f.Customisation.IsRestoreDefaultEnabled);
        Assert.Equal(E(DashboardCustomiseTexts.AlreadyDefault), f.Customisation.RestoreDefaultToolTip);
        Assert.False(f.Customisation.HasUnsavedChanges);
    }

    [Fact]
    public async Task TestTheEditBarMovesResizesAndRemovesAndUndoTakesEachBack()
    {
        using var f = new CustomisationFixture();
        await f.StartEditingAsync(ModulesOnly());

        await f.Slot("p1").Edit!.BtMoveAfterClicked.Execute();
        Assert.Equal(["p2", "p1", "p3", "p4"], f.Ids());
        Assert.Equal(2, f.Slot("p1").Edit!.Position);
        Assert.Equal(new DashboardFocusRequest(DashboardFocusTarget.Panel, "p1"), f.Focus[^1]);

        var bar = f.Slot("p2").Edit!;
        bar.SelectedSize = bar.Sizes.Single(s => s.Size == new DashboardPanelSize(12, 3));
        Assert.Equal(new DashboardPanelSize(12, 3), f.Slot("p2").Panel.Size);

        await f.Slot("p3").Edit!.BtRemoveClicked.Execute();
        Assert.Equal(["p2", "p1", "p4"], f.Ids());
        Assert.True(f.Customisation.IsDirty);
        Assert.True(f.Customisation.IsSaveEnabled);
        Assert.True(f.Customisation.HasUnsavedChanges);

        await f.Customisation.BtUndoClicked.Execute();
        f.Customisation.Undo();
        f.Customisation.Undo();
        Assert.Equal(TodaysFourIds, f.Ids());
        Assert.Equal(new DashboardPanelSize(6, 2), f.Slot("p2").Panel.Size);
        Assert.False(f.Customisation.IsDirty);
        Assert.False(f.Customisation.IsUndoEnabled);
    }

    [Fact]
    public async Task TestTheKeyboardMovesResizesRemovesAndUndoesTheFocusedPanel()
    {
        using var f = new CustomisationFixture();
        await f.StartEditingAsync(ModulesOnly());

        Assert.True(f.Customisation.HandleKey(DashboardEditKey.Right, alt: true, command: false, shift: false, "p1"));
        Assert.Equal(["p2", "p1", "p3", "p4"], f.Ids());

        Assert.True(f.Customisation.HandleKey(DashboardEditKey.Up, alt: true, command: false, shift: false, "p1"));
        Assert.Equal(new DashboardPanelSize(8, 2), f.Slot("p1").Panel.Size);

        Assert.True(f.Customisation.HandleKey(DashboardEditKey.Delete, alt: false, command: false, shift: false, "p1"));
        Assert.DoesNotContain("p1", f.Ids());
        Assert.Equal(DashboardFocusTarget.Panel, f.Focus[^1].Target);
        Assert.NotEqual("p1", f.Focus[^1].PanelId);

        Assert.True(f.Customisation.HandleKey(DashboardEditKey.Z, alt: false, command: true, shift: false, null));
        Assert.Contains("p1", f.Ids());
        Assert.Equal(new DashboardFocusRequest(DashboardFocusTarget.Panel, "p1"), f.Focus[^1]);
    }

    [Fact]
    public async Task TestKeysThatAreNotTheModesStayWithFocusNavigation()
    {
        using var f = new CustomisationFixture();
        await f.Customisation.StartAsync(ModulesOnly());

        Assert.False(f.Customisation.HandleKey(DashboardEditKey.Delete, false, false, false, "p1")); // not editing

        await f.Customisation.BeginEditAsync();
        Assert.False(f.Customisation.HandleKey(DashboardEditKey.Right, alt: false, command: false, shift: false, "p1"));
        Assert.False(f.Customisation.HandleKey(DashboardEditKey.Other, alt: true, command: false, shift: false, "p1"));
        Assert.False(f.Customisation.HandleKey(DashboardEditKey.Delete, alt: false, command: false, shift: false, null));
        Assert.Equal(TodaysFourIds, f.Ids());
    }

    // --- Drag and drop (T456) ------------------------------------------------------------------------------------------

    /// <summary>The grid as DashboardGrid arranges the host's panels at <paramref name="width"/> (its row height and gap).</summary>
    private static DashboardGridArrangement Arranged(CustomisationFixture f, double width) =>
        DashboardGridGeometry.Arrange(f.Host.Slots.Select(s => new DashboardPanelSize(s.ColSpan, s.RowSpan)).ToList(), width, 180, 6);

    /// <summary>Drags <paramref name="panelId"/> by its title and drops it at (x, y): press, two moves, release.</summary>
    private static bool DragAndDrop(CustomisationFixture f, string panelId, double width, double x, double y)
    {
        var grid = Arranged(f, width);
        var from = grid.Cells[f.Ids().ToList().IndexOf(panelId)];
        var drag = f.Customisation.Drag;
        if (!drag.Press(panelId, from.X + 20, from.Y + 5)) return false;
        drag.Move(grid, width, 6, from.X + 40, from.Y + 40);
        drag.Move(grid, width, 6, x, y);
        return drag.Release(grid, width, 6, x, y);
    }

    /// <summary>Acceptance criterion 20: a drop gives the order the buttons give, at 12, 6 and one column alike.</summary>
    [Theory]
    [InlineData(1190, 12)]
    [InlineData(900, 6)]
    [InlineData(500, 1)]
    public async Task TestDraggingAPanelGivesTheOrderTheButtonsGiveAndUndoesInOneStep(double width, int columns)
    {
        using var byButton = new CustomisationFixture();
        await byButton.StartEditingAsync(ModulesOnly());
        await byButton.Slot("p1").Edit!.BtMoveAfterClicked.Execute();

        using var f = new CustomisationFixture();
        await f.StartEditingAsync(ModulesOnly());
        var grid = Arranged(f, width);
        Assert.Equal(columns, grid.Columns);
        var target = grid.Cells[1]; // the lower right of p2: after it, whether the row is shared or not
        var focusBefore = f.Focus.Count;

        Assert.True(DragAndDrop(f, "p1", width, target.X + target.Width * 0.75, target.Y + target.Height * 0.75));

        Assert.Equal(byButton.Ids(), f.Ids());
        Assert.Equal(["p2", "p1", "p3", "p4"], f.Ids());
        Assert.Equal(2, f.Slot("p1").Edit!.Position);
        Assert.Equal(new DashboardFocusRequest(DashboardFocusTarget.Panel, "p1"), f.Focus[^1]); // focus follows, as by button
        Assert.Equal(focusBefore + 1, f.Focus.Count);
        Assert.True(f.Customisation.IsDirty);
        Assert.False(f.Customisation.Drag.IsPressed);

        f.Customisation.Undo(); // one drop, one step
        Assert.Equal(TodaysFourIds, f.Ids());
        Assert.False(f.Customisation.IsDirty);
        Assert.False(f.Customisation.IsUndoEnabled);
    }

    [Fact]
    public async Task TestDraggingAPanelToTheEndOfAWideLayout()
    {
        using var f = new CustomisationFixture();
        await f.StartEditingAsync(ModulesOnly());
        var last = Arranged(f, 1190).Cells[3];

        Assert.True(DragAndDrop(f, "p1", 1190, last.X + last.Width - 1, last.Y + 10));

        Assert.Equal(["p2", "p3", "p4", "p1"], f.Ids());
    }

    [Fact]
    public async Task TestADropOutsideTheGridOrOnThePanelsOwnPlaceChangesNothing()
    {
        using var f = new CustomisationFixture();
        await f.StartEditingAsync(ModulesOnly());
        var height = Arranged(f, 1190).Height;

        Assert.False(DragAndDrop(f, "p2", 1190, 600, height + 40));
        Assert.True(DragAndDrop(f, "p2", 1190, 1000, 100)); // over itself: asked, and the editor leaves it where it is

        Assert.Equal(TodaysFourIds, f.Ids());
        Assert.False(f.Customisation.IsDirty);
        Assert.False(f.Customisation.IsUndoEnabled);
        Assert.False(f.Customisation.HasEditMessage);
    }

    [Fact]
    public async Task TestDraggingNeverStartsOutsideTheModeAndEndsWithIt()
    {
        using var f = new CustomisationFixture();
        await f.Customisation.StartAsync(ModulesOnly());

        Assert.False(f.Customisation.Drag.Press("p1", 20, 5)); // not editing

        await f.Customisation.BeginEditAsync();
        Assert.True(f.Customisation.Drag.Press("p1", 20, 5));
        f.Customisation.Drag.Move(Arranged(f, 1190), 1190, 6, 900, 100);
        Assert.True(f.Customisation.Drag.IsDragging);

        await f.Customisation.CancelAsync(); // the mode ends under the pointer
        Assert.False(f.Customisation.Drag.IsPressed);
        Assert.False(f.Customisation.Drag.ShowsMark);
        Assert.False(f.Customisation.Drag.Release(Arranged(f, 1190), 1190, 6, 900, 100));
        Assert.Equal(TodaysFourIds, f.Ids());
    }

    [Fact]
    public async Task TestEscapeCancelsADragAndTheKeyboardStillMoves()
    {
        using var f = new CustomisationFixture();
        await f.StartEditingAsync(ModulesOnly());

        f.Customisation.Drag.Press("p1", 20, 5);
        f.Customisation.Drag.Move(Arranged(f, 1190), 1190, 6, 900, 500);
        Assert.True(f.Customisation.Drag.Cancel());
        Assert.False(f.Customisation.Drag.Release(Arranged(f, 1190), 1190, 6, 900, 500));
        Assert.Equal(TodaysFourIds, f.Ids());

        Assert.True(f.Customisation.HandleKey(DashboardEditKey.Right, alt: true, command: false, shift: false, "p1"));
        Assert.Equal(["p2", "p1", "p3", "p4"], f.Ids());
    }

    [Fact]
    public async Task TestRemovingEveryPanelLeavesTheEmptyStateAndFocusOnTheToolbar()
    {
        using var f = new CustomisationFixture();
        await f.StartEditingAsync(ModulesOnly());

        foreach (var id in TodaysFourIds) f.Customisation.Remove(id);

        Assert.True(f.Host.IsEmpty);
        Assert.True(f.Customisation.ShowsNoPanels);
        Assert.Equal(new DashboardFocusRequest(DashboardFocusTarget.Toolbar), f.Focus[^1]);
    }

    [Fact]
    public async Task TestARefusedEditSaysWhyAndChangesNothing()
    {
        using var f = new CustomisationFixture();
        await f.StartEditingAsync(ModulesOnly());

        f.Customisation.AddPanel(C.RisksPanel);

        Assert.Equal(TodaysFourIds, f.Ids());
        Assert.Equal(E(DashboardEditMessages.AlreadyPresent), f.Customisation.EditMessage);
        Assert.False(f.Customisation.IsDirty);

        f.Customisation.MoveBy("p2", 1);
        Assert.Null(f.Customisation.EditMessage); // the next change that goes through clears it
    }

    [Fact]
    public async Task TestThePickerListsWhatThisVersionShowsWithReasonsAndAddsAtTheEnd()
    {
        using var f = new CustomisationFixture();
        await f.StartEditingAsync(User(RiskManagement));
        Assert.Equal([C.RisksOverTime, C.RisksPanel], Types(f.Host.Layout)); // the default without Vulnerabilities

        f.Customisation.Remove(f.Host.Layout.Panels[1].Id);
        await f.Customisation.BtAddPanelClicked.Execute();

        Assert.True(f.Customisation.IsPickerOpen);
        var items = f.Customisation.PickerGroups.SelectMany(g => g.Items).ToList();
        Assert.Equal(Renderable.Order(StringComparer.Ordinal), items.Select(i => i.Type).Order(StringComparer.Ordinal));
        var vulnerabilities = items.Single(i => i.Type == C.VulnerabilitiesStats);
        Assert.False(vulnerabilities.IsEnabled);
        Assert.Contains(E(DashboardPanelAccess.PermissionNameKey(Vulnerabilities)!), vulnerabilities.Reason);
        var present = items.Single(i => i.Type == C.RisksOverTime);
        Assert.False(present.IsEnabled);
        Assert.False(present.ShowsPresent); // a single-instance type says so in its reason
        Assert.Equal(E(DashboardEditMessages.AlreadyPresent), present.Reason);

        await items.Single(i => i.Type == C.RisksPanel).BtAddClicked.Execute();

        Assert.False(f.Customisation.IsPickerOpen);
        Assert.Equal(C.RisksPanel, f.Host.Layout.Panels[^1].Type);
        Assert.Equal(new DashboardFocusRequest(DashboardFocusTarget.Panel, f.Host.Layout.Panels[^1].Id), f.Focus[^1]);
    }

    [Fact]
    public async Task TestClosingThePickerReturnsFocusToTheToolbar()
    {
        using var f = new CustomisationFixture();
        await f.StartEditingAsync(ModulesOnly());

        f.Customisation.TogglePicker();
        await f.Customisation.BtClosePickerClicked.Execute();

        Assert.False(f.Customisation.IsPickerOpen);
        Assert.Equal(new DashboardFocusRequest(DashboardFocusTarget.Toolbar), f.Focus[^1]);
    }

    /// <summary>§6.4: the window of "Risks over time" is a setting; the panel reads the new one once the mode ends.</summary>
    [Fact]
    public async Task TestChangingAWindowSettingReadsThePanelWithItAfterTheSave()
    {
        using var f = new CustomisationFixture();
        await f.StartEditingAsync(ModulesOnly());
        var window = Assert.Single(f.Slot("p1").Edit!.Settings);
        Assert.Equal(DashboardPanelSetting.WindowDaysKey, window.Key);
        Assert.Equal(["30 days", "90 days", "365 days"], window.Options.Select(o => o.Label));
        Assert.Equal("90", window.Selected!.Value);

        window.Selected = window.Options.Single(o => o.Value == "365");

        Assert.Equal("365", f.Host.Layout.Find("p1")!.Setting("windowDays"));
        Assert.Equal(0, f.Contents["p1"].Loads); // a new panel, not read while customising

        await f.Customisation.SaveAsync();
        Assert.Equal(1, f.Contents["p1"].Loads);
        Assert.Equal("365", Assert.Single(f.Saves).Panels.Single(p => p.Id == "p1").Settings["windowDays"]);
    }

    // --- Saving --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestSaveWritesTheLayoutWithTheRevisionReadAndEndsTheMode()
    {
        using var f = new CustomisationFixture();
        f.Saved(4, Panel("p1", C.RisksOverTime, 6, 2), Panel("p2", C.VulnerabilitiesStats, 6, 2));
        f.SavesAs(revision: 5);
        await f.StartEditingAsync(ModulesOnly());

        f.Customisation.MoveBy("p1", 1);
        await f.Customisation.BtSaveClicked.Execute();

        var saved = Assert.Single(f.Saves);
        Assert.Equal((DashboardLayout.CurrentSchema, (int?)4), (saved.Schema, saved.Revision));
        Assert.Equal(["p2", "p1"], saved.Panels.Select(p => p.Id));
        Assert.Equal(5, f.Customisation.Revision);
        Assert.False(f.Customisation.IsEditing);
        Assert.False(f.Host.IsEditing);
        Assert.Equal(["p2", "p1"], f.Ids());
        Assert.Equal(new DashboardFocusRequest(DashboardFocusTarget.Customise), f.Focus[^1]);
        Assert.False(f.Customisation.HasUnsavedChanges);
    }

    [Fact]
    public async Task TestTheFirstSaveCreatesTheLayoutWithoutARevision()
    {
        using var f = new CustomisationFixture();
        await f.StartEditingAsync(ModulesOnly());

        f.Customisation.Remove("p4");
        await f.Customisation.SaveAsync();

        Assert.Null(Assert.Single(f.Saves).Revision);
        Assert.Equal(1, f.Customisation.Revision);
        Assert.True(f.Customisation.HasOwnLayout);
    }

    [Fact]
    public async Task TestAStaleSaveKeepsTheEditAndOverwriteSavesOverTheCurrentRevision()
    {
        using var f = new CustomisationFixture();
        f.Saved(4, Panel("p1", C.RisksOverTime, 6, 2), Panel("p2", C.VulnerabilitiesStats, 6, 2));
        await f.StartEditingAsync(ModulesOnly());
        f.Customisation.MoveBy("p1", 1);
        f.SavesFail(new DashboardLayoutRefusedException(LayoutCodes.LayoutStale, "stale"));

        await f.Customisation.SaveAsync();

        Assert.True(f.Customisation.IsStale);
        Assert.True(f.Customisation.IsStaleActionEnabled);
        Assert.Equal(E(DashboardCustomiseTexts.Stale), f.Customisation.StrStale);
        Assert.True(f.Customisation.IsEditing);
        Assert.Equal(["p2", "p1"], f.Ids());
        Assert.Empty(f.Failures);

        f.Saved(9, Panel("p2", C.VulnerabilitiesStats, 6, 2));
        f.SavesAs(revision: 10);
        await f.Customisation.BtOverwriteClicked.Execute();

        Assert.Equal(9, f.Saves[^1].Revision);
        Assert.Equal(["p2", "p1"], f.Saves[^1].Panels.Select(p => p.Id));
        Assert.Equal(10, f.Customisation.Revision);
        Assert.False(f.Customisation.IsStale);
        Assert.False(f.Customisation.IsEditing);
    }

    [Fact]
    public async Task TestReloadAfterAStaleSaveShowsTheOtherSessionsLayoutAndEndsTheMode()
    {
        using var f = new CustomisationFixture();
        f.Saved(4, Panel("p1", C.RisksOverTime, 6, 2), Panel("p2", C.VulnerabilitiesStats, 6, 2));
        await f.StartEditingAsync(ModulesOnly());
        f.Customisation.MoveBy("p1", 1);
        f.SavesFail(new DashboardLayoutRefusedException(LayoutCodes.LayoutStale, "stale"));
        await f.Customisation.SaveAsync();

        f.Saved(9, Panel("p3", C.RisksPanel, 6, 2));
        await f.Customisation.BtReloadClicked.Execute();

        Assert.Equal(["p3"], f.Ids());
        Assert.Equal(9, f.Customisation.Revision);
        Assert.False(f.Customisation.IsEditing);
        Assert.False(f.Customisation.IsStale);
        Assert.Single(f.Saves); // reload writes nothing
    }

    [Theory]
    [InlineData(LayoutCodes.LayoutTooManyPanels, "DashboardLayoutRefused_layout_too_many_panels")]
    [InlineData(LayoutCodes.LayoutTooLarge, "DashboardLayoutRefused_layout_too_large")]
    [InlineData(LayoutCodes.LayoutInvalid, "DashboardLayoutRefused_layout_invalid")]
    [InlineData(LayoutCodes.LayoutSchemaUnsupported, "DashboardLayoutRefused_layout_schema_unsupported")]
    [InlineData("a_code_from_a_newer_server", DashboardCustomiseTexts.SaveFailed)]
    public async Task TestASaveRefusedByARuleSaysWhichAndKeepsTheEdit(string code, string key)
    {
        using var f = new CustomisationFixture();
        await f.StartEditingAsync(ModulesOnly());
        f.Customisation.Remove("p2");
        f.SavesFail(new DashboardLayoutRefusedException(code, "refused"));

        await f.Customisation.SaveAsync();

        Assert.Equal(E(key), f.Customisation.EditMessage);
        Assert.False(f.Customisation.IsStale);
        Assert.True(f.Customisation.IsEditing);
        Assert.True(f.Customisation.IsDirty);
    }

    /// <summary>T452: the third line gets 403 on PUT; the client says the role cannot save, never an error.</summary>
    [Fact]
    public async Task TestAForbiddenSaveIsTheRoleThatCannotSaveNotAnError()
    {
        using var f = new CustomisationFixture();
        await f.StartEditingAsync(ModulesOnly());
        f.Customisation.Remove("p2");
        f.SavesFail(new RestComunicationException("x", Forbidden()));

        await f.Customisation.SaveAsync();

        Assert.True(f.Customisation.RoleCannotSave);
        Assert.False(f.Customisation.IsSaveEnabled);
        Assert.Equal(E(DashboardCustomiseTexts.RoleCannotSave), f.Customisation.SaveToolTip);
        Assert.Null(f.Customisation.EditMessage);
        Assert.Empty(f.Failures);
        Assert.True(f.Customisation.IsEditing);
        Assert.DoesNotContain("p2", f.Ids());

        await f.Customisation.SaveAsync();
        Assert.Single(f.Saves); // not tried again
    }

    [Fact]
    public async Task TestAThirdLineUserCanArrangeButIsNeverOfferedASave()
    {
        using var f = new CustomisationFixture();
        await f.StartEditingAsync(ThirdLine());

        f.Customisation.MoveBy(f.Ids()[0], 1);
        await f.Customisation.SaveAsync();
        await f.Customisation.RestoreDefaultAsync();

        Assert.True(f.Customisation.RoleCannotSave);
        Assert.Equal(E(DashboardCustomiseTexts.RoleCannotSave), f.Customisation.StrRoleCannotSave);
        Assert.True(f.Customisation.IsDirty);
        Assert.False(f.Customisation.IsSaveEnabled);
        Assert.False(f.Customisation.IsRestoreDefaultEnabled);
        Assert.Equal(E(DashboardCustomiseTexts.RoleCannotSave), f.Customisation.RestoreDefaultToolTip);
        Assert.Empty(f.Saves);
        await f.Layouts.DidNotReceive().ResetAsync(Arg.Any<string>());
        Assert.Empty(f.Questions);
        Assert.All(f.Host.Slots, s => Assert.False(s.Edit!.IsCustomisable));
    }

    [Fact]
    public async Task TestAnyOtherSaveFailureIsReportedAndKeepsTheEdit()
    {
        using var f = new CustomisationFixture();
        await f.StartEditingAsync(ModulesOnly());
        f.Customisation.Remove("p2");
        f.SavesFail(new RestComunicationException("x", new HttpRequestException("down", null, HttpStatusCode.InternalServerError)));

        await f.Customisation.SaveAsync();

        Assert.Equal(E(DashboardCustomiseTexts.SaveFailed), f.Customisation.EditMessage);
        Assert.Single(f.Failures);
        Assert.False(f.Customisation.RoleCannotSave);
        Assert.True(f.Customisation.IsEditing);
        Assert.True(f.Customisation.IsSaveEnabled); // the user can try again
    }

    // --- Cancel, restore default, leaving -----------------------------------------------------------------------------

    [Fact]
    public async Task TestCancelGoesBackToTheLayoutTheModeOpenedWithWithoutWriting()
    {
        using var f = new CustomisationFixture();
        await f.StartEditingAsync(ModulesOnly());
        f.Customisation.MoveBy("p1", 2);
        f.Customisation.Remove("p4");

        await f.Customisation.BtCancelClicked.Execute();

        Assert.Equal(TodaysFourIds, f.Ids());
        Assert.False(f.Customisation.IsEditing);
        Assert.Empty(f.Saves);
        Assert.Empty(f.Questions);
        Assert.Equal(new DashboardFocusRequest(DashboardFocusTarget.Customise), f.Focus[^1]);
    }

    [Fact]
    public async Task TestRestoreDefaultAsksThenDeletesTheLayoutAndShowsTheDefault()
    {
        using var f = new CustomisationFixture();
        f.Saved(4, Panel("p3", C.RisksPanel, 12, 2));
        await f.StartEditingAsync(ModulesOnly());

        await f.Customisation.BtRestoreDefaultClicked.Execute();

        Assert.Equal((E("Warning"), E(DashboardCustomiseTexts.RestoreDefaultConfirm)), Assert.Single(f.Questions));
        await f.Layouts.Received(1).ResetAsync(Arg.Any<string>());
        Assert.Equal(TodaysFourIds, f.Ids());
        Assert.Null(f.Customisation.Revision);
        Assert.False(f.Customisation.HasOwnLayout);
        Assert.False(f.Customisation.IsEditing);
    }

    [Fact]
    public async Task TestRestoreDefaultDeclinedChangesNothing()
    {
        using var f = new CustomisationFixture { Answer = false };
        f.Saved(4, Panel("p3", C.RisksPanel, 12, 2));
        await f.StartEditingAsync(ModulesOnly());

        await f.Customisation.RestoreDefaultAsync();

        Assert.Single(f.Questions);
        await f.Layouts.DidNotReceive().ResetAsync(Arg.Any<string>());
        Assert.Equal(["p3"], f.Ids());
        Assert.True(f.Customisation.IsEditing);
        Assert.Equal(4, f.Customisation.Revision);
    }

    [Fact]
    public async Task TestRestoringTheDefaultWithoutALayoutOfOnesOwnDeletesNothing()
    {
        using var f = new CustomisationFixture();
        await f.StartEditingAsync(ModulesOnly());
        f.Customisation.Remove("p1");

        await f.Customisation.RestoreDefaultAsync();

        await f.Layouts.DidNotReceive().ResetAsync(Arg.Any<string>());
        Assert.Equal(TodaysFourIds, f.Ids());
        Assert.False(f.Customisation.IsEditing);
    }

    [Fact]
    public async Task TestAForbiddenRestoreIsTheRoleThatCannotSave()
    {
        using var f = new CustomisationFixture();
        f.Saved(4, Panel("p3", C.RisksPanel, 12, 2));
        f.Layouts.ResetAsync(Arg.Any<string>()).Returns(Task.FromException(Forbidden()));
        await f.StartEditingAsync(ModulesOnly());

        await f.Customisation.RestoreDefaultAsync();

        Assert.True(f.Customisation.RoleCannotSave);
        Assert.True(f.Customisation.IsEditing);
        Assert.Equal(["p3"], f.Ids());
        Assert.Equal(4, f.Customisation.Revision);
        Assert.Empty(f.Failures);
    }

    [Fact]
    public async Task TestAFailedRestoreIsReportedAndSaysSo()
    {
        using var f = new CustomisationFixture();
        f.Saved(4, Panel("p3", C.RisksPanel, 12, 2));
        f.Layouts.ResetAsync(Arg.Any<string>()).Returns(Task.FromException(new HttpRequestException("down")));
        await f.StartEditingAsync(ModulesOnly());

        await f.Customisation.RestoreDefaultAsync();

        Assert.Equal(E(DashboardCustomiseTexts.RestoreFailed), f.Customisation.EditMessage);
        Assert.Single(f.Failures);
        Assert.True(f.Customisation.IsEditing);
    }

    [Fact]
    public async Task TestLeavingWithUnsavedChangesAsksAndOnlyYesDiscardsThem()
    {
        using var f = new CustomisationFixture { Answer = false };
        await f.StartEditingAsync(ModulesOnly());
        Assert.True(await f.Customisation.ConfirmLeaveAsync()); // nothing changed: nothing asked
        Assert.Empty(f.Questions);

        f.Customisation.Remove("p1");
        Assert.False(await f.Customisation.ConfirmLeaveAsync());
        Assert.Equal((E("Warning"), E(DashboardCustomiseTexts.DiscardChangesConfirm)), Assert.Single(f.Questions));
        Assert.True(f.Customisation.IsEditing);
        Assert.DoesNotContain("p1", f.Ids());

        f.Answer = true;
        Assert.True(await f.Customisation.ConfirmLeaveAsync());
        Assert.False(f.Customisation.IsEditing);
        Assert.Equal(TodaysFourIds, f.Ids());
        Assert.False(f.Customisation.HasUnsavedChanges);
        Assert.Empty(f.Saves);
    }

    // --- "Remove from dashboard" on a no-access card (§6.6) -----------------------------------------------------------

    [Fact]
    public async Task TestRemoveFromDashboardTakesANoAccessPanelOffAndSaves()
    {
        using var f = new CustomisationFixture();
        f.Saved(2, Quality(), Panel("p1", C.RisksOverTime, 6, 2));
        f.SavesAs(revision: 3);
        await f.Customisation.StartAsync(ModulesOnly());

        var bar = f.Slot("q1").Edit!;
        Assert.Equal(DashboardPanelState.NoAccess, f.Slot("q1").Status.State);
        Assert.True(bar.ShowsRemoveFromDashboard);
        Assert.False(f.Slot("p1").Edit!.ShowsRemoveFromDashboard);

        await bar.BtRemoveFromDashboardClicked.Execute();

        Assert.Equal(["p1"], Assert.Single(f.Saves).Panels.Select(p => p.Id));
        Assert.Equal(2, f.Saves[0].Revision);
        Assert.Equal(["p1"], f.Ids());
        Assert.False(f.Customisation.IsEditing);
        Assert.Equal(3, f.Customisation.Revision);
    }

    [Fact]
    public async Task TestRemoveFromDashboardThatCannotBeSavedLeavesTheRemovalPending()
    {
        using var f = new CustomisationFixture();
        f.Saved(2, Quality(), Panel("p1", C.RisksOverTime, 6, 2));
        f.SavesFail(new HttpRequestException("down", null, HttpStatusCode.ServiceUnavailable));
        await f.Customisation.StartAsync(ModulesOnly());

        await f.Customisation.RemoveFromDashboardAsync("q1");

        Assert.True(f.Customisation.IsEditing);
        Assert.True(f.Customisation.HasUnsavedChanges);
        Assert.Equal(["p1"], f.Ids());
        Assert.Equal(E(DashboardCustomiseTexts.SaveFailed), f.Customisation.EditMessage);
    }

    [Fact]
    public async Task TestRemoveFromDashboardIsNotOfferedWhenTheLayoutCannotBeSaved()
    {
        using var f = new CustomisationFixture();
        f.Saved(2, Quality(), Panel("p1", C.RisksOverTime, 6, 2));
        await f.Customisation.StartAsync(User(RiskManagement, ThirdLineMarker));

        Assert.Equal(DashboardPanelState.NoAccess, f.Slot("q1").Status.State);
        Assert.False(f.Slot("q1").Edit!.ShowsRemoveFromDashboard);

        await f.Customisation.BeginEditAsync();
        Assert.False(f.Slot("q1").Edit!.ShowsRemoveFromDashboard); // in the mode it is the edit bar's remove
    }

    private const string ThirdLineMarker = Model.DecisionCycle.ThirdLineAssurance.PermissionKey;
}
