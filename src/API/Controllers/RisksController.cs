using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using API.Security;
using API.Tools;
using DAL.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Model.DTO;
using Model.Exceptions;
using Model.Risks;
using ServerServices.Interfaces;
using ILogger = Serilog.ILogger;

using Gridify;
using ServerServices.Filtering;

namespace API.Controllers;

[ApiController]
[Authorize(Policy = "RequireValidUser")]
[Route("[controller]")]
public class RisksController : ApiBaseController
{

    private IRisksService _risksService;
    private IMitigationsService _mitigations;
    private readonly IFilesService _filesService;
    private readonly IMgmtReviewsService _mgmtReviewsService;

    public RisksController(
        ILogger logger,
        IHttpContextAccessor httpContextAccessor,
        IUsersService usersService,
        IMitigationsService mitigationsService,
        IFilesService filesService,
        IMgmtReviewsService mgmtReviewsService,
        IRisksService risksService) : base(logger, httpContextAccessor, usersService)
    {
        _risksService = risksService;
        _mitigations = mitigationsService;
        _filesService = filesService;
        _mgmtReviewsService = mgmtReviewsService;
    }
    
    
    [HttpGet]
    [Authorize(Policy = "RequireRiskmanagement")]
    [Route("")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<Risk>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<List<Risk>>> GetAllAsync([FromQuery] string? status = null, [FromQuery] bool includeClosed = false, [FromQuery] bool includeCatalogs = true)
    {
        var user = GetUser();

        Logger.Information("User:{UserValue} listed all risks", user.Value);

        try
        {
            
            List<Risk> risks;
            if(!includeClosed)
                risks = await _risksService.GetAllAsync(status, notStatus:"Closed", includeCatalogs);
            else 
                risks = await _risksService.GetAllAsync(status, notStatus:null, includeCatalogs);

            return Ok(risks);
        }
        catch (UserNotAuthorizedException ex)
        {
            Logger.Warning("The user {UserName} is not authorized to see risks message: {ExMessage}", user.Name, ex.Message);
            return Unauthorized();
        }
        
        
    }


    [HttpGet]
    [Authorize(Policy = "RequireRiskmanagement")]
    [Route("ToReview")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<Risk>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<List<Risk>> GetToReview( [FromQuery] int daysSinceLastReview, [FromQuery] string? status = null, [FromQuery] bool includeNew = false )
    {
        try
        {
            var risks = _risksService.GetToReview(daysSinceLastReview, status, includeNew);
            return Ok(risks);
        }
        catch (Exception ex)
        {
            Logger.Error("Internal error getting risks: {Message}", ex.Message);
            return StatusCode(500);
        }

        
    }

    /// <summary>
    /// Gets a risk by id
    /// </summary>
    /// <param name="id">Risk Id</param>
    /// <returns></returns>
    [HttpGet]
    [Route("{id}")]
    [Authorize(Policy = "RequireRiskmanagement")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<Risk>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<Risk> GetRisk(int id)
    {

        var user = GetUser();

        Logger.Information("User:{UserValue} got risk with id={Id}", user.Value, id);

        Risk risk;
        
        try
        {
            if (user.Admin)
            {
                risk = _risksService.GetRisk(id);
            }else risk = _risksService.GetUserRisk(user, id);
        }
        catch (UserNotAuthorizedException ex)
        {
            Logger.Warning("The user {UserName} is not authorized to see risks message: {ExMessage}", user.Name, ex.Message);
            return this.Unauthorized();
        }
        catch (DataNotFoundException ex)
        {
            Logger.Warning("The risk: {Id} was not found in the database: {ExMessage}", id, ex.Message);
            return this.NotFound();
        }
        catch (Exception ex)
        {
            Logger.Error("Internal error getting risk: {Message}", ex.Message);
            return StatusCode(500);
        }

        return Ok(risk);
    }
    
    /// <summary>
    /// Gets a mitigation by risk ID
    /// </summary>
    /// <param name="id">Risk Id</param>
    /// <returns></returns>
    [HttpGet]
    [Authorize(Policy = "RequireRiskmanagement")]
    [Route("{id}/Mitigation")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<Mitigation>))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<Mitigation> GetMitigation(int id)
    {

        var user = GetUser();

        Logger.Information("User:{UserValue} got mitigation for risk with id={Id}", user.Value, id);

        Mitigation mitigation;
        
        try
        {
            mitigation = _mitigations.GetByRiskId(id);
        }
        catch (DataNotFoundException ex)
        {
            Logger.Warning("The risk: {Id} has no mitigations: {ExMessage}", id, ex.Message);
            return this.NotFound();
        }
        catch (Exception ex)
        {
            Logger.Error("Internal error getting mitigation: {Message}", ex.Message);
            return StatusCode(500);
        }

        return Ok(mitigation);
    }
    
    /// <summary>
    /// Gets a risk score 
    /// </summary>
    /// <param name="id">Risk Id</param>
    /// <returns></returns>
    [HttpGet]
    [Authorize(Policy = "RequireRiskmanagement")]
    [Route("{id}/Scoring")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<Risk>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<RiskScoring> GetRiskScoring(int id)
    {

        var user = GetUser();

        Logger.Information("User:{UserValue} got risk scoring with id={Id}", user.Value, id);

        RiskScoring scoring;
        
        try
        {
            scoring = _risksService.GetRiskScoring(id);
        }
        catch (DataNotFoundException ex)
        {
            Logger.Warning("The riskscoring: {Id} was not found in the database: {ExMessage}", id, ex.Message);
            return this.NotFound();
        }
        catch (Exception ex)
        {
            Logger.Error("Internal error getting riskscoring: {Message}", ex.Message);
            return StatusCode(500);
        }

        return Ok(scoring);
    }
    
    /// <summary>
    /// Gets a risk entity 
    /// </summary>
    /// <param name="id">Risk Id</param>
    /// <returns></returns>
    [HttpGet]
    [Authorize(Policy = "RequireRiskmanagement")]
    [Route("{id}/Entity")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<Risk>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<Int32> GetRiskEntity(int id)
    {

        var user = GetUser();

        Logger.Information("User:{UserValue} got the entity for risk with id={Id}", user.Value, id);

        Entity entity;
        
        try
        {
            entity = _risksService.GetRiskEntityByRiskId(id);
        }
        catch (DataNotFoundException ex)
        {
            Logger.Warning("The entity for risk: {Id} was not found in the database: {ExMessage}", id, ex.Message);
            return this.NotFound();
        }
        catch (Exception ex)
        {
            Logger.Error("Internal error getting risk entity: {Message}", ex.Message);
            return StatusCode(500);
        }

        return Ok(entity.Id);
    }
    
    /// <summary>
    /// Updates a risk Entity association
    /// </summary>
    /// <param name="id">Risk Id</param>
    /// <param name="entityId">Entity Id</param>
    /// <returns></returns>
    [HttpPut]
    [Authorize(Policy = "RequireRiskmanagement")]
    [Route("{id}/Entity")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<Risk>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<string> AssociateRiskEntity(int id, [FromBody] int entityId)
    {

        var user = GetUser();

        Logger.Information("User:{UserValue} updatet de risk with id={Id}, with entity={EntityId}", 
            user.Value, id, entityId);

        try
        {
            _risksService.CleanRiskEntityAssociations(id);
            _risksService.AssociateRiskWithEntity(id, entityId);
        }
        catch (DataNotFoundException ex)
        {
            Logger.Warning("The entity for risk: {Id} was not found in the database: {ExMessage}", id, ex.Message);
            return this.NotFound("Risk or entity not found");
        }
        catch (Exception ex)
        {
            Logger.Error("Internal error getting risk entity: {Message}", ex.Message);
            return StatusCode(500);
        }

        return Ok("Entity associated");
    }
    
    /// <summary>
    /// Deletes a risk Entity association
    /// </summary>
    /// <param name="id">Risk Id</param>
    /// <param name="entityId">Entity Id</param>
    /// <returns></returns>
    [HttpDelete]
    [Authorize(Policy = "RequireRiskmanagement")]
    [Route("{id}/Entity")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<Risk>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<string> DeleteRiskEntity(int id, [FromBody] int entityId)
    {

        var user = GetUser();

        Logger.Information("User:{UserValue} unassociated de risk with id={Id}, with entity={EntityId}", 
            user.Value, id, entityId);

        try
        {
            _risksService.DeleteEntityAssociation(id, entityId);
        }
        catch (DataNotFoundException ex)
        {
            Logger.Warning("The entity for risk: {Id} was not found in the database: {ExMessage}", id, ex.Message);
            return this.NotFound("Risk or entity not found");
        }
        catch (Exception ex)
        {
            Logger.Error("Internal error getting risk entity: {Message}", ex.Message);
            return StatusCode(500);
        }

        return Ok("Entity unassociated");
    }
    
    /// <summary>
    /// Gets files associated to a risk
    /// </summary>
    /// <param name="id">Risk Id</param>
    /// <returns></returns>
    [HttpGet]
    [Authorize(Policy = "RequireRiskmanagement")]
    [Route("{id}/Files")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<Risk>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<List<FileListing>> GetRiskFiles(int id)
    {

        var user = GetUser();

        Logger.Information("User:{UserValue} got risk files with id={Id}", user.Value, id);

        try
        {
            var files = _filesService.GetRiskFiles(id);
            return Ok(files.OrderBy(f => f.Name));
        }

        catch (Exception ex)
        {
            Logger.Error("Internal error getting risk files: {Message}", ex.Message);
            return StatusCode(500);
        }

        
    }
    
    
    /// <summary>
    /// Gets reviews associated to a risk
    /// </summary>
    /// <param name="id">Risk Id</param>
    /// <returns></returns>
    [HttpGet]
    [Route("{id}/MgmtReviews")]
    [Authorize(Policy = "RequireMgmtReviewAccess")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<Risk>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<List<MgmtReview>> GetRiskMgmtReviews(int id)
    {

        var user = GetUser();

        Logger.Information("User:{UserValue} got risk reviews with id={Id}", user.Value, id);

        try
        {
            var reviews = _mgmtReviewsService.GetRiskReviews(id);
            return Ok(reviews);
        }

        catch (Exception ex)
        {
            Logger.Error("Internal error getting risk reviews: {Message}", ex.Message);
            return StatusCode(500);
        }

        
    }
    
    [HttpGet]
    [Authorize(Policy = "RequireRiskmanagement")]
    [Route("{id}/Vulnerabilities")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<Vulnerability>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<List<Vulnerability>>> GetVulnerabilities(int id)
    {

        var user = GetUser();

        Logger.Information("User:{UserValue} got risk Vulnerabilities with id={Id}", user.Value, id);

        try
        {
            var vulnerabilities = await _risksService.GetVulnerabilitiesAsync(id, true);
            return Ok(vulnerabilities);
        }
        catch (DataNotFoundException ex)
        {
            Logger.Error("The risk could not be found: {Message}", ex.Message);
            return NotFound();
        }
        catch (Exception ex)
        {
            Logger.Error("Internal error getting risk reviews: {Message}", ex.Message);
            return StatusCode(500);
        }


    }

    /// <summary>
    /// The assessment runs citing the risk, through the run or its answers (M86, T547, S72 D7): those the caller may see,
    /// newest first, and how many others do. A risk outside the caller's scope is 404, as on <c>GET /Risks/{id}</c>.
    /// The answer is assessment data, so the assessments policy is required too — both policies must pass (S72 D14) — and
    /// a run's entity outside the caller's scope comes back redacted.
    /// </summary>
    [HttpGet]
    [Authorize(Policy = "RequireRiskmanagement")]
    [Authorize(Policy = "RequireAssessmentAccess")]
    [Route("{riskId:int}/assessment-runs")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(Model.Assessments.AssessmentRunCitationList))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<Model.Assessments.AssessmentRunCitationList>> GetAssessmentRunsCitingRisk(int riskId,
        [FromServices] IAssessmentRiskLinksService assessmentRiskLinks)
    {
        var user = GetUser();
        Logger.Information("User:{UserValue} listed the assessment runs citing risk {RiskId}", user.Value, riskId);

        try
        {
            return Ok(await assessmentRiskLinks.GetRunsCitingRiskAsync(riskId));
        }
        catch (DataNotFoundException)
        {
            return NotFound();
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Internal error listing the assessment runs citing risk {RiskId}", riskId);
            return StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    [HttpGet]
    [Authorize(Policy = "RequireRiskmanagement")]
    [Route("{id}/IncidentResponsePlan")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(IncidentResponsePlan))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<IncidentResponsePlan>> GetIncidentResponsePlan(int id)
    {

        var user = await GetUserAsync();

        Logger.Information("User:{UserValue} got incident response plan for risk with id={Id}", user.Value, id);

        try
        {
            var irp = await _risksService.GetIncidentResponsePlanAsync(id);
            return Ok(irp);
        }
        catch (DataNotFoundException ex)
        {
            Logger.Error("The incident response plan could not be found: {Message}", ex.Message);
            return NotFound();
        }
        catch (Exception ex)
        {
            Logger.Error("Internal error getting incident response plan: {Message}", ex.Message);
            return StatusCode(500);
        }

        
    }

    
    // M72 D6: linking a plan also needs the plan permission (the one IncidentResponsePlansController carries), not only
    // the risk audience. The two attributes are combined with AND (RisksControllerTest.TestLinkingAPlanRequiresThePlanPermission).
    [HttpPatch]
    [Authorize(Policy = "RequireRiskmanagement")]
    [PermissionAuthorize("incident-response-plans")]
    [Route("{riskId}/IncidentResponsePlan/{planId}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(IncidentResponsePlan))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult> AssocianteRiskToIncidentResponsePlan(int riskId, int planId)
    {
            
            var user = await GetUserAsync();
    
            Logger.Information("User:{UserValue} associated risk with id={RiskId} to incident response plan with id={PlanId}", user.Value, riskId, planId);
    
            try
            {
                await _risksService.AssocianteRiskToIncidentResponsePlanAsync(riskId, planId);
                return Ok();
            }
            catch (DataNotFoundException ex)
            {
                Logger.Error("The risk or incident response plan could not be found: {Message}", ex.Message);
                return NotFound();
            }
            catch (Exception ex)
            {
                Logger.Error("Internal error associating risk to incident response plan: {Message}", ex.Message);
                return StatusCode(500);
            }
    }

    /// <summary>
    /// Removes the link between a risk and its incident response plan (M72 D6). The plan is kept. Like linking, it
    /// needs both the risk audience and the plan permission — the two attributes are combined with AND by the
    /// framework (<c>RisksControllerTest.TestUnlinkingAPlanRequiresThePlanPermission</c>).
    /// </summary>
    [HttpDelete]
    [Authorize(Policy = "RequireRiskmanagement")]
    [PermissionAuthorize("incident-response-plans")]
    [Route("{riskId}/IncidentResponsePlan")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> UnlinkIncidentResponsePlan(int riskId)
    {
        var user = await GetUserAsync();

        Logger.Information("User:{UserValue} unlinked the incident response plan of risk with id={RiskId}",
            user.Value, riskId);

        try
        {
            await _risksService.UnlinkRiskFromIncidentResponsePlanAsync(riskId);
            return Ok();
        }
        catch (DataNotFoundException ex)
        {
            Logger.Warning("The risk could not be found: {Message}", ex.Message);
            return NotFound();
        }
        catch (Exception ex)
        {
            Logger.Error("Internal error unlinking the incident response plan of a risk: {Message}", ex.Message);
            return StatusCode(500);
        }
    }


    [HttpGet]
    [Authorize(Policy = "RequireRiskmanagement")]
    [Route("{id}/Vulnerabilities/Open")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<Vulnerability>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<List<Vulnerability>>> GetOpenVulnerabilities(int id)
    {

        var user = await GetUserAsync();

        Logger.Information("User:{UserValue} got risk Vulnerabilities with id={Id}", user.Value, id);

        try
        {
            var vulnerabilities = await _risksService.GetVulnerabilitiesAsync(id, false);
            return Ok(vulnerabilities);
        }
        catch (DataNotFoundException ex)
        {
            Logger.Error("The risk could not be found: {Message}", ex.Message);
            return NotFound();
        }
        catch (Exception ex)
        {
            Logger.Error("Internal error getting risk Vulnerabilities: {Message}", ex.Message);
            return StatusCode(500);
        }

        
    }
    
    [HttpGet]
    [Authorize(Policy = "RequireRiskmanagement")]
    [Route("{id}/Vulnerabilities/Filtered")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<Vulnerability>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<List<Vulnerability>>> GetFilteredVulnerabilities(int id, [FromQuery] ListQuery filter)
    {

        var user = await GetUserAsync();

        Logger.Information("User:{UserValue} got filtered risk Vulnerabilities with id={Id}", user.Value, id);

        try
        {
            var vulnerabilities = await _risksService.GetFilteredVulnerabilitiesAsync(id, filter);
            Response.Headers.Append("X-Total-Count", vulnerabilities.Item1.ToString());
            return Ok(vulnerabilities.Item2);
        }
        catch (DataNotFoundException ex)
        {
            Logger.Error("The risk could not be found: {Message}", ex.Message);
            return NotFound();
        }
        catch (Exception ex)
        {
            Logger.Error("Internal error getting risk vulnerabilities filtered: {Message}", ex.Message);
            return StatusCode(500);
        }

        
    }
    
    [HttpGet]
    [Route("{id}/LastMgmtReview")]
    [Authorize(Policy = "RequireMgmtReviewAccess")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<Risk>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<MgmtReview> GetRiskLastMgmtReview(int id)
    {

        var user = GetUser();

        Logger.Information("User:{UserValue} got last risk review with id={Id}", user.Value, id);

        try
        {
            var review = _mgmtReviewsService.GetRiskLastReview(id);
            if (review == null) return NotFound();
            return Ok(review);
        }
        catch (DataNotFoundException ex)
        {
            Logger.Error("Risk not found: {Message}", ex.Message);
            return NotFound();
        }
        catch (Exception ex)
        {
            Logger.Error("Internal error getting last risk review: {Message}", ex.Message);
            return StatusCode(500);
        }

        
    }
    
    /// <summary>
    /// The review level (cadence) of a risk — what the desktop proposes as the next-review date. Since T278 it is the
    /// cadence the overdue list applies (<c>GetRiskReviewLevelAsync</c>: the <c>next_review_date_uses</c> basis and the
    /// inclusive band function): the list now honours an earlier next-review date, so a proposal from the legacy
    /// inherent-only resolution would have overridden a residual basis.
    /// </summary>
    /// <param name="id">Risk Id</param>
    [HttpGet]
    [Route("{id}/ReviewLevel")]
    [Authorize(Policy = "RequireMgmtReviewAccess")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ReviewLevel))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<ReviewLevel>> GetRiskReviewLevel(int id)
    {

        var user = GetUser();

        Logger.Information("User:{UserValue} got risk review level with id={Id}", user.Value, id);

        try
        {
            var rl = await _mgmtReviewsService.GetRiskReviewLevelAsync(id);
            return Ok(rl);
        }

        catch (Exception ex)
        {
            Logger.Error("Internal error getting risk review level: {Message}", ex.Message);
            return StatusCode(500);
        }

        
    }
    

    /// <summary>
    /// Creates a new scoring
    /// </summary>
    /// <param name="id">Risk ID</param>
    /// <param name="scoring">Scoring to be created</param>
    /// <returns></returns>
    [HttpPost]
    [Authorize(Policy = "RequireSubmitRisk")]
    [Route("{id}/Scoring")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<Risk>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<RiskScoring> CreateRiskScoring(int id, [FromBody] RiskScoring? scoring)
    {
        if(scoring == null) return StatusCode(StatusCodes.Status500InternalServerError);
        
        var user = GetUser();
        var risk = _risksService.GetUserRisk(user, id);
        
        //if(risk == null) return NotFound();

        scoring.Id = risk.Id;

        try
        {
            var finalScoring = _risksService.CreateRiskScoring(scoring);

            return Created($"{id}/Scoring", finalScoring);
        }
        catch (DataAlreadyExistsException daEx)
        {
            return StatusCode(StatusCodes.Status409Conflict, daEx.Message);
        }
        catch (Exception ex)
        {
            return StatusCode(StatusCodes.Status500InternalServerError, ex.Message);
        }


    }
    
    
    /// <summary>
    /// Get the list of possible risk close reasons
    /// </summary>
    /// <returns></returns>
    [HttpGet]
    [Authorize(Policy = "RequireValidUser")]
    [Route("CloseReasons")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<Risk>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<List<CloseReason>> ListCloseReasons()
    {
        var user = GetUser();
        Logger.Information("User:{UserValue} listed risk close reasons", user.Value);
        try
        {
            var reasons = _risksService.GetRiskCloseReasons();
            return Ok(reasons.OrderBy(cr => cr.Name));
        } catch (Exception ex)
        {
            return StatusCode(StatusCodes.Status500InternalServerError, ex.Message);
        }
    }
    
    [HttpGet]
    [Authorize(Policy = "RequireRiskmanagement")]
    [Route("{riskId}/Closure")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<Risk>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<List<CloseReason>> GetClosure(int riskId)
    {
        var user = GetUser();
        Logger.Information("User:{UserValue} got risk:{Id} closure", user.Value, riskId);
        try
        {
            var closure = _risksService.GetRiskClosureByRiskId(riskId);
            return Ok(closure);
        }
        catch (DataNotFoundException dnfe)
        {
            return NotFound($"Risk or closure not found:{dnfe.Message}");
        } 
        
        catch (Exception ex)
        {
            return StatusCode(StatusCodes.Status500InternalServerError, ex.Message);
        }
    }
    
   

    [HttpDelete]
    [Route("{riskId}/Closure")]
    [Authorize(Policy = "RequireCloseRisk")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<Risk>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult ReopenRisk(int riskId)
    {
        var user = GetUser();
        Logger.Information("User:{UserValue} reopened risk:{Id}", 
            user.Value, riskId);
        try
        {
            // Let´s check if the risk exists

            var risk = _risksService.GetRisk(riskId);
            
            // let´s check the risk status
            
            if (risk.Status != RiskHelper.GetRiskStatusName(RiskStatus.Closed)) return BadRequest("Risk is not closed");
            
            if (_risksService.ClosureExists(riskId))
            {
                _risksService.DeleteRiskClosure(riskId);
            }

            risk.Status = RiskHelper.GetRiskStatusName(RiskStatus.MitigationPlanned);

            // Deliberately the unguarded save. The 8.3.1 machine requires a mitigation before
            // Mitigation Planned, and a risk being reopened frequently has none — reopening is how
            // you get to the point of planning one. The spec names this as the one sanctioned route
            // out of Closed, and it is already gated by RequireCloseRisk plus the is-it-closed check
            // above.
            _risksService.SaveRisk(risk);

            return Ok();
        }
        catch (DataNotFoundException dnfe)
        {
            return NotFound($"Risk not found:{dnfe.Message}");
        } 
        
        catch (Exception ex)
        {
            return StatusCode(StatusCodes.Status500InternalServerError, ex.Message);
        }
    }

    [HttpPost]
    [Route("{riskId}/Closure")]
    [Authorize(Policy = "RequireCloseRisk")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<Risk>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<Closure>> CloseRisk(int riskId, [FromBody] Closure closure)
    {
        var user = GetUser();
        Logger.Information("User:{UserValue} closed risk:{Id} closure:{Reason}",
            user.Value, riskId, closure.CloseReason);

        // T496 (S66): the governance override, decided before anything is read or written. The opt-in alone is not enough:
        // the request must not come through an agent or an API token, must carry a justification, and the caller must hold
        // risk_administrator as a direct grant (read from the database; the Admin role does not imply it).
        Model.Governance.GovernanceOverride? governanceOverride = null;
        if (closure.BypassGovernance)
        {
            var refusal = GovernanceOverrideGuard.RequestRefusal(_httpContextAccessor.HttpContext, closure.BypassJustification);
            if (refusal == null && !await _risksService.HoldsRiskAdministratorAsync(user.Value))
                refusal = GovernanceOverrideGuard.NotPermitted;
            if (refusal != null)
            {
                Logger.Warning("Refused a governance override closing risk {Id} by user {User}: {Refusal}", riskId,
                    user.Value, refusal);
                return GovernanceOverrideGuard.RefusalResult(refusal);
            }

            governanceOverride = new Model.Governance.GovernanceOverride(user.Value, closure.BypassJustification!.Trim());
        }

        // Taken from the body once; never carried further, stored on the closure row or echoed in the reply.
        closure.BypassGovernance = false;
        closure.BypassJustification = null;

        try
        {
            // Let´s check if the risk exists
            var risk = _risksService.GetRisk(riskId);

            //if(risk == null) return NotFound($"Risk:{riskId} not found");

            if(closure.RiskId != riskId) return BadRequest("RiskId does not match the riskId in the closure");

            //let´s check if the risk is already closed
            if(risk.Status == RiskHelper.GetRiskStatusName(RiskStatus.Closed)) return BadRequest("Risk is already closed");

            // M72 D6 (T465/T467): the superseding risk is checked before anything is written. Only its id is taken
            // from the body; the navigation is dropped so a body cannot hand EF a risk graph to insert or attach.
            closure.SupersededByRisk = null;
            if (closure.SupersededByRiskId is { } supersededBy)
            {
                var refusal = SupersedingRiskRefusal(user, riskId, supersededBy);
                if (refusal != null)
                {
                    Logger.Warning("Refused closing risk {Id} as superseded by {SupersededBy}: {Error}",
                        riskId, supersededBy, refusal);
                    return UnprocessableEntity(new { error = refusal, message = SupersedingRiskMessages[refusal] });
                }
            }

            risk.Status = RiskHelper.GetRiskStatusName(RiskStatus.Closed);

            //let´s check if there is already a closure for this risk
            if (_risksService.ClosureExists(riskId))
            {
                _risksService.DeleteRiskClosure(riskId);
            }

            // The author and the date of a closure are the server's, never the body's (M72 D5, T465): a caller
            // with the close permission must not be able to write a closure in somebody else's name or at a
            // date of their choosing. Whatever the body carried for either is overwritten. So is the identity: the
            // database generates it, and a body id would exhaust AUTO_INCREMENT (int.MaxValue) or collide (a 500).
            closure.Id = 0;
            closure.UserId = user.Value;
            closure.ClosureDate = DateTime.UtcNow;

            var newClosure = _risksService.CreateRiskClosure(closure);
            
            risk.LastUpdate = DateTime.Now;
            
            risk.CloseId = newClosure.Id;

            // Track 8 milestone 8.3.1: closing is the transition the state machine cares about most.
            // A risk reaches Closed only with a management review that did not ask for another one,
            // or with a live acceptance — the closure row is not on its own evidence that anybody
            // looked.
            // T496: the same save, with the override when one was admitted above; nothing else about the close changes.
            if (governanceOverride == null)
                await _risksService.SaveRiskAsync(risk);
            else
                await _risksService.SaveRiskAsync(risk, governanceOverride);


            return Ok(newClosure);
        }
        catch (InvalidStateTransitionException ex)
        {
            Logger.Warning("Refused closing risk {Id}: {Message}", riskId, ex.Message);

            // The closure row was written before the transition was refused, so it is removed again:
            // leaving one behind would make the risk look closed to anything reading closures rather
            // than status.
            if (_risksService.ClosureExists(riskId)) _risksService.DeleteRiskClosure(riskId);

            return UnprocessableEntity(new { error = "invalid_transition", ex.FromState, ex.ToState, ex.Message });
        }
        catch (RuleBrokenException ex)
        {
            // Stage 9.5 (S46 §4.7): Gate A refuses closing a risk carrying a non-discretionary condition. The
            // closure row is removed again for the same reason as above.
            Logger.Warning("Refused closing risk {Id}: {Rule}", riskId, ex.RuleName);
            if (_risksService.ClosureExists(riskId)) _risksService.DeleteRiskClosure(riskId);

            return UnprocessableEntity(new { error = ex.RuleName, ex.Message });
        }
        catch (PermissionInvalidException) when (governanceOverride != null)
        {
            // T496: the service's own re-check refused the override (the grant was revoked in between).
            if (_risksService.ClosureExists(riskId)) _risksService.DeleteRiskClosure(riskId);
            return GovernanceOverrideGuard.RefusalResult(GovernanceOverrideGuard.NotPermitted);
        }
        catch (InvalidParameterException ex) when (governanceOverride != null)
        {
            if (_risksService.ClosureExists(riskId)) _risksService.DeleteRiskClosure(riskId);
            return UnprocessableEntity(new { error = "invalid_parameter", ex.Message });
        }
        catch (DataNotFoundException dnfe)
        {
            return NotFound($"Risk not found:{dnfe.Message}");
        }
        catch (Exception ex) when (governanceOverride != null)
        {
            // T496: the close and its audit record are one save; when it fails, neither is written. The closure row is
            // removed too, so nothing reads the risk as closed by an override that left no record.
            Logger.Error(ex, "Refused closing risk {Id} with a governance override: the close could not be recorded", riskId);
            if (_risksService.ClosureExists(riskId)) _risksService.DeleteRiskClosure(riskId);
            return StatusCode(StatusCodes.Status500InternalServerError,
                new { error = GovernanceOverrideGuard.NotRecorded, message = "The close was refused: its governance override could not be recorded." });
        }

        catch (Exception ex)
        {
            return StatusCode(StatusCodes.Status500InternalServerError, ex.Message);
        }
    }

    private const string SupersededBySelf = "superseded_by_self";
    private const string SupersededByUnavailable = "superseded_by_unavailable";
    private const string SupersededByClosed = "superseded_by_closed";

    /// <summary>The sentence of each refusal. Fixed text: it never names or describes the risk that was asked for.</summary>
    private static readonly IReadOnlyDictionary<string, string> SupersedingRiskMessages = new Dictionary<string, string>
    {
        [SupersededBySelf] = "A risk cannot be superseded by itself.",
        [SupersededByUnavailable] = "The superseding risk does not exist or is not visible to you.",
        [SupersededByClosed] = "The superseding risk is closed; choose an open risk."
    };

    /// <summary>
    /// Why <paramref name="supersededBy"/> cannot supersede <paramref name="riskId"/>, or null when it can. The risk is
    /// read exactly as <c>GET /Risks/{id}</c> reads it for this caller — an administrator through <c>GetRisk</c>,
    /// anyone else through <c>GetUserRisk</c> — so both run in the caller's entity scope (the context's query filter)
    /// and the second also applies the owner/submitter/manager rule. A risk that does not exist, one outside the scope
    /// and one the caller may not see get the same answer, so the refusal tells nobody which ids exist.
    /// </summary>
    private string? SupersedingRiskRefusal(User user, int riskId, int supersededBy)
    {
        if (supersededBy == riskId) return SupersededBySelf;

        Risk successor;
        try
        {
            successor = user.Admin ? _risksService.GetRisk(supersededBy) : _risksService.GetUserRisk(user, supersededBy);
        }
        catch (DataNotFoundException)
        {
            return SupersededByUnavailable;
        }
        catch (UserNotAuthorizedException)
        {
            return SupersededByUnavailable;
        }

        return successor.Status == RiskHelper.GetRiskStatusName(RiskStatus.Closed) ? SupersededByClosed : null;
    }


    // Updates a Scoring
    [HttpPut]
    [Route("{id}/Scoring")]
    [Authorize(Policy = "RequireSubmitRisk")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult SaveRiskScoring(int id, [FromBody] RiskScoring? scoring = null)
    {
        var user = GetUser();
        Logger.Information("User:{UserValue} saved a risk soring:{Id}", user.Value, id);

        if(scoring == null) return StatusCode(StatusCodes.Status500InternalServerError);
            scoring.Id = id;
        try
        {
            _risksService.SaveRiskScoring(scoring);
            return Ok();
        } catch (Exception ex)
        {
            return StatusCode(StatusCodes.Status500InternalServerError, ex.Message);
        }

    }
    
    // Deletes a Risk scoring
    [HttpDelete]
    [Route("{id}/Scoring")]
    [Authorize(Policy = "RequireDeleteRisk")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult DeleteScoring(int id)
    {

        var user = GetUser();
        Logger.Information("User:{UserValue} deleted risk soring:{Id}", user.Value, id);

        try
        {
           
            _risksService.DeleteRiskScoring(id);

            return Ok();
        }
        catch (Exception ex)
        {

            if (typeof(DataNotFoundException) == ex.GetType())
            {
                Logger.Warning("The risk scoring: {Id} was not found in the database:{ExMessage}", id, ex.Message);
                return this.NotFound();
            }
            else
            {
                Logger.Error("Internal error deleting risk scoring");
                return StatusCode(500);
            }

        }
        
        
    }

    // Create new Risk
    [HttpPost]
    [Route("")]
    [Authorize(Policy = "RequireSubmitRisk")]
    [ProducesResponseType(StatusCodes.Status201Created, Type = typeof(Risk))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<Risk>> CreateAsync([FromBody] Risk? risk = null)
    {

        if(risk == null) return StatusCode(StatusCodes.Status500InternalServerError);
        
        var user = GetUser();

        Logger.Information("User:{UserValue} submitted a risk", user.Value);

        try
        {
            risk.SubmittedBy = user.Value;
            risk.Status = "New";
            
            var crisk = await _risksService.CreateRiskAsync(risk);

            if (crisk != null) return Created("risks/" + crisk.Id, crisk);
            
            return StatusCode(StatusCodes.Status500InternalServerError);
        }
        catch (InvalidParameterException ex)
        {
            // Stage 9.2 (S42 §6): an undefined evidence confidence is the caller's error, not a 500.
            return BadRequest(new { error = "invalid_parameter", ex.ParameterName, ex.Message });
        }
        catch (UserNotAuthorizedException ex)
        {
            Logger.Warning("The user {UserName} is not authorized to create risks message: {ExMessage}", user.Name, ex.Message);
            return this.Unauthorized();
        }
        
        
    }
    
    // Updates a Risk
    [HttpPut]
    [Route("{id}")]
    [Authorize(Policy = "RequireSubmitRisk")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult> Save(int id, [FromBody] Risk? risk = null)
    {

        if(risk == null) return StatusCode(StatusCodes.Status500InternalServerError);
        
        var user = GetUser();

        Logger.Information("User:{UserValue} updated risk: {Id}", user.Value, id);

        try
        {
            risk.LastUpdate = DateTime.Now;

            // Track 8 milestone 8.3.1. This endpoint used to persist whatever status the client
            // sent, which is how a risk could reach Closed with no management review or sit in
            // Mitigation Planned with no mitigation row. SaveRiskAsync validates the transition
            // against the state machine first.
            await _risksService.SaveRiskAsync(risk);

            return Ok();
        }
        catch (InvalidStateTransitionException ex)
        {
            Logger.Warning("Refused risk {Id} transition {From} -> {To}: {Message}", id, ex.FromState,
                ex.ToState, ex.Message);
            return UnprocessableEntity(new { error = "invalid_transition", ex.FromState, ex.ToState, ex.Message });
        }
        catch (RuleBrokenException ex)
        {
            // Stage 9.5 (S46 §4.7): saving a risk as Closed while Gate A holds.
            Logger.Warning("Refused saving risk {Id}: {Rule}", id, ex.RuleName);
            return UnprocessableEntity(new { error = ex.RuleName, ex.Message });
        }
        catch (InvalidParameterException ex)
        {
            return BadRequest(new { error = "invalid_parameter", ex.ParameterName, ex.Message });
        }
        catch (DAL.Exceptions.EntityScopeViolationException)
        {
            // T576 (S76 D15): the write guard refused filing the risk under an entity outside the caller's scope. The
            // catch-all below answered it 500, hiding it from EntityScopeViolationMiddleware; it is the middleware's 403.
            Logger.Warning("Refused saving risk {Id}: its entity is outside the caller's scope", id);
            return StatusCode(StatusCodes.Status403Forbidden, new { error = "entity_scope_violation" });
        }
        catch (Exception ex)
        {
            if (typeof(UserNotAuthorizedException) == ex.GetType())
            {
                Logger.Warning("The user {UserName} is not authorized to create risks message: {ExMessage}", user.Name, ex.Message);
                return this.Unauthorized();
            }
            else
            {
                Logger.Error("Internal error saving risk error: {Message} ", ex.Message);
                return StatusCode(500);
            }

        }
        
        
    }
    
    // Deletes a Risk
    [HttpDelete]
    [Route("{id}")]
    [Authorize(Policy = "RequireDeleteRisk")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult Delete(int id)
    {

        var user = GetUser();

        Logger.Information("User:{UserValue} deleted risk: {Id}", user.Value, id);

        try
        {
           
            _risksService.DeleteRisk(id);

            return Ok();
        }
        catch (RuleBrokenException ex)
        {
            // Stage 9.5 (S46 §4.7): a risk carrying a Gate A condition is not deleted.
            Logger.Warning("Refused deleting risk {Id}: {Rule}", id, ex.RuleName);
            return UnprocessableEntity(new { error = ex.RuleName, ex.Message });
        }
        catch (Exception ex)
        {

            if (typeof(DataNotFoundException) == ex.GetType())
            {
                Logger.Warning("The risk: {Id} was not found in the database: {ExMessage}", id, ex.Message);
                return this.NotFound();
            }
            else
            {
                Logger.Error("Internal error deleting risk");
                return StatusCode(500);
            }

        }
        
        
    }
    
    // Check if risk subject exists new Risk
    [HttpGet]
    [Route("Exists")]
    [Authorize(Policy = "RequireSubmitRisk")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<bool> Create([FromQuery] string? subject = null)
    {

        try
        {
            if (subject != null)
            {
                var exists = _risksService.SubjectExists(subject);
                if (exists) return StatusCode(StatusCodes.Status200OK);
                return StatusCode(StatusCodes.Status404NotFound);
            }
            

            return StatusCode(StatusCodes.Status500InternalServerError);
            
        }
        catch (UserNotAuthorizedException ex)
        {
            var user = GetUser();
            Logger.Warning("The user {UserValue} is not authorized to check risks subjects message: {ExMessage}", user.Value, ex.Message);
            return this.Unauthorized();
        }
        
        
    }
    

    [HttpGet]
    [Authorize(Policy = "RequireMgmtReviewAccess")]
    [Route("ManagementReviews")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<Risk>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<List<MgmtReview>> GetAllManagementReviews([FromQuery] string? status = null)
    {
        
        var user = GetUser();

        Logger.Information("User:{UserValue} listed all management reviews", user.Value);
        
        var reviews = new List<MgmtReview>();
        return reviews;
    }

    [HttpGet]
    [Authorize(Policy = "RequireValidUser")]
    [Route("MyRisks")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<Risk>))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<List<Risk>> GetMyRisks([FromQuery] string? status = null)
    {
        var user = GetUser();

        Logger.Information("User:{UserValue} listed own risks", user.Value);
        //var risks = new List<Risk>();

        try
        {
            var risks = _risksService.GetUserRisks(user, status);

            if(risks.Count > 0) return Ok(risks);
            return NotFound(risks);
        }
        catch (UserNotAuthorizedException ex)
        {
            Logger.Warning("The user {UserName} is not authorized to see risks message: {ExMessage}", user.Name, ex.Message);
            return this.Unauthorized();
        }
        
    }

    [HttpGet]
    [Authorize(Policy = "RequireRiskmanagement")]
    [Route("Categories/{id}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<Risk>))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<Category> GetRiskCategory(int id)
    {
        
        try
        {
            var cat  = _risksService.GetRiskCategory(id);
            return Ok(cat);
            
        }
        catch (DataNotFoundException ex)
        {
            Logger.Warning("The category {Id} was not found: {ExMessage}", id, ex.Message);
            return NotFound();

        }
        
    }
    
    [HttpGet]
    [Authorize(Policy = "RequireValidUser")]
    [Route("Categories")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<Risk>))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<List<Category>> GetRiskCategories()
    {
        
        try
        {
            var cats  = _risksService.GetRiskCategories();
            return Ok(cats.OrderBy(c => c.Name));
            
        }
        catch (DataNotFoundException ex)
        {
            Logger.Warning("Error Listing categories {ExMessage}", ex.Message);
            return StatusCode(StatusCodes.Status500InternalServerError);

        }
        
    }
    
    [HttpGet]
    //Using the controller policy
    [Route("Probabilities")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<Likelihood>))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<List<Likelihood>> GetRiskProbabilities()
    {
        
        try
        {
            var probs = _risksService.GetRiskProbabilities();
            return Ok(probs);
            
        }
        catch (DataNotFoundException ex)
        {
            Logger.Warning("Error Listing probabilities {ExMessage}", ex.Message);
            return StatusCode(StatusCodes.Status500InternalServerError);

        }
        
    }
    
    [HttpGet]
    [Authorize(Policy = "RequireValidUser")]
    [Route("Impacts")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<Impact>))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<List<Impact>>> GetRiskImpacts()
    {
        
        try
        {
            var impacts = await _risksService.GetRiskImpactsAsync();
            return Ok(impacts);
            
        }
        catch (DataNotFoundException ex)
        {
            Logger.Warning("Error Listing impacts {ExMessage}", ex.Message);
            return StatusCode(StatusCodes.Status500InternalServerError);

        }
        
    }
    
    [HttpGet]
    [Authorize(Policy = "RequireRiskmanagement")]
    [Route("ScoreValue-{probability}-{impact}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<Impact>))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<double> GetRiskScoreValue(int probability, int impact)
    {
        
        try
        {
            var score = _risksService.GetRiskScore(probability, impact);
            return Ok(score);
            
        }
        catch (DataNotFoundException ex)
        {
            Logger.Warning("Error getting score {ExMessage}", ex.Message);
            return StatusCode(StatusCodes.Status500InternalServerError);

        }
        
    }

    
    [HttpGet]
    [Authorize(Policy = "RequireRiskmanagement")]
    [Route("Catalogs/{id}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<Risk>))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<RiskCatalog> GetRiskCatalog(int id)
    {
        
        try
        {
            var cat  = _risksService.GetRiskCatalog(id);
            return Ok(cat);
            
        }
        catch (DataNotFoundException ex)
        {
            Logger.Warning("The catalog {Id} was not found: {ExMessage}", id, ex.Message);
            return NotFound();

        }
        
    }
    
    [HttpGet]
    [Authorize(Policy = "RequireValidUser")]
    [Route("Catalogs")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<Risk>))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<List<RiskCatalog>> GetRisksCatalog([FromQuery] string list = "")
    {
        var all = list == "";

        const string regex = @"^\d+(,\d+)*$";
        var match = Regex.Match(list, regex, RegexOptions.IgnoreCase);

        if (all == false && !match.Success)
        {
            Logger.Warning($"Invalid catalog list format");
            return StatusCode(409);
        }
        
        try
        {
            if (all)
            {
                var cats  = _risksService.GetRiskCatalogs();
                return Ok(cats);
            }
            
            var sids = list.Split(',').ToList();

            var ids = new List<int>();

            foreach (var sid in sids)
            {
                ids.Add(Int32.Parse(sid));
            }
            
            var cat  = _risksService.GetRiskCatalogs(ids);
            return Ok(cat.OrderBy(c => c.Name));
            
        }
        catch (DataNotFoundException ex)
        {
            Logger.Warning("The catalogs {List} was not found: {ExMessage}", list, ex.Message);
            return NotFound();

        }
        
    }
    
    [HttpGet]
    [Authorize(Policy = "RequireRiskmanagement")]
    [Route("Sources/{id}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<Risk>))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<Source> GetRiskSource(int id)
    {
        
        try
        {
            var src  = _risksService.GetRiskSource(id);
            return Ok(src);
            
        }
        catch (DataNotFoundException ex)
        {
            Logger.Warning("The category {Id} was not found: {ExMessage}", id, ex.Message);
            return NotFound();

        }
        
    }
    
    [HttpGet]
    [Authorize(Policy = "RequireValidUser")]
    [Route("Sources")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<Risk>))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<Source> GetRiskSources()
    {
        
        try
        {
            var srcs  = _risksService.GetRiskSources();
            return Ok(srcs);
            
        }
        catch (DataNotFoundException ex)
        {
            Logger.Warning("Error listing the sources: {ExMessage}", ex.Message);
            return NotFound();

        }
        
    }

    [HttpGet]
    [Authorize(Policy = "RequireRiskmanagement")]
    [Route("NeedingMgmtReviews")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<Risk>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<List<Risk>> GetRisksNeedingMgmtReviews([FromQuery] string? status = null)
    {
        var user = GetUser();

        //var risks = new List<Risk>();
        try
        {
            var risks = _risksService.GetRisksNeedingReview(status);

            return Ok(risks);
        }
        catch (UserNotAuthorizedException ex)
        {
            Logger.Warning("The user {UserName} is not authorized to see risks message: {ExMessage}", user.Name, ex.Message);
            return this.Unauthorized();
        }

    }
    
}