using Mapster;
using DAL;
using DAL.Entities;
using Microsoft.EntityFrameworkCore;
using Model.Exceptions;
using Model.Risks;
using Serilog;
using ServerServices.Governance;
using ServerServices.Interfaces;

namespace ServerServices.Services;

public class MitigationsService: IMitigationsService
{
    private IDalService _dalService;
    private ILogger _log;
    private readonly IRolesService _roles;

    public MitigationsService(
        ILogger logger, 
        IDalService dalService,
        IRolesService rolesService
    )
    {
        _dalService = dalService;
        _log = logger;
        _roles = rolesService;
    }
    
    public Mitigation GetById(int id)
    {
        using var context = _dalService.GetContext();
        var mitigation = context.Mitigations.FirstOrDefault(m => m.Id == id);
        if (mitigation == null)
        {
            Log.Error("Mitigation with id {Id} not found", id);
            throw new DataNotFoundException("Mitigation", id.ToString());
        }

        return mitigation;
    }
    
    public Mitigation GetByRiskId(int id)
    {
        using var context = _dalService.GetContext();
        var mitigation = context.Mitigations.FirstOrDefault(m => m.RiskId == id);
        if (mitigation == null)
        {
            Log.Error("Mitigation with id {Id} not found", id);
            throw new DataNotFoundException("Mitigation", id.ToString());
        }

        return mitigation;
    }

    public List<PlanningStrategy> ListStrategies()
    {
        using var context = _dalService.GetContext();
        var strategies = context.PlanningStrategies.ToList();
        return strategies;

    }

    public List<MitigationEffort> ListEfforts()
    {
        using var context = _dalService.GetContext();
        var efforts = context.MitigationEfforts.ToList();
        if (efforts == null)
        {
            Log.Error("Error Listing Efforts");
            throw new DataNotFoundException("MitigationEffort", "");
        }

        return efforts;
    }

    public List<MitigationCost> ListCosts()
    {
        using var context = _dalService.GetContext();
        var costs = context.MitigationCosts.ToList();
        if (costs == null)
        {
            Log.Error("Error Listing Efforts");
            throw new DataNotFoundException("MitigationEffort", "");
        }

        return costs;
    }

    /// <summary>The index that keeps one mitigation per risk under concurrency (T500); MariaDB names it in a 1062.</summary>
    public const string UniqueRiskIndex = "uq_mitigations_risk_id";

    /// <summary>
    /// Plans the mitigation of an open risk that has none (T500, S67): a closed risk is reopened only through
    /// <c>RequireCloseRisk</c>, and a second plan would drive the residual the job reads from the newest one.
    /// </summary>
    public Mitigation Create(Mitigation mitigation)
    {
        using var context = _dalService.GetContext();

        var risk = context.Risks.FirstOrDefault(r => r.Id == mitigation.RiskId);

        if (risk == null) throw new DataNotFoundException("Risk", mitigation.RiskId.ToString());

        var planned = RiskHelper.GetRiskStatusName(RiskStatus.MitigationPlanned);

        if (string.Equals(risk.Status?.Trim(), RiskHelper.GetRiskStatusName(RiskStatus.Closed),
                StringComparison.OrdinalIgnoreCase))
        {
            _log.Warning("Refused a mitigation for closed risk {RiskId}", risk.Id);
            throw new InvalidStateTransitionException(risk.Status!, planned,
                $"Risk {risk.Id} is closed. Planning a mitigation would reopen it, and reopening a risk is a decision " +
                "of its own: reopen it first, then plan the mitigation.");
        }

        var existing = context.Mitigations.Where(m => m.RiskId == risk.Id).Select(m => (int?)m.Id).FirstOrDefault();
        if (existing != null)
        {
            _log.Warning("Refused a second mitigation for risk {RiskId}, which has mitigation {MitigationId}", risk.Id,
                existing);
            throw AlreadyPlanned(risk.Id,
                $"Risk {risk.Id} already has a mitigation (#{existing}). A risk has one mitigation plan: change that " +
                "one instead of adding another.");
        }

        // One save: the row, the risk's pointer and its status land together or not at all.
        context.Mitigations.Add(mitigation);
        risk.Mitigation = mitigation;
        risk.Status = planned;

        try
        {
            context.SaveChanges();
        }
        catch (DbUpdateException ex) when (ContinuityService.Mentions(ex, UniqueRiskIndex))
        {
            _log.Warning("A concurrent request planned the mitigation of risk {RiskId} first", risk.Id);
            throw AlreadyPlanned(risk.Id,
                $"Risk {risk.Id} already has a mitigation: another request planned it first. Change that one instead " +
                "of adding another.");
        }

        return mitigation;
    }

    private static DataAlreadyExistsException AlreadyPlanned(int riskId, string message) =>
        new("netrisk", "mitigations", riskId.ToString(), message);

    public void Save(Mitigation mitigation)
    {
        using var context = _dalService.GetContext();
        // First let´s check if the mitigation exists
        var existingMitigation = context.Mitigations.FirstOrDefault(m => m.Id == mitigation.Id);
        if (existingMitigation == null)
        {
            Log.Error("Mitigation with id {Id} not found", mitigation.Id);
            throw new DataNotFoundException("Mitigation", mitigation.Id.ToString());
        }
        mitigation.Adapt(existingMitigation);
        context.SaveChanges();

    }

    public void DeleteTeamsAssociations(int mitigationId)
    {
        using var context = _dalService.GetContext();
        
        var mitigation = context.Mitigations.FirstOrDefault(m => m.Id == mitigationId);
        if(mitigation == null) throw new DataNotFoundException("Mitigation", mitigationId.ToString());
        var associations = context.MitigationToTeams.Where(m => m.MitigationId == mitigationId).ToList();
        foreach (var association in associations)
        {
            context.MitigationToTeams.Remove(association);
        }
        context.SaveChanges();
    }
}