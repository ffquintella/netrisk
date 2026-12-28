using System.Security.Claims;

namespace ServerServices.Security;

/// <summary>
/// Whether a principal may create the findings a submitted assessment run raises (M88, T567): what
/// <c>POST /Vulnerabilities</c> asks — the <c>Admin</c> role claim, or both <c>vulnerabilities</c> and
/// <c>vulnerabilities_create</c> — restated because only a run that raises a finding needs it, so it cannot be an attribute.
/// A null principal is a denial. <c>AssessmentRunSubmissionControllerTest</c> compares it with that endpoint's attributes.
/// </summary>
public static class AssessmentSubmissionAccess
{
    public const string Vulnerabilities = "vulnerabilities";
    public const string CreateVulnerabilities = "vulnerabilities_create";

    public static bool MayCreateFindings(ClaimsPrincipal? user)
    {
        if (user is null) return false;

        return user.HasClaim(c => c.Type == ClaimTypes.Role && c.Value == "Admin")
               || (user.HasClaim(c => c.Type == "Permission" && c.Value == Vulnerabilities)
                   && user.HasClaim(c => c.Type == "Permission" && c.Value == CreateVulnerabilities));
    }
}
