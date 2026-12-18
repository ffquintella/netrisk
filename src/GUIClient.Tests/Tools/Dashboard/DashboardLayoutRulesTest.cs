using System;
using System.Collections.Generic;
using System.Linq;
using GUIClient.Models.Dashboard;
using GUIClient.Tools.Dashboard;
using JetBrains.Annotations;
using Xunit;
using static GUIClient.Tests.Tools.Dashboard.DashboardTestSupport;
using C = GUIClient.Tools.Dashboard.DashboardPanelCatalog;
using R = GUIClient.Tools.Dashboard.DashboardLayoutRules;

namespace GUIClient.Tests.Tools.Dashboard;

/// <summary>
/// T453 (S61 §7.2, §7.3, §6.4): the layout model, the server's shape rules mirrored on the client, the catalogue's own
/// rules, and what a setting may hold — only a closed-list value, a node key or a connection id, never free text.
/// </summary>
[TestSubject(typeof(DashboardLayoutRules))]
public class DashboardLayoutRulesTest
{
    private static string[] Codes(DashboardLayout layout) => R.Violations(layout).Select(v => $"{v.Code}@{v.PanelId}").ToArray();

    [Fact]
    public void TestEveryFactoryLayoutIsValid()
    {
        foreach (var user in new[] { ModulesOnly(), Everything(), Admin(), User(IndexView) })
        foreach (var connection in new[] { "4", null })
            Assert.Empty(Codes(DefaultDashboardLayout.Factory(Global(user, connection))));
    }

    [Theory]
    [InlineData("p1", true)]
    [InlineData("abcdefghij012345", true)]
    [InlineData("abcdefghij0123456", false)]
    [InlineData("P1", false)]
    [InlineData("p-1", false)]
    [InlineData("", false)]
    [InlineData("p 1", false)]
    public void TestAnIdIsLowerCaseLettersAndDigits(string id, bool valid)
    {
        Assert.Equal(valid, R.IsValidId(id));
    }

    [Theory]
    [InlineData("icr.headline", true)]
    [InlineData("a.b_c.d.e9", true)]
    [InlineData("icr", false)]
    [InlineData("a.b.c.d.e", false)]
    [InlineData("Icr.headline", false)]
    [InlineData("icr..headline", false)]
    [InlineData("icr.", false)]
    [InlineData("_icr.headline", false)]
    [InlineData("icr.head-line", false)]
    [InlineData("icr.headline\n", false)]
    public void TestATypeFollowsTheServersPattern(string type, bool valid)
    {
        Assert.Equal(valid, R.IsValidType(type));
    }

    [Fact]
    public void TestATypeIsAtMostSixtyFourCharacters()
    {
        Assert.True(R.IsValidType("a." + new string('b', 62)));
        Assert.False(R.IsValidType("a." + new string('b', 63)));
    }

    [Theory]
    [InlineData("node", true)]
    [InlineData("windowDays", true)]
    [InlineData("a", true)]
    [InlineData("1node", false)]
    [InlineData("window_days", false)]
    [InlineData("nó", false)]
    [InlineData("", false)]
    public void TestASettingKeyIsAnAsciiIdentifier(string key, bool valid)
    {
        Assert.Equal(valid, R.IsValidSettingKey(key));
        Assert.False(R.IsValidSettingKey("a" + new string('b', 32)));
    }

    [Fact]
    public void TestTheShapeRulesAreTheServers()
    {
        var tooMany = new DashboardLayout(Enumerable.Range(1, 25).Select(i => Panel($"x{i}", FutureType, 3, 1)));
        var nineSettings = Enumerable.Range(1, 9).Select(i => ($"k{i}", "v")).ToArray();

        Assert.Equal(["layout_schema_unsupported@"], Codes(Layout() with { Schema = 2 }));
        Assert.Equal(["layout_too_many_panels@"], Codes(tooMany));
        Assert.Equal(["layout_invalid@a"], Codes(Layout(Panel("a", C.RisksPanel, 6, 2), Panel("a", C.RisksOverTime, 6, 2))));
        Assert.Equal(["layout_invalid@A"], Codes(Layout(Panel("A", C.RisksPanel, 6, 2))));
        Assert.Equal(["layout_invalid@a"], Codes(Layout(Panel("a", "risks", 6, 2))));
        Assert.Equal(["layout_invalid@a"], Codes(Layout(Panel("a", FutureType, 9, 2))));
        Assert.Equal(["layout_invalid@a"], Codes(Layout(Panel("a", FutureType, 6, 4))));
        Assert.Equal(["layout_invalid@a"], Codes(Layout(Panel("a", FutureType, 6, 1, nineSettings))));
        Assert.Equal(["layout_invalid@a"], Codes(Layout(Panel("a", FutureType, 6, 1, ("bad-key", "v")))));
        Assert.Equal(["layout_invalid@a"], Codes(Layout(Panel("a", FutureType, 6, 1, ("k", new string('v', 129))))));
        Assert.Empty(Codes(Layout(Panel("a", FutureType, 6, 1, ("k", new string('v', 128))))));
    }

    [Fact]
    public void TestTheCatalogueRulesApplyOnlyToKnownTypes()
    {
        Assert.Equal(["panel_size_not_allowed@a"], Codes(Layout(Panel("a", C.IcrHeadline, 12, 3))));
        Assert.Equal(["panel_instance_limit@b"], Codes(Layout(Panel("a", C.RisksPanel, 6, 2), Panel("b", C.RisksPanel, 6, 2))));
        Assert.Equal(["panel_instance_limit@e"], Codes(new DashboardLayout(new[] { "a", "b", "c", "d", "e" }
            .Select(id => Panel(id, C.IcrHeadline, 3, 1)))));
        Assert.Equal(["panel_connection_in_use@b"], Codes(Layout(
            Panel("a", C.VendorV1Cri, 4, 1, ("connection", "3")), Panel("b", C.VendorV1Cri, 4, 1, ("connection", "3")))));
        Assert.Equal(["panel_setting_invalid@a"], Codes(Layout(Panel("a", C.IcrTrend, 6, 1, ("windowDays", "45")))));
        Assert.Empty(Codes(Layout(Panel("a", C.IcrTrend, 6, 1, ("futureKnob", "x")))));
        Assert.Empty(Codes(new DashboardLayout(Enumerable.Range(1, 6).Select(i => Panel($"f{i}", FutureType, 12, 3)))));
    }

    [Theory]
    [InlineData("org", true)]
    [InlineData("scope", true)]
    [InlineData("e:12", true)]
    [InlineData("e:12;c:server", true)]
    [InlineData("u;c:devices", true)]
    [InlineData("e:0", false)]
    [InlineData("e:abc", false)]
    [InlineData(" org", false)]
    [InlineData("org ", false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("SELECT 1", false)]
    public void TestANodeIsAKeyTheIndexGrammarAccepts(string value, bool accepted)
    {
        Assert.Equal(accepted, DashboardPanelSetting.Node.Accepts(value));
    }

    [Theory]
    [InlineData("12", true)]
    [InlineData("1", true)]
    [InlineData("0", false)]
    [InlineData("-1", false)]
    [InlineData("012", false)]
    [InlineData("+12", false)]
    [InlineData("1.0", false)]
    [InlineData("99999999999", false)]
    [InlineData("api-key", false)]
    public void TestAConnectionIsAPositiveIdInItsCanonicalForm(string value, bool accepted)
    {
        Assert.Equal(accepted, DashboardPanelSetting.Connection.Accepts(value));
    }

    [Fact]
    public void TestAChoiceAcceptsOnlyItsListAndItsDefaultMustBeInIt()
    {
        var window = C.Find(C.IcrTrend)!.FindSetting("windowDays")!;

        Assert.True(window.Accepts("365"));
        Assert.False(window.Accepts("366"));
        Assert.False(window.Accepts(null));
        Assert.Throws<ArgumentException>(() => DashboardPanelSetting.Choice("windowDays", "7", ["30", "90"]));
    }

    [Fact]
    public void TestANewEntryStartsWithTheDefaultsAndOnlyValidNodeAndConnection()
    {
        var trend = C.Find(C.IcrTrend)!;
        var v1 = C.Find(C.VendorV1Cri)!;

        Assert.Equal(new Dictionary<string, string> { ["node"] = "e:2", ["series"] = "icr", ["windowDays"] = "90" },
            DashboardPanelSettings.Initial(trend, "e:2", "5"));
        Assert.Equal(new Dictionary<string, string> { ["series"] = "icr", ["windowDays"] = "90" },
            DashboardPanelSettings.Initial(trend, "e:x", null));
        Assert.Equal(new Dictionary<string, string> { ["connection"] = "5", ["windowDays"] = "90" },
            DashboardPanelSettings.Initial(v1, "org", "5"));
        Assert.Empty(DashboardPanelSettings.Initial(C.Find(C.RisksPanel)!, "org", "5"));
    }

    [Fact]
    public void TestAStoredValueOutsideItsListReadsAsTheTypesDefault()
    {
        var trend = C.Find(C.IcrTrend)!;

        var effective = DashboardPanelSettings.Effective(trend, Panel("t", C.IcrTrend, 6, 1, ("windowDays", "45"), ("series", "exp"), ("x", "y")));

        Assert.Equal(new Dictionary<string, string?> { ["node"] = null, ["windowDays"] = "90", ["series"] = "exp" }, effective);
    }

    [Fact]
    public void TestPanelsCompareBySettingsContentNotByReference()
    {
        var a = new DashboardPanel("a", C.IcrTrend, 6, 1, new Dictionary<string, string> { ["node"] = "org", ["series"] = "icr" });
        var b = new DashboardPanel("a", C.IcrTrend, 6, 1, new SortedDictionary<string, string> { ["series"] = "icr", ["node"] = "org" });

        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, b.WithSetting("series", "exp"));
        Assert.NotEqual(a, a.WithSetting("node", null));
        Assert.Equal(a, a.WithSetting("series", "exp").WithSetting("series", "icr"));
    }

    [Fact]
    public void TestAPanelKeepsItsOwnCopyOfTheSettings()
    {
        var settings = new Dictionary<string, string> { ["node"] = "org" };
        var panel = new DashboardPanel("a", C.IcrHeadline, 3, 1, settings);
        var copy = panel with { Settings = settings };

        settings["node"] = "e:1";
        settings["extra"] = "x";

        Assert.Equal("org", panel.Setting("node"));
        Assert.Equal("org", copy.Setting("node"));
        Assert.Single(panel.Settings);
    }

    [Fact]
    public void TestANullSettingIsDroppedAndANullIdOrTypeIsRefused()
    {
        var panel = new DashboardPanel("a", C.IcrHeadline, 3, 1, [new KeyValuePair<string, string>("node", null!)]);

        Assert.Empty(panel.Settings);
        Assert.Throws<ArgumentNullException>(() => new DashboardPanel(null!, C.IcrHeadline, 3, 1));
        Assert.Throws<ArgumentNullException>(() => new DashboardPanel("a", null!, 3, 1));
        Assert.Throws<ArgumentException>(() => new DashboardLayout([Panel("a", C.RisksPanel, 6, 2), null!]));
    }

    [Fact]
    public void TestLayoutsCompareByTheirPanelsInOrder()
    {
        Assert.Equal(Five(), Five());
        Assert.NotEqual(Five(), DashboardLayoutEditor.MoveBy(Five(), "a", 1).Layout);
        Assert.Equal(Five().Panels.Reverse(), new DashboardLayout(Five().Panels.Reverse()).Panels);
        Assert.Equal((2, -1, "c"), (Five().IndexOf("c"), Five().IndexOf("zz"), Five().Find("c")!.Id));
        Assert.Null(Five().Find(null));
        Assert.Equal(1, Five().CountOf(C.RisksPanel));
    }
}
