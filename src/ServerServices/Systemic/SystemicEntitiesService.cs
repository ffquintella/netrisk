using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using DAL.Context;
using DAL.Entities;
using Microsoft.EntityFrameworkCore;
using Model.Entities;
using Model.Systemic;
using ServerServices.Interfaces;
using ServerServices.Services;
using SharedServices.DataPolicy;

namespace ServerServices.Systemic;

/// <summary>
/// T588 (S77 D5, D6). The entity map carries no query filter of its own, so every read here filters by the caller's
/// effective scope (<see cref="IDalService.GetCurrentEntityScope"/>: binding subtree, assignments with descendants, or
/// everything when global) — stricter than the desktop, which reads the whole map (Q4). Properties go through
/// <see cref="EntityPropertyPolicy"/>, the list the desktop agent tools use.
/// </summary>
public sealed class SystemicEntitiesService(IDalService dal, IEntitiesService entities) : ISystemicEntitiesService
{
    /// <summary>Types a token never creates (S77 D6 row 5): people, the organization itself and its classification levels.</summary>
    public static readonly IReadOnlySet<string> NotCreatable =
        new HashSet<string>(StringComparer.Ordinal) { "person", "organization", "securityClassificationLevel" };

    private static readonly string[] CreateFields = ["type", "parentId", .. EntityPropertyPolicy.EditableEntityProperties.Keys];

    // The name an entity's summary shows is its first name row by id (Project); sort and q read that one row, no other.
    private static readonly IReadOnlyDictionary<string, Func<IQueryable<Entity>, IOrderedQueryable<Entity>>> Sorts =
        new Dictionary<string, Func<IQueryable<Entity>, IOrderedQueryable<Entity>>>(StringComparer.OrdinalIgnoreCase)
        {
            ["id"] = q => q.OrderBy(e => e.Id),
            ["name"] = q => q.OrderBy(e => e.EntitiesProperties.Where(p => p.Type == "name").OrderBy(p => p.Id)
                    .Select(p => p.Value).FirstOrDefault())
                .ThenBy(e => e.Id),
            ["updatedAt"] = q => q.OrderByDescending(e => e.Updated).ThenBy(e => e.Id)
        };

    public async Task<SystemicPage<SystemicEntitySummary>> ListAsync(SystemicEntityQuery query)
    {
        var type = SystemicPaging.Text("type", query.Type);
        var text = SystemicPaging.Text("q", query.Q)?.ToLowerInvariant();
        var status = SystemicPaging.Text("status", query.Status);
        var sort = SystemicPaging.Text("sort", query.Sort) ?? "id";
        if (!Sorts.TryGetValue(sort, out var order))
            throw SystemicRequestException.InvalidParameter("sort", "must be one of name, id, updatedAt");

        var scope = dal.GetCurrentEntityScope();
        await using var db = dal.GetContext();
        var visible = InScope(db.Entities.AsNoTracking(), scope);
        if (type is not null) visible = visible.Where(e => e.DefinitionName == type);
        // A parent outside the scope matches nothing, exactly as a parent that does not exist: listing its children would
        // confirm the link Project withholds (T588 review). /Entities/{id}/Children answers both 404, as it always did.
        if (query.ParentId is { } parentId)
            visible = scope.Allows(parentId) ? visible.Where(e => e.Parent == parentId) : visible.Where(e => false);
        if (status is not null) visible = visible.Where(e => e.Status == status);
        if (query.UpdatedSince is { } since) visible = visible.Where(e => e.Updated >= since);
        if (text is not null)
            visible = visible.Where(e => (e.EntitiesProperties.Where(p => p.Type == "name").OrderBy(p => p.Id)
                .Select(p => p.Value).FirstOrDefault() ?? "").ToLower().Contains(text));

        var ordered = order(visible);
        if (text is null && !string.Equals(sort, "name", StringComparison.OrdinalIgnoreCase))
            return await PageAsync(ordered, query.Page, query.PageSize, scope);

        // q or sort=name read the shown name, which Project withholds when EntityPropertyPolicy flags it. Screening is .NET,
        // not SQL, so the candidates' ids and names are read and screened here before the page is cut: a withheld name
        // matches no q, and sorts as no name at all — first, by id, as the store sorts a missing name — so neither the
        // answer nor its order can be used to recover it.
        var candidates = await ordered.Select(e => new NamedId(e.Id,
            e.EntitiesProperties.Where(p => p.Type == "name").OrderBy(p => p.Id).Select(p => p.Value).FirstOrDefault()))
            .ToListAsync();
        bool Shown(NamedId c) => c.Name is not null && EntityPropertyPolicy.Screen("name", c.Name) is null;
        var ids = text is not null
            ? candidates.Where(Shown).Select(c => c.Id).ToList()
            : candidates.Where(c => !Shown(c)).OrderBy(c => c.Id).Concat(candidates.Where(Shown)).Select(c => c.Id).ToList();
        return await PageAsync(db, ids, query.Page, query.PageSize, scope);
    }

    private sealed record NamedId(int Id, string? Name);

    /// <summary>A page of <paramref name="ids"/>, already filtered and in their final order.</summary>
    private static async Task<SystemicPage<SystemicEntitySummary>> PageAsync(AuditableContext db, IReadOnlyList<int> ids,
        int? page, int? pageSize, EntityScope scope)
    {
        var (number, size) = SystemicPaging.Clamp(page, pageSize);
        var slice = ids.Skip((number - 1) * size).Take(size).ToList();
        var rows = (await db.Entities.AsNoTracking().Where(e => slice.Contains(e.Id)).Include(e => e.EntitiesProperties)
            .ToListAsync()).ToDictionary(e => e.Id);
        var items = slice.Where(rows.ContainsKey).Select(id => Project(rows[id], scope).Summary).ToList();
        return new SystemicPage<SystemicEntitySummary>(items, ids.Count, number, size, (long)number * size < ids.Count);
    }

    public async Task<SystemicEntityDetail> GetAsync(int id)
    {
        var scope = dal.GetCurrentEntityScope();
        await using var db = dal.GetContext();
        return Project(await LoadVisibleAsync(db, scope, id, tracked: false), scope);
    }

    public async Task<SystemicPage<SystemicEntitySummary>> ChildrenAsync(int id, int? page, int? pageSize)
    {
        var scope = dal.GetCurrentEntityScope();
        await using var db = dal.GetContext();
        await LoadVisibleAsync(db, scope, id, tracked: false);
        var children = InScope(db.Entities.AsNoTracking(), scope).Where(e => e.Parent == id).OrderBy(e => e.Id);
        return await PageAsync(children, page, pageSize, scope);
    }

    public async Task<IReadOnlyList<SystemicEntityType>> TypesAsync()
    {
        var configuration = await entities.GetEntitiesConfigurationAsync();
        return configuration.Definitions.OrderBy(d => d.Key, StringComparer.Ordinal).Select(d =>
        {
            var guarded = EntityPropertyPolicy.ProtectedDefinitions.Contains(d.Key);
            var keys = d.Value.Properties.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
            return new SystemicEntityType(d.Key, d.Value.IsRoot, d.Value.AllowedChildren ?? [],
                guarded ? [] : keys.Where(k => EntityPropertyPolicy.Screen(k, null) is null).ToList(),
                guarded ? [] : keys.Where(EntityPropertyPolicy.EditableEntityProperties.ContainsKey).ToList(),
                IsCreatable(d.Key, d.Value));
        }).ToList();
    }

    public async Task<SystemicEntityDetail> CreateAsync(int actorUserId, JsonElement body)
    {
        var fields = SystemicBody.Parse(body, CreateFields);
        var typeName = fields.Text("type", 100, required: true)!;
        var parentId = fields.Int("parentId", 1, int.MaxValue);
        var configuration = await entities.GetEntitiesConfigurationAsync();

        if (!configuration.Definitions.TryGetValue(typeName, out var definition))
            throw SystemicRequestException.InvalidField("type", "names no entity type (see /Systemic/v1/Entities/Types)");
        if (!IsCreatable(typeName, definition))
            throw new SystemicRequestException(400, "type_not_creatable",
                $"An entity of type '{typeName}' is not created through this API. Nothing was written.");

        // Scope before existence (S77 D6, the T282 rule): an id outside the scope is refused alike whether or not it
        // exists, so ids cannot be probed. A root belongs to no subtree, so only a global caller may create one.
        var scope = dal.GetCurrentEntityScope();
        if (parentId is null ? !scope.IsUnrestricted : !scope.Allows(parentId)) throw SystemicRequestException.OutsideScope();

        var values = WritableValues(fields, typeName, definition);
        if (definition.Properties.Where(p => !p.Value.Nullable).Select(p => p.Key).FirstOrDefault(k => !values.ContainsKey(k))
            is { } missing)
            throw SystemicRequestException.InvalidField(missing, $"is required for an entity of type '{typeName}'");

        await using var db = dal.GetContext();
        if (parentId is { } pid)
        {
            var parent = await db.Entities.AsNoTracking().FirstOrDefaultAsync(e => e.Id == pid)
                         ?? throw new SystemicRequestException(400, "parent_not_found",
                             "The parent entity does not exist. Nothing was written.");
            var allowed = configuration.Definitions.TryGetValue(parent.DefinitionName, out var parentDefinition)
                          && (parentDefinition.AllowedChildren ?? []).Contains(typeName, StringComparer.Ordinal);
            if (!allowed)
                throw new SystemicRequestException(400, "type_not_allowed_here",
                    $"An entity of type '{typeName}' cannot be placed under a '{parent.DefinitionName}'. Nothing was written.");
        }
        else if (!definition.IsRoot)
            throw new SystemicRequestException(400, "type_not_allowed_here",
                $"An entity of type '{typeName}' needs a parent. Nothing was written.");

        // Local time, as every other writer of the entity map stores it (EntitiesService.CreateInstance).
        var now = DateTime.Now;
        var entity = new Entity
        {
            DefinitionName = typeName, DefinitionVersion = configuration.Version, Parent = parentId, Status = "active",
            Created = now, Updated = now, CreatedBy = actorUserId, UpdatedBy = actorUserId
        };
        // One save, so the entity never exists without its required properties; the rows' labels name the new id after.
        foreach (var (key, value) in values)
            entity.EntitiesProperties.Add(new EntitiesProperty { Type = key, Value = value, OldValue = "", Name = key });
        db.Entities.Add(entity);
        await db.SaveChangesAsync();
        foreach (var row in entity.EntitiesProperties) row.Name = $"{row.Type}-{entity.Id}";
        await db.SaveChangesAsync();

        return Project(await LoadAsync(db, entity.Id, tracked: false) ?? entity, scope);
    }

    public async Task<SystemicEntityDetail> UpdateAsync(int actorUserId, int id, string? ifMatch, JsonElement body)
    {
        var fields = SystemicBody.Parse(body, EntityPropertyPolicy.EditableEntityProperties.Keys.ToList());
        var scope = dal.GetCurrentEntityScope();
        await using var db = dal.GetContext();
        var entity = await LoadVisibleAsync(db, scope, id, tracked: true);

        if (EntityPropertyPolicy.ProtectedDefinitions.Contains(entity.DefinitionName))
            throw new SystemicRequestException(403, "entity_protected",
                "A person's record is personal data and is edited only by a user. Nothing was written.");
        SystemicEtag.Require(ifMatch, Project(entity, scope).Etag);
        if (fields.Names.Count == 0) throw SystemicRequestException.InvalidBody("The body changes nothing. Nothing was written.");

        var configuration = await entities.GetEntitiesConfigurationAsync();
        var definition = configuration.Definitions.GetValueOrDefault(entity.DefinitionName)
                         ?? throw new SystemicRequestException(409, "type_not_configured",
                             "This entity's type is no longer in the entity configuration. Nothing was written.");
        var values = WritableValues(fields, entity.DefinitionName, definition);

        foreach (var (key, value) in values)
        {
            var rows = entity.EntitiesProperties.Where(p => p.Type == key).ToList();
            if (rows.Count > 1)
                throw new SystemicRequestException(400, "multi_valued",
                    $"The field '{key}' holds several values on this entity; a user resolves it. Nothing was written.");
            if (rows.Count == 1 && EntityPropertyPolicy.Screen(key, rows[0].Value) is not null)
                throw new SystemicRequestException(400, "value_withheld",
                    $"The current '{key}' is withheld from this API, so it is not changed through it. Nothing was written.");
        }

        var changed = false;
        foreach (var (key, value) in values)
        {
            var row = entity.EntitiesProperties.SingleOrDefault(p => p.Type == key);
            if (row is null)
            {
                entity.EntitiesProperties.Add(new EntitiesProperty
                    { Entity = entity.Id, Type = key, Value = value, OldValue = "", Name = $"{key}-{entity.Id}" });
                changed = true;
            }
            else if (!string.Equals(row.Value, value, StringComparison.Ordinal))
            {
                row.OldValue = row.Value;
                row.Value = value;
                changed = true;
            }
        }

        entity.UpdatedBy = actorUserId;
        await db.SaveChangesAsync();

        // `Updated` belongs to the store (ON UPDATE CURRENT_TIMESTAMP; EF never writes it), which moves it only when another
        // column of the row changes, and a property edit by the actor who last edited changes none: bump it, so updatedSince
        // sees the change, then answer what is stored, so the tag is the next read's (T594). Parameterised; MariaDB only.
        if (changed && db.Database.IsRelational())
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE entities SET Updated = CURRENT_TIMESTAMP() WHERE Id = {entity.Id}");
        await db.Entry(entity).ReloadAsync();
        return Project(entity, scope);
    }

    /// <summary>Creatable by a token: not excluded, and every property the type requires is one a token may write.</summary>
    private static bool IsCreatable(string name, EntityDefinition definition) =>
        !NotCreatable.Contains(name) && !EntityPropertyPolicy.ProtectedDefinitions.Contains(name) &&
        definition.Properties.Where(p => !p.Value.Nullable).All(p => EntityPropertyPolicy.EditableEntityProperties.ContainsKey(p.Key));

    /// <summary>The body's writable fields, each one the type has, validated as text within the tighter of the two limits.</summary>
    private static Dictionary<string, string> WritableValues(SystemicBody fields, string typeName, EntityDefinition definition)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, limit) in EntityPropertyPolicy.EditableEntityProperties)
        {
            if (!fields.Has(key)) continue;
            if (!definition.Properties.TryGetValue(key, out var property))
                throw SystemicRequestException.InvalidField(key, $"is not a property of an entity of type '{typeName}'");
            var max = property.MaxSize > 0 ? Math.Min(limit, property.MaxSize) : limit;
            values[key] = fields.Text(key, max, required: !property.Nullable, allowEmpty: property.Nullable)!;
        }
        return values;
    }

    private static IQueryable<Entity> InScope(IQueryable<Entity> query, EntityScope scope)
    {
        if (scope.IsUnrestricted) return query;
        var ids = scope.EntityIds.ToArray();
        return query.Where(e => ids.Contains(e.Id));
    }

    private static async Task<Entity?> LoadAsync(AuditableContext db, int id, bool tracked)
    {
        var entities = tracked ? db.Entities : db.Entities.AsNoTracking();
        return await entities.Include(e => e.EntitiesProperties).FirstOrDefaultAsync(e => e.Id == id);
    }

    /// <summary>The entity, or 404 — the same answer for one outside the scope as for one that does not exist.</summary>
    private static async Task<Entity> LoadVisibleAsync(AuditableContext db, EntityScope scope, int id, bool tracked) =>
        (scope.Allows(id) ? await LoadAsync(db, id, tracked) : null) ?? throw SystemicRequestException.NotFound("entity");

    private static async Task<SystemicPage<SystemicEntitySummary>> PageAsync(IOrderedQueryable<Entity> query, int? page,
        int? pageSize, EntityScope scope)
    {
        var (number, size) = SystemicPaging.Clamp(page, pageSize);
        var total = await query.CountAsync();
        var rows = await query.Skip((number - 1) * size).Take(size).Include(e => e.EntitiesProperties).ToListAsync();
        var items = rows.Select(e => Project(e, scope).Summary).ToList();
        return new SystemicPage<SystemicEntitySummary>(items, total, number, size, (long)number * size < total);
    }

    /// <summary>
    /// The DTO of one entity. A person's properties are all withheld (Q13), its name kept in the summary; any other
    /// entity's go through <see cref="EntityPropertyPolicy.Screen"/>, and a reference to an entity outside the scope is
    /// withheld too. The tag hashes only what is returned.
    /// </summary>
    internal static SystemicEntityDetail Project(Entity entity, EntityScope scope)
    {
        var rows = entity.EntitiesProperties.OrderBy(p => p.Type, StringComparer.Ordinal).ThenBy(p => p.Id).ToList();
        var nameRow = rows.FirstOrDefault(p => p.Type == "name");
        var name = nameRow is not null && EntityPropertyPolicy.Screen("name", nameRow.Value) is null ? nameRow.Value : null;
        var parentId = entity.Parent is { } parent && scope.Allows(parent) ? parent : (int?)null;

        int personal = 0, secret = 0, undeclared = 0, outside = 0;
        var properties = new List<SystemicEntityProperty>();
        var guarded = EntityPropertyPolicy.ProtectedDefinitions.Contains(entity.DefinitionName);
        foreach (var row in rows)
        {
            if (guarded)
            {
                if (row != nameRow) personal++;
                continue;
            }

            switch (EntityPropertyPolicy.Screen(row.Type, row.Value))
            {
                case EntityPropertyWithheld.Personal: personal++; continue;
                case EntityPropertyWithheld.Secret: secret++; continue;
                case EntityPropertyWithheld.Undeclared: undeclared++; continue;
            }

            if (EntityPropertyPolicy.EntityReferenceProperties.Contains(row.Type) &&
                int.TryParse(row.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var referenced) &&
                !scope.Allows(referenced))
            {
                outside++;
                continue;
            }

            properties.Add(new SystemicEntityProperty(row.Type, row.Value));
        }

        var withheld = new SystemicWithheldCounts(personal, secret, undeclared, outside);
        var etag = SystemicEtag.Compute(entity.Id, entity.DefinitionName, name, entity.Status, parentId, entity.Created,
            entity.Updated, properties, withheld);
        var summary = new SystemicEntitySummary(entity.Id, entity.DefinitionName, name, entity.Status, parentId,
            entity.Created, entity.Updated, etag);
        return new SystemicEntityDetail(summary, properties, withheld, etag);
    }
}
