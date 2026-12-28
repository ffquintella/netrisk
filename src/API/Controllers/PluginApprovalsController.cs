using API.Security;
using DAL.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Model.Exceptions;
using Model.Plugins;
using ServerServices.Interfaces;
using ServerServices.Plugins.Approval;
using ILogger = Serilog.ILogger;

namespace API.Controllers;

/// <summary>
/// Install-time granular approval of manifest plugins (S79 D2, T607). Administrator-only, and the bare
/// <see cref="RequireApiScopeAttribute"/> refuses every API token, an administrator's included: approving a plugin
/// decides what code runs in this process and what data it may read, so it is a person's decision, never a script's.
/// </summary>
[Authorize(Policy = "RequireAdminOnly")]
[RequireApiScope]
[ApiController]
[Route("[controller]")]
public class PluginApprovalsController(
    ILogger logger,
    IHttpContextAccessor httpContextAccessor,
    IUsersService usersService,
    IPluginApprovalService approvals,
    IPluginsService pluginsService)
    : ApiBaseController(logger, httpContextAccessor, usersService)
{
    /// <summary>A decision answers a manifest of at most 64 KiB and carries one assertion.</summary>
    private const long DecisionMaxBytes = 256 * 1024;

    /// <summary>Installations waiting for a decision: uploaded, or found on disk by the API.</summary>
    [HttpGet]
    [Route("pending")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<PluginApprovalRequestView>))]
    public async Task<ActionResult<List<PluginApprovalRequestView>>> Pending() =>
        Ok((await approvals.GetPendingAsync()).ToList());

    [HttpGet]
    [Route("{installationId:int}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(PluginApprovalRequestView))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(PluginApprovalError))]
    public Task<ActionResult<PluginApprovalRequestView>> Get(int installationId) =>
        Refusable(async () => await approvals.GetRequestAsync(installationId));

    /// <summary>
    /// Checks a decision without taking it and, when it approves, issues the challenge the administrator's security key must
    /// answer for that decision to be accepted (T620).
    /// </summary>
    [HttpPost]
    [Route("{installationId:int}/decision/proof")]
    [RequestSizeLimit(DecisionMaxBytes)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(PluginApprovalProofChallenge))]
    [ProducesResponseType(StatusCodes.Status403Forbidden, Type = typeof(PluginApprovalError))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(PluginApprovalError))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(PluginApprovalError))]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity, Type = typeof(PluginApprovalError))]
    public Task<ActionResult<PluginApprovalProofChallenge>> DecisionProof(int installationId,
        [FromBody] PluginApprovalDecision decision) =>
        Refusable(async () => await approvals.BeginDecisionProofAsync(installationId, decision, Actor()));

    /// <summary>
    /// One decision per requested capability, on the manifest digest the dialog displayed (D2.4). One that approves carries
    /// the answer to its <see cref="DecisionProof"/> challenge (T620).
    /// </summary>
    [HttpPost]
    [Route("{installationId:int}/decision")]
    [RequestSizeLimit(DecisionMaxBytes)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(PluginApprovalResult))]
    [ProducesResponseType(StatusCodes.Status403Forbidden, Type = typeof(PluginApprovalError))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(PluginApprovalError))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(PluginApprovalError))]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity, Type = typeof(PluginApprovalError))]
    public Task<ActionResult<PluginApprovalResult>> Decide(int installationId, [FromBody] PluginApprovalDecision decision) =>
        Refusable(async () =>
        {
            var actor = Actor();
            var outcome = await approvals.DecideAsync(installationId, decision, actor);
            Logger.Information("User:{Actor} decided plugin installation {Id}: {State}", actor.Name, installationId,
                outcome.Result.State);
            await pluginsService.ApplyApprovalOutcomeAsync(outcome);

            if (decision.EnableNow && outcome.Result.State is PluginInstallationState.Approved or PluginInstallationState.PartiallyApproved)
            {
                await pluginsService.SetPluginEnabledStatusAsync(outcome.PluginName, true);
                await approvals.RecordSwitchAsync(outcome.PluginName, true, actor);
            }

            return outcome.Result;
        });

    [HttpPost]
    [Route("{installationId:int}/reject")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(PluginApprovalResult))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(PluginApprovalError))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(PluginApprovalError))]
    public Task<ActionResult<PluginApprovalResult>> Reject(int installationId) =>
        Refusable(async () =>
        {
            var outcome = await approvals.RejectAsync(installationId, Actor());
            await pluginsService.ApplyApprovalOutcomeAsync(outcome);
            return outcome.Result;
        });

    /// <summary>Revokes one granted capability, or every one with <c>all</c> (D2.6).</summary>
    [HttpPost]
    [Route("{installationId:int}/revoke")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(PluginApprovalResult))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(PluginApprovalError))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(PluginApprovalError))]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity, Type = typeof(PluginApprovalError))]
    public Task<ActionResult<PluginApprovalResult>> Revoke(int installationId, [FromBody] PluginRevokeRequest request) =>
        Refusable(async () =>
        {
            var outcome = await approvals.RevokeAsync(installationId, request.Capability, Actor());
            await pluginsService.ApplyApprovalOutcomeAsync(outcome);
            return outcome.Result;
        });

    /// <summary>"Verify again" (D2.8): restores a broken binding whose files match the approval again.</summary>
    [HttpPost]
    [Route("{installationId:int}/verify")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(PluginApprovalResult))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(PluginApprovalError))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(PluginApprovalError))]
    public Task<ActionResult<PluginApprovalResult>> Verify(int installationId) =>
        Refusable(async () => (await pluginsService.VerifyInstallationAsync(installationId, Actor())).Result);

    [HttpGet]
    [Route("{pluginKey}/history")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(PluginGrantEventPage))]
    public async Task<ActionResult<PluginGrantEventPage>> History(string pluginKey, [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50) =>
        InvalidPage(page, pageSize) ?? Ok(await approvals.GetHistoryAsync(pluginKey, page, pageSize));

    /// <summary>What the plugin read or was refused, call by call and newest first; never which records (D3.7, T612).</summary>
    [HttpGet]
    [Route("{pluginKey}/access-log")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(PluginDataAccessPage))]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity, Type = typeof(PluginApprovalError))]
    public async Task<ActionResult<PluginDataAccessPage>> AccessLog(string pluginKey, [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50) =>
        InvalidPage(page, pageSize) ?? Ok(await approvals.GetAccessLogAsync(pluginKey, page, pageSize));

    private ActionResult? InvalidPage(int page, int pageSize) =>
        page >= 1 && pageSize is >= 1 and <= 200
            ? null
            : UnprocessableEntity(new PluginApprovalError
            {
                Code = "invalid_page", Message = "page must be 1 or more, and pageSize between 1 and 200."
            });

    /// <summary>The signed-in administrator, as the approval records name them.</summary>
    private PluginApprovalActor Actor()
    {
        var user = GetUser();
        return new PluginApprovalActor(user.Value, string.IsNullOrEmpty(user.Login) ? user.Name : user.Login,
            SessionTokens.ReadBearer(_httpContextAccessor.HttpContext)?.Jti,
            _httpContextAccessor.HttpContext?.Connection?.RemoteIpAddress?.ToString());
    }

    /// <summary>
    /// Maps a refusal to 404 (no such installation), 403 (the security-key step, T620), 409 (its state changed) or 422 (the
    /// request is wrong).
    /// </summary>
    private async Task<ActionResult<T>> Refusable<T>(Func<Task<T>> action)
    {
        try
        {
            return Ok(await action());
        }
        catch (PluginApprovalRefusedException refused)
        {
            Logger.Warning("Plugin approval request refused: {Code} {Message}", refused.Code, refused.Message);
            var error = new PluginApprovalError { Code = refused.Code, Message = refused.Message };
            if (refused.Code == PluginApprovalRefusedException.NotFound) return NotFound(error);
            if (refused.IsStepUp) return StatusCode(StatusCodes.Status403Forbidden, error);
            return refused.IsConflict ? Conflict(error) : UnprocessableEntity(error);
        }
    }
}
