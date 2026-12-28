using DAL.Entities;
using Model.DTO;

namespace ServerServices.Interfaces;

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
    /// <param name="year">The year of the sequence. If left for the default the current year is used</param>
    /// <returns></returns>
    public Task<int> GetNextSequenceAsync(int year = -1);
    
    /// <summary>
    /// Get an incident by its id
    /// </summary>
    /// <returns></returns>
    public Task<Incident> GetByIdAsync(int id);
    
    /// <summary>
    /// Get all attachments for an incident
    /// </summary>
    /// <param name="id"></param>
    /// <returns></returns>
    public Task<List<FileListing>> GetAttachmentsByIdAsync(int id);
    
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
    /// <param name="loggedUser">The current logged user</param>
    /// <returns></returns>
    public Task AssociateIncidentResponsPlanIdsByIdAsync(int id, List<int> ids, User loggedUser);
    
    /// <summary>
    /// Create a new incident
    /// </summary>
    /// <param name="incident"></param>
    /// <param name="user"></param>
    /// <returns></returns>
    public Task<Incident> CreateAsync(Incident incident, User user);
    
    /// <summary>
    /// Update an existing incident
    /// </summary>
    /// <param name="incident"></param>
    /// <param name="user"></param>
    /// <returns></returns>
    public Task<Incident> UpdateAsync(Incident incident, User user);

    /// <summary>
    /// Appends one dated, text-only entry to an incident's timeline (S55, T354) as <paramref name="user"/>, now. The incident
    /// is found through the caller's entity scope; nothing else of it changes. Throws InvalidParameterException for empty,
    /// over-long (<see cref="IncidentTimelineEntryDto.MaxTextLength"/>) or control-laden text, DataNotFoundException otherwise.
    /// </summary>
    public Task<IncidentTimelineEntryDto> AddTimelineEntryAsync(int incidentId, string? text, User user);

    /// <summary>
    /// The entries of an incident's timeline, oldest first (T662, S80). DataNotFoundException for an incident that does not
    /// exist or is outside the caller's entity scope.
    /// </summary>
    public Task<List<IncidentTimelineEntryDto>> GetTimelineAsync(int incidentId);

    /// <summary>
    /// Replaces the text of an entry <paramref name="user"/> wrote (T662, S80); its author and its time stay, the incident is
    /// not touched, and the text it replaces is kept in the incident's history. Text is refused as by
    /// <see cref="AddTimelineEntryAsync"/>. PermissionInvalidException for an entry written by someone else, an administrator
    /// included; DataNotFoundException for one that is not an entry of this incident, or an incident out of scope.
    /// </summary>
    public Task<IncidentTimelineEntryDto> UpdateTimelineEntryAsync(int incidentId, int entryId, string? text, User user);

    /// <summary>
    /// Deletes an entry <paramref name="user"/> wrote (T662, S80), refused as by <see cref="UpdateTimelineEntryAsync"/>.
    /// </summary>
    public Task DeleteTimelineEntryAsync(int incidentId, int entryId, User user);

    /// <summary>
    /// Delete an incident
    /// </summary>
    /// <param name="id"></param>
    /// <returns></returns>
    public Task DeleteByIdAsync(int id);
}