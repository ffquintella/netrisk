using System.Globalization;
using System.Security.Claims;
using Model.Findings;
using ServerServices.Security;

namespace ServerServices.Plugins;

/// <summary>
/// Who a plugin works for, read from a principal's claims in one place: the data reader decides by it, and the window
/// catalogue and the query endpoint ask the same question.
/// </summary>
internal static class PluginCallers
{
    /// <summary>
    /// The person signed in, or null. An API token acts for an integration and not for somebody looking at a window, and the
    /// host's own principal is unrestricted: neither may be what a plugin reads as.
    /// </summary>
    public static (ClaimsPrincipal User, int UserId)? PersonBehind(ClaimsPrincipal? user)
    {
        if (user?.Identity is not { IsAuthenticated: true }) return null;
        if (BackgroundServiceHttpContextAccessor.IsBackgroundPrincipal(user)) return null;
        if (user.Identities.Any(i => i.AuthenticationType == ApiTokenClaims.SchemeName)) return null;
        return int.TryParse(user.FindFirst(ClaimTypes.Sid)?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var userId) &&
               userId > 0
            ? (user, userId)
            : null;
    }

    /// <summary>The <c>Admin</c> role, as <c>PermissionAuthorizationHandler</c> asks it — not the role named Administrator.</summary>
    public static bool IsAdministrator(ClaimsPrincipal user) => user.HasClaim(ClaimTypes.Role, "Admin");

    public static bool Holds(ClaimsPrincipal user, string permission) =>
        IsAdministrator(user) || user.HasClaim("Permission", permission);
}
