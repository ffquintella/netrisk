using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DAL.Entities;
using Model.Entities;
using Model.Exceptions;

namespace ClientServices.Interfaces;

public interface IEntitiesService
{
    /// <summary>
    /// Gets the configuration
    /// </summary>
    /// <returns></returns>
    public Task<EntitiesConfiguration> GetEntitiesConfigurationAsync();
    
    /// <summary>
    /// Gets the entity contiguration
    /// </summary>
    /// <returns></returns>
    public EntitiesConfiguration GetEntitiesConfiguration();
    
    
    /// <summary>
    /// Clears the cache
    /// </summary>
    public void ClearCache();
    
    /// <summary>
    /// Gets the entity by it´s ID
    /// </summary>
    /// <param name="entityId"></param>
    /// <returns></returns>
    public Entity GetEntity(int entityId, bool loadProperties = true);
    
    /// <summary>
    /// Gets all entities
    /// </summary>
    /// <returns></returns>
    public List<Entity> GetAll(string? definitionName = null, bool loadProperties = true);
        
    /// <summary>
     /// Loads all entities
     /// </summary>
     /// <param name="definitionName"></param>
     /// <param name="loadProperties"></param>
     /// <returns></returns>
    public Task<List<Entity>> GetAllAsync(string? definitionName = null, bool loadProperties = true);

    /// <summary>
    /// Every entity, always read from the API with the current session, never from the cache: for the agent reads marked
    /// fresh (S55 as amended, <c>AgentFreshRead</c>). It writes nothing into the cache, but drops the cached entity lists
    /// when the cached "All" list contradicts what it read, so a stale copy does not outlive a fresh read. Concurrent
    /// callers of the same agent share one request sent after each of their calls (T572); treat the entities as read-only.
    /// </summary>
    public Task<List<Entity>> GetAllFromServerAsync(bool loadProperties = true);

    /// <summary>
    /// T572: one entity with its properties, always read from the API with the current session
    /// (<c>GET /Entities/{id}</c>): neither reads nor writes the cache. Null when the server has no such entity (404).
    /// </summary>
    /// <exception cref="RestComunicationException">Refused (the status in an inner <c>HttpRequestException</c>) or unanswered.</exception>
    public Task<Entity?> GetByIdFromServerAsync(int entityId);

    /// <summary>
    /// T676: what the agent data classification reads of the entities (<c>GET /Entities/Skeleton/v1</c>, S81), always read
    /// from the API with the current session: neither reads nor writes the cache. Concurrent callers of the same agent with
    /// the same query share one request sent after each of their calls. Null only when the server has no such route (404),
    /// so the caller may read the whole map instead; any other failure throws and is never a reason to (S81 D7).
    /// </summary>
    /// <exception cref="RestComunicationException">
    /// Refused (the status in an inner <c>HttpRequestException</c>), unanswered or unreadable.
    /// </exception>
    public Task<EntitySkeletonDto?> GetSkeletonFromServerAsync(EntitySkeletonQuery query);

    /// <summary>
    /// Creates a new entity
    /// </summary>
    /// <param name="entityDto"></param>
    /// <returns></returns>
    public Entity? CreateEntity(EntityDto entityDto);
    
    /// <summary>
    /// Saves an entity
    /// </summary>
    /// <param name="entityDto"></param>
    /// <returns></returns>
    [Obsolete("Please use SaveEntityAsync")]
    public Entity? SaveEntity(EntityDto entityDto);
    
    /// <summary>
    /// Saves an entity
    /// </summary>
    /// <param name="entityDto"></param>
    /// <returns></returns>
    public Task<Entity?> SaveEntityAsync(EntityDto entityDto);

    /// <summary>
    /// Deletes one entity
    /// </summary>
    /// <param name="entityId"></param>
    public void Delete(int entityId);

    /// <summary>
    /// T506: <c>POST /Entities</c>, awaited. Unlike <see cref="CreateEntity"/>, it does not need the "All" list to be
    /// cached: the server's copy goes into whichever entity lists are already cached and nothing else, so a creation that
    /// landed is never reported as failed because a cache was never loaded.
    /// </summary>
    public Task<Entity?> CreateEntityAsync(EntityDto entityDto);

    /// <summary>
    /// T508: <c>DELETE /Entities/{id}</c>, awaited. The server deletes physically, and its <c>fk_parent</c> cascade takes the
    /// entity's descendants with it, so every cached entity list is dropped rather than patched. Throws when refused.
    /// </summary>
    public Task DeleteAsync(int entityId);

    /// <summary>
    /// Gets the mandatory properties for a definition
    /// </summary>
    /// <param name="definitionName"></param>
    /// <returns></returns>
    public Task<List<EntitiesPropertyDto>> GetMandatoryPropertiesAsync(string definitionName);

    /// <summary>
    /// The Risk context tab's rows (<c>GET /Entities/RiskContext</c>, S40 §8.5): the entities of <paramref name="types"/>
    /// (null or empty: the server's default types) with their criticality, internet exposure and classification.
    /// </summary>
    /// <exception cref="InvalidHttpRequestException">Refused: <c>StatusCode</c>, <c>ErrorCode</c> and the server's message.</exception>
    /// <exception cref="RestComunicationException">The server did not answer.</exception>
    public Task<IReadOnlyList<EntityRiskContextRowDto>> GetRiskContextAsync(IEnumerable<string>? types = null,
        CancellationToken ct = default);

    /// <summary>
    /// Applies a risk-context batch (<c>PUT /Entities/RiskContext</c>), all or nothing. Clears the entity cache on success,
    /// since the cached entities carry the old values.
    /// </summary>
    /// <exception cref="InvalidHttpRequestException">Refused (400/403/404): <c>StatusCode</c>, <c>ErrorCode</c>, message.</exception>
    /// <exception cref="RestComunicationException">The server did not answer.</exception>
    public Task<EntityRiskContextBatchResultDto> SaveRiskContextAsync(EntityRiskContextBatchRequest request,
        CancellationToken ct = default);

    /// <summary>One entity's change history, newest first, with each batch's justification (<c>GET /Entities/{id}/History</c>).</summary>
    /// <exception cref="InvalidHttpRequestException">Refused (400/403/404): <c>StatusCode</c>, <c>ErrorCode</c>, message.</exception>
    /// <exception cref="RestComunicationException">The server did not answer.</exception>
    public Task<IReadOnlyList<EntityHistoryEntryDto>> GetHistoryAsync(int entityId, int limit = 200,
        CancellationToken ct = default);
}