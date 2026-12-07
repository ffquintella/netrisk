using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using API.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Model.DecisionCycle;
using ServerServices.Interfaces;
using ILogger = Serilog.ILogger;

namespace API.Controllers;

/// <summary>
/// M75 (S65 §API) — the secretary of the risk committee, under <c>/RiskCommittees</c> beside <see cref="RiskCommitteesController"/>.
/// One <see cref="PermissionAuthorizeAttribute"/> per action, pinned by <c>CommitteeSecretaryAuthorizationTest</c>. The
/// permission is not authority (D8): <see cref="IRiskCommitteeSecretaryService"/> also requires the serving secretary
/// acting as the committee (D5), and refuses the administrator who is not. Minutes and resolutions have no PUT or DELETE
/// (D7). Errors are mapped by <c>DecisionCycleErrors</c>.
/// </summary>
[ApiController]
[Authorize(Policy = "RequireValidUser")]
[Route("RiskCommittees")]
public class RiskCommitteeSecretaryController(
    ILogger logger,
    IHttpContextAccessor httpContextAccessor,
    IUsersService usersService,
    IRiskCommitteeSecretaryService secretary)
    : ApiBaseController(logger, httpContextAccessor, usersService)
{
    // --- the designation ---------------------------------------------------------------------------------------

    [HttpGet]
    [Route("{id:int}/Secretary")]
    [PermissionAuthorize(CommitteeSecretaryPermissions.RecordsView)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(RiskCommitteeSecretaryStateDto))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<RiskCommitteeSecretaryStateDto>> GetSecretary(int id)
    {
        GetUser();

        try
        {
            return Ok(await secretary.GetSecretaryAsync(id));
        }
        catch (Exception ex)
        {
            return DecisionCycleErrors.Map(this, Logger, ex, $"reading the secretary of risk committee {id}");
        }
    }

    /// <summary>Appoints the committee's secretary; a serving one is ended in the same write.</summary>
    [HttpPut]
    [Route("{id:int}/Secretary")]
    [PermissionAuthorize(CommitteeSecretaryPermissions.Manage)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(RiskCommitteeSecretaryStateDto))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<RiskCommitteeSecretaryStateDto>> AppointSecretary(int id,
        [FromBody] RiskCommitteeSecretaryAppointRequest? request)
    {
        var user = GetUser();

        try
        {
            return Ok(await secretary.AppointAsync(id, request ?? new RiskCommitteeSecretaryAppointRequest(), user.Value));
        }
        catch (Exception ex)
        {
            return DecisionCycleErrors.Map(this, Logger, ex, $"appointing the secretary of risk committee {id}");
        }
    }

    /// <summary>Ends the serving secretary's designation; the row stays as evidence.</summary>
    [HttpDelete]
    [Route("{id:int}/Secretary")]
    [PermissionAuthorize(CommitteeSecretaryPermissions.Manage)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(RiskCommitteeSecretaryStateDto))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<RiskCommitteeSecretaryStateDto>> EndSecretary(int id)
    {
        var user = GetUser();

        try
        {
            return Ok(await secretary.EndAsync(id, user.Value));
        }
        catch (Exception ex)
        {
            return DecisionCycleErrors.Map(this, Logger, ex, $"ending the secretary of risk committee {id}");
        }
    }

    // --- meetings ------------------------------------------------------------------------------------------------

    [HttpGet]
    [Route("{id:int}/Meetings")]
    [PermissionAuthorize(CommitteeSecretaryPermissions.RecordsView)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<RiskCommitteeMeetingDto>))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<List<RiskCommitteeMeetingDto>>> GetMeetings(int id)
    {
        GetUser();

        try
        {
            return Ok(await secretary.GetMeetingsAsync(id));
        }
        catch (Exception ex)
        {
            return DecisionCycleErrors.Map(this, Logger, ex, $"listing the meetings of risk committee {id}");
        }
    }

    [HttpPost]
    [Route("{id:int}/Meetings")]
    [PermissionAuthorize(CommitteeSecretaryPermissions.MeetingRequest)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(RiskCommitteeMeetingDto))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<RiskCommitteeMeetingDto>> RequestMeeting(int id,
        [FromBody] RiskCommitteeMeetingRequest? request)
    {
        var user = GetUser();

        try
        {
            return Ok(await secretary.RequestMeetingAsync(id, request ?? new RiskCommitteeMeetingRequest(), user.Value));
        }
        catch (Exception ex)
        {
            return DecisionCycleErrors.Map(this, Logger, ex, $"requesting a meeting of risk committee {id}");
        }
    }

    [HttpGet]
    [Route("Meetings/{meetingId:int}")]
    [PermissionAuthorize(CommitteeSecretaryPermissions.RecordsView)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(RiskCommitteeMeetingDto))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<RiskCommitteeMeetingDto>> GetMeeting(int meetingId)
    {
        GetUser();

        try
        {
            return Ok(await secretary.GetMeetingAsync(meetingId));
        }
        catch (Exception ex)
        {
            return DecisionCycleErrors.Map(this, Logger, ex, $"reading committee meeting {meetingId}");
        }
    }

    /// <summary>Schedules, holds or cancels a meeting. A meeting is closed, never deleted.</summary>
    [HttpPut]
    [Route("Meetings/{meetingId:int}")]
    [PermissionAuthorize(CommitteeSecretaryPermissions.MeetingRequest)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(RiskCommitteeMeetingDto))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<RiskCommitteeMeetingDto>> UpdateMeeting(int meetingId,
        [FromBody] RiskCommitteeMeetingUpdateRequest? request)
    {
        var user = GetUser();

        try
        {
            return Ok(await secretary.UpdateMeetingAsync(meetingId, request ?? new RiskCommitteeMeetingUpdateRequest(),
                user.Value));
        }
        catch (Exception ex)
        {
            return DecisionCycleErrors.Map(this, Logger, ex, $"updating committee meeting {meetingId}");
        }
    }

    // --- minutes and resolutions: GET and POST only (D7) ----------------------------------------------------------

    [HttpGet]
    [Route("Meetings/{meetingId:int}/Minutes")]
    [PermissionAuthorize(CommitteeSecretaryPermissions.RecordsView)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<RiskCommitteeMinutesDto>))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<List<RiskCommitteeMinutesDto>>> GetMinutes(int meetingId)
    {
        GetUser();

        try
        {
            return Ok(await secretary.GetMinutesAsync(meetingId));
        }
        catch (Exception ex)
        {
            return DecisionCycleErrors.Map(this, Logger, ex, $"reading the minutes of committee meeting {meetingId}");
        }
    }

    /// <summary>Registers the minutes of a held meeting, or a correction that supersedes the version in force.</summary>
    [HttpPost]
    [Route("Meetings/{meetingId:int}/Minutes")]
    [PermissionAuthorize(CommitteeSecretaryPermissions.MinutesRegister)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(RiskCommitteeMinutesDto))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<RiskCommitteeMinutesDto>> RegisterMinutes(int meetingId,
        [FromBody] RiskCommitteeMinutesRequest? request)
    {
        var user = GetUser();

        try
        {
            return Ok(await secretary.RegisterMinutesAsync(meetingId, request ?? new RiskCommitteeMinutesRequest(),
                user.Value));
        }
        catch (Exception ex)
        {
            return DecisionCycleErrors.Map(this, Logger, ex, $"registering minutes of committee meeting {meetingId}");
        }
    }

    [HttpGet]
    [Route("Meetings/{meetingId:int}/Resolutions")]
    [PermissionAuthorize(CommitteeSecretaryPermissions.RecordsView)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<RiskCommitteeResolutionDto>))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<List<RiskCommitteeResolutionDto>>> GetResolutions(int meetingId)
    {
        GetUser();

        try
        {
            return Ok(await secretary.GetResolutionsAsync(meetingId));
        }
        catch (Exception ex)
        {
            return DecisionCycleErrors.Map(this, Logger, ex, $"reading the resolutions of committee meeting {meetingId}");
        }
    }

    /// <summary>Registers a resolution of a held meeting. It records a deliberation and never accepts a risk (D4).</summary>
    [HttpPost]
    [Route("Meetings/{meetingId:int}/Resolutions")]
    [PermissionAuthorize(CommitteeSecretaryPermissions.ResolutionRegister)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(RiskCommitteeResolutionDto))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<RiskCommitteeResolutionDto>> RegisterResolution(int meetingId,
        [FromBody] RiskCommitteeResolutionRequest? request)
    {
        var user = GetUser();

        try
        {
            return Ok(await secretary.RegisterResolutionAsync(meetingId, request ?? new RiskCommitteeResolutionRequest(),
                user.Value));
        }
        catch (Exception ex)
        {
            return DecisionCycleErrors.Map(this, Logger, ex,
                $"registering a resolution of committee meeting {meetingId}");
        }
    }
}
