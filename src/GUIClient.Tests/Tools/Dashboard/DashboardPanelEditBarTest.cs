using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using GUIClient.Models.Dashboard;
using GUIClient.Tests.Tools.RiskIndex;
using GUIClient.Tools.Dashboard;
using JetBrains.Annotations;
using Xunit;
using static GUIClient.Tests.Tools.Dashboard.DashboardTestSupport;
using C = GUIClient.Tools.Dashboard.DashboardPanelCatalog;

namespace GUIClient.Tests.Tools.Dashboard;

/// <summary>
/// T455 (S61 §6.2, §6.6, §9.2): a panel's edit bar — which of its buttons apply where the panel stands, the sizes and
/// closed-list settings its type admits, the accessible names, and "remove from dashboard" on a no-access card — and
/// that each control asks the customise mode, by panel id, for exactly one operation.
/// </summary>
[TestSubject(typeof(DashboardPanelEditBar))]
public class DashboardPanelEditBarTest
{
    private sealed class RecordingActions : IDashboardPanelEditActions
    {
        public List<string> Calls { get; } = [];

        public void MoveBy(string panelId, int delta) => Calls.Add($"move {panelId} {delta}");

        public void Resize(string panelId, DashboardPanelSize size) => Calls.Add($"resize {panelId} {size.ColSpan}x{size.RowSpan}");

        public void Remove(string panelId) => Calls.Add($"remove {panelId}");

        public void Configure(string panelId, string key, string? value) => Calls.Add($"configure {panelId} {key}={value}");

        public Task RemoveFromDashboardAsync(string panelId)
        {
            Calls.Add($"remove-from-dashboard {panelId}");
            return Task.CompletedTask;
        }
    }

    private sealed class Fixture : System.IDisposable
    {
        public Fixture(DashboardLayout layout, Model.Authentication.AuthenticatedUserInfo? user = null)
        {
            Host = new DashboardHost(new DashboardHostOptions
            {
                Text = RiskIndexTestText.English,
                Culture = CultureInfo.InvariantCulture,
                Clock = new DashboardClock(),
                CreateContent = (panel, _) => C.Find(panel.Type) is null ? null : new FakePanelContent()
            });
            Host.AttachEditor(Actions);
            Host.Start(user ?? ModulesOnly(), layout);
        }

        public RecordingActions Actions { get; } = new();

        public DashboardHost Host { get; }

        public DashboardPanelEditBar Bar(string id) => Host.Slots.Single(s => s.Id == id).Edit!;

        /// <summary>What the customise mode does after each change: tells every bar where it stands.</summary>
        public void Update(bool editing, bool customisable = true)
        {
            for (var i = 0; i < Host.Slots.Count; i++) Host.Slots[i].Edit!.Update(i, Host.Slots.Count, editing, customisable);
        }

        public void Dispose() => Host.Dispose();
    }

    private static string E(string key) => CustomisationFixture.E(key);

    private sealed class NodeFixture : System.IDisposable
    {
        public NodeFixture(string? node, params DashboardSettingOption[] choices)
        {
            Host = new DashboardHost(new DashboardHostOptions
            {
                Text = RiskIndexTestText.English,
                Culture = CultureInfo.InvariantCulture,
                Clock = new DashboardClock(),
                CreateContent = (_, _) => new FakePanelContent(),
                SettingChoices = (setting, _) =>
                {
                    Reads.Add(setting.Key);
                    return Task.FromResult<IReadOnlyList<DashboardSettingOption>>(choices);
                }
            });
            Host.AttachEditor(Actions);
            var settings = node is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["node"] = node };
            Host.Start(Everything(), new DashboardLayout([new DashboardPanel("h", C.IcrHeadline, 3, 1, settings)]));
        }

        public List<string> Reads { get; } = [];

        public RecordingActions Actions { get; } = new();

        public DashboardHost Host { get; }

        public DashboardPanelEditBar Bar => Host.Slots.Single().Edit!;

        public DashboardSettingEditor Node => Bar.Settings.Single(s => s.Key == "node");

        public void Dispose() => Host.Dispose();
    }

    /// <summary>
    /// T457 (S61 §6.4): an index panel's node is offered in the edit bar. Its values are read when the mode opens — never
    /// on a dashboard only being looked at — and the current value stays offered and selected even when the list no
    /// longer has it, so opening the mode never changes what the panel reads.
    /// </summary>
    [Fact]
    public void TestTheNodeIsReadWhenTheModeOpensAndKeepsTheCurrentValue()
    {
        using var f = new NodeFixture("e:9", new DashboardSettingOption("org", "Organization"),
            new DashboardSettingOption("e:1", "Unit A"));

        Assert.Equal(["e:9"], f.Node.Options.Select(o => o.Value));
        Assert.Empty(f.Reads);

        f.Bar.Update(0, 1, editing: true, customisable: true);

        Assert.Equal(["node"], f.Reads);
        Assert.Equal(["e:9", "org", "e:1"], f.Node.Options.Select(o => o.Value));
        Assert.Equal("e:9", f.Node.Selected?.Value);
        Assert.Empty(f.Actions.Calls);
    }

    [Fact]
    public void TestPickingANodeConfiguresThePanelAndTheChoicesAreReadOnce()
    {
        using var f = new NodeFixture("org", new DashboardSettingOption("org", "Organization"),
            new DashboardSettingOption("e:1", "Unit A"));
        Assert.Equal(E("DashboardSetting_node_org"), f.Node.Options.Single().Label);

        f.Bar.Update(0, 1, editing: true, customisable: true);
        f.Node.Selected = f.Node.Options.Single(o => o.Value == "e:1");
        f.Bar.Update(0, 1, editing: false, customisable: true);
        f.Bar.Update(0, 1, editing: true, customisable: true);

        Assert.Equal(["configure h node=e:1"], f.Actions.Calls);
        Assert.Equal(["node"], f.Reads);
        Assert.Equal(["org", "e:1"], f.Node.Options.Select(o => o.Value));
    }

    [Fact]
    public void TestAHostWithoutChoicesOffersNoNode()
    {
        using var f = new Fixture(new DashboardLayout([new DashboardPanel("h", C.IcrHeadline, 3, 1,
            new Dictionary<string, string> { ["node"] = "org" })]), Everything());

        Assert.DoesNotContain(f.Bar("h").Settings, s => s.Key == "node");
    }

    [Fact]
    public void TestWithoutACustomiseModeAPanelHasNoEditBar()
    {
        using var f = new DashboardHostFixture();
        f.Host.Start(ModulesOnly(), DashboardHostLayouts.TodaysFour());

        Assert.All(f.Host.Slots, s => Assert.Null(s.Edit));
    }

    [Fact]
    public void TestOutsideTheModeNothingIsOfferedAndTheNameIsTheTitle()
    {
        using var f = new Fixture(DashboardHostLayouts.TodaysFour());
        f.Update(editing: false);

        var bar = f.Bar("p2");
        Assert.False(bar.IsEditing);
        Assert.False(bar.CanMoveBefore || bar.CanMoveAfter || bar.CanResize || bar.CanRemove || bar.HasSettings);
        Assert.Equal(E(C.Find(C.VulnerabilitiesStats)!.NameKey), bar.AccessibleName);
        Assert.False(bar.ShowsRemoveFromDashboard);
        Assert.Null(bar.DragHandleToolTip); // T456: the title drags nothing outside the mode
    }

    [Fact]
    public void TestInTheModeTheBarKnowsWhereThePanelStands()
    {
        using var f = new Fixture(DashboardHostLayouts.TodaysFour());
        f.Update(editing: true);

        Assert.Equal((false, true), (f.Bar("p1").CanMoveBefore, f.Bar("p1").CanMoveAfter));
        Assert.Equal((true, true), (f.Bar("p2").CanMoveBefore, f.Bar("p2").CanMoveAfter));
        Assert.Equal((true, false), (f.Bar("p4").CanMoveBefore, f.Bar("p4").CanMoveAfter));
        Assert.Equal((2, 4), (f.Bar("p2").Position, f.Bar("p2").Count));
        Assert.Equal($"{E(C.Find(C.VulnerabilitiesStats)!.NameKey)}, position 2 of 4", f.Bar("p2").AccessibleName);
        Assert.Equal($"Move before: {E(C.Find(C.VulnerabilitiesStats)!.NameKey)}", f.Bar("p2").MoveBeforeName);
        Assert.True(f.Bar("p2").CanRemove);
        Assert.Equal(E(DashboardCustomiseTexts.DragHandle), f.Bar("p2").DragHandleToolTip); // T456: the title drags it
        Assert.Equal(E(DashboardCustomiseTexts.DragHandle), f.Bar("p2").StrDragHandle);
    }

    [Fact]
    public async Task TestEachControlAsksForOneOperationOnItsPanel()
    {
        using var f = new Fixture(DashboardHostLayouts.TodaysFour());
        f.Update(editing: true);
        var bar = f.Bar("p2");

        await bar.BtMoveBeforeClicked.Execute();
        await bar.BtMoveAfterClicked.Execute();
        await bar.BtRemoveClicked.Execute();
        bar.SelectedSize = bar.Sizes.Single(s => s.Size == new DashboardPanelSize(12, 2));
        bar.SelectedSize = bar.Sizes.Single(s => s.Size == new DashboardPanelSize(6, 2)); // the current size: nothing
        bar.SelectedSize = null;

        Assert.Equal(["move p2 -1", "move p2 1", "remove p2", "resize p2 12x2"], f.Actions.Calls);
    }

    [Fact]
    public void TestTheSizesAreTheTypesWithTheirLabels()
    {
        using var f = new Fixture(DashboardHostLayouts.TodaysFour());
        f.Update(editing: true);
        var bar = f.Bar("p1");

        Assert.Equal(["4 × 2", "6 × 2", "8 × 2", "6 × 3", "12 × 2", "12 × 3"], bar.Sizes.Select(s => s.Label));
        Assert.Equal(new DashboardPanelSize(6, 2), bar.SelectedSize!.Size);
        Assert.Equal("6 × 2", bar.SizeText);
        Assert.True(bar.CanResize);
        Assert.Equal("6 × 2", bar.Sizes[1].ToString());
    }

    [Fact]
    public void TestAWindowSettingIsOfferedWithItsLabelsAndConfiguresThePanel()
    {
        using var f = new Fixture(Layout(Panel("p1", C.RisksOverTime, 6, 2, ("windowDays", "30")), Panel("p3", C.RisksPanel, 6, 2)));
        f.Update(editing: true);

        var window = Assert.Single(f.Bar("p1").Settings);
        Assert.Equal(E("DashboardSetting_windowDays_Name"), window.StrName);
        Assert.Equal($"{window.StrName}: {E(C.Find(C.RisksOverTime)!.NameKey)}", window.AccessibleName);
        Assert.Equal("30", window.Selected!.Value);
        Assert.True(f.Bar("p1").HasSettings);
        Assert.Empty(f.Bar("p3").Settings);
        Assert.False(f.Bar("p3").HasSettings);

        window.Selected = window.Options.Single(o => o.Value == "365");
        window.Selected = window.Options.Single(o => o.Value == "365");
        window.Selected = null;

        Assert.Equal(["configure p1 windowDays=365"], f.Actions.Calls);
    }

    [Fact]
    public void TestAPanelOfAnUnknownTypeCanOnlyBeMovedAndRemoved()
    {
        using var f = new Fixture(Layout(Panel("x", FutureType, 5, 2), Panel("p1", C.RisksOverTime, 6, 2)));
        f.Update(editing: true);

        var bar = f.Bar("x");
        Assert.Empty(bar.Sizes);
        Assert.False(bar.CanResize);
        Assert.Null(bar.SelectedSize);
        Assert.Equal("5 × 2", bar.SizeText);
        Assert.Empty(bar.Settings);
        Assert.True(bar.CanMoveAfter);
        Assert.True(bar.CanRemove);
    }

    [Fact]
    public async Task TestRemoveFromDashboardIsOfferedOnlyOnANoAccessCardOutsideTheModeWhenTheLayoutCanBeSaved()
    {
        using var f = new Fixture(Layout(Panel("q1", C.IcrQuality, 4, 1, ("node", "org")), Panel("p1", C.RisksOverTime, 6, 2)));

        f.Update(editing: false, customisable: true);
        Assert.Equal(DashboardPanelState.NoAccess, f.Host.Slots[0].Status.State);
        Assert.True(f.Bar("q1").ShowsRemoveFromDashboard);
        Assert.False(f.Bar("p1").ShowsRemoveFromDashboard);
        Assert.Equal($"Remove from dashboard: {E(C.Find(C.IcrQuality)!.NameKey)}", f.Bar("q1").RemoveFromDashboardName);

        await f.Bar("q1").BtRemoveFromDashboardClicked.Execute();
        Assert.Equal(["remove-from-dashboard q1"], f.Actions.Calls);

        f.Update(editing: true, customisable: true);
        Assert.False(f.Bar("q1").ShowsRemoveFromDashboard);

        f.Update(editing: false, customisable: false);
        Assert.False(f.Bar("q1").ShowsRemoveFromDashboard);
    }
}
