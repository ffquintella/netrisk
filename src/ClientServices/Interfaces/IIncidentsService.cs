using DAL.Entities;
using Model.DTO;

namespace ClientServices.Interfaces;

public interface IIncidentsService
{
    /// <summary>
    /// Get all incidents
    /// </summary>
    /// <returns></returns>
    public Task<List<Incident>> GetAllAsync();
    
    /// <summary>
    /// Gets the next sequence number for an incident
    /// </summary>
    /// <param name="year"></param>
    /// <returns></returns>
    public Task<int> GetNextSequenceAsync(int year = -1);
    
    
    /// <summary>
    /// Create a new incident
    /// </summary>
    /// <param name="incident"></param>
    /// <returns></returns>
    public Task<Incident> CreateAsync(Incident incident);
    
    /// <summary>
    /// Update an incident
    /// </summary>
    /// <param name="incident"></param>
    /// <returns></returns>
    public Task<Incident> UpdateAsync(Incident incident);
    
    /// <summary>
    /// Delete an incident
    /// </summary>
    /// <param name="incidentId"></param>
    /// <returns></returns>
    public Task DeleteAsync(int incidentId);
    
    /// <summary>
    /// Get an incident by its id
    /// </summary>
    /// <param name="incidentId"></param>
    /// <returns></returns>
    public Task<List<FileListing>> GetAttachmentsAsync(int incidentId);
    
    /// <summary>
    /// Get all incident response plans for an incident
    /// </summary>
    /// <param name="id">The incident Id</param>
    /// <returns></returns>
    public Task<List<int>> GetIncidentResponsPlanIdsByIdAsync(int id);
    
    /// <summary>
    /// Associate incident response plans to an incident
    /// </summary>
    /// <param name="id">Incident Id</param>
    /// <param name="ids">IncidentResponsePlan Ids</param>
    /// <returns></returns>
    public Task AssociateIncidentResponsPlanIdsByIdAsync(int id, List<int> ids);

    /// <summary>
    /// Appends one dated, text-only entry to an incident's timeline (<c>POST /Incidents/{id}/Timeline</c>, S55 T354).
    /// Sent once (a POST is not retried); a refusal throws with the server's status code, an empty answer throws.
    /// </summary>
    public Task<IncidentTimelineEntryDto> AddTimelineEntryAsync(int incidentId, string text);

    /// <summary>The incident's timeline entries, oldest first (<c>GET /Incidents/{id}/Timeline</c>, S80 T662).</summary>
    public Task<List<IncidentTimelineEntryDto>> GetTimelineAsync(int incidentId);

    /// <summary>
    /// Replaces the text of an entry the caller wrote (<c>PUT /Incidents/{id}/Timeline/{entryId}</c>, S80 T662). Not retried; a
    /// refusal (403 for someone else's entry) throws with the server's status code, an entry or incident that is gone throws
    /// DataNotFoundException.
    /// </summary>
    public Task<IncidentTimelineEntryDto> UpdateTimelineEntryAsync(int incidentId, int entryId, string text);

    /// <summary>
    /// Deletes an entry the caller wrote (<c>DELETE /Incidents/{id}/Timeline/{entryId}</c>, S80 T662), refused as an update is.
    /// </summary>
    public Task DeleteTimelineEntryAsync(int incidentId, int entryId);

}