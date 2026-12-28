using Mapster;
using DAL.Context;
using DAL.Entities;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Model;
using Model.DTO;
using Model.Exceptions;
using Model.File;
using Model.Status;
using Serilog;
using ServerServices.Interfaces;

namespace ServerServices.Services;

public class IncidentsService(
    ILogger logger,
    IDalService dalService, 
    IFilesService filesService, 
    IIncidentResponsePlansService incidentResponsePlansService,
    IIrpAutomationService irpAutomationService,
    INotificationEventPublisher notifications
):ServiceBase(logger, dalService), IIncidentsService
{
    
    
    private IFilesService FilesService { get; } = filesService;
    private IIncidentResponsePlansService IncidentResponsePlansService { get; } = incidentResponsePlansService;
    private readonly IIrpAutomationService _irpAutomationService = irpAutomationService;
    
    public async Task<List<Incident>> GetAllAsync()
    {
        await using var dbContext = DalService.GetContext();
        
        var incidents = await dbContext.Incidents.ToListAsync();
        
        return incidents;
    }

    public async Task<int> GetNextSequenceAsync(int year = -1)
    {
        if(year == -1)
        {
            year = DateTime.Now.Year;
        }
        
        await using var dbContext = DalService.GetContext();
        
        //check if there are incidents for the year
        if (!await dbContext.Incidents.AnyAsync(x => x.Year == year))
        {
            return 1;
        }
        
        var sequence = await dbContext.Incidents.Where(i => i.Year == year).MaxAsync(x => x.Sequence);
        
        return sequence + 1;
    }

    public async Task<Incident> CreateAsync(Incident incident, User user)
    {
        EnsureKindDefined(incident);
        EnsureSeverityDefined(incident);

        await using var dbContext = DalService.GetContext();
        
        // M58, T279 (S39 D-15): the server's stamps are UTC, like every timestamp the risk index reads.
        var now = DateTime.UtcNow;
        incident.Id = 0;
        incident.CreatedById = user.Value;
        incident.CreationDate = now;
        incident.UpdatedById = user.Value;
        incident.LastUpdate = now;
        if(incident.Status == 0) incident.Status = (int)IntStatus.New;
        incident.ResolvedAt = ResolvedAtAfter(previousStatus: null, previousResolvedAt: null, incident.Status, now);
        
        await dbContext.Incidents.AddAsync(incident);

        await dbContext.SaveChangesAsync();

        // Dynamically evaluate and trigger active IRP templates (SOAR)
        try
        {
            await _irpAutomationService.TriggerForIncidentAsync(incident);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to execute automatic incident response plan activation for Incident {IncidentId}", incident.Id);
        }

        // Track 4.1.3 — incident.created.
        await notifications.IncidentCreatedAsync(incident);

        return incident;

    }

    public async Task<Incident> GetByIdAsync(int id)
    {
        await using var dbContext = DalService.GetContext();
        
        var incident = await dbContext.Incidents.FirstOrDefaultAsync(x => x.Id == id);
        
        if (incident == null)
        {
            throw new DataNotFoundException("Incidents", "Incident not found");
        }
        
        return incident;
        
    }

    public async Task<List<FileListing>> GetAttachmentsByIdAsync(int id)
    {
       
        return await FilesService.GetObjectFileListingsAsync(id, FileCollectionType.IncidentFile);
        
    }

    public async Task<List<int>> GetIncidentResponsPlanIdsByIdAsync(int id)
    {
        await using var dbContext = DalService.GetContext();
        
        var incident = await dbContext.Incidents.Include(x => x.IncidentResponsePlansActivated)
            .FirstOrDefaultAsync(x => x.Id == id);
        
        if (incident == null)
        {
            throw new DataNotFoundException("Incidents", "Incident not found");
        }
        
        return incident.IncidentResponsePlansActivated.Select(x => x.Id).ToList();
    }

    public async Task AssociateIncidentResponsPlanIdsByIdAsync(int id, List<int> ids, User loggedUser)
    {
        await using var dbContext = DalService.GetContext();
        
        var incident = await dbContext.Incidents.Include(x => x.IncidentResponsePlansActivated).FirstOrDefaultAsync(x => x.Id == id);
        
        if (incident == null)
        {
            throw new DataNotFoundException("Incidents", "Incident not found");
        }
        
        // Now let's check if there was any changes
        var currentIds = incident.IncidentResponsePlansActivated.Select(x => x.Id).ToList();
        
        var changes = false;
        
        List<int> newIds = new List<int>();
        
        foreach (var i in ids)
        {
            if (!currentIds.Contains(i))
            {
                newIds.Add(i);
                changes = true;
                break;
            }
        }
        
        if (!changes)
        {
            return;
        }
        

        
        // Ok now we know there are changes, let's update the incident
        
        //Let's create a new execution for each new id
        
        foreach (var i in newIds)
        {
            var execution = new IncidentResponsePlanExecution()
            {
                PlanId = i,
                ExecutionDate = DateTime.Now,
                CreatedById = incident.CreatedById,
                CreationDate = DateTime.Now,
                LastUpdateDate = DateTime.Now,
                LastUpdatedById = incident.CreatedById,
                Status = (int)IntStatus.New,
                IsTest = false,
                IsExercise = false,
                ExecutionTrigger = $"Incident-{id}",
                ExecutionResult = "---"
            };
            
            await IncidentResponsePlansService.CreateExecutionAsync(execution, incident, loggedUser);
        }
        
        incident.IncidentResponsePlansActivated = new List<IncidentResponsePlan>();
        
        foreach (var i in ids)
        {
            var irp = await dbContext.IncidentResponsePlans.FirstOrDefaultAsync(x => x.Id == i);
            
            if (irp == null)
            {
                throw new DataNotFoundException("IncidentResponsePlans", "IncidentResponsePlan not found");
            }
            
            incident.IncidentResponsePlansActivated.Add(irp);
        }
        
        await dbContext.SaveChangesAsync();
        

    }
    
    public async Task<Incident> UpdateAsync(Incident incident, User user)
    {
        EnsureKindDefined(incident);
        EnsureSeverityDefined(incident);

        await using var dbContext = DalService.GetContext();
        
        var existingIncident = await dbContext.Incidents.FirstOrDefaultAsync(x => x.Id == incident.Id);
        
        if (existingIncident == null)
        {
            throw new DataNotFoundException("Incidents", "Incident not found");
        }
        
        incident.Id = existingIncident.Id;
        // Stage 9.9 (S50 §4.4, R11): when the incident entered the register is not editable. It bounds the occurrence
        // backtesting compares registrations with, so moving it later would let a risk written after the fact count as
        // having foreseen the incident.
        incident.CreationDate = existingIncident.CreationDate;
        incident.UpdatedById = user.Value;
        var now = DateTime.UtcNow;
        incident.LastUpdate = now;
        // M58, T279: never the client's value — moved only by the status transition this save makes.
        incident.ResolvedAt = ResolvedAtAfter(existingIncident.Status, existingIncident.ResolvedAt, incident.Status, now);

        incident.Adapt(existingIncident);

        await dbContext.SaveChangesAsync();

        return incident;

    }

    public async Task<IncidentTimelineEntryDto> AddTimelineEntryAsync(int incidentId, string? text, User user)
    {
        ArgumentNullException.ThrowIfNull(user);

        var entry = TimelineText(text);

        await using var dbContext = DalService.GetContext();

        // Through the scoped context (Track 2): an incident outside the caller's entities is "not found", never appended to.
        await EnsureVisibleAsync(dbContext, incidentId);

        // Append-only: the incident row itself is not touched, so its last update (and an agent's version of it) stays.
        var action = new NrAction
        {
            ObjectType = nameof(Incident),
            IncidentId = incidentId,
            UserId = user.Value,
            DateTime = DateTime.Now,
            Message = entry
        };
        dbContext.NrActions.Add(action);
        await dbContext.SaveChangesAsync();

        return TimelineEntry(action, incidentId);
    }

    // ---- T662 (S80, M108): reading, correcting and removing one entry -------------------------------------------------

    /// <summary>The field prefix of the incident's trail row for a corrected entry; the entry's id follows it.</summary>
    public const string TimelineEntryAuditField = "TimelineEntry:";

    public async Task<List<IncidentTimelineEntryDto>> GetTimelineAsync(int incidentId)
    {
        await using var dbContext = DalService.GetContext();
        await EnsureVisibleAsync(dbContext, incidentId);

        var actions = await TimelineOf(dbContext, incidentId).AsNoTracking()
            .OrderBy(a => a.DateTime).ThenBy(a => a.Id).ToListAsync();
        return actions.Select(a => TimelineEntry(a, incidentId)).ToList();
    }

    public async Task<IncidentTimelineEntryDto> UpdateTimelineEntryAsync(int incidentId, int entryId, string? text, User user)
    {
        ArgumentNullException.ThrowIfNull(user);
        var entry = TimelineText(text);

        await using var dbContext = DalService.GetContext();
        var action = await OwnTimelineEntryAsync(dbContext, incidentId, entryId, user, "update_incident_timeline_entry");
        if (action.Message == entry) return TimelineEntry(action, incidentId);

        // Who wrote it and when stay: a correction changes the words, not the moment they describe. What they said before is
        // kept in the incident's own trail (GET /Incidents/{id}/History), in the same save, as for its other text fields.
        dbContext.AuditLogs.Add(new AuditLog
        {
            EntityType = nameof(Incident),
            EntityId = incidentId,
            Field = $"{TimelineEntryAuditField}{entryId}",
            OldValue = action.Message,
            NewValue = entry,
            Action = DAL.Enums.AuditLogAction.Update,
            UserId = dbContext.AuditUserId,
            Actor = dbContext.AuditActor.Length <= 64 ? dbContext.AuditActor : dbContext.AuditActor[..64],
            OccurredAt = DateTime.UtcNow,
            CorrelationId = Guid.NewGuid().ToString("N")[..32]
        });
        action.Message = entry;
        await dbContext.SaveChangesAsync();

        return TimelineEntry(action, incidentId);
    }

    public async Task DeleteTimelineEntryAsync(int incidentId, int entryId, User user)
    {
        ArgumentNullException.ThrowIfNull(user);

        await using var dbContext = DalService.GetContext();
        dbContext.NrActions.Remove(
            await OwnTimelineEntryAsync(dbContext, incidentId, entryId, user, "delete_incident_timeline_entry"));
        await dbContext.SaveChangesAsync();
    }

    /// <summary>An incident outside the caller's entities is the same "not found" as a missing one.</summary>
    private static async Task EnsureVisibleAsync(AuditableContext dbContext, int incidentId)
    {
        if (!await dbContext.Incidents.AnyAsync(x => x.Id == incidentId))
            throw new DataNotFoundException("Incidents", "Incident not found");
    }

    /// <summary>
    /// The incident's own entries. <c>nr_actions</c> also holds every finding's actions, so both the incident and the object
    /// type are matched: no id reaches a row that is not an entry of this incident.
    /// </summary>
    private static IQueryable<NrAction> TimelineOf(AuditableContext dbContext, int incidentId) =>
        dbContext.NrActions.Where(a => a.IncidentId == incidentId && a.ObjectType == nameof(Incident));

    /// <summary>
    /// The entry, tracked, when the caller wrote it. One written by someone else, or whose author is no longer recorded, is
    /// refused whoever asks, an administrator included: the timeline is a record of who reported what, and nobody rewrites
    /// what another person reported.
    /// </summary>
    private static async Task<NrAction> OwnTimelineEntryAsync(AuditableContext dbContext, int incidentId, int entryId, User user,
        string operation)
    {
        await EnsureVisibleAsync(dbContext, incidentId);
        var action = await TimelineOf(dbContext, incidentId).FirstOrDefaultAsync(a => a.Id == entryId)
                     ?? throw new DataNotFoundException("nr_actions", $"{incidentId}/{entryId}");

        if (action.UserId is not { } author || author != user.Value)
            throw new PermissionInvalidException("timeline_entry_author", user.Value, operation);
        return action;
    }

    /// <summary>The text as stored: trimmed, and refused rather than cut when it is empty, over-long or carries controls.</summary>
    private static string TimelineText(string? text)
    {
        var entry = text?.Trim() ?? "";
        if (entry.Length == 0)
            throw new InvalidParameterException("text", "A timeline entry needs text.");
        if (entry.Length > IncidentTimelineEntryDto.MaxTextLength)
            throw new InvalidParameterException("text",
                $"A timeline entry holds at most {IncidentTimelineEntryDto.MaxTextLength} characters.");
        if (entry.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')))
            throw new InvalidParameterException("text", "A timeline entry cannot carry control characters.");
        return entry;
    }

    private static IncidentTimelineEntryDto TimelineEntry(NrAction action, int incidentId) => new()
    {
        Id = action.Id, IncidentId = incidentId, At = action.DateTime, UserId = action.UserId, Text = action.Message ?? ""
    };

    /// <summary>
    /// Stage 9.2 (S42 §5.4): an incident is an <c>Incident</c> or a <c>NearMiss</c>. Any other number
    /// would be stored as a third kind nothing reads, and the record would silently stop counting as
    /// either.
    /// </summary>
    private static void EnsureKindDefined(Incident incident)
    {
        ArgumentNullException.ThrowIfNull(incident);

        if (!Enum.IsDefined(incident.Kind))
            throw new InvalidParameterException(nameof(Incident.Kind),
                $"Incident kind {(int)incident.Kind} is not one of Incident (1) or NearMiss (2).");
    }

    /// <summary>
    /// M58, T279 (S39 §9.2, D-15): the resolution date after a save. Entering the closed set (<see cref="ClosedStatuses"/>,
    /// the predicate the risk index reads) stamps <paramref name="now"/>; moving between closed statuses keeps the
    /// recorded date — null for an incident closed before the column existed, whose closure nobody recorded; any open
    /// status clears it, so a reopened incident is stamped anew when it next closes.
    /// </summary>
    public static DateTime? ResolvedAtAfter(int? previousStatus, DateTime? previousResolvedAt, int newStatus, DateTime now)
    {
        if (ClosedStatuses.IsOpen(newStatus)) return null;
        return previousStatus is { } before && ClosedStatuses.IsClosed(before) ? previousResolvedAt : now;
    }

    /// <summary>M58, T279: a severity is one of the four the index anchors, or none; any other number is refused.</summary>
    private static void EnsureSeverityDefined(Incident incident)
    {
        if (incident.Severity is { } severity && !Enum.IsDefined(severity))
            throw new InvalidParameterException(nameof(Incident.Severity),
                $"Incident severity {(int)severity} is not one of Low (1), Medium (2), High (3) or Critical (4).");
    }

    public async Task DeleteByIdAsync(int id)
    {
        await using var dbContext = DalService.GetContext();
        var existingIncident = await dbContext.Incidents.FirstOrDefaultAsync(x => x.Id == id);
        
        if (existingIncident == null)
        {
            throw new DataNotFoundException("Incidents", "Incident not found");
        }

        // T354 review: the incident's timeline entries (nr_actions.IncidentId, fk_inc_actions — RESTRICT since 39.sql)
        // are deleted with it, in the same save; otherwise one appended entry makes the incident undeletable. They are
        // the incident's own history, so they go rather than linger unlinked; the audit table records each deleted row.
        var timeline = await dbContext.NrActions.Where(a => a.IncidentId == id).ToListAsync();
        dbContext.NrActions.RemoveRange(timeline);
        dbContext.Incidents.Remove(existingIncident);

        await dbContext.SaveChangesAsync();

    }
    
}