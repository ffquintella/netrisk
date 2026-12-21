using System.Collections.Generic;
using System.Linq;
using GUIClient.Models.Dashboard;
using GUIClient.Tools.Dashboard;
using JetBrains.Annotations;
using Model.Authentication;
using Model.DecisionCycle;
using Xunit;
using static GUIClient.Tests.Tools.Dashboard.DashboardTestSupport;
using C = GUIClient.Tools.Dashboard.DashboardPanelCatalog;

namespace GUIClient.Tests.Tools.Dashboard;

/// <summary>
/// T460 (S61 §6.2, §6.5, §8.1, decision P-4): who is offered the organisation default's actions, and what of an
/// arrangement it stores — never a unit, never a unit's Vision One connection.
/// </summary>
[TestSubject(typeof(DashboardOrganisationDefault))]
public class DashboardOrganisationDefaultTest
{
    private const string Configuration = DashboardOrganisationDefault.ConfigurationPermission;

    public static TheoryData<string, AuthenticatedUserInfo?, bool> Managers() => new()
    {
        { "configuration", User(Configuration), true },
        { "configuration and both modules", User(Configuration, RiskManagement, Vulnerabilities), true },
        { "admin flag", Admin(), true },
        { "role named Admin", new AuthenticatedUserInfo { UserId = 3, UserRole = "Admin", UserPermissions = [] }, true },
        { "every module, no configuration", Everything(), false },
        { "configuration in another case", User("Configuration"), false },
        { "no permissions at all", User(), false },
        { "permissions list missing", new AuthenticatedUserInfo { UserId = 4, UserRole = "Analyst", UserPermissions = null }, false },
        { "third line with configuration", User(Configuration, ThirdLineAssurance.PermissionKey), false },
        { "third-line administrator", ThirdLineAdmin(), false },
        { "nobody signed in", null, false }
    };

    [Theory]
    [MemberData(nameof(Managers))]
    public void TestOnlyConfigurationOrTheAdminClaimAndNeverTheThirdLineMayManageIt(string who, AuthenticatedUserInfo? user, bool expected)
    {
        Assert.True(expected == DashboardOrganisationDefault.CanManage(user), who);
    }

    [Fact]
    public void TestEveryNodeIsStoredAsTheOrganisationAndNoConnectionIsStored()
    {
        var arrangement = Layout(
            Panel("a", C.IcrTrend, 6, 1, ("node", "e:5"), ("windowDays", "365")),
            Panel("b", C.IcrHeadline, 3, 1),
            Panel("c", C.RisksPanel, 6, 2),
            Panel("d", C.VendorV1Cri, 4, 1, ("connection", "5"), ("windowDays", "30")),
            Panel("e", FutureType, 6, 1, ("Node", "e:3"), ("Connection", "7"), ("colour", "red")));

        var stored = DashboardOrganisationDefault.ForOrganisation(arrangement);

        Assert.Equal(["a", "b", "c", "d", "e"], stored.Panels.Select(p => p.Id));
        Assert.Equal(arrangement.Panels.Select(p => (p.Type, p.Size)), stored.Panels.Select(p => (p.Type, p.Size)));
        Assert.Equal(new Dictionary<string, string> { ["node"] = "org", ["windowDays"] = "365" }, stored.Panels[0].Settings);
        Assert.Equal(new Dictionary<string, string> { ["node"] = "org" }, stored.Panels[1].Settings);
        Assert.Empty(stored.Panels[2].Settings);
        Assert.Equal(new Dictionary<string, string> { ["windowDays"] = "30" }, stored.Panels[3].Settings);
        Assert.Equal(new Dictionary<string, string> { ["node"] = "org", ["colour"] = "red" }, stored.Panels[4].Settings);
    }

    [Fact]
    public void TestWhatIsStoredResolvesForAScopedUserToTheirOwnNodeAndConnection()
    {
        var stored = DashboardOrganisationDefault.ForOrganisation(Layout(
            Panel("a", C.IcrHeadline, 3, 1, ("node", "e:5")),
            Panel("b", C.VendorV1Cri, 4, 1, ("connection", "5"))));

        var layout = DefaultDashboardLayout.Resolve(stored, new DashboardDefaultContext(Everything(), "e:12", "8"));

        Assert.Equal("e:12", layout.Panels[0].Setting("node"));
        Assert.Equal("8", layout.Panels[1].Setting("connection"));
    }

    private static AuthenticatedUserInfo ThirdLineAdmin()
    {
        var admin = Admin();
        admin.UserPermissions = [ThirdLineAssurance.PermissionKey];
        return admin;
    }
}
