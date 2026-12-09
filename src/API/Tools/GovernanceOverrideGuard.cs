using API.Security;
using Microsoft.AspNetCore.Mvc;
using Model.Agents;
using Model.Entities;

namespace API.Tools;

/// <summary>
/// T496 (S66): what <c>POST /Risks/{id}/Closure</c> refuses about a governance-override request before it reads or writes
/// anything. The agent-context header is read here as a deny-only signal — its mere presence, well-formed or not — so it
/// can take the override away, never grant anything, and a forged header only refuses its sender. A request through the
/// agent that lacks the header is not identifiable here; the agent tools never send the opt-in
/// (<c>GUIClient.Tests/Agents/AgentEditToolTest.GovernanceOverride.cs</c>).
/// </summary>
public static class GovernanceOverrideGuard
{
    public const string ThroughAgent = "governance_override_agent";
    public const string ThroughApiToken = "governance_override_api_token";
    public const string ThroughScimToken = "governance_override_scim_token";
    public const string NotPermitted = "governance_override_not_permitted";
    public const string JustificationRequired = "governance_override_justification";
    public const string NotRecorded = "governance_override_not_recorded";

    /// <summary>The refusal code of an override request, or null when it may go on to the permission check.</summary>
    public static string? RequestRefusal(HttpContext? http, string? justification)
    {
        if (http?.Request.Headers.ContainsKey(AgentContextHeader.Name) == true) return ThroughAgent;
        if (http?.User.HasClaim(c => c.Type == ApiTokenAuthenticationHandler.TokenIdClaimType) == true) return ThroughApiToken;
        // A provisioning token is no person. RequireCloseRisk already refuses it (RiskAdministratorAdminOnlyTest); this is
        // the override's own answer should that policy ever admit it.
        if (http?.User.HasClaim(c => c.Type == ScimAuthenticationHandler.TokenIdClaimType) == true) return ThroughScimToken;
        return RiskAdministratorPermission.JustificationRefusal(justification) is null ? null : JustificationRequired;
    }

    private static readonly IReadOnlyDictionary<string, string> Messages = new Dictionary<string, string>
    {
        [ThroughAgent] = "A governance override is never accepted on a request made through an AI agent.",
        [ThroughApiToken] = "A governance override is never accepted on a request authenticated by an API token.",
        [ThroughScimToken] = "A governance override is never accepted on a request authenticated by a SCIM token.",
        [NotPermitted] = "A governance override needs the risk_administrator permission granted directly to you.",
        [JustificationRequired] = $"A governance override needs a written justification of {RiskAdministratorPermission.JustificationMinLength} " +
                                  $"to {RiskAdministratorPermission.JustificationMaxLength} characters, on one line, with no control or invisible formatting characters."
    };

    /// <summary>403 for who is asking, 422 for what the request carries. Fixed text: it never echoes the request.</summary>
    public static ObjectResult RefusalResult(string refusal)
    {
        var body = new { error = refusal, message = Messages[refusal] };
        return refusal == JustificationRequired
            ? new UnprocessableEntityObjectResult(body)
            : new ObjectResult(body) { StatusCode = StatusCodes.Status403Forbidden };
    }
}
