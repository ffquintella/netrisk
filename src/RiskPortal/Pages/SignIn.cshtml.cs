using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Model.Authentication.SecurityKeys;
using RiskPortal.Models;
using RiskPortal.Services;

namespace RiskPortal.Pages;

/// <summary>
/// Sign-in.
///
/// The portal has no user store of its own: it exchanges the reviewer's NetRisk credentials for an API
/// token and keeps the token. The password reaches <see cref="IPortalApiClient.SignInAsync"/> and goes
/// no further — not into the cookie, not into a session, not into a log.
/// </summary>
[AllowAnonymous]
public class SignInModel(IPortalApiClient api, PortalOptions options, ILogger<SignInModel> logger) : PageModel
{
    /// <summary>The pending key sign-in lives in the server-side session, never in the page (S60, T441).</summary>
    public const string VerifierKey = "netrisk.portal.key.verifier";

    public const string RedirectKey = "netrisk.portal.key.redirect";
    public const string ReturnKey = "netrisk.portal.key.return";

    [BindProperty]
    public string Login { get; set; } = string.Empty;

    [BindProperty]
    public string Password { get; set; } = string.Empty;

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    public AlertBag Alerts { get; } = new();

    /// <summary>
    /// Null until checked. Non-null and unapproved means the sign-in form is pointless, so the page
    /// explains the one-time approval instead of collecting credentials that cannot work.
    /// </summary>
    public PortalRegistrationState? Registration { get; private set; }

    public async Task OnGetAsync()
    {
        Registration = await api.GetRegistrationStateAsync(HttpContext.RequestAborted);
    }

    public async Task<IActionResult> OnPostAsync()
    {
        Registration = await api.GetRegistrationStateAsync(HttpContext.RequestAborted);

        if (string.IsNullOrWhiteSpace(Login) || string.IsNullOrWhiteSpace(Password))
        {
            Alerts.Error = "Enter your NetRisk username and password.";
            return Page();
        }

        var token = await api.SignInAsync(Login.Trim(), Password, HttpContext.RequestAborted);

        // Deliberately one message for both "no such account" and "wrong password". Distinguishing
        // them turns the sign-in form into an account-enumeration oracle.
        if (token is null)
        {
            logger.LogInformation("Portal sign-in refused");
            Alerts.Error = "That username and password combination was not accepted.";
            return Page();
        }

        await SignInCookieAsync(Login.Trim(), token);

        // Only local redirects. An open redirect on a sign-in page is a phishing primitive: the
        // attacker gets the victim to authenticate and then lands them somewhere else entirely.
        return Url.IsLocalUrl(ReturnUrl) ? Redirect(ReturnUrl!) : RedirectToPage("/Index");
    }

    /// <summary>Whether the operator configured this portal's key callback; otherwise the link is not offered.</summary>
    public bool SecurityKeyAvailable => !string.IsNullOrWhiteSpace(options.KeySignInRedirectUri);

    /// <summary>
    /// Starts a key sign-in (S60, T441): a fresh PKCE verifier kept in the session, the challenge and the configured
    /// redirect sent to the API, and the browser sent to the ceremony page. A link (GET), not a form: the portal's
    /// <c>form-action 'self'</c> would stop a form submission redirecting to the API's origin.
    /// </summary>
    public async Task<IActionResult> OnGetSecurityKeyAsync()
    {
        var ct = HttpContext.RequestAborted;
        Registration = await api.GetRegistrationStateAsync(ct);
        if (!SecurityKeyAvailable || Registration is { Approved: false } || Registration?.Problem != null)
        {
            Alerts.Error = "Security-key sign-in is not available on this portal.";
            return Page();
        }

        var verifier = KeySignInPkce.CreateVerifier();
        var redirect = options.KeySignInRedirectUri!;
        var started = await api.StartSecurityKeySignInAsync(KeySignInPkce.ChallengeFor(verifier), redirect, ct);
        if (started == null || !global::Tools.Security.ExternalUrlPolicy.IsOpenable(started.CeremonyUrl))
        {
            Alerts.Error = "The security-key sign-in could not be started. Try again, or sign in with your password.";
            return Page();
        }

        var session = HttpContext.Session;
        session.SetString(VerifierKey, verifier);
        session.SetString(RedirectKey, redirect);
        if (Url.IsLocalUrl(ReturnUrl)) session.SetString(ReturnKey, ReturnUrl!);
        else session.Remove(ReturnKey);
        await session.CommitAsync(ct);

        return Redirect(started.CeremonyUrl);
    }

    /// <summary>
    /// The API's redirect back with the code. The pending verifier is taken out of the session first, so a code is
    /// exchanged at most once per start and never in a browser that did not start it.
    /// </summary>
    public async Task<IActionResult> OnGetKeyCallbackAsync(string? code)
    {
        var ct = HttpContext.RequestAborted;
        var session = HttpContext.Session;
        await session.LoadAsync(ct);
        var verifier = session.GetString(VerifierKey);
        var redirect = session.GetString(RedirectKey);
        var returnUrl = session.GetString(ReturnKey);
        session.Remove(VerifierKey);
        session.Remove(RedirectKey);
        session.Remove(ReturnKey);
        await session.CommitAsync(ct);

        if (verifier == null || redirect == null || string.IsNullOrWhiteSpace(code))
        {
            Alerts.Error = "This security-key sign-in did not start in this browser, or it was already used. Start again.";
            return Page();
        }

        var token = await api.ExchangeSecurityKeyCodeAsync(code, verifier, redirect, ct);
        if (token == null)
        {
            logger.LogInformation("Portal security-key sign-in refused");
            Alerts.Error = "The security-key sign-in was not accepted. Start again.";
            return Page();
        }

        var user = await api.GetAuthenticatedUserInfoAsync(token, ct);
        if (user == null || string.IsNullOrWhiteSpace(user.UserAccount) || user.MustEnrolSecurityKey)
        {
            await api.SignOutAsync(token, ct);
            Alerts.Error = user is { MustEnrolSecurityKey: true }
                ? "Your account must register a security key first. Register one in the NetRisk desktop application, then sign in here."
                : "The security-key sign-in could not be completed. Start again.";
            return Page();
        }

        await SignInCookieAsync(user.UserAccount, token);
        return Url.IsLocalUrl(returnUrl) ? Redirect(returnUrl!) : RedirectToPage("/Index");
    }

    private Task SignInCookieAsync(string login, string token)
    {
        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Name, login),
            new Claim(PortalSession.TokenClaim, token)
        ], CookieAuthenticationDefaults.AuthenticationScheme);

        return HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(identity),
            new AuthenticationProperties { IsPersistent = false });
    }
}
