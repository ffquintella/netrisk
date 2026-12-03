using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;

namespace API.Security;

/// <summary>
/// S60 D11, T438 — an account that must enrol a security key reaches only what enrolling needs. Part of every policy the
/// API builds, like <see cref="ThirdLineReadOnlyRequirement"/>, so no action can be written without it. It grants
/// nothing; it refuses a principal the handlers marked enrolment-only on any action not declared
/// <see cref="AllowedDuringSecurityKeyEnrolmentAttribute"/>. Self-handling: there is no registration to forget.
/// </summary>
public sealed class SecurityKeyEnrolmentOnlyRequirement
    : AuthorizationHandler<SecurityKeyEnrolmentOnlyRequirement>, IAuthorizationRequirement
{
    public static readonly SecurityKeyEnrolmentOnlyRequirement Instance = new();

    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context,
        SecurityKeyEnrolmentOnlyRequirement requirement)
    {
        if (!SecurityKeyEnrolmentOnly.IsEnrolmentOnly(context.User))
        {
            context.Succeed(requirement);
            return Task.CompletedTask;
        }

        // Endpoint routing passes the HttpContext as the resource. Without one there is no action to read the
        // declaration from, so the principal is refused (fail closed).
        if (context.Resource is HttpContext http && SecurityKeyEnrolmentOnly.Permits(http.GetEndpoint()))
        {
            context.Succeed(requirement);
            return Task.CompletedTask;
        }

        var request = (context.Resource as HttpContext)?.Request;
        Serilog.Log.Warning("Refused {Method} {Path} to {User}: the account must enrol a security key first",
            request?.Method ?? "(no request)", request?.Path.Value ?? string.Empty,
            context.User.Identity?.Name ?? "(anonymous)");

        context.Fail(new AuthorizationFailureReason(this, SecurityKeyEnrolmentOnly.RefusalReason));
        return Task.CompletedTask;
    }
}

/// <summary>The decision itself, pure over the principal and the endpoint, so it is tested directly.</summary>
public static class SecurityKeyEnrolmentOnly
{
    /// <summary>
    /// The mark. Added only by the Basic and JWT handlers, from <c>ISignInGate.EvaluateAsync</c> on the live account
    /// row of this request; never read from a token (D11), never added by the API-token handler (tokens are not
    /// restricted by the flag).
    /// </summary>
    public const string ClaimType = "netrisk:security_key_enrolment_only";

    public const string RefusalReason =
        "This account must register a security key before it can do anything else.";

    /// <summary>The claim the handlers add to a principal built for an account that must enrol.</summary>
    public static Claim Mark() => new(ClaimType, "true");

    /// <summary>Whether the principal carries the mark, on any of its identities.</summary>
    public static bool IsEnrolmentOnly(ClaimsPrincipal? user) =>
        user?.HasClaim(c => c.Type == ClaimType && c.Value == "true") == true;

    /// <summary>Whether the endpoint declares itself something enrolling needs.</summary>
    public static bool Permits(Endpoint? endpoint) =>
        endpoint?.Metadata.GetMetadata<AllowedDuringSecurityKeyEnrolmentAttribute>() is not null;
}

/// <summary>
/// An action an enrolment-only account still needs (S60 T438): token renewal, sign-out, its own key list, its own account
/// state, and in part 2 the enrolment ticket. Each carries its reason; <c>EnrolmentOnlyInventoryTest</c> pins the set, so
/// adding one is a reviewed act, like an anonymous endpoint.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class AllowedDuringSecurityKeyEnrolmentAttribute(string reason) : Attribute
{
    public string Reason { get; } = reason;
}
