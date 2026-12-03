using System.Security.Claims;

namespace API.Security;

/// <summary>
/// The <c>RequireAdminOnly</c> rule as a function: a role claim of <c>Administrator</c> or <c>Admin</c>. The policy and the
/// on-behalf enrolment ticket (S60 T437), which shares its route with self-service, both ask it, so they cannot drift.
/// </summary>
public static class AdminClaims
{
    public static bool IsAdministrator(ClaimsPrincipal? user) =>
        user?.HasClaim(c => c.Type == ClaimTypes.Role && (c.Value == "Administrator" || c.Value == "Admin")) == true;
}
