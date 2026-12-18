using System;
using System.Linq;
using GUIClient.Models.Dashboard;
using Model.Authentication;
using Model.Entities;

namespace GUIClient.Tools.Dashboard;

/// <summary>
/// The layout the host shows before T455 persists one (S61 §6.5): the permission-derived default of
/// <see cref="DefaultDashboardLayout"/>, less the types this version has no view for yet. A default never shows a card the
/// user cannot use — the catalogue declares the index and vendor panels ahead of their views (T457, T459) — while a
/// layout the user saved keeps such entries and shows them as unavailable (§6.6).
/// </summary>
public static class DashboardHostLayout
{
    /// <summary>The default for <paramref name="user"/>, with only the types <paramref name="canRender"/> admits.</summary>
    public static DashboardLayout DefaultFor(AuthenticatedUserInfo? user, Func<string, bool> canRender,
        DashboardLayout? organisationDefault = null, string? visionOneConnection = null)
    {
        ArgumentNullException.ThrowIfNull(canRender);
        var resolved = DefaultDashboardLayout.Resolve(organisationDefault, Context(user, visionOneConnection));
        return resolved with { Panels = resolved.Panels.Where(p => canRender(p.Type)).ToList() };
    }

    /// <summary>
    /// What a default is resolved for (§6.4): the organisation as the node of a user with unrestricted scope — the admin
    /// flag or <c>global_scope</c>, as <c>EntityScopeClaims.GrantsGlobalScope</c> rules — and no node otherwise, so an
    /// index panel of a scoped user opens on "choose the unit" until the client knows the user's units.
    /// </summary>
    public static DashboardDefaultContext Context(AuthenticatedUserInfo? user, string? visionOneConnection = null)
    {
        var unrestricted = user is not null &&
                           (user.IsAdmin || (user.UserPermissions?.Any(GlobalScopePermission.IsGlobalScope) ?? false));
        return new DashboardDefaultContext(user, DashboardPanelSettings.DefaultNode(unrestricted, null), visionOneConnection);
    }
}
