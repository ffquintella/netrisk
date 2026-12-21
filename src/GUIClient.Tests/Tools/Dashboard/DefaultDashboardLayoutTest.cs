using System.Collections.Generic;
using System.Linq;
using GUIClient.Models.Dashboard;
using GUIClient.Tools.Dashboard;
using JetBrains.Annotations;
using Model.Authentication;
using Xunit;
using static GUIClient.Tests.Tools.Dashboard.DashboardTestSupport;
using C = GUIClient.Tools.Dashboard.DashboardPanelCatalog;

namespace GUIClient.Tests.Tools.Dashboard;

/// <summary>
/// T453 (S61 §6.5, §6.4, acceptance criteria 1 and 18): the layout of a user without one of their own — the organisation
/// default when there is one, else the factory layout — never shows a panel the user cannot read, and never names a unit.
/// </summary>
[TestSubject(typeof(DefaultDashboardLayout))]
public class DefaultDashboardLayoutTest
{
    private static readonly string[] TodaysFour = [C.RisksOverTime, C.VulnerabilitiesStats, C.RisksPanel, C.VulnerabilitiesSla];

    [Fact]
    public void TestWithoutTheIndexAUserWithBothModulesSeesTodaysFourPanelsInTodaysOrder()
    {
        var layout = DefaultDashboardLayout.Resolve(null, Global(ModulesOnly()));

        Assert.Equal(TodaysFour, Types(layout));
        Assert.All(layout.Panels, p => Assert.Equal(new DashboardPanelSize(6, 2), p.Size));
        Assert.Equal(["p1", "p2", "p3", "p4"], layout.Panels.Select(p => p.Id));
        Assert.Equal("90", layout.Panels[0].Setting("windowDays")); // today's chart reads 90 days (T455)
    }

    [Fact]
    public void TestAnIndexReaderWithAVisionOneConnectionGetsTheHighlightRowAboveTodaysPanels()
    {
        var layout = DefaultDashboardLayout.Resolve(null, Global(Everything(), connection: "7"));

        Assert.Equal([C.IcrHeadline, C.IcrTrend, C.VendorV1Cri, C.IcrCategories, C.IcrAssetClasses, .. TodaysFour], Types(layout));
        Assert.Equal([3, 6, 3, 6, 6], layout.Panels.Take(5).Select(p => p.ColSpan));
        Assert.All(layout.Panels.Take(5), p => Assert.Equal(1, p.RowSpan));
        Assert.Equal("7", layout.Panels[2].Setting("connection"));
        Assert.Equal("90", layout.Panels[2].Setting("windowDays"));
        Assert.Null(layout.Panels[2].Setting("node"));
    }

    /// <summary>The spec's "the trend takes 9" is not a span a layout may hold (§7.3), so the row is 4 + 8.</summary>
    [Fact]
    public void TestWithoutAConnectionTheHeadlineAndTheTrendStillFillTheFirstLine()
    {
        var layout = DefaultDashboardLayout.Resolve(null, Global(Everything()));

        Assert.Equal([C.IcrHeadline, C.IcrTrend, C.IcrCategories, C.IcrAssetClasses, .. TodaysFour], Types(layout));
        Assert.Equal([4, 8], layout.Panels.Take(2).Select(p => p.ColSpan));
        Assert.Equal(1, DashboardFlowLayout.Pack(layout, 12).Placements[2].Row);
        Assert.Equal(new Dictionary<string, string> { ["node"] = "org", ["series"] = "icr", ["windowDays"] = "90" }, layout.Panels[1].Settings);
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("-4")]
    [InlineData("07")]
    [InlineData("conn")]
    public void TestAConnectionThatIsNotAnIdCountsAsNone(string connection)
    {
        var layout = DefaultDashboardLayout.Factory(Global(Everything(), connection));

        Assert.DoesNotContain(C.VendorV1Cri, Types(layout));
        Assert.Equal(4, layout.Panels[0].ColSpan);
    }

    [Fact]
    public void TestAConnectionWithoutTheIndexPermissionAddsNothing()
    {
        Assert.Equal(TodaysFour, Types(DefaultDashboardLayout.Factory(Global(ModulesOnly(), connection: "7"))));
    }

    [Fact]
    public void TestWithoutRiskManagementTheTwoRiskPanelsAreLeftOut()
    {
        var layout = DefaultDashboardLayout.Factory(Global(User(IndexView, Vulnerabilities)));

        Assert.Equal([C.IcrHeadline, C.IcrTrend, C.IcrCategories, C.IcrAssetClasses, C.VulnerabilitiesStats, C.VulnerabilitiesSla],
            Types(layout));
    }

    [Fact]
    public void TestWithoutVulnerabilitiesTheTwoVulnerabilityPanelsAreLeftOut()
    {
        Assert.Equal([C.RisksOverTime, C.RisksPanel], Types(DefaultDashboardLayout.Factory(Global(User(RiskManagement)))));
    }

    [Fact]
    public void TestTheIndexAloneGivesOnlyTheHighlights()
    {
        Assert.Equal([C.IcrHeadline, C.IcrTrend, C.IcrCategories, C.IcrAssetClasses],
            Types(DefaultDashboardLayout.Factory(Global(User(IndexView)))));
    }

    [Fact]
    public void TestNoPermissionAtAllOrNoUserGivesAnEmptyLayout()
    {
        Assert.Equal(DashboardLayout.Empty, DefaultDashboardLayout.Resolve(null, Global(User("reports"))));
        Assert.Equal(DashboardLayout.Empty, DefaultDashboardLayout.Resolve(null, Global(null)));
    }

    [Fact]
    public void TestAnAdministratorGetsEverythingTheFactoryOffers()
    {
        var layout = DefaultDashboardLayout.Factory(Global(Admin(), connection: "2"));

        Assert.Equal(9, layout.Count);
        Assert.Equal(C.VendorV1Cri, layout.Panels[2].Type);
    }

    [Fact]
    public void TestTheThirdLineReadsItsDefaultLikeAnyReader()
    {
        Assert.Equal(Types(DefaultDashboardLayout.Factory(Global(Everything()))),
            Types(DefaultDashboardLayout.Factory(Global(ThirdLine()))));
    }

    [Theory]
    [InlineData("org", "org")]
    [InlineData("e:12", "e:12")]
    [InlineData(null, null)]
    public void TestTheIndexPanelsReadTheUsersDefaultNode(string? defaultNode, string? expected)
    {
        var layout = DefaultDashboardLayout.Factory(new DashboardDefaultContext(Everything(), defaultNode, null));

        Assert.Equal(4, layout.Panels.Count(p => p.Type.StartsWith("icr.", System.StringComparison.Ordinal)));
        foreach (var panel in layout.Panels.Where(p => p.Type.StartsWith("icr.", System.StringComparison.Ordinal)))
            Assert.Equal(expected, panel.Setting("node"));
    }

    [Theory]
    [InlineData(true, new string[0], "org")]
    [InlineData(true, new[] { "e:3", "e:4" }, "org")]
    [InlineData(false, new[] { "e:3" }, "e:3")]
    [InlineData(false, new[] { "e:3", "e:4" }, null)]
    [InlineData(false, new string[0], null)]
    [InlineData(false, new[] { "e:x" }, null)]
    [InlineData(false, new[] { " e:3" }, null)]
    public void TestTheDefaultNodeIsTheOrganisationTheSingleScopeNodeOrNone(bool unrestricted, string[] scope, string? expected)
    {
        Assert.Equal(expected, DashboardPanelSettings.DefaultNode(unrestricted, scope));
    }

    [Fact]
    public void TestTheOrganisationDefaultPrevailsOverTheFactoryLayout()
    {
        var organisation = Layout(
            Panel("x1", C.RisksPanel, 12, 2),
            Panel("x2", C.IcrHeadline, 3, 1, ("node", "org")));

        var layout = DefaultDashboardLayout.Resolve(organisation, Global(Everything(), connection: "7"));

        Assert.Equal([C.RisksPanel, C.IcrHeadline], Types(layout));
        Assert.Equal(["x1", "x2"], layout.Panels.Select(p => p.Id));
        Assert.Equal(new DashboardPanelSize(12, 2), layout.Panels[0].Size);
    }

    [Fact]
    public void TestTheOrganisationDefaultIsFilteredByTheUsersPermissions()
    {
        var organisation = Layout(
            Panel("x1", C.RisksPanel, 12, 2),
            Panel("x2", C.IcrHeadline, 3, 1, ("node", "org")),
            Panel("x3", C.VulnerabilitiesSla, 6, 2),
            Panel("x4", C.ControlsSecurity, 6, 2));

        Assert.Equal([C.RisksPanel], Types(DefaultDashboardLayout.Resolve(organisation, Global(User(RiskManagement)))));
        Assert.Equal([C.RisksPanel, C.IcrHeadline, C.VulnerabilitiesSla],
            Types(DefaultDashboardLayout.Resolve(organisation, Global(Everything()))));
        Assert.Equal(4, DefaultDashboardLayout.Resolve(organisation, Global(Admin())).Count);
    }

    [Fact]
    public void TestAnOrganisationDefaultFilteredToNothingIsEmptyAndDoesNotFallBackToTheFactory()
    {
        var organisation = Layout(Panel("x1", C.IcrHeadline, 3, 1, ("node", "org")));

        Assert.Equal(DashboardLayout.Empty, DefaultDashboardLayout.Resolve(organisation, Global(ModulesOnly())));
        Assert.Equal(DashboardLayout.Empty, DefaultDashboardLayout.Resolve(DashboardLayout.Empty, Global(ModulesOnly())));
    }

    /// <summary>§6.5: a default never names a unit, so whatever node it carries, the user's own default node is used.</summary>
    [Theory]
    [InlineData("org", "e:12", "e:12")]
    [InlineData("e:5", "e:12", "e:12")]
    [InlineData("e:5", "org", "org")]
    [InlineData("org", null, null)]
    public void TestTheOrganisationDefaultsNodeIsReplacedByTheUsersDefaultNode(string stored, string? userNode, string? expected)
    {
        var organisation = Layout(
            Panel("x1", C.IcrTrend, 6, 1, ("node", stored), ("windowDays", "365")),
            Panel("x2", C.IcrHeadline, 3, 1));

        var layout = DefaultDashboardLayout.Resolve(organisation, new DashboardDefaultContext(Everything(), userNode, null));

        Assert.Equal(expected, layout.Panels[0].Setting("node"));
        Assert.Equal(expected, layout.Panels[1].Setting("node"));
        Assert.Equal("365", layout.Panels[0].Setting("windowDays"));
    }

    [Fact]
    public void TestAnOrganisationDefaultIsMadeValidForThisVersion()
    {
        var organisation = Layout(
            Panel("x1", FutureType, 6, 1),
            Panel("x2", C.IcrMonthly, 6, 2, ("class", "devices"), ("colour", "red"), ("windowDays", "90")),
            Panel("x3", C.IcrMonthly, 6, 2),
            Panel("x4", C.IcrTrend, 12, 3, ("series", "nonsense")),
            Panel("BAD", C.RisksPanel, 6, 2),
            Panel("x2", C.VulnerabilitiesSla, 6, 2),
            Panel("x6", C.IcrHeadline, 3, 1), Panel("x7", C.IcrHeadline, 3, 1), Panel("x8", C.IcrHeadline, 3, 1),
            Panel("x9", C.IcrHeadline, 3, 1), Panel("x10", C.IcrHeadline, 3, 1),
            Panel("x11", C.VendorV1Cri, 4, 1, ("connection", "5")), Panel("x12", C.VendorV1Cri, 4, 1, ("connection", "5")));

        var layout = DefaultDashboardLayout.Resolve(organisation, Global(Everything(), connection: "9"));

        Assert.Equal([C.IcrMonthly, C.IcrTrend, C.RisksPanel, C.VulnerabilitiesSla, C.IcrHeadline, C.IcrHeadline, C.IcrHeadline,
            C.IcrHeadline, C.VendorV1Cri], Types(layout));
        Assert.Equal("9", layout.Panels[^1].Setting("connection"));
        Assert.Equal(new Dictionary<string, string> { ["class"] = "devices", ["node"] = "org" }, layout.Panels[0].Settings);
        Assert.Equal(new DashboardPanelSize(6, 1), layout.Panels[1].Size);
        Assert.Null(layout.Panels[1].Setting("series"));
        Assert.Equal(layout.Count, layout.Panels.Select(p => p.Id).Distinct().Count());
        Assert.True(DashboardLayoutRules.IsValid(layout), string.Join(", ", DashboardLayoutRules.Violations(layout)));
    }

    [Fact]
    public void TestAnOrganisationDefaultKeepsTheInstanceLimitPerType()
    {
        var organisation = new DashboardLayout(Enumerable.Range(1, 30).Select(i => Panel($"z{i}", C.IcrHeadline, 3, 1))
            .Concat(Enumerable.Range(1, 30).Select(i => Panel($"y{i}", C.IcrTrend, 6, 1))));

        var layout = DefaultDashboardLayout.Resolve(organisation, Global(Everything()));

        Assert.Equal([4, 4], new[] { layout.CountOf(C.IcrHeadline), layout.CountOf(C.IcrTrend) });
        Assert.True(DashboardLayoutRules.IsValid(layout));
    }

    /// <summary>
    /// T459/T460: the stored connection is an administrator's and may sit outside this user's scope, so every Vision One
    /// entry shows the user's own connection — one card — and none is left when the user has no connection.
    /// </summary>
    [Theory]
    [InlineData("3", 1)]
    [InlineData(null, 0)]
    [InlineData("not-an-id", 0)]
    public void TestAnOrganisationDefaultsVisionOneEntriesShowTheUsersOwnConnection(string? userConnection, int expected)
    {
        var organisation = new DashboardLayout(Enumerable.Range(1, 4)
            .Select(i => Panel($"y{i}", C.VendorV1Cri, 4, 1, ("connection", $"{i + 10}"), ("node", "org")))
            .Append(Panel("h", C.IcrHeadline, 3, 1)));

        var layout = DefaultDashboardLayout.Resolve(organisation, Global(Everything(), userConnection));

        Assert.Equal(expected, layout.CountOf(C.VendorV1Cri));
        Assert.All(layout.Panels.Where(p => p.Type == C.VendorV1Cri), p => Assert.Equal(userConnection, p.Setting("connection")));
        Assert.Equal(1, layout.CountOf(C.IcrHeadline));
        Assert.All(layout.Panels, p => Assert.DoesNotContain(p.Settings.Values, v => v is "11" or "12" or "13" or "14"));
        Assert.True(DashboardLayoutRules.IsValid(layout), string.Join(", ", DashboardLayoutRules.Violations(layout)));
    }

    [Fact]
    public void TestAnOrganisationDefaultNeverExceedsTheLayoutLimit()
    {
        // A per-connection type collapses to the user's one connection (see the test above), so it cannot fill the layout.
        var entries = C.All.Where(d => d.Instancing != DashboardPanelInstancing.PerConnection)
            .SelectMany(d => Enumerable.Range(1, d.MaxInstances).Select(i => (d, i))).ToList();
        var organisation = new DashboardLayout(entries.Select((e, n) => new DashboardPanel($"o{n}", e.d.Key, e.d.DefaultSize,
            DashboardPanelSettings.Initial(e.d, "org", $"{e.i}"))));

        var layout = DefaultDashboardLayout.Resolve(organisation, Global(Admin()));

        Assert.True(organisation.Count > DashboardLayoutRules.MaxPanels);
        Assert.Equal(DashboardLayoutRules.MaxPanels, layout.Count);
        Assert.Equal(organisation.Panels.Take(24).Select(p => p.Id), layout.Panels.Select(p => p.Id));
        Assert.True(DashboardLayoutRules.IsValid(layout));
    }

    public static TheoryData<string, string?, string?> Matrix()
    {
        var data = new TheoryData<string, string?, string?>();
        foreach (var user in Users.Keys)
        foreach (var node in new[] { "org", "e:4", null })
        foreach (var connection in new[] { "3", null })
            data.Add(user, node, connection);
        return data;
    }

    private static readonly Dictionary<string, AuthenticatedUserInfo?> Users = new()
    {
        ["none"] = null, ["nothing"] = User(), ["modules"] = ModulesOnly(), ["index"] = User(IndexView),
        ["risks"] = User(RiskManagement), ["everything"] = Everything(), ["third line"] = ThirdLine(), ["admin"] = Admin()
    };

    /// <summary>The restore-default invariant: any default, for any user, is a valid layout of panels the user can read.</summary>
    [Theory]
    [MemberData(nameof(Matrix))]
    public void TestEveryResolvedDefaultIsValidAndReadable(string user, string? node, string? connection)
    {
        var context = new DashboardDefaultContext(Users[user], node, connection);
        var organisation = new DashboardLayout(C.All.Select((d, i) => new DashboardPanel($"o{i}", d.Key, d.DefaultSize,
            DashboardPanelSettings.Initial(d, "org", "9"))));

        foreach (var layout in new[] { DefaultDashboardLayout.Resolve(null, context), DefaultDashboardLayout.Resolve(organisation, context) })
        {
            Assert.True(DashboardLayoutRules.IsValid(layout), string.Join(", ", DashboardLayoutRules.Violations(layout)));
            Assert.All(layout.Panels, p => Assert.True(DashboardPanelAccess.CanRead(C.Find(p.Type)!, context.User)));
            Assert.All(layout.Panels.Where(p => C.Find(p.Type)!.FindSetting("node") is not null),
                p => Assert.Equal(node, p.Setting("node")));
            Assert.All(layout.Panels.Where(p => p.Type == C.VendorV1Cri), p => Assert.Equal(connection, p.Setting("connection")));
        }
    }
}
