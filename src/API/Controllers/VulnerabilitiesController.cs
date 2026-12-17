using API.Security;
using DAL.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Model;
using Model.DTO;
using Model.Exceptions;
using Model.Jobs;
using ServerServices.Interfaces;
using ServerServices.Interfaces.Importers;
using ServerServices.Services;
using Tools.String;
using ILogger = Serilog.ILogger;

using Gridify;
using ServerServices.Filtering;

namespace API.Controllers;

[PermissionAuthorize("vulnerabilities")]
[ApiController]
[Route("[controller]")]
public partial class VulnerabilitiesController: ApiBaseController
{
    IVulnerabilitiesService VulnerabilitiesService { get; }
    IFilesService FilesService { get; }
    IRisksService RisksService { get; }
    IVulnerabilityImporterFactory ImporterFactory { get; }

    // Track 3 (ASPM). Injected rather than resolved from the request's service provider: the
    // controller tests build the type directly from a container, and a service reached through
    // HttpContext.RequestServices is one they cannot substitute at all.
    private IImporterRegistry ImporterRegistry { get; }
    private IFindingIngestionService IngestionService { get; }
    private IFindingLifecycleService LifecycleService { get; }
    private ISlaService SlaService { get; }
    private IDalService DalService { get; }
    private IJobManager JobManager { get; }

    // Track 4 (4.2.3). Injected here rather than into FindingLifecycleService: the issue-tracker
    // service already depends on the lifecycle service to apply an inbound transition, so the reverse
    // dependency would be a constructor cycle. The controller is where the two meet.
    private IIssueTrackerService IssueTrackers { get; }

    public VulnerabilitiesController(ILogger logger, IHttpContextAccessor httpContextAccessor,
        IUsersService usersService,
        IRisksService risksService,
        IFilesService filesService,
        IVulnerabilityImporterFactory importerFactory,
        IVulnerabilitiesService vulnerabilitiesService,
        IImporterRegistry importerRegistry,
        IFindingIngestionService ingestionService,
        IFindingLifecycleService lifecycleService,
        ISlaService slaService,
        IDalService dalService,
        IJobManager jobManager,
        IIssueTrackerService issueTrackers)
        : base(logger, httpContextAccessor, usersService)
    {
        VulnerabilitiesService = vulnerabilitiesService;
        RisksService = risksService;
        FilesService = filesService;
        ImporterFactory = importerFactory;
        ImporterRegistry = importerRegistry;
        IngestionService = ingestionService;
        LifecycleService = lifecycleService;
        SlaService = slaService;
        DalService = dalService;
        JobManager = jobManager;
        IssueTrackers = issueTrackers;
    }
    
    [HttpGet]
    [Route("")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<Vulnerability>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<List<Vulnerability>> GetAll()
    {

        var user = GetUser();

        try
        {
            var vulnerabilities = VulnerabilitiesService.GetAll();
            Logger.Information("User:{User} listed all vulnerabilities", user.Value);
            return Ok(vulnerabilities);
        }
        
        catch (Exception ex)
        {
            Logger.Warning("Unknown error while listing vulnerabilities: {Message}", ex.Message);
            return this.StatusCode(StatusCodes.Status500InternalServerError);
        }
    }
    
    [HttpGet]
    [Route("LastScanDate")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<Vulnerability>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<DateTime>> GetLastScanDateAsync()
    {

        var user = GetUser();

        try
        {
            var lastScan = await VulnerabilitiesService.GetLastScanDateAsync();
            Logger.Information("User:{User} got last scan date", user.Value);
            return Ok(lastScan);
        }
        
        catch (Exception ex)
        {
            Logger.Warning("Unknown error getting last scan date: {Message}", ex.Message);
            return this.StatusCode(StatusCodes.Status500InternalServerError);
        }
    }
    
    [HttpGet]
    [Route("Filtered")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<Vulnerability>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<List<Vulnerability>> GetFiltered([FromQuery] ListQuery listQuery, [FromQuery] string culture = "en-US", [FromQuery] bool includeFixRequests = false)
    {

        SetLocalization(culture);
        var user = GetUser();

        try
        {
            var vulnerabilities = VulnerabilitiesService.GetFiltred(listQuery, out var totalItems, includeFixRequests);
            Response.Headers.Append("X-Total-Count", totalItems.ToString());

            Logger.Information("User:{User} listed vulnerabilities with filters", user.Value);
            return Ok(vulnerabilities);
        }
        catch (GridifyMapperException ex)
        {
            Logger.Warning("Invalid filter: {Message}", ex.Message);
            return this.StatusCode(409, ex.Message);
        }
        catch (Exception ex) when (ex is GridifyFilteringException
                                   or GridifyOrderingException
                                   or GridifyQueryException)
        {
            Logger.Warning("Filter error while listing vulnerabilities with filters: {Message}", ex.Message);
            return this.StatusCode(StatusCodes.Status400BadRequest, ex.Message);
        }
        catch (Exception ex)
        {
            Logger.Error("Unknown error while listing vulnerabilities with filters: {Message}", ex.Message);
            return this.StatusCode(StatusCodes.Status500InternalServerError);
        }
    }
    
    [HttpGet]
    [Route("Find")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<Vulnerability>))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<Vulnerability> FindVulnerability(string hash)
    {

        var user = GetUser();

        try
        {
            var vulnerabilities = VulnerabilitiesService.Find(hash);
            Logger.Information("User:{User} searched vulnerabilities", user.Value);
            return Ok(vulnerabilities);
        }
        catch (DataNotFoundException ex)
        {
            Logger.Warning("Vulnerability not found hash:{Hash} Message:{Message}", hash, ex.Message);
            return NotFound();
        }
        catch (Exception ex)
        {
            Logger.Warning("Unknown error while searching vulnerabilities: {Message}", ex.Message);
            return this.StatusCode(StatusCodes.Status500InternalServerError);
        }
    }
    
    [HttpGet]
    [Route("{id}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(Vulnerability))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<Vulnerability> GetOne(int id, [FromQuery] bool includeDetails = false)
    {

        var user = GetUser();

        try
        {
            Logger.Information("User:{User} got Vulnerability: {Id}", user.Value, id);
            var vulnerability = VulnerabilitiesService.GetById(id, includeDetails);

            return Ok(vulnerability);
        }
        catch (DataNotFoundException ex)
        {
            Logger.Warning("Vulnerability not found Id:{Id} Message:{Message}", id, ex.Message);
            return NotFound();
        }
        
        catch (Exception ex)
        {
            Logger.Warning("Unknown error while getting Vulnerability:{Id} message:{Message}", id, ex.Message);
            return this.StatusCode(StatusCodes.Status500InternalServerError);
        }
    }
    
    [PermissionAuthorize("vulnerabilities_delete")]
    [HttpDelete]
    [Route("{id}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult DeleteOne(int id)
    {
        var user = GetUser();
        try
        {
            VulnerabilitiesService.Delete(id);
            Logger.Information("User:{User} deleted a vulnerability: {Id}", user.Value, id);
            return Ok();
        }
        catch (DataNotFoundException ex)
        {
            Logger.Warning("vulnerability not found Id:{Id} message:{Message}", id, ex.Message);
            return NotFound();
        }
        
        catch (Exception ex)
        {
            Logger.Warning("Unknown error while deleting a vulnerability:{Id} message:{Message}", id, ex.Message);
            return this.StatusCode(StatusCodes.Status500InternalServerError);
        }
    }
    
    [PermissionAuthorize("vulnerabilities_create")]
    [HttpPost]
    [Route("")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(Vulnerability))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<Vulnerability> Create([FromBody] Vulnerability newVulnerability)
    {
        var user = GetUser();
        try
        {
            newVulnerability.Id = 0;
            var vulnerability = VulnerabilitiesService.Create(newVulnerability);

            Logger.Information("User:{User} created a new vulnerability: {Id}", user.Value, vulnerability.Id);
            
            return Created($"/Vulnerabilities/{vulnerability.Id}",vulnerability);
        }
        
        catch (InvalidParameterException ex)
        {
            // An undeclared source type (GitHub #79) is the caller's error, not the server's.
            Logger.Warning("User:{User} sent an invalid vulnerability {Parameter}: {Message}",
                user.Value, ex.ParameterName, ex.Message);
            return BadRequest(new { error = "invalid_parameter", ex.ParameterName, ex.Message });
        }
        
        catch (Exception ex)
        {
            if(ex.InnerException != null)
                Logger.Error("Unknown error while creating a new vulnerability message:{Message} ieMessage:{IEMessage}", 
                    ex.Message, ex.InnerException.Message);
            else Logger.Error("Unknown error while creating a new vulnerability message:{Message} ", ex.Message );
            return this.StatusCode(StatusCodes.Status500InternalServerError);
        }
    }
    
    
    [PermissionAuthorize("vulnerabilities_create")]
    [HttpPost]
    [Route("import/nessus/{fileId}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(Vulnerability))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<JobCreationResult>> ImportNessusVulnerabilities(string fileId)
    {
        var user = GetUser();
        try
        {
            if (!StringCleaner.IsSafeFilename(fileId)) return BadRequest("Invalid fileId");

            // The client streams the report as chunks; the chunk endpoint no longer reassembles them.
            var importFile = FilesService.CombineStagedUpload(fileId);
            if (importFile == null || !System.IO.File.Exists(importFile)) return NotFound("File not found");
            
            // Kept as a compatibility alias for the desktop client's existing call. It now runs
            // through the same Track 3 pipeline as every other importer rather than the old
            // write-as-you-parse path, so there is exactly one import code path to reason about.
            var started = await StartImportJobAsync("nessus", importFile, fileId + ".dat", fileId, user,
                ignoreNegligible: true, idempotencyKey: null);

            Logger.Information("User:{User} started nessus vulnerability import process. JobId {Id}",
                user.Value, started.JobId);

            // The richer result derives from JobCreationResult, so a client that only knows the old
            // shape still deserializes it — and one that knows the new shape gets the import id it
            // needs to poll for counts.
            return Ok(started);
        }
        
        catch (Exception ex)
        {
            Logger.Error("Unknown error while importing nessus vulnerabilities message:{Message} ", ex.Message );
            return this.StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    [PermissionAuthorize("vulnerabilities_create")]
    [HttpPut]
    [Route("{id}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(Vulnerability))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<Vulnerability> Update(int id, [FromBody] Vulnerability vulnerability)
    {

        if(vulnerability == null) throw new ArgumentNullException(nameof(vulnerability));
        if (vulnerability.Id != id) throw new ArgumentException("Id mismatch");

        vulnerability.FixTeam = null;
        vulnerability.Host = null;
        
        var user = GetUser();

        try
        {
            
            VulnerabilitiesService.Update(vulnerability);

            Logger.Information("User:{User} updated a new vulnerability: {Id}", user.Value, vulnerability.Id);
            
            return Ok();
        }
        
        catch (InvalidParameterException ex)
        {
            Logger.Warning("User:{User} sent an invalid vulnerability {Parameter}: {Message}",
                user.Value, ex.ParameterName, ex.Message);
            return BadRequest(new { error = "invalid_parameter", ex.ParameterName, ex.Message });
        }
        
        catch (Exception ex)
        {
            if (ex.InnerException != null)
                Logger.Warning("Unknown error while updating a vulnerability message:{Message} inner:{InnerMessage}", 
                    ex.Message,
                    ex.InnerException.Message);
            else Logger.Warning("Unknown error while updating a vulnerability message:{Message} ", ex.Message);
            return this.StatusCode(StatusCodes.Status500InternalServerError);
        }
    }
    
    [HttpGet]
    [Route("{id}/RisksScores")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(Vulnerability))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<RiskScoring>> GetRisksScoringAsync(int id)
    {
        var user = await GetUserAsync();
        try
        {
           
            var vulnerability = await VulnerabilitiesService.GetByIdAsync(id, true);
            
            var ids = vulnerability.Risks.ToList().Select(r => r.Id).ToList();
            var scores = await RisksService.GetRisksScoringAsync(ids);

            Logger.Information("User:{User} got Vulnerability risks scorings id: {Id}", user.Value, id);
            return Ok(scores);
        }
        catch (DataNotFoundException ex)
        {
            Logger.Warning("Vulnerability not found Id:{Id} Message:{Message}", id, ex.Message);
            return NotFound();
        }
        catch (Exception ex)
        {
            Logger.Warning("Unknown error while getting Vulnerability risks scorings id:{Id} message:{Message}", id, ex.Message);
            return this.StatusCode(StatusCodes.Status500InternalServerError);
        }
    }
    
    // The register's own workflow column (Model.IntStatus), which is not the Track 3 finding
    // lifecycle served by {id}/status - see UpdateWorkflowStatus below for why the route differs.
    [HttpGet]
    [Route("{id}/WorkflowStatus")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(Vulnerability))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<RiskScoring> GetWorkflowStatus(int id)
    {
        var user = GetUser();
        try
        {
           var vulnerability = VulnerabilitiesService.GetById(id, true);

           var status = vulnerability.Status;

            Logger.Information("User:{User} got Vulnerability status id: {Id}", user.Value, id);
            return Ok(status);
        }
        catch (DataNotFoundException ex)
        {
            Logger.Warning("Vulnerability not found Id:{Id} Message:{Message}", id, ex.Message);
            return NotFound();
        }
        catch (Exception ex)
        {
            Logger.Warning("Unknown error while getting Vulnerability status id:{Id} message:{Message}", id, ex.Message);
            return this.StatusCode(StatusCodes.Status500InternalServerError);
        }
    }
    
    [HttpGet]
    [Route("{id}/Actions")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(Vulnerability))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<ICollection<NrAction>> GetActions(int id)
    {
        var user = GetUser();
        try
        {
            var vulnerability = VulnerabilitiesService.GetById(id, true);

            Logger.Information("User:{User} got Vulnerability actions id: {Id}", user.Value, id);
            return Ok(vulnerability.Actions);
        }
        catch (DataNotFoundException ex)
        {
            Logger.Warning("Vulnerability not found Id:{Id} Message:{Message}", id, ex.Message);
            return NotFound();
        }
        catch (Exception ex)
        {
            Logger.Warning("Unknown error while getting Vulnerability actions id:{Id} message:{Message}", id, ex.Message);
            return this.StatusCode(StatusCodes.Status500InternalServerError);
        }
    }
    
    [HttpPost]
    [Route("{id}/Actions")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(Vulnerability))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<NrAction> AddAction(int id, [FromBody] NrAction action)
    {
        var user = GetUser();
        try
        {
            var resultingAction = VulnerabilitiesService.AddAction(id, user.Value, action);

            Logger.Information("User:{User} added Vulnerability action id: {Id}", user.Value, id);
            return Created("/Vulnerabilities/{id}/Actions", resultingAction);
        }
        catch (DataNotFoundException ex)
        {
            Logger.Warning("Vulnerability not found Id:{Id} Message:{Message}", id, ex.Message);
            return NotFound();
        }
        catch (Exception ex)
        {
            Logger.Warning("Unknown error while adding Vulnerability action id:{Id} message:{Message}", id, ex.Message);
            return this.StatusCode(StatusCodes.Status500InternalServerError);
        }
    }
    
    /// <summary>
    /// Sets the register's workflow status - the <c>vulnerabilities.status</c> column, whose values
    /// are <c>Model.IntStatus</c> (Prioritized, AwaitingFix, Rejected, Fixed ...), which is what the
    /// desktop register's status buttons drive.
    ///
    /// The route is <c>{id}/WorkflowStatus</c> rather than <c>{id}/Status</c> because Track 3 added
    /// <see cref="UpdateLifecycleStatus"/> on <c>PUT {id}/status</c>. Route templates are matched
    /// case-insensitively, so the two were indistinguishable to endpoint routing: every call to
    /// either died with an AmbiguousMatchException before reaching a controller, which reached the
    /// client as a bare 500. They stay two endpoints because they write two different columns with
    /// two different value sets - see DAL.Enums.FindingStatus for why those are deliberately apart.
    /// </summary>
    [HttpPut]
    [Route("{id}/WorkflowStatus")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(Vulnerability))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<RiskScoring> UpdateWorkflowStatus(int id, [FromBody] ushort status)
    {
        var user = GetUser();
        try
        {
            VulnerabilitiesService.UpdateStatus(id, status);

            Logger.Information("User:{User} updated Vulnerability status id: {Id}", user.Value, id);
            return Ok();
        }
        catch (DataNotFoundException ex)
        {
            Logger.Warning("Vulnerability not found Id:{Id} Message:{Message}", id, ex.Message);
            return NotFound();
        }
        catch (Exception ex)
        {
            Logger.Warning("Unknown error while updating Vulnerability status id:{Id} message:{Message}", id, ex.Message);
            return this.StatusCode(StatusCodes.Status500InternalServerError);
        }
    }
    
    [HttpPut]
    [Route("{id}/Comments")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(Vulnerability))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public  ActionResult<RiskScoring> UpdateComments(int id, [FromBody] CommentDto comments)
    {
        var user = GetUser();
        try
        {
            VulnerabilitiesService.UpdateCommentsAsync(id, comments.Text);

            Logger.Information("User:{User} updated Vulnerability comments id: {Id}", user.Value, id);
            return Ok();
        }
        catch (DataNotFoundException ex)
        {
            Logger.Warning("Vulnerability not found Id:{Id} Message:{Message}", id, ex.Message);
            return NotFound();
        }
        catch (Exception ex)
        {
            Logger.Warning("Unknown error while updating Vulnerability comments id:{Id} message:{Message}", id, ex.Message);
            return this.StatusCode(StatusCodes.Status500InternalServerError);
        }
    }
    
    [PermissionAuthorize("vulnerabilities_create")]
    [HttpPost]
    [Route("{id}/RisksAssociate")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult> AssociateRisks(int id, [FromBody] List<int> riskIds)
    {
        var user = await GetUserAsync();
        try
        {
            await VulnerabilitiesService.AssociateRisksAsync(id, riskIds);
            Logger.Information("User:{User} associated risks to vulnerability id: {Id}", user.Value, id);
            return Ok();
        }
        catch (DataNotFoundException ex)
        {
            Logger.Warning("Vulnerability not found Id:{Id} Message:{Message}", id, ex.Message);
            return NotFound();
        }
        catch (Exception ex)
        {
            if (ex.InnerException != null)
                Logger.Warning(
                    "Unknown error while associating risks to vulnerability id:{Id} message:{Message} ieMessage:{IEMessage}",
                    id, ex.Message, ex.InnerException.Message);
            else
                Logger.Warning("Unknown error while associating risks to vulnerability id:{Id} message:{Message}", id,
                    ex.Message);
            
            return this.StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    /// <summary>
    /// T578 (S76 D4): links one risk to the vulnerability, leaving its other links as they are — 201 when the link was
    /// made, 200 when it already existed (nothing written). A risk the caller cannot see, missing or outside the scope,
    /// is one 400 naming <c>riskId</c>; a vulnerability the caller cannot see is 404. Linking by id answers "does risk N
    /// exist in my scope", which <c>GET /Risks/{id}</c> answers only under <c>RequireRiskmanagement</c> (S72 D9), so that
    /// policy is required too, on top of the class's <c>vulnerabilities</c> and the risk association's
    /// <c>vulnerabilities_create</c>.
    /// </summary>
    [PermissionAuthorize("vulnerabilities_create")]
    [Authorize(Policy = "RequireRiskmanagement")]
    [HttpPost]
    [Route("{id}/Risks/{riskId}")]
    [ProducesResponseType(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> LinkRisk(int id, int riskId)
    {
        var user = await GetUserAsync();
        try
        {
            var created = await VulnerabilitiesService.LinkRiskAsync(id, riskId);
            Logger.Information("User:{User} linked risk {RiskId} to vulnerability {Id} (new link: {Created})",
                user.Value, riskId, id, created);
            return created ? StatusCode(StatusCodes.Status201Created) : Ok();
        }
        catch (Exception ex)
        {
            return RiskLinkRefusal(ex, id, riskId, "linking");
        }
    }

    /// <summary>
    /// T578 (S76 D4): removes one risk's link from the vulnerability; the risk and the vulnerability stay. 200 when
    /// removed; 404 when the vulnerability is not visible or the visible risk is not linked to it; 400 naming
    /// <c>riskId</c> for a risk the caller cannot see. The policies of <see cref="LinkRisk"/>.
    /// </summary>
    [PermissionAuthorize("vulnerabilities_create")]
    [Authorize(Policy = "RequireRiskmanagement")]
    [HttpDelete]
    [Route("{id}/Risks/{riskId}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> UnlinkRisk(int id, int riskId)
    {
        var user = await GetUserAsync();
        try
        {
            await VulnerabilitiesService.UnlinkRiskAsync(id, riskId);
            Logger.Information("User:{User} unlinked risk {RiskId} from vulnerability {Id}", user.Value, riskId, id);
            return Ok();
        }
        catch (Exception ex)
        {
            return RiskLinkRefusal(ex, id, riskId, "unlinking");
        }
    }

    /// <summary>The status of a refused risk-link write (S76 D4); the log carries ids only, never a title or subject.</summary>
    private ActionResult RiskLinkRefusal(Exception ex, int id, int riskId, string action)
    {
        switch (ex)
        {
            case InvalidParameterException invalid:
                Logger.Warning("Refused {Action} risk {RiskId} and vulnerability {Id}: invalid {Parameter}", action, riskId,
                    id, invalid.ParameterName);
                return BadRequest(new { error = "invalid_parameter", invalid.ParameterName, invalid.Message });
            case DataNotFoundException:
                Logger.Warning("Refused {Action} risk {RiskId} and vulnerability {Id}: not found", action, riskId, id);
                return NotFound();
            default:
                Logger.Error("Error {Action} risk {RiskId} and vulnerability {Id}: {Error}", action, riskId, id,
                    ex.GetType().Name);
                return StatusCode(StatusCodes.Status500InternalServerError);
        }
    }
}