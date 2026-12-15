using System.Security.Claims;
using Model.Findings;

namespace ServerServices.Security;

/// <summary>
/// Whether a principal may write a shared findings view (S69, T528): the rule <c>PermissionAuthorizationHandler</c>
/// applies to <c>[PermissionAuthorize]</c> — the <c>Admin</c> role claim or the permission claim, which a role's grant
/// also issues — restated because only a shared result needs it, so it cannot be an attribute. A null principal is a
/// denial: nothing but a signed-in user writes a view.
/// </summary>
public static class FindingFilterViewAccess
{
    public static bool MayShare(ClaimsPrincipal? user)
    {
        if (user is null) return false;

        return user.HasClaim(c => c.Type == ClaimTypes.Role && c.Value == "Admin")
               || user.HasClaim(c => c.Type == "Permission" && c.Value == FindingFilterViewRules.SharePermission);
    }
}
