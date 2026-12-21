using System;
using System.Linq;
using GUIClient.Models.Dashboard;
using GUIClient.Tools.RiskIndex;
using Model.Authentication;
using Model.DecisionCycle;
using LayoutRules = Model.Layouts.DashboardLayoutRules;

namespace GUIClient.Tools.Dashboard;

/// <summary>
/// T460 (S61 §6.2, §6.5, decision P-4): who may set the organisation default, and what of an arrangement it keeps. Pure,
/// so <c>GUIClient.Tests</c> covers it; the server decides either way (<c>[PermissionAuthorize("configuration")]</c>).
/// </summary>
public static class DashboardOrganisationDefault
{
    /// <summary>The permission the server requires to write or remove the organisation default (S61 §8.1).</summary>
    public const string ConfigurationPermission = "configuration";

    /// <summary>
    /// Whether to offer [Set as organisation default] and [Remove organisation default]: <c>configuration</c>, or the
    /// <c>Admin</c> role claim the server admits for any permission. Never the third line, which reads and never writes.
    /// </summary>
    public static bool CanManage(AuthenticatedUserInfo? user)
    {
        if (user is null) return false;
        if (user.UserPermissions?.Contains(ThirdLineAssurance.PermissionKey) ?? false) return false;
        return AdminRoleClaim.IsHeldBy(user) ||
               (user.UserPermissions?.Any(p => string.Equals(p, ConfigurationPermission, StringComparison.Ordinal)) ?? false);
    }

    /// <summary>
    /// The arrangement as the organisation default stores it (§6.5): every node the organisation, which each client then
    /// replaces by the user's own default node, so a default never names a unit. A type with a node setting gets the
    /// organisation even when the entry carried none. A connection is not stored at all (T459): it belongs to a unit, and
    /// each client puts the user's own in its place. Anything else is kept, entries of unknown types included.
    /// </summary>
    public static DashboardLayout ForOrganisation(DashboardLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var panels = layout.Panels.Select(panel =>
        {
            var declaresNode = DashboardPanelCatalog.Find(panel.Type)?.Settings.Any(s => s.Kind == DashboardSettingKind.Node) ?? false;
            var carriesNode = panel.Settings.Keys.Where(IsNodeKey).ToList();
            var result = panel.Settings.Keys.Where(k => IsNodeKey(k) || IsConnectionKey(k)).ToList()
                .Aggregate(panel, (current, key) => current.WithSetting(key, null));
            return declaresNode || carriesNode.Count > 0
                ? result.WithSetting(DashboardPanelSetting.NodeKey, NodeKeyRules.Organization)
                : result;
        });
        return layout with { Panels = panels.ToList() };
    }

    private static bool IsNodeKey(string key) =>
        string.Equals(key, LayoutRules.NodeSettingKey, StringComparison.OrdinalIgnoreCase);

    private static bool IsConnectionKey(string key) =>
        string.Equals(key, DashboardPanelSetting.ConnectionKey, StringComparison.OrdinalIgnoreCase);
}
