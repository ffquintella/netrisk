using System;
using System.Collections.Generic;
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
using ServerServices.Security;
using ILogger = Serilog.ILogger;

namespace API.Controllers;

/// <summary>
/// Security keys as an account sees them (Track 4 milestone 4.3.3, reworked for S60 T436/T437): its own keys, the
/// enrolment ticket that opens the ceremony page, and an administrator's view and revocation. The ceremonies themselves
/// run on the page (<see cref="SecurityKeyCeremonyController"/>): there is no session-bound registration route any more.
/// The class-level policy is the control (NR-2026-009); <c>ControllerAuthorizationInventoryTest</c> pins it.
/// </summary>
[Authorize(Policy = "RequireValidUser")]
[ApiController]
[Route("[controller]")]
public class WebAuthnController(
    ILogger logger,
    IHttpContextAccessor httpContextAccessor,
    IUsersService usersService,
    IWebAuthnService service,
    ISecurityKeyAccountService accounts,
    IEnrolmentTicketService tickets,
    IConfiguration configuration)
    : IntegrationsControllerBase(logger, httpContextAccessor, usersService)
{
    /// <summary>The caller's own keys, pending ones included: name, model, created, registered by, last used.</summary>
    [HttpGet]
    [Route("credentials")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<WebAuthnCredentialView>))]
    [AllowedDuringSecurityKeyEnrolment("The enrolment page lists the caller's own keys, pending ones included.")]
    public Task<ActionResult<List<WebAuthnCredentialView>>> GetMine(
        [FromQuery] bool includeRevoked = false)
    {
        var user = GetUser();
        return RunAsync(() => service.GetCredentialsAsync(user.Value, includeRevoked),
            "listing WebAuthn credentials");
    }

    /// <summary>Another user's keys: how an administrator sees whether a colleague has enrolled.</summary>
    [PermissionAuthorize("configuration")]
    [HttpGet]
    [Route("credentials/user/{userId:int}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<WebAuthnCredentialView>))]
    public Task<ActionResult<List<WebAuthnCredentialView>>> GetForUser(int userId,
        [FromQuery] bool includeRevoked = false)
    {
        GetUser();
        return RunAsync(() => service.GetCredentialsAsync(userId, includeRevoked),
            $"listing WebAuthn credentials for user {userId}");
    }

    /// <summary>
    /// A ticket for the ceremony page (S60 T436): the caller's own account, or, for an administrator, another's. The proof
    /// follows the S60 table; a wrong one is a 403, a federated account or a disabled feature a 422.
    /// </summary>
    [HttpPost]
    [Route("enrolment-tickets")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(EnrolmentTicketResponse))]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    [AllowedDuringSecurityKeyEnrolment("Enrolling is all an enrolment-only session may do; this opens its ceremony page.")]
    [ThirdLineSelfService("Registers a security key for the caller's own account; another account needs an administrator.")]
    public async Task<ActionResult<EnrolmentTicketResponse>> CreateEnrolmentTicket(
        [FromBody] EnrolmentTicketRequest? request)
    {
        var user = GetUser();
        var http = _httpContextAccessor.HttpContext;
        var requester = new TicketRequester(user.Value, AdminClaims.IsAdministrator(http?.User),
            SecurityKeyEnrolmentOnly.IsEnrolmentOnly(http?.User), SessionTokens.ReadBearer(http));

        return await RunKeyAsync(async () =>
        {
            var body = request ?? new EnrolmentTicketRequest();
            var (ticket, expires) = await tickets.IssueAsync(requester, body, ClientAddress, Aborted);

            // T446: a native ticket is the desktop's to run, so it gets the ticket and no page address.
            if (body.Native) return new EnrolmentTicketResponse { Ticket = ticket, ExpiresInSeconds = expires };

            var origin = WebAuthnService.ConfiguredPageOrigin(configuration) ?? $"{http!.Request.Scheme}://{http.Request.Host}";
            return new EnrolmentTicketResponse
            {
                Url = SecurityKeyPage.RegistrationUrl(origin, ticket),
                ExpiresInSeconds = expires
            };
        }, "issuing an enrolment ticket");
    }

    /// <summary>
    /// T446: advances a native enrolment ticket, one ceremony at a time, for the desktop that runs them. Only the account
    /// that asked for the ticket, from the session that asked, may present it; anything else spends it.
    /// </summary>
    [HttpPost]
    [Route("enrolment-tickets/advance")]
    [RequestSizeLimit(64 * 1024)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(SecurityKeyTicketStep))]
    [AllowedDuringSecurityKeyEnrolment("Enrolling is all an enrolment-only session may do; this runs its ceremonies.")]
    [ThirdLineSelfService("Registers a security key behind a ticket the caller's own session was issued.")]
    public async Task<ActionResult<SecurityKeyTicketStep>> AdvanceEnrolmentTicket(
        [FromBody] EnrolmentTicketAdvanceRequest? request)
    {
        var user = GetUser();
        var presenter = new TicketPresenter(user.Value, SessionTokens.ReadBearer(_httpContextAccessor.HttpContext)?.Jti);

        var step = await tickets.AdvanceNativeAsync(request?.Ticket, request?.Response, request?.Name, presenter,
            ClientAddress, Aborted);
        return Ok(KeyPageTicketStep.From(step).ToContract());
    }

    /// <summary>Renames one of the caller's own keys.</summary>
    [HttpPut]
    [Route("credentials/{credentialId:int}/name")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(WebAuthnCredentialView))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ThirdLineSelfService("Renames one of the caller's own security keys; another account's key is not found.")]
    public Task<ActionResult<WebAuthnCredentialView>> RenameMine(int credentialId,
        [FromBody] SecurityKeyRenameRequest? request)
    {
        var user = GetUser();
        return RunKeyAsync(() => accounts.RenameOwnKeyAsync(user.Value, credentialId, request?.Name,
            SecurityKeyActor.ForUser(user), ClientAddress, Aborted), $"renaming security key {credentialId}");
    }

    /// <summary>Removes one of the caller's own keys; the last confirmed key of a key account is refused (422).</summary>
    [HttpDelete]
    [Route("credentials/{credentialId:int}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    [ThirdLineSelfService("Removes one of the caller's own security keys; another account's key is not found.")]
    public Task<ActionResult<bool>> RemoveMine(int credentialId)
    {
        var user = GetUser();
        return RunKeyAsync(async () =>
        {
            await accounts.RemoveOwnKeyAsync(user.Value, credentialId, SecurityKeyActor.ForUser(user), ClientAddress, Aborted);
            return true;
        }, $"removing security key {credentialId}");
    }

    /// <summary>
    /// An administrator revokes a user's key (S60 T437): the row is kept, the user's sessions end
    /// (<c>last_password_change_date</c>), an event is written and the user is e-mailed.
    /// </summary>
    [Authorize(Policy = "RequireAdminOnly")]
    [HttpPost]
    [Route("credentials/{credentialId:int}/revoke")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(WebAuthnCredentialView))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    public Task<ActionResult<WebAuthnCredentialView>> Revoke(int credentialId)
    {
        var user = GetUser();
        return RunKeyAsync(() => accounts.RevokeKeyAsync(credentialId, SecurityKeyActor.ForUser(user), ClientAddress, Aborted),
            $"revoking security key {credentialId}");
    }

    /// <summary>Whether the caller must still enrol a key, and what they have.</summary>
    [HttpGet]
    [Route("status")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(HardwareFactorStatus))]
    public Task<ActionResult<HardwareFactorStatus>> GetStatus()
    {
        var user = GetUser();
        return RunAsync(() => service.GetHardwareFactorStatusAsync(user.Value),
            "reading the hardware-factor status");
    }

    /// <summary>The same for another user. Administrator-only.</summary>
    [PermissionAuthorize("configuration")]
    [HttpGet]
    [Route("status/{userId:int}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(HardwareFactorStatus))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public Task<ActionResult<HardwareFactorStatus>> GetStatusFor(int userId)
    {
        GetUser();
        return RunAsync(() => service.GetHardwareFactorStatusAsync(userId),
            $"reading the hardware-factor status of user {userId}");
    }

    /// <summary><see cref="IntegrationsControllerBase.RunAsync{T}"/>, plus the two refusals the key routes add.</summary>
    private async Task<ActionResult<T>> RunKeyAsync<T>(Func<Task<T>> action, string description)
    {
        // Caught inside, because RunAsync's last arm turns any other exception into a 500.
        RuleBrokenException? broken = null;
        var proofRefused = false;

        var result = await RunAsync(async () =>
        {
            try
            {
                return await action();
            }
            catch (RuleBrokenException ex)
            {
                broken = ex;
                return default!;
            }
            catch (SecurityKeyProofRefusedException)
            {
                proofRefused = true;
                return default!;
            }
        }, description);

        if (broken != null)
        {
            Logger.Warning("{Description} was refused: {Rule}", description, broken.RuleName);
            return UnprocessableEntity(new { error = broken.RuleName, message = broken.Message });
        }

        if (proofRefused)
        {
            Logger.Warning("{Description} was refused: the proof was not accepted", description);
            return StatusCode(StatusCodes.Status403Forbidden,
                new { error = SecurityKeyProofRefusedException.Rule, message = SecurityKeyProofRefusedException.UniformMessage });
        }

        return result;
    }

    private string? ClientAddress => _httpContextAccessor.HttpContext?.Connection.RemoteIpAddress?.ToString();

    private CancellationToken Aborted => _httpContextAccessor.HttpContext?.RequestAborted ?? CancellationToken.None;
}
