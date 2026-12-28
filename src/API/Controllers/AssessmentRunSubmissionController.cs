using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Model.Assessments;
using Model.Exceptions;
using ServerServices.Interfaces;
using ServerServices.Security;
using ILogger = Serilog.ILogger;

namespace API.Controllers;

/// <summary>
/// The submission of an assessment run (M88, T567; S74 Defect #3). Under the policy of the other run endpoints; a run that
/// raises a finding also needs what <c>POST /Vulnerabilities</c> needs (<see cref="AssessmentSubmissionAccess"/>), so
/// nobody creates here a finding they could not create there.
/// </summary>
[ApiController]
[Authorize(Policy = "RequireAssessmentAccess")]
[Route("Assessments/runs/{runId:int}")]
public class AssessmentRunSubmissionController(
    ILogger logger,
    IHttpContextAccessor httpContextAccessor,
    IUsersService usersService,
    IAssessmentRunSubmissionService submissions)
    : ApiBaseController(logger, httpContextAccessor, usersService)
{
    /// <summary>
    /// Submits an open run: its score, the finding of each shown choice answer with a positive risk score and its status, in
    /// one transaction. A submitted run is refused (409 <c>run_submitted</c>), so a repeated request creates nothing.
    /// </summary>
    [HttpPost]
    [Route("submit")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(AssessmentRunSubmission))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)] // the run raises a finding the caller may not create
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)] // AssessmentRunSubmissionRules
    public async Task<ActionResult<AssessmentRunSubmission>> Submit(int runId,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] AssessmentRunSubmissionRequest? request = null)
    {
        var user = GetUser();
        if (request?.ExpectedOptionIds is { Count: > AssessmentRunSubmissionRequest.MaxExpectedOptions })
            return BadRequest(new { error = "invalid_parameter", ParameterName = "expectedOptionIds",
                Message = $"At most {AssessmentRunSubmissionRequest.MaxExpectedOptions} options may be named." });

        try
        {
            return Ok(await submissions.SubmitAsync(runId, user,
                AssessmentSubmissionAccess.MayCreateFindings(_httpContextAccessor.HttpContext?.User), request?.ExpectedOptionIds));
        }
        catch (DataNotFoundException)
        {
            return NotFound();
        }
        catch (RuleBrokenException ex)
        {
            Logger.Information("User:{User} was refused the submission of assessment run {RunId}: {Rule}", user.Value, runId, ex.RuleName);
            return Conflict(new { error = ex.RuleName, ex.Message });
        }
        catch (PermissionInvalidException ex)
        {
            Logger.Warning("User:{User} was refused the submission of assessment run {RunId}: it raises findings and needs {Permission}",
                user.Value, runId, ex.Permission);
            return StatusCode(StatusCodes.Status403Forbidden, new { error = "permission_required", ex.Permission });
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Unknown error submitting assessment run {RunId}", runId);
            return StatusCode(StatusCodes.Status500InternalServerError);
        }
    }
}
