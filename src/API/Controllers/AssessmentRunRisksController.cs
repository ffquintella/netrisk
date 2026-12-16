using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Model.Assessments;
using Model.Exceptions;
using ServerServices.Interfaces;
using ILogger = Serilog.ILogger;

namespace API.Controllers;

/// <summary>
/// Risk links of an assessment run and of each run answer (M86, T545, S72 D7). Every action sits under the class-level
/// <c>RequireAssessmentAccess</c>; a write over a risk also needs the risk register's read policy and creating one the
/// risk submission policy (S72 D9), so no action here reaches a risk its caller could not reach on <c>/Risks</c>.
/// </summary>
[ApiController]
[Authorize(Policy = "RequireAssessmentAccess")]
[Route("Assessments/runs/{runId:int}")]
public class AssessmentRunRisksController(
    ILogger logger,
    IHttpContextAccessor httpContextAccessor,
    IUsersService usersService,
    IAssessmentRiskLinksService links)
    : ApiBaseController(logger, httpContextAccessor, usersService)
{
    /// <summary>Every link of the run — its own and each answer's — within the caller's risk scope.</summary>
    [HttpGet]
    [Route("risk-links")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(AssessmentRunRiskLinks))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AssessmentRunRiskLinks>> GetRunRiskLinks(int runId)
    {
        GetUser();
        try
        {
            return Ok(await links.GetRunRiskLinksAsync(runId));
        }
        catch (Exception ex)
        {
            return Fail(ex, $"listing the risk links of assessment run {runId}");
        }
    }

    /// <summary>The run's own links.</summary>
    [HttpGet]
    [Route("risks")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(AssessmentRiskLinkList))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AssessmentRiskLinkList>> GetRunRisks(int runId)
    {
        GetUser();
        try
        {
            return Ok(await links.GetRunRisksAsync(runId));
        }
        catch (Exception ex)
        {
            return Fail(ex, $"listing the risks of assessment run {runId}");
        }
    }

    /// <summary>Links an existing risk to the run. Allowed on a submitted run (S72 D3).</summary>
    [HttpPost]
    [Route("risks/{riskId:int}")]
    [Authorize(Policy = "RequireRiskmanagement")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(AssessmentLinkedRisk))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AssessmentLinkedRisk>> LinkRunRisk(int runId, int riskId)
    {
        var user = GetUser();
        try
        {
            return Ok(await links.LinkRunRiskAsync(runId, riskId, user));
        }
        catch (Exception ex)
        {
            return Fail(ex, $"linking a risk to assessment run {runId}");
        }
    }

    /// <summary>Removes the run's link to a risk.</summary>
    [HttpDelete]
    [Route("risks/{riskId:int}")]
    [Authorize(Policy = "RequireRiskmanagement")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult> UnlinkRunRisk(int runId, int riskId)
    {
        var user = GetUser();
        try
        {
            await links.UnlinkRunRiskAsync(runId, riskId);
            Logger.Information("User:{User} unlinked risk {RiskId} from assessment run {RunId}", user.Value, riskId, runId);
            return Ok();
        }
        catch (Exception ex)
        {
            return Fail(ex, $"unlinking a risk from assessment run {runId}");
        }
    }

    /// <summary>The links of one answer of the run.</summary>
    [HttpGet]
    [Route("answers/{answerId:int}/risks")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(AssessmentRiskLinkList))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AssessmentRiskLinkList>> GetAnswerRisks(int runId, int answerId)
    {
        GetUser();
        try
        {
            return Ok(await links.GetAnswerRisksAsync(runId, answerId));
        }
        catch (Exception ex)
        {
            return Fail(ex, $"listing the risks of an answer of assessment run {runId}");
        }
    }

    /// <summary>Links an existing risk to one answer of the run (not to the run, S72 D5).</summary>
    [HttpPost]
    [Route("answers/{answerId:int}/risks/{riskId:int}")]
    [Authorize(Policy = "RequireRiskmanagement")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(AssessmentLinkedRisk))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AssessmentLinkedRisk>> LinkAnswerRisk(int runId, int answerId, int riskId)
    {
        var user = GetUser();
        try
        {
            return Ok(await links.LinkAnswerRiskAsync(runId, answerId, riskId, user));
        }
        catch (Exception ex)
        {
            return Fail(ex, $"linking a risk to an answer of assessment run {runId}");
        }
    }

    /// <summary>Removes one answer's link to a risk.</summary>
    [HttpDelete]
    [Route("answers/{answerId:int}/risks/{riskId:int}")]
    [Authorize(Policy = "RequireRiskmanagement")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult> UnlinkAnswerRisk(int runId, int answerId, int riskId)
    {
        var user = GetUser();
        try
        {
            await links.UnlinkAnswerRiskAsync(runId, answerId, riskId);
            Logger.Information("User:{User} unlinked risk {RiskId} from answer {AnswerId} of assessment run {RunId}",
                user.Value, riskId, answerId, runId);
            return Ok();
        }
        catch (Exception ex)
        {
            return Fail(ex, $"unlinking a risk from an answer of assessment run {runId}");
        }
    }

    /// <summary>Creates a risk from one answer through the risk creation service and links it to the answer (S72 D4).</summary>
    [HttpPost]
    [Route("answers/{answerId:int}/risks/create")]
    [Authorize(Policy = "RequireSubmitRisk")]
    [ProducesResponseType(StatusCodes.Status201Created, Type = typeof(AssessmentLinkedRisk))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)] // risk_outside_scope, or risk_created_not_linked with riskId (D11)
    public async Task<ActionResult<AssessmentLinkedRisk>> CreateRiskFromAnswer(int runId, int answerId,
        [FromBody] AssessmentRiskFromAnswerRequest? request)
    {
        var user = GetUser();
        if (request is null)
            return BadRequest(new { error = "invalid_parameter", ParameterName = "request",
                Message = "The risk description is missing." });

        try
        {
            var created = await links.CreateRiskFromAnswerAsync(runId, answerId, request, user);
            return Created($"Risks/{created.RiskId}", created);
        }
        catch (Exception ex)
        {
            return Fail(ex, $"creating a risk from an answer of assessment run {runId}");
        }
    }

    /// <summary>
    /// The domain exceptions onto status codes, as the other run endpoints map them; anything else is logged and answered
    /// 500 with no detail. A missing run or answer is 404 whatever the reason — out of scope included. A risk created and
    /// then not linked is 409 with its id (S72 D11), checked before the other rules: the service already logged it.
    /// </summary>
    private ActionResult Fail(Exception exception, string operation)
    {
        switch (exception)
        {
            case AssessmentRiskCreatedNotLinkedException ex:
                return Conflict(new { error = ex.RuleName, ex.Message, riskId = ex.RiskId });
            case InvalidParameterException ex:
                return BadRequest(new { error = "invalid_parameter", ex.ParameterName, ex.Message });
            case DataNotFoundException:
                return NotFound();
            case RuleBrokenException ex:
                return Conflict(new { error = ex.RuleName, ex.Message });
            default:
                Logger.Error(exception, "Unknown error {Operation}", operation);
                return StatusCode(StatusCodes.Status500InternalServerError);
        }
    }
}
