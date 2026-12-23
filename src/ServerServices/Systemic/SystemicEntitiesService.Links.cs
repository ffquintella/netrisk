using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using DAL.Context;
using DAL.Entities;
using Microsoft.EntityFrameworkCore;
using Model.Systemic;
using SharedServices.DataPolicy;

namespace ServerServices.Systemic;

/// <summary>
/// T686, T687 (S82 D4): an entity's responsible people and application links, under <c>entities:links</c>. The rules are
/// the agent tools' (<see cref="EntityLinkRules"/>, T685); the routes are idempotent set operations, so the tag moves only
/// when the set does, and a reference the caller cannot see is counted, kept and never shown.
/// </summary>
public sealed partial class SystemicEntitiesService
{
    /// <summary>What a link route reads: the shared family, its body field and query parameter, and the target's noun.</summary>
    private sealed record LinkRoute(EntityLinkFamily Family, string BodyField, string QueryParameter, string Noun);

    private static readonly IReadOnlyDictionary<SystemicLinkKind, LinkRoute> LinkRoutes =
        new Dictionary<SystemicLinkKind, LinkRoute>
        {
            [SystemicLinkKind.Responsible] = new(EntityLinkRules.Responsible, "personIds", "personId", "person"),
            [SystemicLinkKind.Applications] = new(EntityLinkRules.Applications, "applicationIds", "applicationId", "application")
        };

    public const string LinkAdded = "added";
    public const string LinkAlreadyLinked = "already_linked";
    public const string LinkRemoved = "removed";
    public const string LinkNotLinked = "not_linked";

    /// <summary>The longest query value read as an id: <see cref="int.MaxValue"/> has ten digits.</summary>
    private const int IdLength = 10;

    public async Task<SystemicEntityDetail> AddLinksAsync(int actorUserId, int id, SystemicLinkKind kind, string? ifMatch,
        JsonElement body)
    {
        var route = LinkRoutes[kind];
        var ids = SystemicBody.Parse(body, [route.BodyField]).Ids(route.BodyField, route.Family.MaxPerCall);
        if (route.Family.RefusesSelf && ids.Contains(id))
            throw SystemicRequestException.InvalidField(route.BodyField, "names the entity itself; an entity is never linked to itself");
        return await ChangeLinksAsync(actorUserId, id, route, ifMatch, ids, add: true);
    }

    public async Task<SystemicEntityDetail> RemoveLinksAsync(int actorUserId, int id, SystemicLinkKind kind, string? ifMatch,
        IReadOnlyList<string>? ids)
    {
        var route = LinkRoutes[kind];
        var parsed = QueryIds(route, ids ?? []);
        if (route.Family.RefusesSelf && parsed.Contains(id))
            throw SystemicRequestException.InvalidParameter(route.QueryParameter,
                "names the entity itself; an entity is never linked to itself. Nothing was written");
        return await ChangeLinksAsync(actorUserId, id, route, ifMatch, parsed, add: false);
    }

    /// <summary>1 to the family's maximum repeated values, each the digits of an id from 1, kept once in the order given.</summary>
    private static List<int> QueryIds(LinkRoute route, IReadOnlyList<string> values)
    {
        var max = route.Family.MaxPerCall;
        if (values.Count < 1 || values.Count > max)
            throw SystemicRequestException.InvalidParameter(route.QueryParameter,
                $"must be given 1 to {max} times, one id each. Nothing was written");
        var ids = new List<int>(values.Count);
        foreach (var value in values)
        {
            if (value is not { Length: > 0 and <= IdLength }
                || !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed < 1)
                throw SystemicRequestException.InvalidParameter(route.QueryParameter,
                    "must be a whole number from 1. Nothing was written");
            if (!ids.Contains(parsed)) ids.Add(parsed);
        }
        return ids;
    }

    /// <summary>
    /// Both verbs, in the order every write of this API checks (S77 D6): the entity (404 outside the scope, 403 for a
    /// person's record), the type's one link property (400 <c>links_not_supported</c>), <c>If-Match</c> (428, 412), each
    /// target's scope before its existence (403) and its type (400 <c>wrong_type</c>), then the total (409
    /// <c>limit_exceeded</c>) or a required property left empty (409 <c>required_property</c>). Nothing changes: no write.
    /// </summary>
    private async Task<SystemicEntityDetail> ChangeLinksAsync(int actorUserId, int id, LinkRoute route, string? ifMatch,
        IReadOnlyList<int> ids, bool add)
    {
        var configuration = await entities.GetEntitiesConfigurationAsync();
        var scope = dal.GetCurrentEntityScope();
        await using var db = dal.GetContext();
        var entity = await LoadVisibleAsync(db, scope, id, tracked: true);
        RefuseProtected(entity);

        var property = EntityLinkRules.Resolve(route.Family, configuration, entity.DefinitionName);
        if (property.Status == EntityLinkPropertyStatus.TypeNotConfigured)
            throw new SystemicRequestException(409, "type_not_configured",
                "This entity's type is no longer in the entity configuration. Nothing was written.");
        if (property.Status != EntityLinkPropertyStatus.Found)
            throw new SystemicRequestException(400, "links_not_supported",
                $"The entity configuration gives an entity of type '{entity.DefinitionName}' no single {route.Noun} link " +
                "this API writes. Nothing was written.");
        var key = property.Key!;

        var tags = await TagsOfAsync(db, id);
        SystemicEtag.Require(ifMatch, Project(entity, scope, tags).Etag);

        // Scope before existence (S77 D6): an id outside the scope is refused alike whether or not it exists.
        if (ids.Any(target => !scope.Allows(target))) throw SystemicRequestException.OutsideScope();
        var types = await db.Entities.AsNoTracking().Where(e => ids.Contains(e.Id))
            .Select(e => new { e.Id, e.DefinitionName }).ToDictionaryAsync(e => e.Id, e => e.DefinitionName);
        if (ids.FirstOrDefault(target => types.GetValueOrDefault(target) != route.Family.TargetDefinition) is var wrong and > 0)
            throw new SystemicRequestException(400, "wrong_type",
                $"The id {wrong.ToString(CultureInfo.InvariantCulture)} names no {route.Noun}. Nothing was written.");

        var rows = entity.EntitiesProperties.Where(p => p.Type == key).ToList();
        var held = EntityLinkRules.References(rows.Select(r => r.Value)).ToHashSet();
        var changed = add ? ids.Where(target => !held.Contains(target)).ToList() : ids.Where(held.Contains).ToList();

        if (add && EntityLinkRules.ExceedsTotal(route.Family, held.Count, changed.Count))
            throw new SystemicRequestException(409, "limit_exceeded",
                $"An entity holds at most {route.Family.MaxTotal} in '{key}', counting any this caller cannot see. " +
                "Nothing was written.");
        if (!add && changed.Count > 0
                 && EntityLinkRules.LeavesRequiredEmpty(property.Definition!.Properties[key], rows.Select(r => r.Value), changed))
            throw new SystemicRequestException(409, "required_property",
                $"The entity configuration requires '{key}', and this would leave it empty. Nothing was written.");

        if (changed.Count > 0)
        {
            if (add)
                foreach (var target in changed)
                    entity.EntitiesProperties.Add(new EntitiesProperty
                    {
                        Entity = entity.Id, Type = key, Value = target.ToString(CultureInfo.InvariantCulture), OldValue = "",
                        // As the Entities screen names a multi-select value.
                        Name = $"{key}-{entity.Id.ToString(CultureInfo.InvariantCulture)}-{target.ToString(CultureInfo.InvariantCulture)}"
                    });
            else
                db.EntitiesProperties.RemoveRange(rows.Where(r => EntityLinkRules.ReferenceId(r.Value) is { } value
                                                                 && changed.Contains(value)));
            entity.UpdatedBy = actorUserId;
            await db.SaveChangesAsync();
            await StampUpdatedAsync(db, entity.Id);
        }

        var stored = changed.Count > 0 ? await LoadAsync(db, entity.Id, tracked: false) ?? entity : entity;
        var detail = Project(stored, scope, tags, property.Definition);
        var items = await LinkItemsAsync(db, scope, route, ids, add, changed);
        return detail with { Links = new SystemicLinkChange(key, items) };
    }

    /// <summary>
    /// Each id named, once, with its shown name and what the call did. A person's namesakes are counted among the people
    /// the caller sees (<see cref="EntityLinkRules.NameKey"/>); the hint is the unit the record sits under, when visible.
    /// </summary>
    private static async Task<List<SystemicLinkItem>> LinkItemsAsync(AuditableContext db, EntityScope scope, LinkRoute route,
        IReadOnlyList<int> ids, bool add, IReadOnlyCollection<int> changed)
    {
        var names = await NamesAsync(db.Entities.AsNoTracking().Where(e => ids.Contains(e.Id)));
        var hints = new Dictionary<int, string>();
        if (route.Family.TargetDefinition == EntityLinkRules.PersonDefinition)
        {
            var people = await InScope(db.Entities.AsNoTracking(), scope)
                .Where(e => e.DefinitionName == EntityLinkRules.PersonDefinition)
                .Select(e => new
                {
                    e.Id, e.Parent,
                    Name = e.EntitiesProperties.Where(p => p.Type == "name").OrderBy(p => p.Id).Select(p => p.Value).FirstOrDefault()
                })
                .ToListAsync();
            var shown = people.Where(p => Shown(p.Name) is not null).ToList();
            var counts = EntityLinkRules.HomonymCounts(shown.Select(p => (p.Id, EntityLinkRules.NameKey(p.Name))));
            var namesakes = shown.Where(p => ids.Contains(p.Id) && EntityLinkRules.IsHomonym(counts, EntityLinkRules.NameKey(p.Name))
                                             && p.Parent is { } parent && scope.Allows(parent)).ToList();
            var parentIds = namesakes.Select(p => p.Parent!.Value).Distinct().ToList();
            var parents = await NamesAsync(db.Entities.AsNoTracking().Where(e => parentIds.Contains(e.Id)));
            foreach (var person in namesakes)
                if (parents.GetValueOrDefault(person.Parent!.Value) is { } unit)
                    hints[person.Id] = unit;
        }

        return ids.Select(target => new SystemicLinkItem(target, names.GetValueOrDefault(target),
            add ? changed.Contains(target) ? LinkAdded : LinkAlreadyLinked
                : changed.Contains(target) ? LinkRemoved : LinkNotLinked,
            hints.GetValueOrDefault(target))).ToList();
    }

    /// <summary>The shown name of each entity in <paramref name="query"/>: its first name row by id, unless the policy withholds it.</summary>
    private static async Task<Dictionary<int, string>> NamesAsync(IQueryable<Entity> query)
    {
        var rows = await query.Select(e => new
        {
            e.Id, Name = e.EntitiesProperties.Where(p => p.Type == "name").OrderBy(p => p.Id).Select(p => p.Value).FirstOrDefault()
        }).ToListAsync();
        return rows.Where(r => Shown(r.Name) is not null).ToDictionary(r => r.Id, r => r.Name!);
    }

    private static string? Shown(string? name) =>
        name is not null && EntityPropertyPolicy.Screen("name", name) is null ? name : null;
}
