using System.Collections.Generic;
using System.Linq;
using GUIClient.Models.Dashboard;
using GUIClient.Tools.Dashboard;
using JetBrains.Annotations;
using Xunit;
using static GUIClient.Tests.Tools.Dashboard.DashboardTestSupport;
using C = GUIClient.Tools.Dashboard.DashboardPanelCatalog;
using O = GUIClient.Tools.Dashboard.DashboardEditOutcome;

namespace GUIClient.Tests.Tools.Dashboard;

/// <summary>
/// T453 (S61 §6.2, §9.1, §11): the editor's operations as pure functions — the 24 and 4 limits, single-instance and
/// per-connection types, moves at the edges and to any position (what drag and drop uses), sizes the type admits,
/// settings it declares, and entries of an unknown type left untouched. A refusal returns the layout it was given.
/// </summary>
[TestSubject(typeof(DashboardLayoutEditor))]
public class DashboardLayoutEditorTest
{
    private static string[] Ids(DashboardLayout layout) => layout.Panels.Select(p => p.Id).ToArray();

    private static void AssertRefused(DashboardLayout before, DashboardEditResult result, O outcome)
    {
        Assert.Equal(outcome, result.Outcome);
        Assert.True(result.IsRefused);
        Assert.Same(before, result.Layout);
    }

    [Fact]
    public void TestAddAppendsAnEntryAtTheTypesDefaultSizeAndFocusesIt()
    {
        var result = DashboardLayoutEditor.Add(Five(), C.IcrTrend, Everything());

        Assert.Equal(O.Changed, result.Outcome);
        var added = result.Layout.Panels[^1];
        Assert.Equal(("p1", C.IcrTrend, new DashboardPanelSize(6, 1)), (added.Id, added.Type, added.Size));
        Assert.Equal(new Dictionary<string, string> { ["series"] = "icr", ["windowDays"] = "90" }, added.Settings);
        Assert.Equal("p1", result.FocusPanelId);
        Assert.Equal(Ids(Five()), Ids(result.Layout).Take(5));
    }

    [Fact]
    public void TestAddTakesTheCallersInitialSettingsAndPosition()
    {
        var settings = DashboardPanelSettings.Initial(C.Find(C.IcrHeadline)!, "e:12", null);

        var result = DashboardLayoutEditor.Add(Five(), C.IcrHeadline, Everything(), settings, insertAt: 0);

        Assert.Equal(["p1", "a", "b", "c", "d", "e"], Ids(result.Layout));
        Assert.Equal("e:12", result.Layout.Panels[0].Setting("node"));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(6)]
    public void TestAddAtAPositionOutsideTheLayoutIsRefused(int position)
    {
        var layout = Five();
        AssertRefused(layout, DashboardLayoutEditor.Add(layout, C.IcrTrend, Everything(), insertAt: position), O.InvalidPosition);
    }

    [Fact]
    public void TestAddingAnUnknownTypeIsRefused()
    {
        var layout = Five();
        AssertRefused(layout, DashboardLayoutEditor.Add(layout, FutureType, Admin()), O.UnknownType);
    }

    [Fact]
    public void TestAddingATypeTheUserCannotReadIsRefused()
    {
        var layout = DashboardLayout.Empty;

        AssertRefused(layout, DashboardLayoutEditor.Add(layout, C.IcrHeadline, ModulesOnly()), O.PermissionMissing);
        AssertRefused(layout, DashboardLayoutEditor.Add(layout, C.IcrTopRisks, User(IndexView)), O.PermissionMissing);
        AssertRefused(layout, DashboardLayoutEditor.Add(layout, C.RisksPanel, null), O.PermissionMissing);
        Assert.True(DashboardLayoutEditor.Add(layout, C.IcrTopRisks, Everything()).IsChanged);
    }

    [Fact]
    public void TestTheSecurityControlsPanelNeedsGovernanceAndTheRiskRegister()
    {
        var layout = DashboardLayout.Empty;

        AssertRefused(layout, DashboardLayoutEditor.Add(layout, C.ControlsSecurity, Everything()), O.PermissionMissing);
        AssertRefused(layout, DashboardLayoutEditor.Add(layout, C.ControlsSecurity, User(C.GovernancePermission)), O.PermissionMissing);
        Assert.True(DashboardLayoutEditor.Add(layout, C.ControlsSecurity, User(C.GovernancePermission, RiskManagement)).IsChanged);
        Assert.True(DashboardLayoutEditor.Add(layout, C.ControlsSecurity, Admin()).IsChanged);
    }

    [Fact]
    public void TestASingleInstanceTypeCannotBeAddedTwice()
    {
        var layout = Five();
        AssertRefused(layout, DashboardLayoutEditor.Add(layout, C.RisksPanel, Everything()), O.AlreadyPresent);
    }

    [Fact]
    public void TestAMultiInstanceTypeStopsAtFour()
    {
        var layout = DashboardLayout.Empty;
        for (var i = 0; i < 4; i++)
            layout = DashboardLayoutEditor.Add(layout, C.IcrHeadline, Everything()).Layout;

        Assert.Equal(4, layout.CountOf(C.IcrHeadline));
        AssertRefused(layout, DashboardLayoutEditor.Add(layout, C.IcrHeadline, Everything()), O.InstanceLimit);
    }

    [Fact]
    public void TestALayoutStopsAtTwentyFourPanels()
    {
        var layout = DashboardLayout.Empty;
        foreach (var type in new[] { C.IcrHeadline, C.IcrTrend, C.IcrCategories, C.IcrAssetClasses, C.VendorV1Cri })
            for (var i = 1; i <= 4; i++)
                layout = DashboardLayoutEditor.Add(layout, type, Admin(), DashboardPanelSettings.Initial(C.Find(type)!, "org", $"{i}")).Layout;
        foreach (var type in new[] { C.IcrMonthly, C.IcrRiskFactors, C.IcrInventory, C.IcrQuality })
            layout = DashboardLayoutEditor.Add(layout, type, Admin()).Layout;

        Assert.Equal(24, layout.Count);
        AssertRefused(layout, DashboardLayoutEditor.Add(layout, C.RisksPanel, Admin()), O.LayoutFull);
        Assert.Equal(DashboardPanelAvailability.LayoutFull, DashboardLayoutEditor.Availability(layout, C.Find(C.RisksPanel)!, Admin()));
    }

    [Fact]
    public void TestAPerConnectionTypeTakesOneEntryPerConnection()
    {
        var first = DashboardLayoutEditor.Add(DashboardLayout.Empty, C.VendorV1Cri, Everything(),
            new Dictionary<string, string> { ["connection"] = "5" }).Layout;

        AssertRefused(first, DashboardLayoutEditor.Add(first, C.VendorV1Cri, Everything(),
            new Dictionary<string, string> { ["connection"] = "5" }), O.ConnectionInUse);
        Assert.True(DashboardLayoutEditor.Add(first, C.VendorV1Cri, Everything(),
            new Dictionary<string, string> { ["connection"] = "6" }).IsChanged);

        var unset = DashboardLayoutEditor.Add(DashboardLayout.Empty, C.VendorV1Cri, Everything()).Layout;
        AssertRefused(unset, DashboardLayoutEditor.Add(unset, C.VendorV1Cri, Everything()), O.ConnectionInUse);
    }

    [Fact]
    public void TestAddRefusesSettingsTheTypeDoesNotDeclareOrValuesItDoesNotAccept()
    {
        var layout = DashboardLayout.Empty;

        AssertRefused(layout, DashboardLayoutEditor.Add(layout, C.IcrHeadline, Everything(),
            new Dictionary<string, string> { ["filter"] = "name like '%x%'" }), O.SettingNotDeclared);
        AssertRefused(layout, DashboardLayoutEditor.Add(layout, C.IcrTrend, Everything(),
            new Dictionary<string, string> { ["windowDays"] = "45" }), O.SettingValueInvalid);
        AssertRefused(layout, DashboardLayoutEditor.Add(layout, C.IcrHeadline, Everything(),
            new Dictionary<string, string> { ["node"] = "e:abc" }), O.SettingValueInvalid);
    }

    [Fact]
    public void TestANewEntryTakesTheLowestFreeId()
    {
        Assert.Equal("p2", DashboardLayoutEditor.NextId(Layout(Panel("p1", C.RisksPanel, 6, 2), Panel("p3", C.RisksOverTime, 6, 2))));
        Assert.Equal("p1", DashboardLayoutEditor.NextId(DashboardLayout.Empty));
    }

    [Fact]
    public void TestRemoveTakesTheEntryOutAndMovesFocusToTheNextOne()
    {
        var result = DashboardLayoutEditor.Remove(Five(), "b");

        Assert.Equal(["a", "c", "d", "e"], Ids(result.Layout));
        Assert.Equal("c", result.FocusPanelId);
        Assert.Equal("d", DashboardLayoutEditor.Remove(Five(), "e").FocusPanelId);
        Assert.Null(DashboardLayoutEditor.Remove(Layout(Panel("a", C.RisksPanel, 6, 2)), "a").FocusPanelId);
    }

    [Fact]
    public void TestRemoveWorksOnAnEntryOfAnUnknownTypeOrOneTheUserCannotRead()
    {
        var layout = Layout(Panel("a", FutureType, 6, 1), Panel("b", C.ControlsSecurity, 6, 2));

        var result = DashboardLayoutEditor.Remove(DashboardLayoutEditor.Remove(layout, "a").Layout, "b");

        Assert.Equal(DashboardLayout.Empty, result.Layout);
        AssertRefused(layout, DashboardLayoutEditor.Remove(layout, "zz"), O.PanelNotFound);
    }

    [Fact]
    public void TestMovingPastAnEdgeLeavesTheLayoutAlone()
    {
        var layout = Five();

        var first = DashboardLayoutEditor.MoveBy(layout, "a", -1);
        var last = DashboardLayoutEditor.MoveBy(layout, "e", 1);

        Assert.Equal((O.Unchanged, "a"), (first.Outcome, first.FocusPanelId));
        Assert.Equal((O.Unchanged, "e"), (last.Outcome, last.FocusPanelId));
        Assert.Same(layout, first.Layout);
        Assert.False(first.IsRefused);
    }

    [Fact]
    public void TestMovingOneStepSwapsWithTheNeighbourAndKeepsFocus()
    {
        var before = DashboardLayoutEditor.MoveBy(Five(), "c", -1);
        var after = DashboardLayoutEditor.MoveBy(Five(), "c", 1);

        Assert.Equal(["a", "c", "b", "d", "e"], Ids(before.Layout));
        Assert.Equal(["a", "b", "d", "c", "e"], Ids(after.Layout));
        Assert.Equal("c", before.FocusPanelId);
        Assert.Equal(["e", "a", "b", "c", "d"], Ids(DashboardLayoutEditor.MoveBy(Five(), "e", int.MinValue).Layout));
        Assert.Equal(["b", "c", "d", "e", "a"], Ids(DashboardLayoutEditor.MoveBy(Five(), "a", int.MaxValue).Layout));
    }

    public static TheoryData<int, int> Moves()
    {
        var data = new TheoryData<int, int>();
        for (var from = 0; from < 5; from++)
        for (var to = 0; to < 5; to++)
            data.Add(from, to);
        return data;
    }

    /// <summary>Acceptance criterion 20: moving to a position gives the same order as the same number of button presses.</summary>
    [Theory]
    [MemberData(nameof(Moves))]
    public void TestMovingToAnyPositionMatchesRepeatedSteps(int from, int to)
    {
        var layout = Five();
        var id = layout.Panels[from].Id;

        var stepped = layout;
        for (var i = 0; i < System.Math.Abs(to - from); i++)
            stepped = DashboardLayoutEditor.MoveBy(stepped, id, System.Math.Sign(to - from)).Layout;

        var moved = DashboardLayoutEditor.MoveTo(layout, id, to);

        Assert.Equal(stepped, moved.Layout);
        Assert.Equal(to, moved.Layout.IndexOf(id));
        Assert.Equal(from == to ? O.Unchanged : O.Changed, moved.Outcome);
    }

    [Theory]
    [InlineData(0, new[] { "c", "a", "b", "d", "e" })]
    [InlineData(1, new[] { "a", "c", "b", "d", "e" })]
    [InlineData(2, new[] { "a", "b", "c", "d", "e" })]
    [InlineData(3, new[] { "a", "b", "c", "d", "e" })]
    [InlineData(4, new[] { "a", "b", "d", "c", "e" })]
    [InlineData(5, new[] { "a", "b", "d", "e", "c" })]
    public void TestAnInsertionMarkPutsTheEntryInThatGap(int mark, string[] expected)
    {
        Assert.Equal(expected, Ids(DashboardLayoutEditor.MoveToInsertionPoint(Five(), "c", mark).Layout));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(5)]
    public void TestMovingToAPositionOutsideTheLayoutIsRefused(int index)
    {
        var layout = Five();

        AssertRefused(layout, DashboardLayoutEditor.MoveTo(layout, "a", index), O.InvalidPosition);
        AssertRefused(layout, DashboardLayoutEditor.MoveToInsertionPoint(layout, "a", index == 5 ? 6 : index), O.InvalidPosition);
        AssertRefused(layout, DashboardLayoutEditor.MoveTo(layout, "zz", 0), O.PanelNotFound);
    }

    [Fact]
    public void TestResizeAcceptsOnlyASizeTheTypeAdmits()
    {
        var layout = Five();

        var wider = DashboardLayoutEditor.Resize(layout, "a", new DashboardPanelSize(12, 3));

        Assert.Equal(new DashboardPanelSize(12, 3), wider.Layout.Panels[0].Size);
        Assert.Equal("a", wider.FocusPanelId);
        AssertRefused(layout, DashboardLayoutEditor.Resize(layout, "e", new DashboardPanelSize(12, 3)), O.SizeNotAllowed);
        AssertRefused(layout, DashboardLayoutEditor.Resize(layout, "a", new DashboardPanelSize(9, 2)), O.SizeNotAllowed);
        Assert.Equal(O.Unchanged, DashboardLayoutEditor.Resize(layout, "a", new DashboardPanelSize(6, 2)).Outcome);
    }

    [Fact]
    public void TestSteppingWalksTheTypesSizesAndStopsAtEachEnd()
    {
        var layout = Layout(Panel("h", C.IcrHeadline, 3, 1));
        var sizes = new List<DashboardPanelSize>();

        for (var i = 0; i < 4; i++)
        {
            layout = DashboardLayoutEditor.StepSize(layout, "h", 1).Layout;
            sizes.Add(layout.Panels[0].Size);
        }

        Assert.Equal([new(4, 1), new(6, 1), new(6, 1), new(6, 1)], sizes);
        Assert.Equal(O.Unchanged, DashboardLayoutEditor.StepSize(layout, "h", 1).Outcome);
        Assert.Equal(new DashboardPanelSize(3, 1), DashboardLayoutEditor.StepSize(layout, "h", -10).Layout.Panels[0].Size);
    }

    [Fact]
    public void TestSteppingFromASizeTheTypeDoesNotListGoesToItsDefault()
    {
        var layout = Layout(Panel("h", C.IcrHeadline, 12, 3));

        Assert.Equal(new DashboardPanelSize(3, 1), DashboardLayoutEditor.StepSize(layout, "h", 1).Layout.Panels[0].Size);
        Assert.Equal(new DashboardPanelSize(3, 1), DashboardLayoutEditor.StepSize(layout, "h", -1).Layout.Panels[0].Size);
    }

    [Fact]
    public void TestConfigureStoresOnlyDeclaredSettingsWithAcceptedValues()
    {
        var layout = Layout(Panel("t", C.IcrTrend, 6, 1, ("node", "org")));

        var window = DashboardLayoutEditor.Configure(layout, "t", "windowDays", "365");
        var node = DashboardLayoutEditor.Configure(layout, "t", "node", "e:3;c:server");
        var cleared = DashboardLayoutEditor.Configure(layout, "t", "node", null);

        Assert.Equal("365", window.Layout.Panels[0].Setting("windowDays"));
        Assert.Equal("e:3;c:server", node.Layout.Panels[0].Setting("node"));
        Assert.Null(cleared.Layout.Panels[0].Setting("node"));
        Assert.Equal(O.Unchanged, DashboardLayoutEditor.Configure(layout, "t", "node", "org").Outcome);
        AssertRefused(layout, DashboardLayoutEditor.Configure(layout, "t", "windowDays", "7"), O.SettingValueInvalid);
        AssertRefused(layout, DashboardLayoutEditor.Configure(layout, "t", "node", " org"), O.SettingValueInvalid);
        AssertRefused(layout, DashboardLayoutEditor.Configure(layout, "t", "class", "devices"), O.SettingNotDeclared);
        AssertRefused(layout, DashboardLayoutEditor.Configure(layout, "zz", "node", "org"), O.PanelNotFound);
    }

    [Fact]
    public void TestAConnectionAnotherEntryReadsCannotBeChosenAgain()
    {
        var layout = Layout(Panel("v1", C.VendorV1Cri, 4, 1, ("connection", "5")), Panel("v2", C.VendorV1Cri, 4, 1, ("connection", "6")));

        AssertRefused(layout, DashboardLayoutEditor.Configure(layout, "v2", "connection", "5"), O.ConnectionInUse);
        Assert.Equal(O.Unchanged, DashboardLayoutEditor.Configure(layout, "v1", "connection", "5").Outcome);
        Assert.True(DashboardLayoutEditor.Configure(layout, "v2", "connection", "8").IsChanged);
    }

    [Fact]
    public void TestAnEntryOfAnUnknownTypeIsNeverResizedOrConfigured()
    {
        var layout = Layout(Panel("f", FutureType, 6, 1, ("knob", "11")));

        AssertRefused(layout, DashboardLayoutEditor.Resize(layout, "f", new DashboardPanelSize(12, 1)), O.UnknownType);
        AssertRefused(layout, DashboardLayoutEditor.StepSize(layout, "f", 1), O.UnknownType);
        AssertRefused(layout, DashboardLayoutEditor.Configure(layout, "f", "knob", "12"), O.UnknownType);
    }

    /// <summary>§6.6: an entry this version does not know is preserved, as it came, through every edit of the others.</summary>
    [Fact]
    public void TestAnEntryOfAnUnknownTypeSurvivesEveryEditOfTheOthers()
    {
        var future = Panel("f", FutureType, 8, 3, ("knob", "11"), ("mode", "x"));
        var layout = Layout(Panel("a", C.RisksPanel, 6, 2), future, Panel("t", C.IcrTrend, 6, 1));

        layout = DashboardLayoutEditor.Add(layout, C.IcrHeadline, Everything()).Layout;
        layout = DashboardLayoutEditor.MoveBy(layout, "a", 1).Layout;
        layout = DashboardLayoutEditor.MoveTo(layout, "p1", 0).Layout;
        layout = DashboardLayoutEditor.Resize(layout, "t", new DashboardPanelSize(12, 1)).Layout;
        layout = DashboardLayoutEditor.Configure(layout, "t", "series", "exp").Layout;
        layout = DashboardLayoutEditor.Remove(layout, "a").Layout;

        Assert.Equal(["p1", "f", "t"], Ids(layout));
        Assert.Equal(future, layout.Find("f"));
        Assert.True(DashboardLayoutRules.IsValid(layout));
    }

    [Fact]
    public void TestAvailabilityPutsPermissionBeforePresenceAndPresenceBeforeTheLimits()
    {
        var full = new DashboardLayout(Enumerable.Range(1, 24).Select(i => Panel($"x{i}", FutureType, 3, 1)));
        var withPanel = Layout(Panel("a", C.RisksPanel, 6, 2));

        Assert.Equal(DashboardPanelAvailability.PermissionMissing,
            DashboardLayoutEditor.Availability(withPanel, C.Find(C.RisksPanel)!, User(Vulnerabilities)));
        Assert.Equal(DashboardPanelAvailability.AlreadyPresent,
            DashboardLayoutEditor.Availability(withPanel, C.Find(C.RisksPanel)!, ModulesOnly()));
        Assert.Equal(DashboardPanelAvailability.LayoutFull, DashboardLayoutEditor.Availability(full, C.Find(C.RisksPanel)!, ModulesOnly()));
        Assert.Equal(DashboardPanelAvailability.Available, DashboardLayoutEditor.Availability(withPanel, C.Find(C.RisksOverTime)!, ModulesOnly()));
    }
}
