using System.Reflection;
using System.Text.RegularExpressions;
using Mapster;
using DAL;
using DAL.Context;
using DAL.Entities;
using Model.Entities;
using Model.Exceptions;
using Serilog;
using ServerServices.Interfaces;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;
using Microsoft.EntityFrameworkCore;
using ServerServices.Security;
using ServerServices.Systemic;


namespace ServerServices.Services;

public partial class EntitiesService: ServiceBase, IEntitiesService
{
    
    public EntitiesService(ILogger logger, IDalService dalService
    ): base(logger, dalService)
    {
    }
    
    private EntitiesConfiguration? _entitiesConfiguration;
    
    public async Task<EntitiesConfiguration> GetEntitiesConfigurationAsync()
    {
        if (_entitiesConfiguration != null)
            return _entitiesConfiguration;

        var yml = await System.IO.File.ReadAllTextAsync(ConfigurationPath());

        var config = ParseConfiguration(yml);

        _entitiesConfiguration = config;

        return config;
    }

    /// <summary>
    /// Where the loader reads <c>EntitiesConfiguration.yaml</c>: beside this assembly (the API's output directory), or under
    /// <c>/netrisk</c> when the assembly has no location. The API's start-up check (T684) reads the same file.
    /// </summary>
    public static string ConfigurationPath()
    {
        var currentDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        if (string.IsNullOrEmpty(currentDir)) currentDir = "/netrisk";
        return $"{currentDir}/EntitiesConfiguration.yaml";
    }

    /// <summary>The configuration in the file at <paramref name="path"/>, through <see cref="ParseConfiguration"/>.</summary>
    public static EntitiesConfiguration LoadConfiguration(string path) => ParseConfiguration(File.ReadAllText(path));

    /// <summary>
    /// The entity configuration in <paramref name="yaml"/>, as the loader reads <c>EntitiesConfiguration.yaml</c>. One whose
    /// token-creation declarations break <see cref="EntityTokenCreationPolicy"/> (T683) does not load: every entity read and
    /// write then fails, rather than a token creating what it must not.
    /// </summary>
    public static EntitiesConfiguration ParseConfiguration(string yaml)
    {
        var deserializer = new DeserializerBuilder()
            .WithNamingConvention( CamelCaseNamingConvention.Instance)
            .Build();

        var configuration = deserializer.Deserialize<EntitiesConfiguration>(yaml);
        EntityTokenCreationPolicy.EnsureValid(configuration);
        return configuration;
    }

    private EntitiesConfiguration GetConfig()
    {
        return _entitiesConfiguration ??= GetEntitiesConfigurationAsync().Result;
    }

    public Entity CreateInstance(int userId, string entityDefinitionName, int parentEntityId = 0)
    {
        GetConfig();
        Entity entity;
        if (parentEntityId == 0)
        {
            entity = new Entity()
            {
                DefinitionName = entityDefinitionName,
                Created  = DateTime.Now,
                Updated = DateTime.Now,
                DefinitionVersion = _entitiesConfiguration!.Version,
                CreatedBy = userId,
                UpdatedBy = userId,
                Status = "active",
            };
        }
        else
        {
            entity = new Entity()
            {
                DefinitionName = entityDefinitionName,
                Created  = DateTime.Now,
                Updated = DateTime.Now,
                DefinitionVersion = _entitiesConfiguration!.Version,
                CreatedBy = userId,
                UpdatedBy = userId,
                Status = "active",
                Parent = parentEntityId
            };
        }


        using var dbContext = DalService.GetContext();
        
        var result = dbContext.Entities.Add(entity);

        dbContext.SaveChanges();

        return result.Entity;

    }

    public void ValidatePropertyList(string entityDefinitionName, List<EntitiesPropertyDto> properties)
    {
        GetConfig();
        var definition = 
            _entitiesConfiguration!.Definitions[entityDefinitionName];
        if(definition == null) throw new Exception($"Entity definition {entityDefinitionName} not found");
        
        // Check if all required properties are present

        foreach (var key in definition.Properties.Keys)
        {
            if (definition.Properties[key].Nullable == false)
            {
                if(properties.FirstOrDefault(p=> p.Type == key) == null)
                    throw new Exception($"Property {key} is required");
            }
        }

        foreach (var property in properties)
        {
            ValidateProperty(entityDefinitionName, property);
        }

        ValidateConditions(definition, properties);
    }

    /// <summary>
    /// Refuses a property whose <see cref="EntityType.OnlyWhen"/> the same property set does not meet — a person's
    /// <c>leftAt</c> while its <c>linkStatus</c> is <c>active</c>, or absent and so active by default. Only a complete
    /// property set can be judged, so this runs where one is validated (create, and the PUT's reconcile).
    /// </summary>
    private static void ValidateConditions(EntityDefinition definition, List<EntitiesPropertyDto> properties)
    {
        foreach (var property in properties)
        {
            if (!definition.Properties.TryGetValue(property.Type, out var propType) || propType.OnlyWhen is not { } condition)
                continue;

            if (!EntityPropertyTypes.IsConditionMet(definition, propType,
                    key => properties.FirstOrDefault(p => p.Type == key)?.Value))
                throw new Exception(
                    $"Property {property.Type} is only accepted while {condition.Property} is {condition.Value}");
        }
    }

    private void ValidateProperty(string entityDefinitionName, EntitiesPropertyDto property)
    {
        GetConfig();
        var definition = 
            _entitiesConfiguration!.Definitions[entityDefinitionName];
        if(definition == null) throw new Exception($"Entity definition {entityDefinitionName} not found");
        
        var propType = definition.Properties[property.Type];
        
        if(propType == null) throw new Exception($"Property type {property.Type} not found");

        if(propType.Nullable == false && property.Value == null) throw new Exception("Value is required");
        
        switch (propType.Type)
        {
            case "String":
                break;
            case "Boolean":
                if(!bool.TryParse(property.Value, out _))
                    throw new Exception("Value must be a boolean");
                break;
            case "Integer":
                if(!Int32.TryParse(property.Value, out _))
                    throw new Exception("Value must be a integer");
                break;
            // The value is not echoed back in either message: it is caller input, and the controller logs the message.
            case EntityPropertyTypes.Choice:
                if (!EntityPropertyTypes.IsAllowedChoice(propType, property.Value))
                    throw new Exception($"Value of {property.Type} must be one of: " +
                                        string.Join(", ", propType.Options?.Select(o => o.Value) ?? []));
                break;
            case EntityPropertyTypes.Date:
                if (!EntityPropertyTypes.TryParseDate(property.Value, out var date))
                    throw new Exception($"Value of {property.Type} must be a date as {EntityPropertyTypes.DateFormat}");
                if (!propType.AllowFuture && date > EntityPropertyTypes.LatestAllowedDate(DateTime.UtcNow))
                    throw new Exception($"Value of {property.Type} cannot be in the future");
                break;
            default:
                if (propType.Type.StartsWith("Definition"))
                {
                    var defType = Regex.Match(propType.Type, @"\(([^)]*)\)").Groups[1].Value;
                    if(!_entitiesConfiguration.Definitions.Keys.Contains(defType)) throw new Exception("Unknown definition type");
                    if (property.Value == "Parent") break;
                    if(!Int32.TryParse(property.Value, out _))
                        throw new Exception("Value must be a integer");
                    break;
                }
                
                throw new Exception("Unknown property type");
        }

        if (propType.MaxSize > 0 && property.Value.Length > propType.MaxSize)
            throw new Exception("Value is too long");
        
        if (property.Value.Length < propType.MinSize)
            throw new Exception("Value is too short");
        

    }

    public void TryDeleteEntitiesProperty(int propertyId)
    {
        using var dbContext = DalService.GetContext();
        
        var ep = dbContext.EntitiesProperties.FirstOrDefault(e => e.Id == propertyId);
        if (ep == null) return;
        DeleteEntitiesProperty(propertyId);
    }

    public void TryDeleteEntitiesProperty(string type, int entityId)
    {
        using var dbContext = DalService.GetContext();
        
        var epList = dbContext.EntitiesProperties.Where(e => e.Type == type && e.Entity == entityId).ToList();
        if (epList.Count == 0) return;

        foreach (var ep in epList)
        {
            DeleteEntitiesProperty(ep.Id);
        }
        
    }

    public void DeleteEntitiesProperty(int propertyId)
    {
        using var dbContext = DalService.GetContext();
        
        var ep = dbContext.EntitiesProperties.FirstOrDefault(e => e.Id == propertyId);
        if(ep == null) throw new DataNotFoundException("EntitiesProperty", propertyId.ToString(), new Exception("EntitiesProperty not found"));
        
        dbContext.EntitiesProperties.Remove(ep);
        dbContext.SaveChanges();
    }
    
    public EntitiesProperty CreateProperty(string entityDefinitionName, ref Entity entity, EntitiesPropertyDto property)
    {
        
        GetConfig();
        ValidateProperty(entityDefinitionName, property);

        // If we are creating this must be 0
        property.Id = 0; 
        
        var definition = 
            _entitiesConfiguration!.Definitions[entityDefinitionName];
        if(definition == null) throw new Exception($"Entity definition {entityDefinitionName} not found");

        var propType = definition.Properties[property.Type];
        
        if (!propType.Multiple)
        {
            if(entity.EntitiesProperties.FirstOrDefault(ep => ep.Type == property.Type) != null)
                throw new Exception("Property already exists");
        }
        
        using var dbContext = DalService.GetContext();
        
        var prop = property.Adapt<EntitiesProperty>();
        
        if(propType.Type.StartsWith("Definition") &&  property.Value == "Parent")
        {
            if(entity.Parent == null) throw new Exception("Parent is required");
            prop.Value = entity.Parent.ToString()!;
        }
        
        prop.OldValue = "";

        prop.Entity = entity.Id;
        
        var result = dbContext.EntitiesProperties.Add(prop);
        
        dbContext.SaveChanges();
        
        entity.EntitiesProperties.Add(result.Entity);

        return result.Entity;
    }

    public EntitiesProperty UpdateProperty(ref Entity entity, EntitiesPropertyDto property, bool save=true)
    {
        using var dbContext = DalService.GetContext();

        
        var oldProp = dbContext.EntitiesProperties.FirstOrDefault(p => p.Id == property.Id);
        if(oldProp == null) throw new DataNotFoundException("EntityProperty" , property.Id.ToString(), new Exception("EntityProperty not found"));

        var entityDefinitionName = entity.DefinitionName;
        
        GetConfig();
        ValidateProperty(entityDefinitionName, property);

        dbContext.EntitiesProperties.Update(oldProp);
        
        var oldVal = oldProp.Value;
        
        //oldProp = property.Adapt(oldProp);
        
        dbContext.Entry(oldProp).CurrentValues.SetValues(property);
        
        oldProp.OldValue = oldVal;

        if(save) dbContext.SaveChanges();
        
        //entity.EntitiesProperties.Add(oldProp);   

        return oldProp;
        
    }

    public void UpdateEntity(Entity entity)
    {
        using var dbContext = DalService.GetContext();

        var dbEntity = dbContext.Entities.FirstOrDefault(e => e.Id == entity.Id);
        if(dbEntity == null) throw new DataNotFoundException("Entity", entity.Id.ToString(), new Exception("Entity not found"));

        // Only the entity's own columns. This used to be entity.Adapt(dbEntity), which also copied
        // EntitiesProperties onto a *tracked* entity: Mapster built a fresh EntitiesProperty per
        // item, EF discovered them through the navigation as Added, and SaveChanges died with
        // "another instance with the same key value for {'Id'} is already being tracked" whenever
        // the incoming list held a row twice. The property bag is owned by ReplaceProperties and the
        // Create/UpdateProperty pair, which persist through their own contexts.
        dbEntity.DefinitionName = entity.DefinitionName;
        dbEntity.DefinitionVersion = entity.DefinitionVersion;
        dbEntity.Created = entity.Created;
        dbEntity.Updated = entity.Updated;
        dbEntity.CreatedBy = entity.CreatedBy;
        dbEntity.UpdatedBy = entity.UpdatedBy;
        dbEntity.Status = entity.Status;
        dbEntity.Parent = entity.Parent;

        // Distinct: a caller that appended the same row twice must not make this write it twice,
        // and a row that was never persisted has no id to look up.
        foreach (var propertyId in entity.EntitiesProperties
                     .Where(p => p.Id > 0).Select(p => p.Id).Distinct().ToList())
        {
            var property = entity.EntitiesProperties.First(p => p.Id == propertyId);
            UpdateEntitiesProperty(property);
        }
        
        dbContext.SaveChanges();
    }

    /// <summary>
    /// Reconciles <paramref name="entity"/>'s property bag against <paramref name="properties"/>,
    /// which is treated as the complete set of properties the entity should have.
    ///
    /// Matching is done by property <em>type and value</em>, never by the id the caller sent. A
    /// client holds the ids it read when it loaded the form, and those go stale — the previous
    /// update path deleted and re-inserted every row of a multi-valued property, so the next save
    /// from the same open form asked to update a row that no longer existed and the request failed
    /// with "EntityProperty not found". Reconciling by value also makes a repeated save a no-op
    /// instead of a churn of new row ids.
    /// </summary>
    public List<EntitiesProperty> ReplaceProperties(Entity entity, List<EntitiesPropertyDto> properties)
    {
        GetConfig();

        var definition = _entitiesConfiguration!.Definitions[entity.DefinitionName];
        if(definition == null) throw new Exception($"Entity definition {entity.DefinitionName} not found");

        foreach (var property in properties)
            ValidateProperty(entity.DefinitionName, property);

        ValidateConditions(definition, properties);

        // Whether a property holds one value or many is a fact about the definition. The old code
        // inferred it from how many rows the payload happened to carry, so a multi-valued property
        // with a single selection was treated as single-valued and one with none was ignored.
        foreach (var group in properties.GroupBy(p => p.Type))
        {
            if (!definition.Properties[group.Key].Multiple && group.Count() > 1)
                throw new Exception($"Property {group.Key} accepts a single value");
        }

        using var dbContext = DalService.GetContext();

        var existing = dbContext.EntitiesProperties.Where(p => p.Entity == entity.Id).ToList();
        var reconciled = new List<EntitiesProperty>();

        foreach (var (key, propType) in definition.Properties)
        {
            var current = existing.Where(p => p.Type == key).ToList();
            var desired = properties.Where(p => p.Type == key).ToList();

            if (!propType.Multiple)
            {
                var wanted = desired.FirstOrDefault();

                if (wanted == null)
                {
                    // Absent from a complete property set means cleared.
                    foreach (var row in current) dbContext.EntitiesProperties.Remove(row);
                    continue;
                }

                // In place, so the row keeps its id and OldValue records what it held before.
                var row0 = current.FirstOrDefault();
                if (row0 == null)
                {
                    reconciled.Add(NewRow(dbContext, entity, propType, wanted));
                }
                else
                {
                    var value = ResolveValue(entity, propType, wanted);
                    if (row0.Value != value) row0.OldValue = row0.Value;
                    row0.Value = value;
                    row0.Name = wanted.Name;
                    reconciled.Add(row0);

                    // Legacy drift: a single-valued type that somehow accumulated extra rows.
                    foreach (var extra in current.Skip(1)) dbContext.EntitiesProperties.Remove(extra);
                }

                continue;
            }

            // Multi-valued: the payload's set of values wins. Rows already holding a wanted value
            // are kept as they are, so their ids survive the save.
            var wantedValues = desired
                .Select(d => ResolveValue(entity, propType, d))
                .Distinct()
                .ToList();

            var kept = new List<EntitiesProperty>();

            foreach (var value in wantedValues)
            {
                var dto = desired.First(d => ResolveValue(entity, propType, d) == value);

                // "not already kept" collapses legacy drift: two rows of the same type holding the
                // same value leave one row, not two.
                var row = current.FirstOrDefault(p => p.Value == value && !kept.Contains(p));

                if (row == null)
                {
                    reconciled.Add(NewRow(dbContext, entity, propType, dto));
                }
                else
                {
                    row.Name = dto.Name;
                    kept.Add(row);
                    reconciled.Add(row);
                }
            }

            foreach (var row in current.Where(row => !kept.Contains(row)))
                dbContext.EntitiesProperties.Remove(row);
        }

        dbContext.SaveChanges();

        // Rows whose type the definition no longer declares are left alone: an entity saved against
        // an older definition version still carries them, and this is an edit, not a migration.
        entity.EntitiesProperties.Clear();
        foreach (var row in reconciled) entity.EntitiesProperties.Add(row);

        return reconciled;
    }

    private EntitiesProperty NewRow(
        AuditableContext dbContext, Entity entity, EntityType propType, EntitiesPropertyDto property)
    {
        var row = new EntitiesProperty
        {
            Type = property.Type,
            Value = ResolveValue(entity, propType, property),
            OldValue = "",
            Name = property.Name,
            Entity = entity.Id
        };

        return dbContext.EntitiesProperties.Add(row).Entity;
    }

    /// <summary>
    /// The stored value for <paramref name="property"/>. A <c>Definition(...)</c> property whose
    /// value is the literal "Parent" stores the parent entity's id, as CreateProperty does.
    /// </summary>
    private static string ResolveValue(Entity entity, EntityType propType, EntitiesPropertyDto property)
    {
        if (!propType.Type.StartsWith("Definition") || property.Value != "Parent") return property.Value;

        if (entity.Parent == null) throw new Exception("Parent is required");
        return entity.Parent.ToString()!;
    }

    public void UpdateEntitiesProperty(EntitiesProperty property)
    {
        using var dbContext = DalService.GetContext();

        var dbProperty = dbContext.EntitiesProperties.FirstOrDefault(ep => ep.Id == property.Id);
        if(dbProperty == null) throw new DataNotFoundException("EntitiesProperty", property.Id.ToString(), new Exception("EntitiesProperty not found"));
        
        property.Adapt(dbProperty);
        
        dbContext.SaveChanges();
    }
    
    public async Task<List<Entity>> GetEntitiesAsync(string? entityDefinitionName = null, bool propertyLoad = false)
    {
        using var dbContext = DalService.GetContext();
        // Read-only snapshot: a tracked query lets EF fix up ParentNavigation/InverseParentNavigation, and the
        // API's IgnoreCycles serializer then writes the whole tree under every item (response ~ n squared).
        IQueryable<Entity> query = dbContext.Entities.AsNoTracking();
        if(entityDefinitionName != null)
        {
            GetConfig();
            var hasDefinition = _entitiesConfiguration!.Definitions.ContainsKey(entityDefinitionName);
            if(!hasDefinition) throw new EntityDefinitionNotFoundException(entityDefinitionName);
            query = query.Where(e => e.DefinitionName == entityDefinitionName);
        }
        if(propertyLoad) query = query.Include(e => e.EntitiesProperties);

        var entities = await query.ToListAsync();
        // Ordered by name only for the whole-map read, as before; sorted in memory after one SQL round trip.
        if(entityDefinitionName == null && propertyLoad)
            entities = entities.OrderBy(e => e.EntitiesProperties.FirstOrDefault(ep => ep.Type == "name")?.Value).ToList();

        return entities;

    }

    public Entity GetEntity(int id)
    {
        using var dbContext = DalService.GetContext();

        var entity = dbContext.Entities.AsNoTracking().Include(e => e.EntitiesProperties).FirstOrDefault(e => e.Id == id);
        
        //dbContext.Entry(entity!).Collection(e => e.EntitiesProperties).Load();
        
        if(entity == null ) throw new DataNotFoundException("entities", id.ToString(), new Exception("Entity not found"));

        return entity; 
    }

    public void AuthorizeEntityWrite(EntityWriteKind kind, int? entityId, EntityDto? incoming,
        bool holdsRiskContextPermission)
    {
        var scope = DalService.GetCurrentEntityScope();

        // The entity map carries no scope filter: the checks below are the scope rule for it.
        using var db = DalService.GetContext(withIdentity: false, bypassEntityScope: true);

        Entity? stored = null;
        if (kind != EntityWriteKind.Create)
        {
            stored = db.Entities.AsNoTracking().Include(e => e.EntitiesProperties).FirstOrDefault(e => e.Id == entityId)
                     ?? throw new DataNotFoundException("entities", entityId?.ToString() ?? "",
                         new Exception("Entity not found"));

            if (!scope.Allows(stored.Id))
                throw new EntityWriteRefusedException(EntityWriteErrors.EntityOutsideScope,
                    $"Entity {stored.Id} is outside your entity scope.");
        }

        if (kind == EntityWriteKind.Delete) return;

        var body = incoming ?? throw new ArgumentNullException(nameof(incoming));
        var parentChanges = kind == EntityWriteKind.Create || stored!.Parent != body.Parent;

        if (parentChanges)
        {
            if (body.Parent is not { } parent)
            {
                if (!scope.IsUnrestricted)
                    throw new EntityWriteRefusedException(EntityWriteErrors.RootRequiresGlobalScope,
                        "Only a caller with global scope can create a root entity or move one to the root.");
            }
            else
            {
                if (!db.Entities.Any(e => e.Id == parent))
                    throw new EntityWriteRefusedException(EntityWriteErrors.ParentNotFound,
                        $"Parent entity {parent} does not exist.", 400);

                if (!scope.Allows(parent))
                    throw new EntityWriteRefusedException(EntityWriteErrors.EntityOutsideScope,
                        $"Parent entity {parent} is outside your entity scope.");

                if (stored is not null && IsSelfOrAncestorOf(db, stored.Id, parent))
                    throw new EntityWriteRefusedException(EntityWriteErrors.ParentCycle,
                        $"Entity {parent} is entity {stored.Id} itself or one of its descendants; it cannot be its parent.", 400);
            }
        }

        // T570 (EntityApplicationLinkScopeTest): an application link names an entity and pulls it into the process's
        // closure, so a scoped caller adds only applications inside their scope; an id naming no entity gets the same
        // answer. Only the ids this write adds are judged: a link already stored is sent back or removed without refusal.
        // The stored definition on an edit, as the controller validates against it.
        var linkOwner = stored?.DefinitionName ?? body.DefinitionName;
        foreach (var linked in EntityScopedLinks.AddedIds(linkOwner,
                     stored?.EntitiesProperties.Select(p => (p.Type, (string?)p.Value)) ?? [],
                     (body.EntitiesProperties ?? []).Select(p => (p.Type, (string?)p.Value)), body.Parent))
        {
            if (!scope.Allows(linked))
                throw new EntityWriteRefusedException(EntityWriteErrors.EntityOutsideScope,
                    $"Application {linked} is outside your entity scope.");
        }

        var changed = RiskContextProperties.Changed(
            stored?.EntitiesProperties.Select(p => (p.Type, (string?)p.Value)) ?? [],
            (body.EntitiesProperties ?? []).Select(p => (p.Type, (string?)p.Value)));

        if (changed.Count == 0) return;

        // The same policy as PUT /Entities/RiskContext (S40 §6.7 item 5): one rule, one place.
        int[] affected = stored is not null ? [stored.Id] : body.Parent is { } newParent ? [newParent] : [];
        RiskContextWritePolicy.Enforce(holdsRiskContextPermission, scope, affected, string.Join(", ", changed));
    }

    public void EnsureConfigurationCurrent(string? declaredVersion)
    {
        if (declaredVersion is null) return;

        var current = GetConfig().Version;
        if (string.Equals(declaredVersion.Trim(), current.Trim(), StringComparison.Ordinal)) return;

        // The declared value is caller input and the controller logs the message: only the server's version is named.
        throw new EntityWriteRefusedException(EntityWriteErrors.ConfigurationChanged,
            $"The entity configuration is now version {current}. Reload it and the entity, then save again.", 409);
    }

    /// <summary>
    /// Whether <paramref name="entityId"/> is <paramref name="candidateParent"/> or one of its ancestors — that is,
    /// whether making <paramref name="candidateParent"/> its parent would close a cycle. Walks up from the candidate
    /// with a visited set, so an existing cycle above it also answers yes (refused) instead of looping.
    /// </summary>
    private static bool IsSelfOrAncestorOf(AuditableContext db, int entityId, int candidateParent)
    {
        var seen = new HashSet<int>();
        int? current = candidateParent;

        while (current is { } id)
        {
            if (id == entityId || !seen.Add(id)) return true;
            current = db.Entities.AsNoTracking().Where(e => e.Id == id).Select(e => e.Parent).FirstOrDefault();
        }

        return false;
    }

    public Entity DeleteEntity(int id)
    {
        using var dbContext = DalService.GetContext();

        var entity = dbContext.Entities.FirstOrDefault(e => e.Id == id);
        
        if(entity == null ) throw new DataNotFoundException("entities", id.ToString(), new Exception("Entity not found"));

        // T504: a process's documents go with it, in this audited save rather than only by the database's CASCADE.
        // Stubs carry the FK so EF deletes them before the entity; the caller already passed the scope check.
        var documentIds = dbContext.NrFiles.IgnoreQueryFilters()
            .Where(f => f.DocumentedEntityId == id).Select(f => f.Id).ToList();
        foreach (var fileId in documentIds)
            dbContext.NrFiles.Remove(new NrFile
            {
                Id = fileId, Name = string.Empty, UniqueName = string.Empty, Content = [], DocumentedEntityId = id
            });

        // M85 (S71 D9): an assessment answer that names the entity keeps its label, comment and evidence and loses only
        // the link — the database's ON DELETE SET NULL, done here too so it is part of this audited save. Every run's:
        // the link is the entity's, whoever's run it is in.
        foreach (var answer in dbContext.AssessmentRunAnswers.IgnoreQueryFilters().Where(a => a.EntityId == id).ToList())
            answer.EntityId = null;

        // T689 (S82 D6): the entity's tag links go with it (the table has no foreign key), so its id never carries them on;
        // the shared tag rows stay.
        dbContext.TagsTaggees.RemoveRange(dbContext.TagsTaggees
            .Where(l => l.Type == TagsTaggee.EntityTaggee && l.TaggeeId == id).ToList());

        dbContext.Entities.Remove(entity);

        dbContext.SaveChanges();

        return entity;
    }
}