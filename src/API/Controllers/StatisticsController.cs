using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq.Expressions;
using System.Text;
using DAL;
using DAL.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Model.DTO.Statistics;
using Model.Statistics;
using System.Linq;
using API.Security;
using ServerServices;
using ServerServices.Interfaces;
using ServerServices.Services;
using ILogger = Serilog.ILogger;

namespace API.Controllers;

/// <summary>
/// The dashboard and report statistics. T458 (S61 §10.1, decision P-3): every action requires the permission of the
/// module whose data it returns, on top of the class's valid-user policy — a valid session alone used to read the
/// totals of every module. <c>StatisticsControllerAuthorizationTest</c> pins the permissions of each action and observes
/// the 403 through the authorization middleware; the figures honour entity scope through the model-level query filters
/// (<c>StatisticsEntityScopeTest</c>, and <c>StatisticsControllerAuthorizationTest</c> for <see cref="GetSecurityControls"/>).
/// </summary>
[Authorize(Policy = "RequireValidUser")]
[ApiController]
[Route("[controller]")]
public class StatisticsController : ApiBaseController
{
    /// <summary>The Risks module: every risk total, series, scatter and ranking.</summary>
    public const string RisksPermission = "riskmanagement";

    /// <summary>The Vulnerabilities module: every finding total and series.</summary>
    public const string VulnerabilitiesPermission = "vulnerabilities";

    /// <summary>
    /// The Governance module, which owns the control frameworks and their controls: every write permission on them
    /// (<c>add_new_frameworks</c>, <c>modify_controls</c>, …) is described as operating in the "Governance" menu, and no
    /// other module permission names controls. <see cref="GetSecurityControls"/> also returns each control's summed risk
    /// score, so it requires <see cref="RisksPermission"/> as well (S61 §10.1: data of several modules, the most restrictive).
    /// </summary>
    public const string ControlsPermission = "governance";

    private readonly IDalService _dalService;
    private readonly IStatisticsService _statisticsService;

    public StatisticsController(ILogger logger, IDalService dalService,
        IHttpContextAccessor httpContextAccessor, IStatisticsService statisticsService,
        IUsersService usersService) : base(logger, httpContextAccessor, usersService)
    {
        _dalService = dalService;
        _statisticsService = statisticsService;
    }
    

    /// <summary>
    /// The names of the statistics of three modules — risks, controls and vulnerabilities — and no figure. S61 §10.1 asks
    /// for the most restrictive permission of the modules a route aggregates, so it requires all three. No client calls it.
    /// </summary>
    [HttpGet]
    [Route("")]
    [PermissionAuthorize(RisksPermission)]
    [PermissionAuthorize(VulnerabilitiesPermission)]
    [PermissionAuthorize(ControlsPermission)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<string>))]
    public ActionResult<List<string>> ListAvailable()
    {
        Logger.Debug("Listing available statistics");
        return new List<string> { "RisksOverTime", "SecurityControls", "RisksVsCosts", "Vulnerabilities" };
    }

    [HttpGet]
    [Route("Vulnerabilities")]
    [PermissionAuthorize(VulnerabilitiesPermission)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<string>))]
    public ActionResult<List<string>> ListAvailableVulnerabilities()
    {
        Logger.Debug("Listing available vulnerabilities statistics");
        return new List<string> { "Distribution", "VerifiedPercentage", "Numbers", "Sources" };
    }

    [HttpGet] 
    [Route("Vulnerabilities/Distribution")]
    [PermissionAuthorize(VulnerabilitiesPermission)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<string>))]
    public ActionResult<List<ValueName>> VulnerabilitiesDistribution()
    {
        try
        {
            return Ok(_statisticsService.GetVulnerabilitiesDistribution());
        }catch(Exception e)
        {
            Logger.Error(e, "Error while getting vulnerabilities distribution");
            return StatusCode(500, e.Message);
        }
    }
    
    [HttpGet] 
    [Route("Vulnerabilities/VerifiedPercentage")]
    [PermissionAuthorize(VulnerabilitiesPermission)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<string>))]
    public ActionResult<float> VulnerabilitiesVerifiedPercentage()
    {
        try
        {
            return Ok(_statisticsService.GetVulnerabilitiesVerifiedPercentage());
        }catch(Exception e)
        {
            Logger.Error(e, "Error while getting vulnerabilities verified percentage");
            return StatusCode(500, e.Message);
        }
    }
    
    [HttpGet] 
    [Route("Vulnerabilities/Numbers")]
    [PermissionAuthorize(VulnerabilitiesPermission)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<string>))]
    public ActionResult<VulnerabilityNumbers> VulnerabilitiesNumbers()
    {
        try
        {
            return Ok(_statisticsService.GetVulnerabilityNumbers());
        }catch(Exception e)
        {
            Logger.Error(e, "Error while getting vulnerabilities numbers");
            return StatusCode(500, e.Message);
        }
    }
    
    
    [HttpGet] 
    [Route("Vulnerabilities/NumbersByStatus")]
    [PermissionAuthorize(VulnerabilitiesPermission)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<string>))]
    public ActionResult<VulnerabilityNumbersByStatus> VulnerabilitiesNumbersByStatus()
    {
        try
        {
            return Ok(_statisticsService.GetVulnerabilitiesNumbersByStatus());
        }catch(Exception e)
        {
            Logger.Error(e, "Error while getting vulnerabilities numbers by status");
            return StatusCode(500, e.Message);
        }
    }
    
    [HttpGet] 
    [Route("Vulnerabilities/NumbersByTime")]
    [PermissionAuthorize(VulnerabilitiesPermission)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<string>))]
    public async Task<ActionResult<VulnerabilityNumbersByTime>> VulnerabilitiesNumbersByTime([FromQuery] int daysSpan = 30)
    {
        try
        {
            return Ok(await _statisticsService.GetVulnerabilitiesNumbersByTimeAsync(daysSpan));
        }catch(Exception e)
        {
            Logger.Error(e, "Error while getting vulnerabilities numbers by time");
            return StatusCode(500, e.Message);
        }
    }

    [HttpGet] 
    [Route("Vulnerabilities/Sources")]
    [PermissionAuthorize(VulnerabilitiesPermission)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<string>))]
    public ActionResult<List<ValueName>> VulnerabilitiesSources()
    {
        try
        {
            return Ok(_statisticsService.GetVulnerabilitySources());
        }catch(Exception e)
        {
            Logger.Error(e, "Error while getting vulnerabilities sources");
            return StatusCode(500, e.Message);
        }
    }
    

    [HttpGet] 
    [Route("RisksVsCosts")]
    [PermissionAuthorize(RisksPermission)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<string>))]
    public ActionResult<List<LabeledPoints>> RisksVsCosts([FromQuery] double maxRisk = 10, [FromQuery] double minRisk = 0)
    {
        try
        {
            return Ok(_statisticsService.GetRisksVsCosts(minRisk, maxRisk));
        }catch(Exception e)
        {
            Logger.Error(e, "Error while getting risks vs costs");
            return StatusCode(500, e.Message);
        }
    }

    [HttpGet] 
    [Route("RisksImpactVsProbability")]
    [PermissionAuthorize(RisksPermission)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<string>))]
    /// <param name="useResidual">
    /// Track 8 milestone 8.2.2 — plot the post-treatment score instead of the pre-treatment one. It
    /// selects which score the range filter and the label use; the point's position stays the matrix
    /// cell the risk was actually rated in.
    /// </param>
    public ActionResult<List<LabeledPoints>> RisksImpactVsProbability([FromQuery] double maxRisk = 10,
        [FromQuery] double minRisk = 0, [FromQuery] bool useResidual = false)
    {
        try
        {
            return Ok(_statisticsService.GetRisksImpactVsProbability(minRisk, maxRisk, useResidual));
        }catch(Exception e)
        {
            Logger.Error(e, "Error while getting risks vs costs");
            return StatusCode(500, e.Message);
        }
    }
    
    [HttpGet] 
    [Route("EntitiesRiskValues")]
    [PermissionAuthorize(RisksPermission)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<string>))]
    public ActionResult<List<ValueNameType>> EntitiesRiskValues([FromQuery] int? parentId = null, [FromQuery] int topCount = 10)
    {
        try
        {
            return Ok(_statisticsService.GetEntitiesRiskValues(parentId, topCount));
        }catch(Exception e)
        {
            Logger.Error(e, "Error while getting Entities Risk Values");
            return StatusCode(500, e.Message);
        }
    }
    
    [HttpGet]
    [Route("RisksOverTime")]
    [PermissionAuthorize(RisksPermission)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<string>))]
    public ActionResult<List<RisksOnDay>> GetRisksOverTime([FromQuery]int daysSpan = 30)
    {

        try
        {
            return Ok(_statisticsService.GetRisksOverTime(daysSpan));
            
        }catch(Exception e)
        {
            Logger.Error(e, "Error while getting risks overtime");
            return StatusCode(500, e.Message);
        }

    }
    
    [HttpGet]
    [Route("VulnerabilitiesSeverityByImport")]
    [PermissionAuthorize(VulnerabilitiesPermission)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<string>))]
    public async Task<ActionResult<List<RisksOnDay>>> GetVulnerabilitiesServerityByImport([FromQuery]int itemCount = 90)
    {

        try
        {
            return Ok(await _statisticsService.GetVulnerabilitiesServerityByImportAsync(itemCount));
            
        }catch(Exception e)
        {
            Logger.Error(e, "Error while getting vulnerabilities severity by import");
            return StatusCode(500, e.Message);
        }

    }
    
    [HttpGet] 
    [Route("Risks/Numbers")]
    [PermissionAuthorize(RisksPermission)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<string>))]
    public async Task<ActionResult<RisksNumbers>> RisksNumbers()
    {
        try
        {
            return Ok(await _statisticsService.GetRisksNumbersAsync());
        }catch(Exception e)
        {
            Logger.Error(e, "Error while getting risks numbers");
            return StatusCode(500, e.Message);
        }
    }
    
    [HttpGet] 
    [Route("Risks/Top")]
    [PermissionAuthorize(RisksPermission)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<string>))]
    public async Task<ActionResult<List<TopRisk>>> RisksTop([FromQuery] int count = 10)
    {
        try
        {
            return Ok(await _statisticsService.GetRisksTopAsync(count));
        }catch(Exception e)
        {
            Logger.Error(e, "Error while getting risks numbers");
            return StatusCode(500, e.Message);
        }
    }
    
    [HttpGet] 
    [Route("Risks/TopGroups")]
    [PermissionAuthorize(RisksPermission)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<string>))]
    public async Task<ActionResult<List<RiskGroup>>> RisksTopGroups()
    {
        try
        {
            return Ok(await _statisticsService.GetRisksTopGroupsAsync());
        }catch(Exception e)
        {
            Logger.Error(e, "Error while getting risks numbers");
            return StatusCode(500, e.Message);
        }
    }

    [HttpGet]
    [Route("Risks/TopEntities")]
    [PermissionAuthorize(RisksPermission)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<string>))]
    public async Task<ActionResult<List<RiskEntity>>> RisksTopEntities([FromQuery] int count = 10, [FromQuery] string? entityType = null)
    {
        try
        {
            return Ok(await _statisticsService.GetRisksTopEntities(count, entityType));
        }catch(Exception e)
        {
            Logger.Error(e, "Error while getting risks numbers");
            return StatusCode(500, e.Message);
        }
    }
    
    [HttpGet]
    [Route("SecurityControls")]
    [PermissionAuthorize(ControlsPermission)]
    [PermissionAuthorize(RisksPermission)]
    public ActionResult<SecurityControlsStatistics?> GetSecurityControls()
    {
      
        
        var srDbContext = _dalService.GetContext();
       
        var risks = srDbContext.Risks.Join(srDbContext.RiskScorings, 
            risk => risk.Id,
            riskScoring => riskScoring.Id,
            (risk, riskScoring) => new
            {
                Id = risk.Id,
                SubmissionDate = risk.SubmissionDate,
                CalculatedRisk = riskScoring.CalculatedRisk,
                Status = risk.Status,
                ControlNumber = risk.ControlNumber
            }).Where(risk => risk.Status != "Closed").ToList();
        
        //risk.RiskCatalogMappings.Split(',').Select(int.Parse)
        
        var dbControls = srDbContext.Frameworks.Join(srDbContext.FrameworkControlMappings, 
                framework => framework.Value,
                frameworkControlMappings => frameworkControlMappings.Framework,
                (framework, frameworkControlMappings) => new
                {
                    Framework = framework.Name,
                    FrameworkId = framework.Value,
                    ControlId = frameworkControlMappings.ControlId,
                    ReferemceName = frameworkControlMappings.ReferenceName,
                }).Join(srDbContext.FrameworkControls,
                    frameworkControlMappings => frameworkControlMappings.ControlId,
                    frameworkControls => frameworkControls.Id,
                    (framework,  frameworkControls) => new
                    {
                        Framework = framework.Framework,
                        FrameworkId = framework.FrameworkId,
                        ControlId = framework.ControlId,
                        ReferemceName = framework.ReferemceName,
                        ControlName = frameworkControls.ShortName,
                        ClassId = frameworkControls.ControlClass,
                        MaturityId = frameworkControls.ControlMaturity,
                        DesireedMaturityId = frameworkControls.DesiredMaturity,
                        PiorityId = frameworkControls.ControlPriority,
                        Status = frameworkControls.Status,
                        Deleted = frameworkControls.Deleted,
                        ControlNumber = frameworkControls.ControlNumber,
                    }
                ).Where(sc => sc.Status == 1 && !sc.Deleted).ToList();


        var dbControlRisks = dbControls.Where(fc => fc.ControlNumber != null 
                                                    && fc.ControlNumber != "")
            .GroupBy(cr => cr.ControlId)
            .Select(fc => new SecurityControlStatistic
        {
            TotalRisk = risks.Where(r => r.ControlNumber == fc.FirstOrDefault()!.ControlNumber).Select(risk => risk.CalculatedRisk).Sum(),
            Framework = fc.FirstOrDefault()!.Framework,
            FrameworkId = fc.FirstOrDefault()!.FrameworkId,
            ControlId = fc.FirstOrDefault()!.ControlId,
            ReferemceName = fc.FirstOrDefault()!.ReferemceName,
            ControlName = fc.FirstOrDefault()!.ControlName!,
            ClassId = fc.FirstOrDefault()!.ClassId,
            MaturityId = fc.FirstOrDefault()!.MaturityId,
            DesireedMaturityId = fc.FirstOrDefault()!.DesireedMaturityId,
            PiorityId = fc.FirstOrDefault()!.PiorityId,
            Status = fc.FirstOrDefault()!.Status,
            Deleted = fc.FirstOrDefault()!.Deleted,
            ControlNumber = fc.FirstOrDefault()!.ControlNumber!,
        }).OrderBy(sc => sc.TotalRisk).ToList();
        
        var frameworkStats = dbControls
            .GroupBy(dc => dc.FrameworkId)
            .Select(st => new FrameworkStatistic()
        {
            Framework = st.First().Framework,
            Count = st.Count(),
            TotalMaturity = st.Sum(m => m.MaturityId),
            TotalDesiredMaturity = st.Sum(m => m.DesireedMaturityId),
        }).ToList();
        
        var result = new SecurityControlsStatistics
        {
            SecurityControls = dbControlRisks,
            FameworkStats = frameworkStats 
        };
        
        return result;

    }
    
}