using System;
using System.Collections.Generic;
using System.Linq;
using GUIClient.Models;
using GUIClient.Tools.Navigation;
using Model.Authentication;

namespace GUIClient.Tools.Dashboard;

/// <summary>
/// Who may read a panel type (S61 §6.2, §6.5): the mirror of <c>[PermissionAuthorize]</c> on the routes the panel reads,
/// that is every permission it lists, or the <c>Admin</c> role claim the server admits for any permission. A read, so the
/// third line is not refused. Presentation only: a layout never grants anything, and each route decides (§4.1).
/// </summary>
public static class DashboardPanelAccess
{
    /// <summary>Fails closed: no user, or a type that lists no permission, is "no".</summary>
    public static bool CanRead(DashboardPanelDescriptor descriptor, AuthenticatedUserInfo? user)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        if (user is null) return false;
        if (AdminRoleClaim.IsHeldBy(user)) return true;
        if (descriptor.RequiredPermissions.Count == 0) return false;
        return descriptor.RequiredPermissions.All(p => Holds(user, p));
    }

    /// <summary>The permissions the user lacks for the type, in the type's order; empty for an administrator.</summary>
    public static IReadOnlyList<string> MissingPermissions(DashboardPanelDescriptor descriptor, AuthenticatedUserInfo? user)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        if (AdminRoleClaim.IsHeldBy(user)) return [];
        return descriptor.RequiredPermissions.Where(p => user is null || !Holds(user, p)).ToList();
    }

    /// <summary>
    /// The resource key that names a permission in a reason ("requires the Vulnerabilities permission"): the name of the
    /// module that permission opens (<see cref="ModuleAccess"/>), else the name of the menu it opens
    /// (<c>governance</c>, the Governance menu, which has no shell module), or null for any other permission.
    /// </summary>
    public static string? PermissionNameKey(string permission) =>
        Enum.GetValues<AvaliableViews>()
            .Where(v => string.Equals(ModuleAccess.RequiredPermission(v), permission, StringComparison.Ordinal))
            .Select(ModuleAccess.NameKey)
            .FirstOrDefault() ?? MenuNameKeys.GetValueOrDefault(permission);

    /// <summary>The permissions that open a menu rather than a module, and the resource that names that menu.</summary>
    private static readonly IReadOnlyDictionary<string, string> MenuNameKeys =
        new Dictionary<string, string>(StringComparer.Ordinal) { [DashboardPanelCatalog.GovernancePermission] = "Governance" };

    private static bool Holds(AuthenticatedUserInfo user, string permission) =>
        user.UserPermissions?.Any(p => string.Equals(p, permission, StringComparison.Ordinal)) ?? false;
}
