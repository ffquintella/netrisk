using DAL.Context;
using Microsoft.AspNetCore.Http;
using Model.Agents;
using Model.Findings;
using Tools.User;

namespace ServerServices.Security;

/// <summary>
/// "User U via agent A" (T358, S55 "Audit and attribution"): what the API records for a request the desktop client made
/// on behalf of an agent tool. It reads <see cref="AgentContextHeader"/> only for an authenticated request and only to
/// annotate that user's own records; identity, scope and authorization never read it (<c>AgentContextHeaderTest</c>).
/// One deny-only reader: a request carrying it is refused a governance override (T496, <c>GovernanceOverrideGuard</c>).
/// </summary>
public static class AgentAttribution
{
    /// <summary>The agent registration id of an authenticated request, or null (no header, invalid, or anonymous).</summary>
    public static string? AgentOf(HttpContext? http)
    {
        if (http?.User.Identity is not { IsAuthenticated: true }) return null;
        return AgentContextHeader.Parse(http.Request.Headers[AgentContextHeader.Name].ToString());
    }

    /// <summary>
    /// M72 D5: the agent name the client declared — for the request log line only, as a property labelled declared. Null
    /// unless the request is authenticated, carries a valid agent id and exactly one valid name (re-validated here, never
    /// cleaned or cut). Never part of <see cref="AuditActor"/>, never an identity, never read by authorization.
    /// </summary>
    public static string? DeclaredNameOf(HttpContext? http)
    {
        if (AgentOf(http) is null) return null;
        var values = http!.Request.Headers[AgentContextHeader.DeclaredNameHeader];
        return values.Count == 1 ? AgentContextHeader.ParseDeclaredName(values[0]) : null;
    }

    /// <summary>
    /// The <c>audit_logs.actor</c> of a save: the authenticated login, plus <c>" via api token &lt;keyId&gt;"</c> for a
    /// token request (T591, S77) or <c>" via agent &lt;id&gt;"</c> when a person's request came through an agent tool;
    /// the system actor without an authenticated principal. A token request's agent header is ignored for the actor.
    /// </summary>
    public static string AuditActor(HttpContext? http)
    {
        var identity = http?.User.Identity;
        if (identity is not { IsAuthenticated: true }) return AuditableContext.SystemActor;
        var name = UserHelper.GetUserName(identity);
        if (string.IsNullOrWhiteSpace(name)) return AuditableContext.SystemActor;
        if (ApiTokenKeyIdOf(http) is { } keyId) return ApiTokenClaims.Actor(name, keyId);
        return AgentContextHeader.Actor(name, AgentOf(http));
    }

    /// <summary>
    /// The public key id of the token that authenticated <paramref name="http"/>, or null: read only from an identity of
    /// the token scheme, so no other scheme's claims can name one; a malformed value is null too.
    /// </summary>
    public static string? ApiTokenKeyIdOf(HttpContext? http)
    {
        if (http?.User.Identity is not { IsAuthenticated: true, AuthenticationType: ApiTokenClaims.SchemeName }) return null;
        return ApiTokenClaims.ParseKeyId(http.User.FindFirst(ApiTokenClaims.KeyIdClaimType)?.Value);
    }
}
