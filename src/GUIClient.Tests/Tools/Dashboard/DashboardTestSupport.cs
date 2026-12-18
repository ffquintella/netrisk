using System.Collections.Generic;
using System.Linq;
using GUIClient.Models.Dashboard;
using GUIClient.Tools.Dashboard;
using Model.Authentication;
using Model.DecisionCycle;
using Model.RiskIndex;

namespace GUIClient.Tests.Tools.Dashboard;

/// <summary>Users, contexts and layouts the dashboard tests share (T453, S61).</summary>
internal static class DashboardTestSupport
{
    public const string RiskManagement = DashboardPanelCatalog.RiskManagementPermission;
    public const string Vulnerabilities = DashboardPanelCatalog.VulnerabilitiesPermission;
    public const string IndexView = RiskIndexPermissions.View;

    /// <summary>A type no catalogue entry has: what a newer client could have saved.</summary>
    public const string FutureType = "future.widget";

    public static AuthenticatedUserInfo User(params string[] permissions) =>
        new() { UserId = 7, UserName = "analyst", UserRole = "Analyst", UserPermissions = permissions.ToList() };

    public static AuthenticatedUserInfo Admin() =>
        new() { UserId = 1, UserName = "admin", UserRole = "Administrator", IsAdmin = true, UserPermissions = [] };

    /// <summary>The second-line user of today's dashboard: both modules, no index.</summary>
    public static AuthenticatedUserInfo ModulesOnly() => User(RiskManagement, Vulnerabilities);

    public static AuthenticatedUserInfo Everything() => User(IndexView, RiskManagement, Vulnerabilities);

    public static AuthenticatedUserInfo ThirdLine() =>
        User(IndexView, RiskManagement, Vulnerabilities, ThirdLineAssurance.PermissionKey);

    public static DashboardDefaultContext Global(AuthenticatedUserInfo? user, string? connection = null) =>
        new(user, RiskIndexNodeKey.Organization, connection);

    public static DashboardPanel Panel(string id, string type, int colSpan, int rowSpan, params (string Key, string Value)[] settings) =>
        new(id, type, colSpan, rowSpan, settings.ToDictionary(s => s.Key, s => s.Value));

    public static DashboardLayout Layout(params DashboardPanel[] panels) => new(panels);

    public static IReadOnlyList<string> Types(DashboardLayout layout) => layout.Panels.Select(p => p.Type).ToList();

    /// <summary>Five panels of distinct single-instance types, all readable by <see cref="Everything"/>.</summary>
    public static DashboardLayout Five() => Layout(
        Panel("a", DashboardPanelCatalog.RisksOverTime, 6, 2),
        Panel("b", DashboardPanelCatalog.VulnerabilitiesStats, 6, 2),
        Panel("c", DashboardPanelCatalog.RisksPanel, 6, 2),
        Panel("d", DashboardPanelCatalog.VulnerabilitiesSla, 6, 2),
        Panel("e", DashboardPanelCatalog.IcrQuality, 4, 1, ("node", "org")));
}
