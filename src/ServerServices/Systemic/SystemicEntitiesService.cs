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
public sealed partial class SystemicEntitiesService(IDalService dal, IEntitiesService entities) : ISystemicEntitiesService
{
    private static readonly string[] IdentityFields = [SystemicExternalIdentity.ProviderField, SystemicExternalIdentity.IdField];

    private static readonly string[] PlacementFields = ["type", "parentId"];

    /// <summary>The body fields that are not entity properties: placement, identity, and the tags (T689).</summary>
    private static readonly IReadOnlySet<string> NotProperties =
        new HashSet<string>([.. PlacementFields, .. IdentityFields, SystemicTags.Field], StringComparer.Ordinal);

    /// <summary>
    /// Every key the configuration lets a token write on some type (T684): a body naming any other is 400
    /// <c>unknown_field</c> before its type is read, and one this type does not take is 400 <c>invalid_field</c>.
    /// </summary>
    private static IEnumerable<string> WritableKeys(EntitiesConfiguration configuration) =>
        configuration.Definitions.SelectMany(d => EntityPropertyPolicy.TokenWritableProperties(d.Key, d.Value))
            .Select(p => p.Key).Distinct(StringComparer.Ordinal);

    private static string[] CreateFields(EntitiesConfiguration configuration) =>
        [.. PlacementFields, .. WritableKeys(configuration), .. IdentityFields, SystemicTags.Field];

    private static string[] UpdateFields(EntitiesConfiguration configuration) =>
        [.. WritableKeys(configuration), .. IdentityFields, SystemicTags.Field];

    /// <summary>How a value of one kind is read from a body, and whether a stored value already holds it.</summary>
    private sealed record ValueKind(Func<SystemicBody, TokenWritableProperty, EntityType, string> Read,
        Func<string?, string, bool> Holds);

    private sealed record PropertyWrite(string Value, ValueKind Kind);

    /// <summary>
    /// One reader per kind <see cref="EntityPropertyPolicy.TokenWritableProperties"/> reports (T684), never one per type.
    /// A flag is stored as the desktop's form saves it (<c>true</c>/<c>false</c>); one stored as its default (<c>True</c>)
    /// already holds <c>true</c>, so a register's run does not rewrite it. Text keeps the property's one-line rule and a URL
    /// (T692) is read by <see cref="SystemicBody.Url"/>; both compare as stored, byte for byte.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, ValueKind> Kinds = new Dictionary<string, ValueKind>(StringComparer.Ordinal)
    {
        [EntityPropertyPolicy.TextKind] = new(
            (body, target, property) => body.Text(target.Key, target.MaxLength!.Value, required: !property.Nullable,
                allowEmpty: property.Nullable, singleLine: target.SingleLine)!,
            (stored, value) => string.Equals(stored, value, StringComparison.Ordinal)),
        [EntityPropertyPolicy.UrlKind] = new(
            (body, target, property) =>
                body.Url(target.Key, target.MaxLength!.Value, allowEmpty: property.Nullable) ??
                throw SystemicRequestException.InvalidField(target.Key, "is required"),
            (stored, value) => string.Equals(stored, value, StringComparison.Ordinal)),
        [EntityPropertyPolicy.BooleanKind] = new(
            (body, target, _) => body.Boolean(target.Key) == true ? "true" : "false",
            (stored, value) => bool.TryParse(stored?.Trim(), out var held) && held == bool.Parse(value))
    };

    /// <summary>The unique index on the pair; MariaDB names it in the 1062 the loser of two racing creates gets.</summary>
    private const string IdentityIndex = "uq_entities_external_provider_external_id";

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
        var identity = SystemicExternalIdentity.FromQuery(query.ExternalProvider, query.ExternalId);
        var tags = SystemicTags.FromQuery(query.Tags);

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
        // Exact (S82 D1.4): the columns compare byte for byte, as this does. A match outside the scope is an empty page.
        if (identity is var (provider, externalId))
            visible = visible.Where(e => e.ExternalProvider == provider && e.ExternalId == externalId);
        if (text is not null)
            visible = visible.Where(e => (e.EntitiesProperties.Where(p => p.Type == "name").OrderBy(p => p.Id)
                .Select(p => p.Value).FirstOrDefault() ?? "").ToLower().Contains(text));
        // AND, exact (T689, S82 D6): only the tags an entity in the scope carries are read, never the table's others.
        visible = await CarryingAsync(db, visible, tags);

        var ordered = order(visible);
        if (text is null && !string.Equals(sort, "name", StringComparison.OrdinalIgnoreCase))
            return await PageAsync(db, ordered, query.Page, query.PageSize, scope);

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
        var tags = await TagsOfAsync(db, slice);
        var items = slice.Where(rows.ContainsKey).Select(id => Project(rows[id], scope, tags.GetValueOrDefault(id) ?? []).Summary)
            .ToList();
        return new SystemicPage<SystemicEntitySummary>(items, ids.Count, number, size, (long)number * size < ids.Count);
    }

    public async Task<SystemicEntityDetail> GetAsync(int id)
    {
        var scope = dal.GetCurrentEntityScope();
        await using var db = dal.GetContext();
        var entity = await LoadVisibleAsync(db, scope, id, tracked: false);
        return Project(entity, scope, await TagsOfAsync(db, id), await DefinitionOfAsync(entity));
    }

    public async Task<SystemicPage<SystemicEntitySummary>> ChildrenAsync(int id, int? page, int? pageSize)
    {
        var scope = dal.GetCurrentEntityScope();
        await using var db = dal.GetContext();
        await LoadVisibleAsync(db, scope, id, tracked: false);
        var children = InScope(db.Entities.AsNoTracking(), scope).Where(e => e.Parent == id).OrderBy(e => e.Id);
        return await PageAsync(db, children, page, pageSize, scope);
    }

    public async Task<IReadOnlyList<SystemicEntityType>> TypesAsync()
    {
        var configuration = await entities.GetEntitiesConfigurationAsync();
        return configuration.Definitions.OrderBy(d => d.Key, StringComparer.Ordinal).Select(d =>
        {
            var guarded = EntityPropertyPolicy.ProtectedDefinitions.Contains(d.Key);
            var keys = d.Value.Properties.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
            // A person's record has none: the policy's floor, whatever the configuration flags.
            var writable = EntityPropertyPolicy.TokenWritableProperties(d.Key, d.Value);
            return new SystemicEntityType(d.Key, d.Value.IsRoot, d.Value.AllowedChildren ?? [],
                guarded ? [] : keys.Where(k => EntityPropertyPolicy.Screen(k, null) is null).ToList(),
                writable.Select(p => p.Key).ToList(),
                EntityTokenCreationPolicy.IsCreatable(d.Key, d.Value),
                writable.Select(p => new SystemicWritableProperty(p.Key, p.Kind, p.MaxLength, p.SingleLine)).ToList());
        }).ToList();
    }

    public async Task<SystemicEntityDetail> CreateAsync(int actorUserId, JsonElement body)
    {
        var configuration = await entities.GetEntitiesConfigurationAsync();
        var fields = SystemicBody.Parse(body, CreateFields(configuration));
        var identity = SystemicExternalIdentity.FromBody(fields);
        SystemicExternalIdentity.RefuseReserved(identity.Provider);
        SystemicTags.FromBody(fields);
        return await CreateCoreAsync(actorUserId, configuration, fields, identity.Provider, identity.Id);
    }

    /// <summary>
    /// A new entity from a <c>POST</c> body, with the external identity given (both or neither, already validated). The
    /// parent's scope is checked before its existence, and the identity's before the insert: a pair another entity holds
    /// is 409 <c>already_exists</c>, naming that entity only when the caller may see it. The tags (T689) are planned, and
    /// the cap on new ones checked, before anything is written; their links are written with the property labels.
    /// </summary>
    private async Task<SystemicEntityDetail> CreateCoreAsync(int actorUserId, EntitiesConfiguration configuration,
        SystemicBody fields, string? externalProvider, string? externalId)
    {
        var typeName = fields.Text("type", 100, required: true)!;
        var parentId = fields.Int("parentId", 1, int.MaxValue);

        if (!configuration.Definitions.TryGetValue(typeName, out var definition))
            throw SystemicRequestException.InvalidField("type", "names no entity type (see /Systemic/v1/Entities/Types)");
        if (!EntityTokenCreationPolicy.IsCreatable(typeName, definition))
            throw new SystemicRequestException(400, "type_not_creatable",
                $"An entity of type '{typeName}' is not created through this API. Nothing was written.");

        // Scope before existence (S77 D6, the T282 rule): an id outside the scope is refused alike whether or not it
        // exists, so ids cannot be probed. A root belongs to no subtree, so only a global caller may create one.
        var scope = dal.GetCurrentEntityScope();
        if (parentId is null ? !scope.IsUnrestricted : !scope.Allows(parentId)) throw SystemicRequestException.OutsideScope();

        var values = WritableValues(fields, typeName, definition).ToDictionary(w => w.Key, w => w.Value.Value);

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

        FillRequired(values, typeName, definition, parentId);

        if (externalProvider is not null && await IdentityHolderAsync(db, externalProvider, externalId!) is { } holder)
            throw AlreadyExists(holder, scope);
        var tagPlan = SystemicTags.FromBody(fields) is { Count: > 0 } named ? await PlanTagsAsync(db, named) : null;
        var tagIds = tagPlan is null ? [] : await CreateMissingTagsAsync(tagPlan);

        // Local time, as every other writer of the entity map stores it (EntitiesService.CreateInstance).
        var now = DateTime.Now;
        var entity = new Entity
        {
            DefinitionName = typeName, DefinitionVersion = configuration.Version, Parent = parentId, Status = "active",
            Created = now, Updated = now, CreatedBy = actorUserId, UpdatedBy = actorUserId,
            ExternalProvider = externalProvider, ExternalId = externalId
        };
        // One save, so the entity never exists without its required properties; the rows' labels name the new id after.
        foreach (var (key, value) in values)
            entity.EntitiesProperties.Add(new EntitiesProperty { Type = key, Value = value, OldValue = "", Name = key });
        db.Entities.Add(entity);
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException raced) when (externalProvider is not null && IsDuplicate(raced, IdentityIndex))
        {
            // Two creates of one identity passed the check above together; the index let one in. Answer as the check would.
            await using var fresh = dal.GetContext();
            throw AlreadyExists(await IdentityHolderAsync(fresh, externalProvider, externalId!) ?? 0, scope);
        }
        foreach (var row in entity.EntitiesProperties) row.Name = $"{row.Type}-{entity.Id}";
        await ReplaceLinksAsync(db, entity.Id, tagIds);
        await db.SaveChangesAsync();

        return Project(await LoadAsync(db, entity.Id, tracked: false) ?? entity, scope, await TagsOfAsync(db, entity.Id),
            definition);
    }

    /// <summary>
    /// What a token create stores besides the body (T683, S82 D2), on the configuration's word alone: the parent's id in
    /// every <c>derivedFromParent</c> property — as the desktop's <c>"Parent"</c> default stores it, the direct parent
    /// whatever its type — and, for a required property the body left out, its literal default. A required person
    /// reference stays empty, which <see cref="EntityTokenCreationPolicy.OwnerPending"/> reports until a person assigns
    /// it. Anything else required and missing is refused; the loader keeps a token-creatable type from having one.
    /// </summary>
    private static void FillRequired(Dictionary<string, string> values, string typeName, EntityDefinition definition,
        int? parentId)
    {
        foreach (var (key, property) in definition.Properties)
        {
            if (values.ContainsKey(key)) continue;
            if (property.DerivedFromParent && parentId is { } parent)
                values[key] = parent.ToString(CultureInfo.InvariantCulture);
            else if (property.Nullable || EntityTokenCreationPolicy.IsPersonReference(property)) continue;
            else if (EntityTokenCreationPolicy.LiteralDefault(property) is { } fallback)
                values[key] = fallback;
            else
                throw SystemicRequestException.InvalidField(key, $"is required for an entity of type '{typeName}'");
        }
    }

    public async Task<SystemicEntityDetail> UpdateAsync(int actorUserId, int id, string? ifMatch, JsonElement body)
    {
        var configuration = await entities.GetEntitiesConfigurationAsync();
        var fields = SystemicBody.Parse(body, UpdateFields(configuration));
        var identity = SystemicExternalIdentity.FromBody(fields);
        SystemicTags.FromBody(fields);
        var scope = dal.GetCurrentEntityScope();
        await using var db = dal.GetContext();
        var entity = await LoadVisibleAsync(db, scope, id, tracked: true);

        RefuseProtected(entity);
        var tags = await TagsOfAsync(db, id);
        SystemicEtag.Require(ifMatch, Project(entity, scope, tags).Etag);
        if (fields.Names.Count == 0) throw SystemicRequestException.InvalidBody("The body changes nothing. Nothing was written.");

        var binding = Binding(entity, identity);
        if (binding is { } pair && await IdentityHolderAsync(db, pair.Provider, pair.Id) is { } holder)
            throw AlreadyExists(holder, scope);
        return await ApplyAsync(db, configuration, entity, tags, fields, binding, actorUserId, scope);
    }

    public async Task<SystemicUpsertResult> UpsertByExternalAsync(int actorUserId, string? provider, string? externalId,
        string? ifMatch, string? ifNoneMatch, JsonElement body)
    {
        // Everything the request alone decides, before any lookup (D1.7): the path, the headers, the body's shape.
        var (externalProvider, id) = SystemicExternalIdentity.FromPath(provider, externalId);
        SystemicExternalIdentity.RefuseReserved(externalProvider);
        var createOnly = SystemicEtag.CreateOnly(ifMatch, ifNoneMatch);
        var configuration = await entities.GetEntitiesConfigurationAsync();
        var fields = SystemicBody.Parse(body, CreateFields(configuration));
        var named = SystemicExternalIdentity.FromBody(fields);
        if (named.Given && !named.Matches(externalProvider, id))
            throw SystemicRequestException.InvalidField(named.Provider is null || named.Provider == externalProvider
                    ? SystemicExternalIdentity.IdField
                    : SystemicExternalIdentity.ProviderField,
                "must equal the identity the path names");
        SystemicTags.FromBody(fields);

        var scope = dal.GetCurrentEntityScope();
        await using var db = dal.GetContext();
        var found = await IdentityHolderAsync(db, externalProvider, id);
        if (found is null)
        {
            if (!string.IsNullOrWhiteSpace(ifMatch))
                throw new SystemicRequestException(412, "precondition_failed",
                    "No entity has this external identity, so If-Match names no version of it. Nothing was written.");
            try
            {
                return new SystemicUpsertResult(await CreateCoreAsync(actorUserId, configuration, fields, externalProvider, id), true);
            }
            catch (SystemicRequestException taken) when (taken.Error == AlreadyExistsCode)
            {
                // T694: another run created this identity between the lookup and the insert; answer as a lookup that
                // found it would, so the loser gets the 428 (or create-only 409) a replay gets.
                found = await IdentityHolderAsync(db, externalProvider, id);
                if (found is null) throw;
            }
        }
        var holder = found.Value;

        // Found outside the scope: exactly a read's answer (D1.5), whatever the headers ask. The scope is taken again
        // first when it lacks the holder, which another request may have created since it was taken (T694).
        scope = ScopeHolding(holder, scope);
        var entity = await LoadVisibleAsync(db, scope, holder, tracked: true);
        if (createOnly) throw AlreadyExists(holder, scope);
        RefuseProtected(entity);

        // 428 carries the current tag, so the caller's next request succeeds without a read in between (Q4).
        var tags = await TagsOfAsync(db, holder);
        SystemicEtag.RequireOnFound(ifMatch, Project(entity, scope, tags).Etag, "entity");

        RefuseMoveOrRetype(fields, entity, scope);
        return new SystemicUpsertResult(
            await ApplyAsync(db, configuration, entity, tags, fields, null, actorUserId, scope), false);
    }

    /// <summary>
    /// What a <c>PATCH</c> body's pair asks of a stored entity (T681, S82 D1.3, as for a host): nothing when it names none or
    /// the pair the entity holds (and an empty pair asked to stay empty), or a pair to bind onto an entity that holds none
    /// — once, and never a provider an importer writes. Any other pair, or clearing one, is 400 <c>identity_immutable</c>.
    /// </summary>
    private static (string Provider, string Id)? Binding(Entity entity, SystemicExternalIdentity.Requested identity)
    {
        var empty = string.IsNullOrEmpty(entity.ExternalProvider) && string.IsNullOrEmpty(entity.ExternalId);
        if (!identity.Given || (empty ? identity.Provider is null : identity.Matches(entity.ExternalProvider, entity.ExternalId)))
            return null;
        if (!empty || identity.Provider is null)
            throw new SystemicRequestException(400, "identity_immutable",
                "An entity's external identity is set once, when it has none, and never changed through this API. " +
                "Nothing was written.");
        SystemicExternalIdentity.RefuseReserved(identity.Provider);
        return (identity.Provider, identity.Id!);
    }

    /// <summary>
    /// The <c>PATCH</c> rules on a loaded, visible, unprotected entity whose tag was checked: binds <paramref name="binding"/>
    /// when given (its holders checked), sets only writable properties, replaces the tags when the body names them (T689;
    /// <paramref name="tags"/> is the set read for the check), and writes nothing — no row, no audit, the same tag — when
    /// nothing changes, which is what makes a repeated upsert idempotent (D1.5).
    /// </summary>
    private async Task<SystemicEntityDetail> ApplyAsync(AuditableContext db, EntitiesConfiguration configuration, Entity entity,
        IReadOnlyList<string> tags, SystemicBody fields, (string Provider, string Id)? binding, int actorUserId,
        EntityScope scope)
    {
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

        // Every refusal of the tags (pattern, conflict, the cap) comes before anything is written.
        var tagPlan = SystemicTags.FromBody(fields) is { } named ? await PlanTagsAsync(db, named) : null;
        if (tagPlan is not null && await HoldsAsync(db, entity.Id, tagPlan)) tagPlan = null;

        var changed = false;
        foreach (var (key, (value, kind)) in values)
        {
            var row = entity.EntitiesProperties.SingleOrDefault(p => p.Type == key);
            if (row is null)
            {
                entity.EntitiesProperties.Add(new EntitiesProperty
                    { Entity = entity.Id, Type = key, Value = value, OldValue = "", Name = $"{key}-{entity.Id}" });
                changed = true;
            }
            else if (!kind.Holds(row.Value, value))
            {
                row.OldValue = row.Value;
                row.Value = value;
                changed = true;
            }
        }

        if (binding is { } bound)
        {
            entity.ExternalProvider = bound.Provider;
            entity.ExternalId = bound.Id;
            changed = true;
        }

        if (tagPlan is not null)
            changed |= await ReplaceLinksAsync(db, entity.Id, await CreateMissingTagsAsync(tagPlan));

        if (!changed) return Project(entity, scope, tags, definition);

        entity.UpdatedBy = actorUserId;
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException raced) when (binding is not null && IsDuplicate(raced, IdentityIndex))
        {
            // Two writes of one pair passed the holder check together; the index let one in. Answer as the check would.
            await using var fresh = dal.GetContext();
            throw AlreadyExists(await IdentityHolderAsync(fresh, binding.Value.Provider, binding.Value.Id) ?? 0, scope);
        }
        catch (DbUpdateException raced) when (tagPlan is not null && IsDuplicate(raced, TagLinkIndex))
        {
            // Another write linked the same tag to this entity first; the entity moved under this request, as a stale
            // If-Match says. Answer so, with the version now stored (S82 review).
            await using var fresh = dal.GetContext();
            var current = await LoadAsync(fresh, entity.Id, tracked: false) ?? entity;
            throw SystemicRequestException.PreconditionFailed(
                Project(current, scope, await TagsOfAsync(fresh, entity.Id), definition).Etag);
        }

        await StampUpdatedAsync(db, entity.Id);
        await db.Entry(entity).ReloadAsync();
        return Project(entity, scope, await TagsOfAsync(db, entity.Id), definition);
    }

    /// <summary>
    /// `Updated` belongs to the store (ON UPDATE CURRENT_TIMESTAMP; EF never writes it), which moves it only when another
    /// column of the row changes, and a property edit by the actor who last edited changes none: bump it, so updatedSince
    /// sees the change; the caller then answers what is stored, so the tag is the next read's (T594). MariaDB only.
    /// </summary>
    private static async Task StampUpdatedAsync(AuditableContext db, int id)
    {
        if (db.Database.IsRelational())
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE entities SET Updated = CURRENT_TIMESTAMP() WHERE Id = {id}");
    }

    private static void RefuseProtected(Entity entity)
    {
        if (EntityPropertyPolicy.ProtectedDefinitions.Contains(entity.DefinitionName))
            throw new SystemicRequestException(403, "entity_protected",
                "A person's record is personal data and is edited only by a user. Nothing was written.");
    }

    /// <summary>
    /// An upsert's update takes the <c>POST</c> body the caller sends every time, so <c>type</c> and <c>parentId</c> are
    /// accepted when they say what is stored, and never as a change. A parent outside the scope is 403 before it is
    /// compared, so the comparison cannot confirm a hidden parent.
    /// </summary>
    private static void RefuseMoveOrRetype(SystemicBody fields, Entity entity, EntityScope scope)
    {
        if (fields.Text("type", 100) is { } type && !string.Equals(type, entity.DefinitionName, StringComparison.Ordinal))
            throw SystemicRequestException.InvalidField("type", "cannot be changed through this API");
        if (fields.Int("parentId", 1, int.MaxValue) is not { } parentId) return;
        if (!scope.Allows(parentId)) throw SystemicRequestException.OutsideScope();
        if (parentId != entity.Parent)
            throw SystemicRequestException.InvalidField("parentId", "cannot be changed through this API; a user moves an entity");
    }

    /// <summary>The id of the entity holding the pair, in or out of the scope (the map has no query filter), or null.</summary>
    private static Task<int?> IdentityHolderAsync(AuditableContext db, string provider, string externalId) =>
        db.Entities.AsNoTracking().Where(e => e.ExternalProvider == provider && e.ExternalId == externalId)
            .Select(e => (int?)e.Id).FirstOrDefaultAsync();

    /// <summary>409 <c>already_exists</c>, naming the holder only when the caller may see it.</summary>
    private SystemicRequestException AlreadyExists(int holder, EntityScope scope) =>
        new(409, AlreadyExistsCode, "An entity already has this external identity. Nothing was written.",
            id: holder > 0 && ScopeHolding(holder, scope).Allows(holder) ? holder : null);

    private const string AlreadyExistsCode = "already_exists";

    /// <summary>
    /// The scope, taken again from the database when it does not hold <paramref name="holder"/> and the host's cached tree
    /// does not know it either (T694): a request takes the scope before its lookup, through that cache, so an entity another
    /// request created since is missing from both. A holder the cache knows and the scope lacks is outside the scope — the
    /// cached verdict stands, and no reload is spent on it (S82 review). Taken again it is still the caller's scope — it
    /// holds the new entity only when that entity is in the caller's subtree.
    /// </summary>
    private EntityScope ScopeHolding(int holder, EntityScope scope) =>
        holder <= 0 || scope.Allows(holder) || dal.GetEntityTree().Contains(holder) ? scope : dal.GetCurrentEntityScopeUncached();

    /// <summary>MariaDB's duplicate-key error (1062) on <paramref name="index"/>, which it names in the message.</summary>
    private static bool IsDuplicate(DbUpdateException exception, string index)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
            if (current.Message.Contains(index, StringComparison.Ordinal))
                return true;
        return false;
    }

    /// <summary>The configuration's definition of the entity's type, or null when the type left the configuration.</summary>
    private async Task<EntityDefinition?> DefinitionOfAsync(Entity entity) =>
        (await entities.GetEntitiesConfigurationAsync()).Definitions.GetValueOrDefault(entity.DefinitionName);

    /// <summary>
    /// The body's properties, in key order, each one the configuration lets a token write on this type (T684), read by its
    /// kind within its own limit. One this type does not declare, or declares without <c>tokenWritable</c>, is 400.
    /// </summary>
    private static Dictionary<string, PropertyWrite> WritableValues(SystemicBody fields, string typeName,
        EntityDefinition definition)
    {
        var writable = EntityPropertyPolicy.TokenWritableProperties(typeName, definition)
            .ToDictionary(p => p.Key, StringComparer.Ordinal);
        var values = new Dictionary<string, PropertyWrite>(StringComparer.Ordinal);
        foreach (var key in fields.Names.Where(n => !NotProperties.Contains(n)).Order(StringComparer.Ordinal))
        {
            if (!writable.TryGetValue(key, out var target))
                throw SystemicRequestException.InvalidField(key, definition.Properties.ContainsKey(key)
                    ? $"is not written by a token on an entity of type '{typeName}'"
                    : $"is not a property of an entity of type '{typeName}'");
            var kind = Kinds[target.Kind];
            values[key] = new PropertyWrite(kind.Read(fields, target, definition.Properties[key]), kind);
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

    private static async Task<SystemicPage<SystemicEntitySummary>> PageAsync(AuditableContext db,
        IOrderedQueryable<Entity> query, int? page, int? pageSize, EntityScope scope)
    {
        var (number, size) = SystemicPaging.Clamp(page, pageSize);
        var total = await query.CountAsync();
        var rows = await query.Skip((number - 1) * size).Take(size).Include(e => e.EntitiesProperties).ToListAsync();
        var tags = await TagsOfAsync(db, rows.Select(e => e.Id));
        var items = rows.Select(e => Project(e, scope, tags.GetValueOrDefault(e.Id) ?? []).Summary).ToList();
        return new SystemicPage<SystemicEntitySummary>(items, total, number, size, (long)number * size < total);
    }

    /// <summary>
    /// The DTO of one entity. A person's properties are all withheld (Q13), its name kept in the summary; any other
    /// entity's go through <see cref="EntityPropertyPolicy.Screen"/>, and a reference to an entity outside the scope is
    /// withheld too. <paramref name="tags"/> (T689) are the entity's own, as <see cref="TagsOfAsync(AuditableContext, int)"/>
    /// reads them; a person's record shows none. The ETag hashes only what is returned, and the tags only when there are
    /// any, so an entity without them keeps the tag it had before T689. With the type's <paramref name="definition"/>, the
    /// detail says whether a required owner is pending (T683); summaries and tag checks need no definition.
    /// </summary>
    internal static SystemicEntityDetail Project(Entity entity, EntityScope scope, IReadOnlyList<string> tags,
        EntityDefinition? definition = null)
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
        IReadOnlyList<string> shownTags = guarded ? [] : SystemicTags.Normalised(tags);
        object?[] exposed =
        [
            entity.Id, entity.DefinitionName, name, entity.Status, parentId, entity.ExternalProvider, entity.ExternalId,
            entity.Created, entity.Updated, properties, withheld
        ];
        var etag = SystemicEtag.Compute(shownTags.Count == 0 ? exposed : [.. exposed, shownTags]);
        var summary = new SystemicEntitySummary(entity.Id, entity.DefinitionName, name, entity.Status, parentId,
            entity.ExternalProvider, entity.ExternalId, shownTags, entity.Created, entity.Updated, etag);
        var ownerPending = definition is not null &&
                           EntityTokenCreationPolicy.OwnerPending(entity.DefinitionName, definition, entity.EntitiesProperties);
        return new SystemicEntityDetail(summary, properties, withheld, etag, ownerPending);
    }
}
