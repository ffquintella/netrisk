using Mapster;
using DAL;
using DAL.Context;
using DAL.Entities;
using DAL.Enums;
using Gridify;
using Microsoft.EntityFrameworkCore;
using Model.Exceptions;
using Model.Findings;
using Serilog;
using ServerServices.Filtering;
using ServerServices.Interfaces;
using Tools.Helpers;

namespace ServerServices.Services;

public class VulnerabilitiesService(
    ILogger logger,
    IDalService dalService,
    IEntityFilterMapperProvider filterMappers)
    : ServiceBase(logger, dalService), IVulnerabilitiesService
{

    private IEntityFilterMapperProvider FilterMappers { get; } = filterMappers;

    public List<Vulnerability> GetAll()
    {
        using var dbContext = DalService.GetContext();
        
        List<Vulnerability> vulnerabilities = dbContext.Vulnerabilities
            .Include(vul => vul.Risks).ToList();
        
        return vulnerabilities;
    }

    public List<Vulnerability> GetFiltred(ListQuery query, out int totalCount, bool includeFixRequests = false)
    {
        // The facets endpoint and saved views take at most this much, so the list does too (NRM §5.3.5: a maximum
        // size on every input). Gridify's own 400 exception, which the list endpoint already answers.
        if (query.Filters is { Length: > FindingFilterViewRules.MaxFilterLength })
            throw new GridifyQueryException(
                $"The filter is longer than {FindingFilterViewRules.MaxFilterLength} characters.");

        using var dbContext = DalService.GetContext();

        var vul = dbContext.Vulnerabilities;

        IQueryable<Vulnerability> result;

        if(includeFixRequests) result = vul.Include(v => v.Risks).Include(v => v.FixRequests).AsNoTracking();
        else result = vul.Include(v => v.Risks).AsNoTracking();

        var (rows, total) = result.ApplyListQuery(query, FilterMappers.For<Vulnerability>());
        totalCount = total;
        return rows;
    }

    public Vulnerability GetById(int vulnerabilityId, bool includeDetails = false)
    {
        return AsyncHelper.RunSync(() => GetByIdAsync(vulnerabilityId, includeDetails));
    }

    public async Task<Vulnerability> GetByIdAsync(int vulnerabilityId, bool includeDetails = false)
    {
        await using var dbContext = DalService.GetContext();

        Vulnerability? vulnerability;
        
        if(!includeDetails) vulnerability = await dbContext.Vulnerabilities.FindAsync(vulnerabilityId);
        else
        {
            vulnerability = await dbContext.Vulnerabilities
                .AsNoTrackingWithIdentityResolution()
                .Include(vul => vul.FixTeam)
                .Include(vul => vul.Host)
                .Include(vul => vul.Actions.OrderByDescending(a => a.DateTime))
                .Include(vul => vul.Risks).ThenInclude(risk => risk.CategoryNavigation)
                .Include(vul => vul.Risks).ThenInclude(r => r.SourceNavigation)
                .FirstOrDefaultAsync(vul => vulnerabilityId == vul.Id);
        }
        
        if( vulnerability == null) throw new DataNotFoundException("vulnerabilities",vulnerabilityId.ToString(), 
            new Exception("Vulnerability not found"));
        
        return vulnerability;
    }

    public void Delete(int vulnerabilityId)
    {
        using var dbContext = DalService.GetContext();

        var vulnerability = dbContext.Vulnerabilities.Find(vulnerabilityId);
        
        if( vulnerability == null) throw new DataNotFoundException("vulnerabilities",vulnerabilityId.ToString(),
            new Exception("Vulnerability not found"));
        
        dbContext.Vulnerabilities.Remove(vulnerability);
        dbContext.SaveChanges();
    }

    public Vulnerability Create(Vulnerability vulnerability)
    {
        EnsureValidSourceType(vulnerability);
        ClearExploitationSignals(vulnerability);
        vulnerability.Id = 0;
        using var dbContext = DalService.GetContext();

        if (vulnerability.AssessmentRunId is { } runId)
        {
            var runEntityId = dbContext.AssessmentRuns.Where(r => r.Id == runId).Select(r => (int?)r.EntityId).FirstOrDefault();
            if (runEntityId is null) throw AssessmentRunNotVisible(runId);
            // A finding a run raised belongs to the run's entity, whatever the caller sent: without it the entity-scope
            // filter hides the finding from every reader who has no global scope.
            vulnerability.EntityId = runEntityId;
        }

        var newVulnerability = dbContext.Vulnerabilities.Add(vulnerability);
        dbContext.SaveChanges();

        return newVulnerability.Entity;
    }

    public async Task<Vulnerability> CreateAsync(Vulnerability vulnerability)
    {
        EnsureValidSourceType(vulnerability);
        ClearExploitationSignals(vulnerability);
        vulnerability.Id = 0;
        await using var dbContext = DalService.GetContext();

        if (vulnerability.AssessmentRunId is { } runId)
        {
            var runEntityId = await dbContext.AssessmentRuns.Where(r => r.Id == runId).Select(r => (int?)r.EntityId)
                .FirstOrDefaultAsync();
            if (runEntityId is null) throw AssessmentRunNotVisible(runId);
            vulnerability.EntityId = runEntityId;
        }

        var newVulnerability = dbContext.Vulnerabilities.Add(vulnerability);
        await dbContext.SaveChangesAsync();
        
        return newVulnerability.Entity;
    }

    public void Update(Vulnerability vulnerability)
    {
        if(vulnerability == null) throw new ArgumentNullException(nameof(vulnerability));
        if(vulnerability.Id == 0) throw new ArgumentException("Vulnerability id cannot be 0");
        EnsureValidSourceType(vulnerability);
        
        using var dbContext = DalService.GetContext();
        
        var dbVulnerability = dbContext.Vulnerabilities.FirstOrDefault(vul => vul.Id == vulnerability.Id);
        
        if(dbVulnerability == null) throw new DataNotFoundException("vulnerabilities",vulnerability.Id.ToString(),
            new Exception("Vulnerability not found"));
        
        // The actions, comments and fix requests are not copied by Adapt (MapsterConfiguration), so the stored ones are kept.
        KeepExploitationSignals(dbVulnerability, vulnerability);
        KeepAssessmentOrigin(dbVulnerability, vulnerability);
        vulnerability.Adapt(dbVulnerability);
        
        dbContext.SaveChanges();
    }

    public async Task UpdateAsync(Vulnerability vulnerability)
    {
        // Outside the try below, which logs and swallows: an undeclared classification is the
        // caller's error and must reach the caller rather than read as a silent successful update.
        if (vulnerability != null) EnsureValidSourceType(vulnerability);

        try
        {
            if (vulnerability == null) throw new ArgumentNullException(nameof(vulnerability));
            if (vulnerability.Id == 0) throw new ArgumentException("Vulnerability id cannot be 0");

            await using var dbContext = DalService.GetContext();
            var dbVulnerability = await dbContext.Vulnerabilities
                .FirstOrDefaultAsync(vul => vul.Id == vulnerability.Id);

            if (dbVulnerability == null)
                throw new DataNotFoundException("vulnerabilities", vulnerability.Id.ToString(),
                    new Exception("Vulnerability not found"));
                
            // Detach the passed in vulnerability instance
            dbContext.Entry(vulnerability).State = EntityState.Detached;

            foreach (var action in vulnerability.Actions)
            {
                action.Vulnerabilities = null!;
            }

            vulnerability.Host = null;
            vulnerability.FixTeam = null;

            foreach (var risk in vulnerability.Risks)
            {
                risk.Vulnerabilities = null!;
            }

            KeepExploitationSignals(dbVulnerability, vulnerability);
            KeepAssessmentOrigin(dbVulnerability, vulnerability);
            vulnerability.Adapt(dbVulnerability);

            await dbContext.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            Log.Error("Error on update operation message: {Message}", ex.Message);
            if (ex.InnerException != null)
            {
                Log.Error("Error on update operation inner exception message: {Message}", ex.InnerException.Message);
            }
        }

    }

    /// <summary>
    /// The EPSS columns belong to the synchronization (Stage 9.4, T162, S45 §4.1): a new finding starts
    /// with none, whatever the body said, and the next sync fills them.
    /// </summary>
    private static void ClearExploitationSignals(Vulnerability? vulnerability)
    {
        if (vulnerability == null) return;

        vulnerability.EpssScore = null;
        vulnerability.EpssPercentile = null;
        vulnerability.EpssSource = null;
        vulnerability.EpssCve = null;
        vulnerability.EpssAsOf = null;
        vulnerability.EpssUpdatedAt = null;
        vulnerability.ExploitAttemptCount = null;
        vulnerability.GlobalExploitActivity = null;
    }

    /// <summary>
    /// An edit keeps the stored EPSS columns (S45 §2): <c>Adapt</c> copies every property of the body, so a
    /// client that does not know the columns would erase them, and one that does could forge them.
    /// </summary>
    private static void KeepExploitationSignals(Vulnerability stored, Vulnerability incoming)
    {
        incoming.EpssScore = stored.EpssScore;
        incoming.EpssPercentile = stored.EpssPercentile;
        incoming.EpssSource = stored.EpssSource;
        incoming.EpssCve = stored.EpssCve;
        incoming.EpssAsOf = stored.EpssAsOf;
        incoming.EpssUpdatedAt = stored.EpssUpdatedAt;
        // M57, T275: the Vision One exploit columns are the sync's too.
        incoming.ExploitAttemptCount = stored.ExploitAttemptCount;
        incoming.GlobalExploitActivity = stored.GlobalExploitActivity;
    }

    /// <summary>
    /// T574 (S72): the assessment origin is written once, at creation. An edit keeps the stored run, so a client that
    /// does not know the field cannot erase it and one that does cannot point a finding at another run.
    /// </summary>
    private static void KeepAssessmentOrigin(Vulnerability stored, Vulnerability incoming)
    {
        incoming.AssessmentRunId = stored.AssessmentRunId;
    }

    /// <summary>
    /// T574 (S72): a finding names an assessment run only if the creator can see it. The context's scope filter on
    /// assessment runs decides, so an unknown run and another entity's run get the same answer — a 400, as for any
    /// other invalid field — and the reply never says whether the run exists.
    /// </summary>
    private static InvalidParameterException AssessmentRunNotVisible(int runId) =>
        new(nameof(Vulnerability.AssessmentRunId), $"There is no assessment run {runId} you can see.");

    /// <summary>
    /// Rejects a <see cref="Vulnerability.SourceType"/> that is not a declared member (GitHub #79). The
    /// API binds the enum from a number and System.Text.Json accepts any integer for an enum, so without
    /// this an undeclared value would be stored and read back as a classification no screen can show.
    /// </summary>
    private static void EnsureValidSourceType(Vulnerability vulnerability)
    {
        if (vulnerability != null && !vulnerability.SourceType.IsDefined())
            throw new InvalidParameterException(nameof(Vulnerability.SourceType),
                $"Unknown vulnerability source type {(int)vulnerability.SourceType}; expected " +
                $"{(int)VulnerabilitySourceType.Unknown} (Unknown), {(int)VulnerabilitySourceType.Server} (Server) " +
                $"or {(int)VulnerabilitySourceType.Application} (Application).");
    }

    public void AssociateRisks(int id, List<int> riskIds)
    {
        AsyncHelper.RunSync(() => AssociateRisksAsync(id, riskIds));
    }

    public async Task AssociateRisksAsync(int id, List<int> riskIds)
    {
        await using var dbContext = DalService.GetContext();
        
        //var risks = await dbContext.Risks.Where(r => riskIds.Contains(r.Id)).ToListAsync();
        
        // This is not the best way to do so but it is a work around a driver issue

        var risks = new List<Risk>();

        foreach (var rid in riskIds)
        {
            var risk = await dbContext.Risks
                .FirstOrDefaultAsync(r => r.Id == rid);
            
            if (risk != null) 
                risks.Add(risk);
            else
                throw new DataNotFoundException("risks", rid.ToString(), 
                    new Exception("Risk not found"));
        }
        
        var vulnerability = await dbContext.Vulnerabilities.Include(v=>v.Risks).FirstOrDefaultAsync(v => v.Id == id);
        
        if( vulnerability == null) throw new DataNotFoundException("vulnerabilities",id.ToString(),
            new Exception("Vulnerability not found"));
        
        vulnerability.Risks.Clear();
        
        foreach (var risk in risks)
        {
            if(vulnerability.Risks.Contains(risk)) continue;
            vulnerability.Risks.Add(risk);
        }

        await dbContext.SaveChangesAsync();
    }

    /// <summary>The one refusal for a risk the caller cannot see, whether it is missing or outside the scope (S76 D7).</summary>
    public const string RiskNotLinkableMessage = "No risk with that id is visible to the caller.";

    public async Task<bool> LinkRiskAsync(int vulnerabilityId, int riskId)
    {
        await using var dbContext = DalService.GetContext();
        var (vulnerability, risk) = await VisiblePairAsync(dbContext, vulnerabilityId, riskId);

        // The include reads only the risks the caller may see, so a visible risk already linked is here.
        if (vulnerability.Risks.Any(r => r.Id == riskId)) return false;

        vulnerability.Risks.Add(risk);
        await dbContext.SaveChangesAsync();
        return true;
    }

    public async Task UnlinkRiskAsync(int vulnerabilityId, int riskId)
    {
        await using var dbContext = DalService.GetContext();
        var (vulnerability, _) = await VisiblePairAsync(dbContext, vulnerabilityId, riskId);

        var linked = vulnerability.Risks.FirstOrDefault(r => r.Id == riskId)
                     ?? throw new DataNotFoundException("vulnerability_risks", $"{vulnerabilityId}/{riskId}",
                         new Exception("The risk is not linked to the vulnerability"));
        vulnerability.Risks.Remove(linked);
        await dbContext.SaveChangesAsync();
    }

    /// <summary>
    /// T578 (S76 D4, D7): the vulnerability and the risk as the caller's entity scope lets them be read — the query filters
    /// decide, so an out-of-scope row is simply not found. The vulnerability's links come with it, filtered the same way.
    /// </summary>
    private static async Task<(Vulnerability Vulnerability, Risk Risk)> VisiblePairAsync(AuditableContext dbContext,
        int vulnerabilityId, int riskId)
    {
        var vulnerability = await dbContext.Vulnerabilities.Include(v => v.Risks)
                                .FirstOrDefaultAsync(v => v.Id == vulnerabilityId)
                            ?? throw new DataNotFoundException("vulnerabilities", vulnerabilityId.ToString(),
                                new Exception("Vulnerability not found"));
        var risk = await dbContext.Risks.FirstOrDefaultAsync(r => r.Id == riskId)
                   ?? throw new InvalidParameterException("riskId", RiskNotLinkableMessage);
        return (vulnerability, risk);
    }

    public Vulnerability Find(string hash){
        
        using var dbContext = DalService.GetContext();

        Vulnerability? vulnerability;
        
        vulnerability = dbContext.Vulnerabilities
            .AsNoTrackingWithIdentityResolution()
            .Include(vul => vul.FixTeam)
            .Include(vul => vul.Host)
            .Include(vul => vul.Actions)
            .Include(vul => vul.Risks).ThenInclude(risk => risk.CategoryNavigation)
            .Include(vul => vul.Risks).ThenInclude(r => r.SourceNavigation)
            .FirstOrDefault(vul => vul.ImportHash == hash);
        
        if( vulnerability == null) throw new DataNotFoundException("netrisk",nameof(Vulnerability), 
            new Exception("Vulnerability not found"));
        
        return vulnerability;
    }

    public async Task<Vulnerability?> FindAsync(string hash)
    {
        Vulnerability? vulnerability = null;
        using (var dbContext = DalService.GetContext())
        { 
            vulnerability = await dbContext.Vulnerabilities
                .AsNoTrackingWithIdentityResolution()
                .Include(vul => vul.FixTeam)
                .Include(vul => vul.Host)
                .Include(vul => vul.Actions)
                .Include(vul => vul.Risks).ThenInclude(risk => risk.CategoryNavigation)
                .Include(vul => vul.Risks).ThenInclude(r => r.SourceNavigation)
                .FirstOrDefaultAsync(vul => vul.ImportHash == hash);

            if (vulnerability == null)
                throw new DataNotFoundException("netrisk", nameof(Vulnerability),
                    new Exception("Vulnerability not found"));
            
        }

        return vulnerability;
        
    }

    public void UpdateStatus(int id, ushort status)
    {
        using var dbContext = DalService.GetContext();
        var vulnerability = dbContext.Vulnerabilities.Find(id);
        if(vulnerability == null) throw new DataNotFoundException("vulnerabilities",id.ToString(),
            new Exception("Vulnerability not found"));
        
        
        
        vulnerability.Status = status;
        dbContext.SaveChanges();
    }

    public async void UpdateCommentsAsync(int id, string comments)
    {
        await using var dbContext = DalService.GetContext();
        var vulnerability = await dbContext.Vulnerabilities.FindAsync(id);
        if(vulnerability == null) throw new DataNotFoundException("vulnerabilities",id.ToString(),
            new Exception("Vulnerability not found"));
        vulnerability.Comments = comments;
        dbContext.SaveChanges();
    }
    
    public NrAction AddAction(int id, int userId, NrAction action)
    {
        using var dbContext = DalService.GetContext();
        var vulnerability = dbContext.Vulnerabilities
            .Include(vul => vul.Actions).FirstOrDefault(vul => vul.Id == id);
            
        if(vulnerability == null) throw new DataNotFoundException("vulnerabilities",id.ToString(),
            new Exception("Vulnerability not found"));
        
        action.UserId = userId;
        action.Id = 0;
        
        vulnerability.Actions.Add(action);
        dbContext.SaveChanges();
        return action;
    }

    public async Task<NrAction> AddActionAsync(int id, int userId, NrAction action)
    {
        await using var dbContext = DalService.GetContext();
        var vulnerability = await dbContext.Vulnerabilities
            .Include(vul => vul.Actions).FirstOrDefaultAsync(vul => vul.Id == id);
            
        if(vulnerability == null) throw new DataNotFoundException("vulnerabilities",id.ToString(),
            new Exception("Vulnerability not found"));
        
        action.UserId = userId;
        action.Id = 0;
        
        vulnerability.Actions.Add(action);
        await dbContext.SaveChangesAsync();
        return action;
    }

    public async Task<List<Vulnerability>> GetVulnerabilitiesByHostIdAsync(int hostId)
    {
        await using var dbContext = DalService.GetContext();
        
        var vulnerabilities = await dbContext.Vulnerabilities
            .Include(vul => vul.Risks)
            .Where(vul => vul.HostId == hostId)
            .ToListAsync();
        if(vulnerabilities == null) throw new DataNotFoundException("vulnerabilities",hostId.ToString(),
            new Exception("Vulnerabilities not found"));
        return vulnerabilities;
    }

    public async Task<DateTime?> GetLastScanDateAsync()
    {
        await using var dbContext = DalService.GetContext();

        var mostRecent = await dbContext.Vulnerabilities.OrderByDescending(v => v.LastDetection).FirstOrDefaultAsync();
        
        if(mostRecent == null) throw new DataNotFoundException("vulnerabilities","last scan date",
            new Exception("Vulnerabilities not found"));
        
        return mostRecent?.LastDetection;
    }
    
}