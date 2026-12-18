using System;
using System.Linq;
using GUIClient.Tools.Dashboard;
using JetBrains.Annotations;
using Model.Entities;
using Model.RiskIndex;
using Xunit;
using static GUIClient.Tests.Tools.Dashboard.DashboardTestSupport;
using C = GUIClient.Tools.Dashboard.DashboardPanelCatalog;

namespace GUIClient.Tests.Tools.Dashboard;

/// <summary>
/// T454 (S61 §6.5, acceptance criterion 1): until T455 persists a layout, the host shows the permission-derived default,
/// less the types this version has no view for — so an index reader still sees today's four panels, in today's order.
/// </summary>
[TestSubject(typeof(DashboardHostLayout))]
public class DashboardHostLayoutTest
{
    private static readonly string[] TodaysFour = [C.RisksOverTime, C.VulnerabilitiesStats, C.RisksPanel, C.VulnerabilitiesSla];

    private static bool TodaysViews(string type) => TodaysFour.Contains(type, StringComparer.Ordinal);

    [Fact]
    public void TestAUserWithBothModulesGetsTodaysFourPanels()
    {
        var layout = DashboardHostLayout.DefaultFor(ModulesOnly(), TodaysViews);

        Assert.Equal(TodaysFour, Types(layout));
    }

    [Fact]
    public void TestAnIndexReaderLosesOnlyThePanelsThisVersionCannotShow()
    {
        var everything = DashboardHostLayout.DefaultFor(Everything(), _ => true, visionOneConnection: "7");
        var shown = DashboardHostLayout.DefaultFor(Everything(), TodaysViews, visionOneConnection: "7");

        Assert.Contains(everything.Panels, p => p.Type == C.IcrHeadline);
        Assert.Equal(TodaysFour, Types(shown));
        Assert.Equal(everything.Panels.Where(p => TodaysViews(p.Type)), shown.Panels);
    }

    [Fact]
    public void TestAUserWithoutEitherModuleGetsNothingToShow()
    {
        Assert.Empty(DashboardHostLayout.DefaultFor(User(), TodaysViews).Panels);
        Assert.Empty(DashboardHostLayout.DefaultFor(null, TodaysViews).Panels);
    }

    [Fact]
    public void TestOnlyAnUnrestrictedUserDefaultsToTheOrganisation()
    {
        Assert.Equal(RiskIndexNodeKey.Organization, DashboardHostLayout.Context(Admin()).DefaultNode);
        Assert.Equal(RiskIndexNodeKey.Organization, DashboardHostLayout.Context(User(GlobalScopePermission.PermissionKey)).DefaultNode);
        Assert.Null(DashboardHostLayout.Context(Everything()).DefaultNode);
        Assert.Null(DashboardHostLayout.Context(null).DefaultNode);
        Assert.Equal("7", DashboardHostLayout.Context(Admin(), "7").VisionOneConnection);
    }

    [Fact]
    public void TestTheRenderFilterIsRequired() =>
        Assert.Throws<ArgumentNullException>(() => DashboardHostLayout.DefaultFor(ModulesOnly(), null!));
}
