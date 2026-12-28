using DAL.Entities;
using Model.Entities;

namespace ServerServices.Interfaces;

public interface IEntitiesService
{
    /// <summary>
    /// Loads the entities configuration from the disk
    /// </summary>
    /// <returns></returns>
    public Task<EntitiesConfiguration> GetEntitiesConfigurationAsync();
    
    /// <summary>
    /// Creates a new entity object
    /// </summary>
    /// <param name="entityName"></param>
    /// <param name="entityDefinitionName"></param>
    /// <returns></returns>
    public Entity CreateInstance(int userId, string entityDefinitionName, int parentEntityId = 0);
    
    /// <summary>
    /// Validates the property list
    /// </summary>
    /// <param name="entityDefinitionName"></param>
    /// <param name="properties"></param>
    public void ValidatePropertyList(string entityDefinitionName, List<EntitiesPropertyDto> properties);

    /// <summary>
    /// Refuses a write to the entity map the caller may not make, before anything is written (T241, T292):
    /// <list type="bullet">
    /// <item>a scoped caller may touch only entities inside their subtree — the entity itself and, on create or
    /// re-parent, the new parent; creating or moving a root needs unrestricted scope. With hierarchical scope the
    /// parent link <em>is</em> an access grant, so a re-parent into one's own subtree would otherwise be a way to
    /// take another unit's records;</item>
    /// <item>a re-parent may not make the entity its own ancestor;</item>
    /// <item>a scoped caller adds to a process's or sub-process's <c>applications</c> only applications inside their
    /// scope (T570, <see cref="EntityScopedLinks"/>);</item>
    /// <item>setting or changing a <see cref="RiskContextProperties">risk-context property</see> needs
    /// <paramref name="holdsRiskContextPermission"/> and unrestricted scope.</item>
    /// </list>
    /// </summary>
    /// <param name="kind">Create, update or delete.</param>
    /// <param name="entityId">The entity updated or deleted; ignored on create.</param>
    /// <param name="incoming">The body of a create or update (parent and complete property set); null on delete.</param>
    /// <param name="holdsRiskContextPermission">Whether the caller holds <c>entity_risk_context</c> (or the Admin role).</param>
    /// <exception cref="Model.Exceptions.EntityWriteRefusedException">The write is refused; carries the error code.</exception>
    /// <exception cref="Model.Exceptions.DataNotFoundException">The entity updated or deleted does not exist.</exception>
    public void AuthorizeEntityWrite(EntityWriteKind kind, int? entityId, EntityDto? incoming,
        bool holdsRiskContextPermission);

    /// <summary>
    /// T569: refuses a write whose body declares an entity-configuration version that is not the server's
    /// (<see cref="EntityDto.ConfigurationVersion"/>), before the body is validated or anything is written: a property set
    /// built from another configuration would clear, on reconcile, every property that configuration does not know. A body
    /// that declares none (an older client) is not checked.
    /// </summary>
    /// <exception cref="Model.Exceptions.EntityWriteRefusedException">409 <see cref="EntityWriteErrors.ConfigurationChanged"/>.</exception>
    public void EnsureConfigurationCurrent(string? declaredVersion);

    /// <summary>
    /// Creates a new EntityProperty
    /// </summary>
    /// <param name="entityDefinitionName"></param>
    /// <param name="entity"></param>
    /// <param name="property"></param>
    /// <returns></returns>
    public EntitiesProperty CreateProperty(string entityDefinitionName, ref Entity entity, EntitiesPropertyDto property);
    
    
    /// <summary>
    /// Updates an EntityProperty
    /// </summary>
    /// <param name="entityDefinitionName"></param>
    /// <param name="entity"></param>
    /// <param name="property"></param>
    /// <returns></returns>
    public EntitiesProperty UpdateProperty(ref Entity entity, EntitiesPropertyDto property, bool save=true);

    /// <summary>
    /// Reconciles an entity's property bag against the complete set of properties it should have,
    /// matching on property type and value rather than on caller-supplied row ids.
    /// </summary>
    /// <param name="entity">The entity to reconcile; its EntitiesProperties is replaced with the result.</param>
    /// <param name="properties">The complete set of properties the entity should end up with.</param>
    /// <returns>The persisted rows, in definition order.</returns>
    public List<EntitiesProperty> ReplaceProperties(Entity entity, List<EntitiesPropertyDto> properties);
    
    
    /// <summary>
    /// Updates an Entity
    /// </summary>
    /// <param name="entity"></param>
    public void UpdateEntity(Entity entity);
    
    /// <summary>
    /// Updates an Entity Property
    /// </summary>
    /// <param name="property"></param>
    public void UpdateEntitiesProperty(EntitiesProperty property);
    
    
    
    /// <summary>
    /// Deletes the entity property with the given id
    /// </summary>
    /// <param name="propertyId"></param>
    public void DeleteEntitiesProperty(int propertyId);
    
    /// <summary>
    /// Deletes the properties based on the type and entities id
    /// </summary>
    /// <param name="type"></param>
    /// <param name="entityId"></param>
    public void TryDeleteEntitiesProperty(string type, int entityId);
    
    /// <summary>
    /// Tries to delete the entity property with the given id if not found does nothing
    /// </summary>
    /// <param name="propertyId"></param>
    public void TryDeleteEntitiesProperty(int propertyId);
    
    /// <summary>
    /// List all Entities
    /// </summary>
    /// <returns></returns>
    public Task<List<Entity>> GetEntitiesAsync(string? entityDefinitionName = null, bool propertyLoad = false);

    /// <summary>
    /// What the agent data classification reads of the entity map (T674, S81): raw values, read from the database in one
    /// snapshot each time, never interpreted and never cached. Unscoped like <see cref="GetEntitiesAsync"/> — the same
    /// entities, fewer of their properties.
    /// </summary>
    /// <param name="includeCatalogue">
    /// Whether the caller may read the data catalogue; when not, no data record carries a mark and the answer says so.
    /// </param>
    public Task<EntitySkeletonDto> GetSkeletonAsync(EntitySkeletonQuery query, bool includeCatalogue,
        CancellationToken ct = default);

    /// <summary>
    /// Gets one identy
    /// </summary>
    /// <param name="id"></param>
    /// <returns></returns>
    public Entity GetEntity(int id);
    
    /// <summary>
    /// Deletes one entity
    /// </summary>
    /// <param name="id"></param>
    /// <returns></returns>
    public Entity DeleteEntity(int id);

    /// <summary>
    /// The Risk context tab's rows (S40 §6.7, §8.5): every entity of <paramref name="types"/> (default
    /// <see cref="EntityRiskContextRules.DefaultTypes"/>; names the configuration does not define are ignored), what its
    /// definition supports, its three values and the newest audit row of them. Unscoped, like <c>GET /Entities</c>.
    /// </summary>
    public Task<List<EntityRiskContextRowDto>> GetRiskContextAsync(IReadOnlyCollection<string>? types = null,
        CancellationToken ct = default);

    /// <summary>
    /// Applies a risk-context batch (S40 §6.7, §8.5) all or nothing: the policy first (<c>RiskContextWritePolicy</c>),
    /// then every line validated, then one save that writes the changed properties, one note per changed entity and
    /// audit rows whose correlation id is the returned batch id. Entities whose context does not change are not written.
    /// </summary>
    /// <exception cref="Model.Exceptions.EntityWriteRefusedException">Refused; carries the code, status and the row's entity.</exception>
    public Task<EntityRiskContextBatchResultDto> SaveRiskContextAsync(EntityRiskContextBatchRequest request, int userId,
        bool holdsRiskContextPermission, CancellationToken ct = default);

    /// <summary>
    /// The change history of one entity and its audited properties, newest first, with each risk-context batch's
    /// justification (S40 §8.5). Access is checked before the trail is read: <c>entity_risk_context</c> or
    /// <c>entities_manage</c> (or Admin), and the entity inside the caller's scope (T292) — else 403, or 404.
    /// </summary>
    /// <exception cref="Model.Exceptions.EntityRequestRefusedException">400 <c>limit</c>, 403, or 404 <c>entity_not_found</c>.</exception>
    public Task<List<EntityHistoryEntryDto>> GetHistoryAsync(int entityId, int limit, bool isAdmin,
        IReadOnlyCollection<string> permissions, CancellationToken ct = default);
}