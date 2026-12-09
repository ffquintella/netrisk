using System;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using DAL.Entities;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ServerServices.Security;
using ServerServices.Services;

namespace API.Security;

/// <summary>
/// T495: the SAML browser cookie is not a NetRisk session for an account whose sign-in asks for a security key. Every
/// policy accepts that cookie, so without this the browser could mint its own JWT at <c>GetToken</c> and never meet the
/// key. The cookie's validation marks the principal from the live row; <see cref="FederatedBrowserSessionRequirement"/>
/// confines a marked one to the SAML approval actions. Design: docs/features/security-key-login.md, "SAML second factor".
/// </summary>
public static class FederatedBrowserSession
{
    /// <summary>The mark. Added only by the SAML cookie's validation, never read from anything a client sends.</summary>
    public const string ClaimType = "netrisk:federated_browser_session_confined";

    public const string RefusalReason =
        "The single sign-on session of this browser is not a NetRisk session: this account signs in through the " +
        "desktop client, which asks for its security key.";

    public static Claim Mark() => new(ClaimType, "true");

    public static bool IsConfined(ClaimsPrincipal? user) =>
        user?.HasClaim(c => c.Type == ClaimType && c.Value == "true") == true;

    /// <summary>Whether the endpoint declares itself part of the SAML sign-in the browser runs.</summary>
    public static bool Permits(Endpoint? endpoint) =>
        endpoint?.Metadata.GetMetadata<AllowedBeforeFederatedSecondFactorAttribute>() is not null;

    /// <summary>
    /// Whether the account a SAML cookie names is confined, resolved as <see cref="ValidUserRequirementHandler"/> resolves
    /// it. Yes for a federated account that holds a key or must enrol, and for a local account (a SAML assertion never
    /// authenticates one); no for an unknown name, which that handler refuses anyway.
    /// </summary>
    public static async Task<bool> MustConfineAsync(ClaimsPrincipal principal, IDalService dal, ISignInGate gate,
        CancellationToken cancellationToken = default)
    {
        var name = principal.Identities.FirstOrDefault()?.Name;
        if (string.IsNullOrWhiteSpace(name)) return false;

        var login = (name.Contains('@') ? name.Split('@')[0] : name).ToLower();

        User? user;
        await using (var db = dal.GetContext(withIdentity: false, bypassEntityScope: true))
            user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Login.ToLower() == login, cancellationToken);

        if (user == null) return false;
        if (!SignInGate.IsFederated(user)) return true;

        return await gate.RequiresSecondFactorAsync(user, cancellationToken)
               || await gate.MustEnrolAsync(user, cancellationToken);
    }

    /// <summary>
    /// The <c>saml2.cookies</c> <c>OnValidatePrincipal</c> event: marks the principal for this request only, nothing is
    /// written back to the cookie. Fails closed: an account that cannot be read is confined.
    /// </summary>
    public static async Task ValidatePrincipalAsync(CookieValidatePrincipalContext context)
    {
        if (context.Principal == null) return;

        bool confine;
        try
        {
            var services = context.HttpContext.RequestServices;
            confine = await MustConfineAsync(context.Principal, services.GetRequiredService<IDalService>(),
                services.GetRequiredService<ISignInGate>(), context.HttpContext.RequestAborted);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Serilog.Log.Error("Could not read the account of a SAML browser session ({Error}); confining it",
                ex.GetType().Name);
            confine = true;
        }

        if (!confine || IsConfined(context.Principal)) return;

        context.Principal.Identities.FirstOrDefault()?.AddClaim(Mark());
    }
}

/// <summary>
/// T495: refuses a principal <see cref="FederatedBrowserSession"/> marked on any action not declared
/// <see cref="AllowedBeforeFederatedSecondFactorAttribute"/>. Part of every policy the API builds; grants nothing.
/// </summary>
public sealed class FederatedBrowserSessionRequirement
    : AuthorizationHandler<FederatedBrowserSessionRequirement>, IAuthorizationRequirement
{
    public static readonly FederatedBrowserSessionRequirement Instance = new();

    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context,
        FederatedBrowserSessionRequirement requirement)
    {
        if (!FederatedBrowserSession.IsConfined(context.User))
        {
            context.Succeed(requirement);
            return Task.CompletedTask;
        }

        // Without the endpoint there is no declaration to read, so the principal is refused (fail closed).
        if (context.Resource is HttpContext http && FederatedBrowserSession.Permits(http.GetEndpoint()))
        {
            context.Succeed(requirement);
            return Task.CompletedTask;
        }

        var request = (context.Resource as HttpContext)?.Request;
        Serilog.Log.Warning("Refused {Method} {Path} to the SAML browser session of {User}: its sign-in asks for a key",
            request?.Method ?? "(no request)", request?.Path.Value ?? string.Empty,
            context.User.Identity?.Name ?? "(anonymous)");

        context.Fail(new AuthorizationFailureReason(this, FederatedBrowserSession.RefusalReason));
        return Task.CompletedTask;
    }
}

/// <summary>
/// T495: an action of the SAML sign-in the browser runs, which a confined SAML browser session still reaches. Pinned by
/// <c>FederatedBrowserSessionInventoryTest</c>, so adding one is a reviewed act, like an anonymous endpoint.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class AllowedBeforeFederatedSecondFactorAttribute(string reason) : Attribute
{
    public string Reason { get; } = reason;
}
