using System;
using System.Threading;
using System.Threading.Tasks;
using API.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Model.Authentication.SecurityKeys;
using Model.Authentication.WebAuthn;
using Model.Exceptions;
using ServerServices.Auth;
using ServerServices.Interfaces;
using ServerServices.Services;
using ILogger = Serilog.ILogger;

namespace API.Controllers;

/// <summary>
/// The security-key sign-in and its ceremony page (S60 T432, T433, T437), and the desktop's native sign-in (T446). Every
/// action here is anonymous because it runs before a session exists; each is on <c>ControllerAuthorizationInventoryTest</c>'s
/// allowlist with its reason. The credential exchanges and the native routes require an approved client, as Basic does.
/// </summary>
[ApiController]
[Route("Authentication/key")]
public class SecurityKeyCeremonyController(
    ILogger logger,
    IConfiguration configuration,
    IEnvironmentService environment,
    IDalService dal,
    IKeySignInService signIn,
    IEnrolmentTicketService tickets,
    ISecurityKeyAccountService accounts,
    Microsoft.Extensions.Logging.ILogger<SecurityKeyCeremonyController> tokenLogger) : ControllerBase
{
    /// <summary>The one sentence every refused exchange answers, whatever the cause (S60 "Failures").</summary>
    public const string UniformRefusal = "The sign-in was not accepted.";

    /// <summary>Page bodies are small; an assertion or attestation is a few kilobytes.</summary>
    private const long MaxPageBody = 64 * 1024;

    /// <summary>
    /// Starts a usernameless key sign-in; a bad challenge or redirect is a 400 before any ceremony starts. With a
    /// second-factor ticket (T495) it starts the key ceremony a SAML sign-in asked for, bound to that account instead.
    /// </summary>
    [AllowAnonymous]
    [HttpPost]
    [Route("signin")]
    [RequestSizeLimit(MaxPageBody)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(KeySignInStartResponse))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public ActionResult<KeySignInStartResponse> StartSignIn([FromBody] KeySignInStartRequest? request)
    {
        try
        {
            var started = string.IsNullOrEmpty(request?.SecondFactorTicket)
                ? signIn.Start(request?.CodeChallenge, request?.RedirectUri, ClientAddress)
                : signIn.StartSecondFactor(request.CodeChallenge, request.RedirectUri, request.SecondFactorTicket,
                    ClientAddress);
            return Ok(new KeySignInStartResponse
            {
                RequestId = started.RequestId,
                CeremonyUrl = SecurityKeyPage.SignInUrl(PageOrigin(), started.RequestId),
                ExpiresInSeconds = started.ExpiresInSeconds
            });
        }
        catch (InvalidParameterException ex)
        {
            logger.Warning("Key sign-in refused before the ceremony: {Parameter}", ex.ParameterName);
            return BadRequest(new { error = "invalid_parameter", ex.ParameterName, ex.Message });
        }
        catch (KeySignInCapacityException)
        {
            // The same answer the auth rate limiter gives, so a client already handles it.
            Response.Headers.RetryAfter = "60";
            return StatusCode(StatusCodes.Status429TooManyRequests);
        }
    }

    /// <summary>The ceremony page: the same document for sign-in and registration, chosen by its URL fragment.</summary>
    [AllowAnonymous]
    [HttpGet]
    [Route("page")]
    [PageContentSecurityPolicy(SecurityKeyPage.ContentSecurityPolicy)]
    public ContentResult Page()
    {
        NoStore();
        return Content(SecurityKeyPage.Html(SecurityKeyPage.LanguageFor(Request.Headers.AcceptLanguage.ToString())),
            "text/html; charset=utf-8");
    }

    /// <summary>The page's only script.</summary>
    [AllowAnonymous]
    [HttpGet]
    [Route("page.js")]
    [PageContentSecurityPolicy(SecurityKeyPage.ContentSecurityPolicy)]
    public ContentResult Script()
    {
        NoStore();
        return Content(SecurityKeyPage.Script, "text/javascript; charset=utf-8");
    }

    /// <summary>The page's only stylesheet.</summary>
    [AllowAnonymous]
    [HttpGet]
    [Route("page.css")]
    [PageContentSecurityPolicy(SecurityKeyPage.ContentSecurityPolicy)]
    public ContentResult Style()
    {
        NoStore();
        return Content(SecurityKeyPage.Css, "text/css; charset=utf-8");
    }

    /// <summary>The assertion options for a sign-in request.</summary>
    [AllowAnonymous]
    [HttpPost]
    [Route("signin/options")]
    [RequestSizeLimit(MaxPageBody)]
    public async Task<ActionResult<KeyPageStep>> SignInOptions([FromBody] KeyPageSignInRequest? request)
    {
        var step = await signIn.GetOptionsAsync(request?.RequestId, ClientAddress, Aborted);
        return Ok(new KeyPageStep { Ok = step.Ok, OptionsJson = step.OptionsJson });
    }

    /// <summary>The assertion: on success the page is told where to send the browser with the code.</summary>
    [AllowAnonymous]
    [HttpPost]
    [Route("signin/assert")]
    [RequestSizeLimit(MaxPageBody)]
    public async Task<ActionResult<KeyPageStep>> SignInAssert([FromBody] KeyPageSignInRequest? request)
    {
        var step = await signIn.AssertAsync(request?.RequestId, request?.Assertion, ClientAddress, Aborted);
        return Ok(new KeyPageStep { Ok = step.Ok, RedirectTo = step.RedirectTo });
    }

    /// <summary>
    /// Exchanges a code and its PKCE verifier for a session JWT. Approved clients only; a second-factor code (T495) only
    /// for the registration that started the SAML sign-in.
    /// </summary>
    [AllowAnonymous]
    [HttpPost]
    [Route("token")]
    [RequestSizeLimit(MaxPageBody)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(string))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<string>> Token([FromBody] KeySignInTokenRequest? request)
    {
        if (!await IsApprovedClientAsync()) return Unauthorized("Invalid Client");

        var grant = await signIn.ExchangeAsync(request?.Code, request?.CodeVerifier, request?.RedirectUri, ClientAddress,
            ClientId, Aborted);
        if (grant == null) return Unauthorized(UniformRefusal);

        return Ok(SessionTokens.Issue(configuration, environment, tokenLogger, grant.User.Login).Token);
    }

    /// <summary>
    /// T446: starts a sign-in the desktop runs with its own CTAP2 ceremony, and answers the assertion options at once.
    /// Approved clients only; the request is bound to the <c>ClientId</c> that started it and the page never serves it.
    /// </summary>
    [AllowAnonymous]
    [HttpPost]
    [Route("native/signin")]
    [RequestSizeLimit(MaxPageBody)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(NativeKeySignInStartResponse))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<NativeKeySignInStartResponse>> StartNativeSignIn(
        [FromBody] NativeKeySignInStartRequest? request)
    {
        if (!await IsApprovedClientAsync()) return Unauthorized("Invalid Client");

        try
        {
            var started = await signIn.StartNativeAsync(request?.CodeChallenge, request?.SecondFactorTicket, ClientId,
                ClientAddress, Aborted);
            if (started == null) return Unauthorized(UniformRefusal);

            return Ok(new NativeKeySignInStartResponse
            {
                RequestId = started.RequestId,
                OptionsJson = started.OptionsJson,
                ExpiresInSeconds = started.ExpiresInSeconds
            });
        }
        catch (InvalidParameterException ex)
        {
            logger.Warning("Native key sign-in refused before the ceremony: {Parameter}", ex.ParameterName);
            return BadRequest(new { error = "invalid_parameter", ex.ParameterName, ex.Message });
        }
        catch (KeySignInCapacityException)
        {
            Response.Headers.RetryAfter = "60";
            return StatusCode(StatusCodes.Status429TooManyRequests);
        }
    }

    /// <summary>
    /// T446: the desktop's assertion and PKCE verifier, exchanged in one step for a session JWT. Approved clients only, and
    /// only the registration that started the request; every refusal is the same sentence.
    /// </summary>
    [AllowAnonymous]
    [HttpPost]
    [Route("native/signin/assert")]
    [RequestSizeLimit(MaxPageBody)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(string))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<string>> NativeSignInAssert([FromBody] NativeKeySignInAssertRequest? request)
    {
        if (!await IsApprovedClientAsync()) return Unauthorized("Invalid Client");

        var grant = await signIn.AssertNativeAsync(request?.RequestId, request?.Assertion, request?.CodeVerifier, ClientId,
            ClientAddress, Aborted);
        if (grant == null) return Unauthorized(UniformRefusal);

        return Ok(SessionTokens.Issue(configuration, environment, tokenLogger, grant.User.Login).Token);
    }

    /// <summary>
    /// Exchanges an enrolment code for a session JWT (T437). The account is flagged, so the session is enrolment-only;
    /// it is revoked by its jti when the key is confirmed. Approved clients only.
    /// </summary>
    [AllowAnonymous]
    [HttpPost]
    [Route("enrolment-code")]
    [RequestSizeLimit(MaxPageBody)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(string))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<string>> RedeemEnrolmentCode([FromBody] EnrolmentCodeSignInRequest? request)
    {
        if (!await IsApprovedClientAsync()) return Unauthorized("Invalid Client");

        var grant = await signIn.RedeemEnrolmentCodeAsync(request?.Login, request?.Code, ClientAddress, Aborted);
        if (grant == null) return Unauthorized(UniformRefusal);

        var issued = SessionTokens.Issue(configuration, environment, tokenLogger, grant.User.Login);
        accounts.RecordEnrolmentCodeSession(grant.User.Value, new RequesterSession(issued.Jti, issued.ExpiresAtUtc));
        return Ok(issued.Token);
    }

    /// <summary>Advances an enrolment ticket: the page's registration mode, step by step.</summary>
    [AllowAnonymous]
    [HttpPost]
    [Route("ticket")]
    [RequestSizeLimit(MaxPageBody)]
    public async Task<ActionResult<KeyPageTicketStep>> Ticket([FromBody] KeyPageTicketRequest? request)
    {
        var step = await tickets.AdvanceAsync(request?.Ticket, request?.Response, request?.Name, ClientAddress, Aborted);
        return Ok(KeyPageTicketStep.From(step));
    }

    private async Task<bool> IsApprovedClientAsync()
    {
        if (await ApprovedClients.FindAsync(dal, ClientId, Aborted) != null) return true;

        logger.Error("Unauthorized client {clientId}", ClientId);
        return false;
    }

    private string PageOrigin() =>
        WebAuthnService.ConfiguredPageOrigin(configuration) ?? $"{Request.Scheme}://{Request.Host}";

    private void NoStore()
    {
        Response.Headers.CacheControl = "no-store";
        Response.Headers["Permissions-Policy"] = SecurityKeyPage.PermissionsPolicy;
    }

    private string? ClientAddress => HttpContext?.Connection.RemoteIpAddress?.ToString();

    private string ClientId => Request.Headers[ApprovedClients.HeaderName].ToString();

    private CancellationToken Aborted => HttpContext?.RequestAborted ?? CancellationToken.None;
}

/// <summary>The page's sign-in body.</summary>
public sealed class KeyPageSignInRequest
{
    public string? RequestId { get; set; }

    /// <summary>The browser's assertion, as the page serializes it.</summary>
    public string? Assertion { get; set; }
}

/// <summary>The page's answer for a sign-in step. A refusal carries no cause.</summary>
public sealed class KeyPageStep
{
    public bool Ok { get; set; }
    public string? OptionsJson { get; set; }
    public string? RedirectTo { get; set; }
}

/// <summary>The page's ticket body: no response asks for the stage's options.</summary>
public sealed class KeyPageTicketRequest
{
    public string? Ticket { get; set; }
    public string? Response { get; set; }
    public string? Name { get; set; }
}

/// <summary>One registration step as the page reads it: the stage and failure as lower-camel strings.</summary>
public sealed class KeyPageTicketStep
{
    public string Stage { get; set; } = "failed";
    public string? AccountName { get; set; }
    public string? AccountLogin { get; set; }
    public string? RequesterName { get; set; }
    public bool OnBehalf { get; set; }
    public string? OptionsJson { get; set; }
    public string? Failure { get; set; }
    public bool Switched { get; set; }

    /// <summary>The same step as the desktop reads it (T446): <see cref="SecurityKeyTicketStep"/> has this exact shape.</summary>
    public SecurityKeyTicketStep ToContract() => new()
    {
        Stage = Stage, AccountName = AccountName, AccountLogin = AccountLogin, RequesterName = RequesterName,
        OnBehalf = OnBehalf, OptionsJson = OptionsJson, Failure = Failure, Switched = Switched
    };

    public static KeyPageTicketStep From(EnrolmentTicketStep step) => new()
    {
        Stage = Camel(step.Stage.ToString()),
        AccountName = step.AccountName,
        AccountLogin = step.AccountLogin,
        RequesterName = step.RequesterName,
        OnBehalf = step.OnBehalf,
        OptionsJson = step.OptionsJson,
        Failure = step.Failure == SecurityKeyRegistrationFailure.None ? null : Camel(step.Failure.ToString()),
        Switched = step.Switched
    };

    private static string Camel(string value) => char.ToLowerInvariant(value[0]) + value[1..];
}
