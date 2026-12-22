using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using DAL.Entities;
using GUIClient.Agents.ReadTools;
using Model.DTO;
using Model.Entities;

namespace GUIClient.Agents.EditTools;

/// <summary>One item of a <c>create_entities</c> answer (T506): its position, the agent's own ref, what happened, the id.</summary>
/// <param name="Status">created, already_exists, created_withheld, failed or not_attempted.</param>
public sealed record AgentEntityBatchItem(int Index, string? Ref, string Status, int? EntityId, string? Version);

/// <summary>
/// The answer of <c>create_entities</c> (T506): the counts, every item by position, and the status of the creation that
/// failed when the batch stopped. Ids and versions only; no value the agent sent is echoed.
/// </summary>
/// <param name="Outcome">created, unchanged (every item already existed) or created_partially (stopped at a failure).</param>
public sealed record AgentEntityBatchResult(string Outcome, int Requested, int Created, int AlreadyExisting, int NotAttempted,
    IReadOnlyList<AgentEntityBatchItem> Items, string? FailedStatus = null, string? Message = null);

/// <summary>
/// M79 (T506–T508): <c>create_entity</c>, <c>create_entities</c>, <c>move_entity</c> and <c>delete_entity</c>, through the
/// GUI's own ClientServices calls with the user's session, so the API decides <c>entities_manage</c>, the subtree scope
/// (T241/T292), the parent cycle and the risk-context rule. The Entities screen's rules are mirrored first, so the user is
/// never asked to approve what the screen or the server would refuse. Every write waits for the user, whatever the lease.
/// </summary>
public static partial class AgentEntityTools
{
    /// <summary>The most entities one <c>create_entities</c> call may hold: one approval, every item listed.</summary>
    public const int MaxBatchItems = 200;

    /// <summary>The most entities one <c>delete_entity</c> may remove (the entity and its descendants), every one listed.</summary>
    public const int MaxDeletedEntities = 50;

    public const int RefLength = 40;
    public const int DefinitionLength = 64;

    /// <summary>A type name or a ref: an identifier, never stored as the user's text (AgentEditArgs.Identifier enforces it).</summary>
    public const string IdentifierPattern = "^[A-Za-z0-9_.-]+$";

    public const string DefinitionField = "definition";
    public const string ParentField = "parent";
    public const string DefaultsField = "defaults";
    public const string TreeField = "tree";
    public const string RisksFiledUnderField = "risks_filed_under";
    public const string BatchItemFieldPrefix = "item_";
    public const string DeletedEntityFieldPrefix = "entity_";

    /// <summary>Dialog lines (three <c>Localization*.resx</c>): what NetRisk does by itself when each change lands.</summary>
    public const string CreateSideEffectsKey = "AgentCreateEntitySideEffectsMSG";
    public const string MoveSideEffectsKey = "AgentMoveEntitySideEffectsMSG";
    public const string DeleteSideEffectsKey = "AgentDeleteEntitySideEffectsMSG";

    /// <summary>Boxes the user ticks before a deletion's Approve arms (M72 D4).</summary>
    public const string AckDeletePermanentKey = "AgentAckDeleteEntityPermanentMSG";
    public const string AckDeleteDescendantsKey = "AgentAckDeleteEntityDescendantsMSG";
    public const string AckDeleteRisksKey = "AgentAckDeleteEntityRisksMSG";

    /// <summary>The descriptive properties a new entity may carry beyond its name (the update_entity_fields set).</summary>
    private static readonly string[] OptionalTexts = { "description", "objective", "technology" };

    // GET /Risks: RequireRiskmanagement. delete_entity counts the risks filed under the subtree only for a user it admits.
    private static readonly AgentToolPermission RiskRead = AgentToolPermission.RoleOrPermission("Administrator", "riskmanagement");

    public static IEnumerable<IAgentTool> Edits(AgentEditServices s)
    {
        yield return new AgentEditTool("create_entity",
            "Create one entity of a type from NetRisk's entity configuration (e.g. organizationUnit, businessProcess, " +
            "subProcess, activity, application) under an existing parent the type is allowed under, with a name and, where the type " +
            "has them, a description, objective or technology. NetRisk fills the type's required properties as the " +
            "Entities screen does. A person's record is never created here (create_person takes the name alone); risk " +
            "context (criticality, exposure, classification), people and links stay with the user (application links: " +
            "link_entity_applications, once the entity exists). An entity " +
            "with the same type, name and parent that already exists is not created " +
            "again (outcome already_exists). The user approves every new entity on screen first.",
            AgentWritePermissions.CreateEntity,
            AgentSchema.Object(ItemProperties(withParentRef: false)),
            async (call, args, ct) =>
            {
                var world = await World.ReadAsync(s, call.Classification, ct);
                var planned = await PlanAsync(call, world, new[] { ReadItem(args, 0, withParentRef: false) }, ct);
                var item = planned[0];
                if (item.ExistingId is { } existing)
                {
                    var plan = AgentEditPlan.NewItem(AgentItemKinds.Entity, Label(item.Name), Array.Empty<AgentFieldChange>(),
                        _ => throw new InvalidOperationException("Nothing to create."));
                    plan.ReportResult(new AgentEditResult("already_exists", AgentItemKinds.Entity, existing,
                        AgentVersions.Entity(world.ById[existing]), Array.Empty<string>()));
                    return plan;
                }

                return AgentEditPlan.NewItem(AgentItemKinds.Entity, Label(item.Name), SingleChanges(world, item), async cancellation =>
                {
                    await EnsureStillAbsentAsync(s, planned);
                    var created = await s.Entities.CreateEntityAsync(item.Build(item.ParentId)) ?? throw AgentToolErrors.NoAnswerError();
                    return await ReadBackAsync(call, s, created.Id, cancellation);
                }, CreateSideEffectsKey);
            }, createsItems: true);

        yield return new AgentEditTool("create_entities",
            $"Create up to {MaxBatchItems} entities in one approval, in order: each item names its type and name and either an " +
            "existing parent (parent_id) or an earlier item of the same call (parent_ref, that item's ref), so a unit, its " +
            "processes and their activities go in one call. Every item is checked before anything is written; an item " +
            "with the same type, name and parent as an existing entity is skipped as already_exists, so the same call can " +
            "be sent again safely. The user approves the whole tree on screen first. If NetRisk refuses one creation " +
            "midway, the call stops there: the items before it exist, the answer lists each by position with its id, and " +
            "nothing is undone.",
            AgentWritePermissions.CreateEntity,
            AgentSchema.Object(("items", new JsonObject
            {
                ["type"] = "array", ["minItems"] = 1, ["maxItems"] = MaxBatchItems,
                ["description"] = "The entities, parents before children.",
                ["items"] = AgentSchema.Object(ItemProperties(withParentRef: true))
            }, true)),
            async (call, args, ct) =>
            {
                var itemArgs = args.Objects("items", 1, MaxBatchItems, AgentSchema.Object(ItemProperties(withParentRef: true)));
                var items = itemArgs.Select((a, i) => ReadItem(a, i, withParentRef: true)).ToList();
                var world = await World.ReadAsync(s, call.Classification, ct);
                var planned = await PlanAsync(call, world, items, ct);
                return BatchPlan(call, s, world, planned);
            }, createsItems: true, resultType: typeof(AgentEntityBatchResult));

        // T575 (S75 amendment): a person's record, by name only, under a unit — the one creation of a person an agent may ask.
        yield return CreatePerson(s);

        yield return new AgentEditTool("move_entity",
            "Move one entity, with everything under it, to another existing parent its type is allowed under (as the " +
            "Entities screen's parent field does). Moving to the root, a person's record and every other field stay with " +
            "the user. A parent that is the entity itself or one of its descendants is refused. The user approves every " +
            "move on screen.",
            AgentWritePermissions.MoveEntity,
            AgentSchema.Object(AgentSchema.Id("entity_id", "The entity to move."), VersionArgument(),
                AgentSchema.Id("parent_id", "The new parent: an existing entity whose type allows this one as a child.")),
            async (call, args, ct) =>
            {
                var id = args.Id("entity_id");
                var version = args.Version();
                var parentId = args.Id("parent_id");
                var world = await World.ReadAsync(s, call.Classification, ct);
                var entity = world.Find(id) ?? throw AgentToolErrors.NotFoundError("entity");
                await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(id), edit: true, ct);
                if (AgentVersions.Entity(entity) != version) throw AgentEditArgs.Stale("get_entity");
                RefuseProtected(entity.DefinitionName);
                var parent = world.Find(parentId) ?? throw AgentToolErrors.NotFoundError("parent entity");
                await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(parentId), edit: true, ct);
                RefuseProtected(parent.DefinitionName);
                var parentVersion = AgentVersions.Entity(parent);

                var changes = new List<AgentFieldChange>();
                if (entity.Parent != parentId)
                {
                    RefuseNotAllowedUnder(world, entity.DefinitionName, parent);
                    // The server refuses a cycle too (EntityWriteErrors.ParentCycle); refused here before the user is asked.
                    if (parentId == id || world.Descendants(id).Contains(parentId))
                        throw new AgentToolException(AgentToolErrors.RefusedByRule,
                            "The new parent is this entity or one of its descendants, which would close a cycle. Nothing was written.");
                    changes.Add(new AgentFieldChange(ParentField,
                        entity.Parent is { } old ? world.Describe(old) : null, world.Describe(parentId)));
                }

                return new AgentEditPlan(new AgentItemRef(AgentItemKinds.Entity, id), Label(world.NameOf(entity)), changes, "updated",
                    async cancellation =>
                    {
                        // The PUT carries the whole property set: built from a copy read now, only if nothing changed since —
                        // the entity, and the parent the user was shown (its name, its place: still no cycle).
                        var classification = FreshClassification(call);
                        var now = await World.ReadAsync(s, classification, cancellation);
                        var fresh = now.Find(id) ?? throw AgentToolErrors.NotFoundError("entity");
                        if (AgentVersions.Entity(fresh) != version || now.Find(parentId) is not { } newParent
                            || AgentVersions.Entity(newParent) != parentVersion || now.Descendants(id).Contains(parentId))
                            throw AgentEditArgs.ChangedSincePrepared("get_entity");
                        // Classified while the dialog was open: a fresh view, not the one this call loaded before asking.
                        await EnsureStillVisibleAsync(classification, new[] { id, parentId }, cancellation);
                        // As EntitiesViewModel's edit: the same properties, the new parent; nothing else changes.
                        var dto = new EntityDto
                        {
                            Id = fresh.Id, DefinitionName = fresh.DefinitionName, Status = fresh.Status, Parent = parentId,
                            EntitiesProperties = (fresh.EntitiesProperties ?? new List<EntitiesProperty>()).Select(p =>
                                new EntitiesPropertyDto { Id = p.Id, Name = p.Name, Type = p.Type, Value = p.Value }).ToList()
                        };
                        if (await s.Entities.SaveEntityAsync(dto) is null) throw AgentToolErrors.NoAnswerError();
                        var after = (await TryAsync(() => World.ReadAsync(s)))?.Find(id);
                        return after is null ? null : AgentVersions.Entity(after);
                    }, version) { SideEffectsKey = MoveSideEffectsKey };
            }, alwaysConfirms: true);

        yield return new AgentEditTool("delete_entity",
            "Delete one entity. NetRisk deletes it physically — it cannot be restored — with its properties and documents, " +
            "as the Entities screen's delete does. An entity with descendants is refused unless cascade is true; then the " +
            $"user is shown every descendant (at most {MaxDeletedEntities - 1}) and they are deleted too, deepest first. A " +
            "person's record, or a subtree holding one, stays with the user. The user approves every deletion on screen, " +
            "every time, and ticks that it is permanent.",
            AgentWritePermissions.DeleteEntity,
            AgentSchema.Object(AgentSchema.Id("entity_id", "The entity to delete."), VersionArgument(),
                AgentSchema.Flag("cascade", "True to ask the user to delete the entity's descendants with it.")),
            async (call, args, ct) =>
            {
                var id = args.Id("entity_id");
                var version = args.Version();
                var cascade = args.Flag("cascade") ?? false;
                var world = await World.ReadAsync(s, call.Classification, ct);
                var entity = world.Find(id) ?? throw AgentToolErrors.NotFoundError("entity");
                await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(id), edit: true, ct);
                if (AgentVersions.Entity(entity) != version) throw AgentEditArgs.Stale("get_entity");
                RefuseProtected(entity.DefinitionName);

                var descendants = world.Descendants(id);
                // An entity the agent cannot see is never deleted by it, nor named — nor counted: checked before anything
                // about the subtree is said.
                foreach (var d in descendants)
                    await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(d), edit: true, ct);
                if (descendants.Count > 0 && !cascade)
                    throw new AgentToolException(AgentToolErrors.RefusedByRule,
                        $"This entity has {descendants.Count} descendant(s), which NetRisk deletes with it. Nothing was written. " +
                        "To ask the user to delete the whole subtree, call again with cascade=true.");
                if (descendants.Count + 1 > MaxDeletedEntities)
                    throw new AgentToolException(AgentToolErrors.RefusedByRule,
                        $"Deleting this entity would delete {descendants.Count + 1} entities, more than the {MaxDeletedEntities} " +
                        "one approval may list. Nothing was written; ask the user to delete it in NetRisk.");
                if (descendants.Any(d => AgentEditToolCatalog.ProtectedDefinitions.Contains(world.ById[d].DefinitionName)))
                    throw new AgentToolException(AgentToolErrors.Refused,
                        "This subtree holds a person's record, which is personal data and is deleted only by the user. " +
                        "Nothing was written.");

                var subtree = descendants.Append(id).ToHashSet();
                var risks = await CountRisksAsync(call, s, subtree);
                var changes = new List<AgentFieldChange>();
                foreach (var (entityId, depth) in world.TreeOrder(id))
                    changes.Add(new AgentFieldChange(DeletedEntityFieldPrefix + entityId.ToString(CultureInfo.InvariantCulture),
                        new string(' ', depth * 2) + world.Describe(entityId) +
                        (depth == 0 ? ", under " + (entity.Parent is { } p ? world.Describe(p) : "no parent (root)") : ""), null));
                changes.Add(new AgentFieldChange(RisksFiledUnderField,
                    risks is { } n ? n.ToString(CultureInfo.InvariantCulture) : "not counted: the signed-in user cannot read risks",
                    risks is null ? null : "0 (the risks stay, without an entity)"));

                var acknowledgements = new List<string> { AckDeletePermanentKey };
                if (descendants.Count > 0) acknowledgements.Add(AckDeleteDescendantsKey);
                if (risks is > 0) acknowledgements.Add(AckDeleteRisksKey);
                var expected = subtree.ToDictionary(x => x, x => AgentVersions.Entity(world.ById[x]));
                AgentEditPlan? plan = null;
                plan = new AgentEditPlan(new AgentItemRef(AgentItemKinds.Entity, id), Label(world.NameOf(entity)), changes, "deleted",
                    async cancellation =>
                    {
                        // Only what the user saw: exactly the same entities, each unchanged (a rename moves its version), read now.
                        var classification = FreshClassification(call);
                        var fresh = await World.ReadAsync(s, classification, cancellation);
                        var nowSubtree = fresh.Find(id) is null ? new List<int>() : fresh.Descendants(id).Append(id).ToList();
                        if (nowSubtree.Count != expected.Count
                            || nowSubtree.Any(x => !expected.TryGetValue(x, out var v) || AgentVersions.Entity(fresh.ById[x]) != v))
                            throw AgentEditArgs.ChangedSincePrepared("get_entity");
                        // Classified while the dialog was open: a fresh view, not the one this call loaded before asking.
                        await EnsureStillVisibleAsync(classification, nowSubtree, cancellation);

                        // As EntitiesViewModel.DeleteSubtree: one DELETE per entity, deepest first, the entity itself last.
                        var order = fresh.TreeOrder(id).OrderByDescending(t => t.Depth).Select(t => t.Id).ToList();
                        var deleted = 0;
                        foreach (var target in order)
                        {
                            try
                            {
                                await s.Entities.DeleteAsync(target);
                                deleted++;
                            }
                            catch (Exception) when (deleted > 0)
                            {
                                // Whatever failed — a refusal, a time-out — what is gone is gone: decided by the count, not
                                // by the exception's type.
                                // Some are gone and cannot come back: name exactly those that are not, never "nothing".
                                plan!.ReportNotWritten(order.Skip(deleted)
                                    .Select(x => DeletedEntityFieldPrefix + x.ToString(CultureInfo.InvariantCulture))
                                    .Append(RisksFiledUnderField));
                                return null;
                            }
                        }
                        return null;
                    }, version)
                {
                    Deletes = true, SideEffectsKey = DeleteSideEffectsKey, AcknowledgementKeys = acknowledgements
                };
                return plan;
            }, alwaysConfirms: true);
    }

    private static (string, JsonObject, bool) VersionArgument() =>
        (AgentEditArgs.VersionArgument, new JsonObject
        {
            ["type"] = "string", ["maxLength"] = AgentEditLimits.VersionLength,
            ["description"] = "The entity's 'version' from get_entity. A stale version is refused: read again."
        }, true);

    // ---- creation: arguments, checks and the plan ----------------------------------------------------------------------

    private static (string, JsonObject, bool)[] ItemProperties(bool withParentRef)
    {
        var properties = new List<(string, JsonObject, bool)>();
        if (withParentRef)
            properties.Add(("ref", new JsonObject
            {
                ["type"] = "string", ["maxLength"] = RefLength, ["pattern"] = IdentifierPattern,
                ["description"] = "Your own name for this item, so a later item can name it as parent_ref (letters, digits, '_', '-', '.')."
            }, false));
        properties.Add((DefinitionField, new JsonObject
        {
            ["type"] = "string", ["maxLength"] = DefinitionLength, ["pattern"] = IdentifierPattern,
            ["description"] = "The entity type, a definition name from NetRisk's entity configuration (e.g. organizationUnit)."
        }, true));
        properties.Add(("name", new JsonObject
        {
            ["type"] = "string", ["maxLength"] = AgentEditLimits.TitleLength,
            ["description"] = "The name, one line. " + AgentEditToolCatalog.StoredAsUserText
        }, true));
        properties.Add(AgentSchema.OptionalId("parent_id", "An existing parent entity; its type must allow this type as a child."));
        if (withParentRef)
            properties.Add(("parent_ref", new JsonObject
            {
                ["type"] = "string", ["maxLength"] = RefLength, ["pattern"] = IdentifierPattern,
                ["description"] = "The ref of an earlier item of this call to create this one under (instead of parent_id)."
            }, false));
        foreach (var key in OptionalTexts)
            properties.Add(AgentSchema.Text(key, AgentEditToolCatalog.EditableEntityProperties[key],
                $"The {key}, where the type has one. " + AgentEditToolCatalog.StoredAsUserText));
        return properties.ToArray();
    }

    /// <summary>One item as the agent sent it, screened; nothing is looked up yet.</summary>
    private sealed record RequestedEntity(int Index, string? Ref, string Definition, string Name, int? ParentId, string? ParentRef,
        IReadOnlyList<(string Key, string Value)> Texts);

    private static RequestedEntity ReadItem(AgentEditArgs a, int index, bool withParentRef)
    {
        try
        {
            var definition = a.Identifier(DefinitionField, DefinitionLength)
                             ?? throw new AgentToolException(AgentToolErrors.Invalid, "Argument 'definition' is required. Nothing was written.");
            var name = a.Text("name", AgentEditLimits.TitleLength, required: true)!;
            if (name.Any(c => c is '\n' or '\r' or '\t'))
                throw new AgentToolException(AgentToolErrors.Invalid, "Argument 'name' must be one line. Nothing was written.");
            var parentId = a.OptionalId("parent_id");
            var parentRef = withParentRef ? a.Identifier("parent_ref", RefLength) : null;
            if (parentId is not null && parentRef is not null)
                throw new AgentToolException(AgentToolErrors.Invalid, "Give parent_id or parent_ref, not both. Nothing was written.");
            var texts = OptionalTexts
                .Select(k => (Key: k, Value: a.Text(k, AgentEditToolCatalog.EditableEntityProperties[k], allowEmpty: true)))
                .Where(t => !string.IsNullOrEmpty(t.Value)).Select(t => (t.Key, t.Value!)).ToList();
            // In a batch every item's values share one dialog row: a line break there could pass for another line of it.
            if (withParentRef && texts.FirstOrDefault(t => t.Item2.Any(c => c is '\n' or '\r')) is { Item1: { } broken })
                throw new AgentToolException(AgentToolErrors.Invalid,
                    $"Argument '{broken}' must be one line in create_entities. Nothing was written.");
            return new RequestedEntity(index, withParentRef ? a.Identifier("ref", RefLength) : null, definition, name, parentId,
                parentRef, texts);
        }
        catch (AgentToolException ex) when (withParentRef)
        {
            throw new AgentToolException(ex.Status, $"Item {index + 1}: {ex.Message}");
        }
    }

    /// <summary>One item checked against the entity map and configuration, ready to write (or already there).</summary>
    private sealed record PlannedEntity(int Index, string? Ref, string Definition, string Name, int? ParentId, int? ParentIndex,
        int Depth, int? ExistingId, IReadOnlyList<(string Key, string Value)> Texts,
        IReadOnlyList<(string Key, string Value)> Defaults, Func<int?, EntityDto> Build);

    /// <summary>
    /// Checks every item before anything is written: a known type that is not a person's record; a parent that exists, is
    /// visible to the agent and whose type allows this one (none: a root type); texts that fit the type; required
    /// properties the screen could fill; no two items alike. An item matching an existing entity is marked as there.
    /// </summary>
    private static async Task<IReadOnlyList<PlannedEntity>> PlanAsync(AgentToolCall call, World world,
        IReadOnlyList<RequestedEntity> items, CancellationToken ct)
    {
        var planned = new List<PlannedEntity>(items.Count);
        var refs = new Dictionary<string, int>(StringComparer.Ordinal);
        var seen = new HashSet<(string, string, string)>();
        foreach (var item in items)
        {
            string Where(string message) => items.Count == 1 ? message : $"Item {item.Index + 1}: {message}";
            AgentToolException Problem(string status, string message) => new(status, Where(message) + " Nothing was written.");
            async Task Visible(int entityId)
            {
                try
                {
                    await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(entityId), edit: true, ct);
                }
                catch (AgentToolException ex)
                {
                    throw new AgentToolException(ex.Status, Where(ex.Message));
                }
            }

            if (!world.Configuration.Definitions.TryGetValue(item.Definition, out var definition))
                throw Problem(AgentToolErrors.Invalid, "NetRisk's entity configuration has no such type.");
            if (AgentEditToolCatalog.ProtectedDefinitions.Contains(item.Definition))
                throw Problem(AgentToolErrors.Refused,
                    "A person's record is personal data: it is created only with create_person, which takes the name alone.");
            if (!definition.Properties.TryGetValue("name", out var nameProperty))
                throw Problem(AgentToolErrors.Invalid, "This type has no name property.");

            int? parentIndex = null;
            string? parentDefinition = null;
            if (item.ParentRef is { } parentRef)
            {
                if (!refs.TryGetValue(parentRef, out var index))
                    throw Problem(AgentToolErrors.Invalid, "parent_ref names no earlier item of this call.");
                parentIndex = index;
                parentDefinition = planned[index].Definition;
            }
            else if (item.ParentId is { } parentId)
            {
                var parent = world.Find(parentId)
                             ?? throw Problem(AgentToolErrors.NotFound, "NetRisk has no parent entity with that id visible to this user.");
                await Visible(parentId);
                if (AgentEditToolCatalog.ProtectedDefinitions.Contains(parent.DefinitionName))
                    throw Problem(AgentToolErrors.Refused, "A person's record does not take children from an agent.");
                parentDefinition = parent.DefinitionName;
            }

            if (parentDefinition is null)
            {
                // The server also refuses a root without global scope (EntityWriteErrors.RootRequiresGlobalScope).
                if (!definition.IsRoot)
                    throw Problem(AgentToolErrors.RefusedByRule, "This type is not a root type: give it a parent its type is allowed under.");
            }
            else if (!(world.Configuration.Definitions.TryGetValue(parentDefinition, out var parentType)
                       && parentType.AllowedChildren?.Contains(item.Definition) == true))
                throw Problem(AgentToolErrors.RefusedByRule,
                    "The parent's type does not allow this type as a child (the Entities screen would not offer that parent).");

            foreach (var (key, value) in item.Texts)
            {
                if (!definition.Properties.TryGetValue(key, out var property))
                    throw Problem(AgentToolErrors.Invalid, $"This type has no '{key}'.");
                if (property.MaxSize > 0 && value.Length > property.MaxSize)
                    throw Problem(AgentToolErrors.Invalid, $"'{key}' must be at most {property.MaxSize} characters for this type.");
            }
            if (nameProperty.MaxSize > 0 && item.Name.Length > nameProperty.MaxSize)
                throw Problem(AgentToolErrors.Invalid, $"'name' must be at most {nameProperty.MaxSize} characters for this type.");

            var defaults = Defaults(definition, item.Texts, parentDefinition, out var problem);
            if (problem is not null) throw Problem(AgentToolErrors.RefusedByRule, problem);

            // The parent as resolved: a ref to an item that already exists is that entity's id, like a parent_id to it.
            var resolvedParent = item.ParentId ?? (parentIndex is { } ri ? planned[ri].ExistingId : null);
            var parentKey = resolvedParent is { } rp ? "id:" + rp.ToString(CultureInfo.InvariantCulture)
                : parentIndex is { } ni ? "item:" + ni.ToString(CultureInfo.InvariantCulture) : "root";
            if (!seen.Add((item.Definition, item.Name, parentKey)))
                throw Problem(AgentToolErrors.Invalid, "An earlier item of this call has the same type, name and parent.");
            if (item.Ref is { } own && !refs.TryAdd(own, planned.Count))
                throw Problem(AgentToolErrors.Invalid, "Another item of this call already uses this ref.");

            // Idempotence: under an existing parent (given, or an earlier item that already exists), the same type and name.
            var parentRefExisting = parentIndex is { } pi ? planned[pi].ExistingId : null;
            var existingParent = item.ParentId ?? parentRefExisting;
            int? existing = null;
            if (existingParent is not null || (item.ParentId is null && item.ParentRef is null))
            {
                var matches = world.All.Where(e => e.Parent == existingParent && e.DefinitionName == item.Definition
                                                   && string.Equals(world.NameOf(e).Trim(), item.Name, StringComparison.Ordinal))
                    .ToList();
                if (matches.Count > 1)
                    throw Problem(AgentToolErrors.Invalid, "Several existing entities have this type, name and parent; ask the user which one.");
                if (matches.Count == 1)
                {
                    await Visible(matches[0].Id);
                    existing = matches[0].Id;
                }
            }

            var depth = parentIndex is { } at ? planned[at].Depth + 1 : 0;
            var name = item.Name;
            var definitionName = item.Definition;
            var texts = item.Texts;
            planned.Add(new PlannedEntity(item.Index, item.Ref, item.Definition, item.Name, item.ParentId, parentIndex, depth,
                existing, texts, defaults, newParent => new EntityDto
                {
                    Id = 0, DefinitionName = definitionName, Status = "active", Parent = newParent,
                    // EntitiesViewModel.ExecuteAddEntity: the required properties and the name, each named "<type>-<name>".
                    EntitiesProperties = new[] { ("name", name) }.Concat(texts).Concat(defaults)
                        .Select(p => new EntitiesPropertyDto
                        {
                            Type = p.Item1, Name = p.Item1 + "-" + name,
                            Value = p.Item2 == ParentIdMarker ? newParent?.ToString(CultureInfo.InvariantCulture) ?? "" : p.Item2
                        }).ToList()
                }));
        }
        return planned;
    }

    /// <summary>Stands for the new entity's parent id in <see cref="PlannedEntity.Defaults"/> until it is known.</summary>
    private const string ParentIdMarker = "\u0000parent-id";

    /// <summary>
    /// The required properties the agent did not give, as <c>EntitiesViewModel.ExecuteAddEntity</c> fills them: the default;
    /// <c>"Parent"</c> kept as the sentinel (only with a parent); an empty reference to the parent's type set to its id. On
    /// purpose, an empty required text stays empty (the screen writes the parent's id into it). Anything else refuses.
    /// </summary>
    private static List<(string Key, string Value)> Defaults(EntityDefinition definition,
        IReadOnlyList<(string Key, string Value)> texts, string? parentDefinition, out string? problem)
    {
        problem = null;
        var defaults = new List<(string, string)>();
        foreach (var (key, property) in definition.Properties.Where(p => p.Value.Nullable == false))
        {
            if (key == "name" || texts.Any(t => t.Key == key)) continue;
            var value = property.DefaultValue;
            if (value == "Parent")
            {
                if (parentDefinition is null)
                {
                    problem = $"This type requires a parent ('{key}').";
                    return defaults;
                }
                defaults.Add((key, "Parent"));
            }
            else if (!string.IsNullOrEmpty(value)) defaults.Add((key, value));
            else if (property.Type?.StartsWith("Definition(", StringComparison.Ordinal) == true)
            {
                var referenced = property.Type["Definition(".Length..].TrimEnd(')');
                if (parentDefinition != referenced)
                {
                    problem = $"This type requires '{key}', a {referenced}: create it under a {referenced}.";
                    return defaults;
                }
                defaults.Add((key, ParentIdMarker));
            }
            else if (string.Equals(property.Type, "String", StringComparison.OrdinalIgnoreCase)) defaults.Add((key, ""));
            else
            {
                problem = $"This type requires '{key}', which only the user can set.";
                return defaults;
            }
        }
        return defaults;
    }

    private static List<AgentFieldChange> SingleChanges(World world, PlannedEntity item)
    {
        var parentLabel = item.ParentId is { } p ? world.Describe(p) : null;
        var changes = new List<AgentFieldChange>
        {
            new(DefinitionField, null, item.Definition),
            new("name", null, item.Name),
            new(ParentField, null, parentLabel ?? "no parent (root)")
        };
        changes.AddRange(item.Texts.Select(t => new AgentFieldChange(t.Key, null, t.Value)));
        changes.Add(new AgentFieldChange(DefaultsField, null, DefaultsText(item, parentLabel)));
        return changes;
    }

    /// <summary>What NetRisk sets on the new entity besides the agent's values: its status and the filled required properties.</summary>
    private static string DefaultsText(PlannedEntity item, string? parentLabel) => DefaultsText(item.Defaults, parentLabel);

    private static string DefaultsText(IReadOnlyList<(string Key, string Value)> defaults, string? parentLabel) =>
        string.Join("\n", new[] { "status: active" }.Concat(defaults.Select(d => d.Key + ": " +
            (d.Value == ParentIdMarker ? parentLabel ?? "the parent's id" : d.Value.Length == 0 ? "(empty)" : AgentWriteDisplay.Line(d.Value)))));

    private static AgentEditPlan BatchPlan(AgentToolCall call, AgentEditServices s, World world, IReadOnlyList<PlannedEntity> planned)
    {
        var toCreate = planned.Where(p => p.ExistingId is null).ToList();
        if (toCreate.Count == 0)
        {
            var unchanged = AgentEditPlan.NewItems(AgentItemKinds.Entity, "", Array.Empty<AgentFieldChange>(),
                (_, _) => throw new InvalidOperationException("Nothing to create."));
            unchanged.ReportResult(new AgentEntityBatchResult("unchanged", planned.Count, 0, planned.Count, 0,
                planned.Select(p => new AgentEntityBatchItem(p.Index + 1, p.Ref, "already_exists", p.ExistingId,
                    AgentVersions.Entity(world.ById[p.ExistingId!.Value]))).ToList(),
                Message: "Every item already exists; nothing was written."));
            return unchanged;
        }

        string ParentLabel(PlannedEntity p) => p.ParentId is { } id ? world.Describe(id)
            : p.ParentIndex is { } at ? planned[at].ExistingId is { } existing ? world.Describe(existing)
                : $"item {planned[at].Index + 1} of this call"
            : "no parent (root)";

        var changes = new List<AgentFieldChange> { new(TreeField, null, Tree(world, planned)) };
        foreach (var p in toCreate)
        {
            var text = new StringBuilder();
            text.Append(p.Definition).Append(": ").Append(p.Name).Append("\nparent: ").Append(ParentLabel(p));
            foreach (var (key, value) in p.Texts) text.Append('\n').Append(key).Append(": ").Append(value);
            text.Append('\n').Append(DefaultsText(p, ParentLabel(p)));
            changes.Add(new AgentFieldChange(BatchItemFieldPrefix + (p.Index + 1).ToString(CultureInfo.InvariantCulture), null,
                text.ToString()));
        }

        var label = $"{toCreate.Count} new, {planned.Count - toCreate.Count} already existing";
        return AgentEditPlan.NewItems(AgentItemKinds.Entity, label, changes, async (plan, ct) =>
        {
            await EnsureStillAbsentAsync(s, planned);
            var ids = planned.Select(p => p.ExistingId).ToArray();
            var created = new List<int>();
            int? failedAt = null;
            string? failedStatus = null;
            for (var i = 0; i < planned.Count; i++)
            {
                var p = planned[i];
                if (p.ExistingId is not null) continue;
                var parentId = p.ParentId ?? (p.ParentIndex is { } at ? ids[at] : null);
                try
                {
                    var entity = await s.Entities.CreateEntityAsync(p.Build(parentId)) ?? throw AgentToolErrors.NoAnswerError();
                    ids[i] = entity.Id;
                    created.Add(i);
                }
                catch (Exception ex) when (created.Count > 0)
                {
                    // A refusal or a time-out alike: what was created exists (decided by the count, not the exception).
                    // Nothing is undone: an undo would be a deletion the user never approved.
                    failedAt = i;
                    failedStatus = AgentToolErrors.From(ex).Status;
                    break;
                }
            }
            var (result, touched, audit) = await BatchResultAsync(call, s, world, planned, ids, created, failedAt, failedStatus, ct);
            plan.ReportResult(result, touched, audit);
        }, CreateSideEffectsKey);
    }

    private static async Task<(AgentEntityBatchResult Result, List<AgentItemRef> Touched, string Audit)> BatchResultAsync(
        AgentToolCall call, AgentEditServices s, World world, IReadOnlyList<PlannedEntity> planned, int?[] ids,
        IReadOnlyList<int> created, int? failedAt, string? failedStatus, CancellationToken ct)
    {
        // Read back once, with a fresh classification view: the new entities were not in the map this call loaded.
        var classification = FreshClassification(call);
        var after = await TryReadBackAsync(s, classification, ct);
        var items = new List<AgentEntityBatchItem>(planned.Count);
        var touched = new List<AgentItemRef>();
        for (var i = 0; i < planned.Count; i++)
        {
            var p = planned[i];
            if (p.ExistingId is { } existing)
            {
                items.Add(new AgentEntityBatchItem(p.Index + 1, p.Ref, "already_exists", existing, AgentVersions.Entity(world.ById[existing])));
                continue;
            }
            if (failedAt is { } stop && i >= stop)
            {
                items.Add(new AgentEntityBatchItem(p.Index + 1, p.Ref, i == stop ? "failed" : "not_attempted", null, null));
                continue;
            }
            var id = ids[i]!.Value;
            touched.Add(new AgentItemRef(AgentItemKinds.Entity, id));
            var fresh = after?.Find(id);
            var withheld = fresh is null ? classification.IsActive
                : await classification.IsExcludedAsync(AgentItemLinks.ForEntity(id), ct);
            items.Add(withheld
                ? new AgentEntityBatchItem(p.Index + 1, p.Ref, "created_withheld", null, null)
                : new AgentEntityBatchItem(p.Index + 1, p.Ref, "created", id, fresh is null ? null : AgentVersions.Entity(fresh)));
        }

        var notAttempted = failedAt is { } f ? planned.Skip(f + 1).Count(p => p.ExistingId is null) : 0;
        var result = new AgentEntityBatchResult(failedAt is null ? "created" : "created_partially", planned.Count, created.Count,
            planned.Count(p => p.ExistingId is not null), notAttempted, items, failedStatus,
            failedAt is null ? null
                : "NetRisk refused one creation, so the call stopped there. The items marked created exist and are not undone; " +
                  "fix or drop the failed item and send the call again: what exists is skipped as already_exists.");
        var createdIds = string.Join(",", created.Select(i => ids[i]!.Value.ToString(CultureInfo.InvariantCulture)));
        var audit = $"entity batch: {created.Count} created ({createdIds}), {result.AlreadyExisting} already existing" +
                    (failedAt is { } stopped ? $", stopped at item {stopped + 1} ({failedStatus})" : "");
        return (result, touched, audit);
    }

    /// <summary>
    /// Review M63 #2 for a creation: read again at the write, before anything is created. Every existing parent the user
    /// was shown must still be there, and nothing the user approved as new may have been created meanwhile.
    /// </summary>
    private static async Task EnsureStillAbsentAsync(AgentEditServices s, IReadOnlyList<PlannedEntity> planned)
    {
        var now = await World.ReadAsync(s);
        foreach (var p in planned.Where(p => p.ExistingId is null))
        {
            var parent = p.ParentId ?? (p.ParentIndex is { } at ? planned[at].ExistingId : null);
            if (parent is { } parentId && now.Find(parentId) is null
                || p.ParentIndex is { } i && planned[i].ExistingId is { } existing && now.Find(existing) is null)
                throw AgentEditArgs.ChangedSincePrepared("get_entity");
            if ((parent is not null || (p.ParentId is null && p.ParentIndex is null))
                && now.All.Any(e => e.Parent == parent && e.DefinitionName == p.Definition
                                    && string.Equals(now.NameOf(e).Trim(), p.Name, StringComparison.Ordinal)))
                throw new AgentToolException(AgentToolErrors.Stale,
                    "An entity with the same type, name and parent was created after your change was prepared. Nothing was " +
                    "written; send it again to have it reported as already existing.");
        }
    }

    /// <summary>The batch as an indented tree, one line per item; existing parents and skipped items are marked.</summary>
    private static string Tree(World world, IReadOnlyList<PlannedEntity> planned)
    {
        var text = new StringBuilder();
        foreach (var group in planned.Where(p => p.ParentIndex is null).GroupBy(p => p.ParentId))
        {
            if (text.Length > 0) text.Append('\n');
            text.Append(group.Key is { } parent ? world.Describe(parent) + " (exists)" : "(root)");
            foreach (var root in group) Branch(root, 1);
        }
        return text.ToString();

        void Branch(PlannedEntity p, int depth)
        {
            text.Append('\n').Append(new string(' ', depth * 2)).Append(p.Index + 1).Append(". ").Append(p.Definition)
                .Append(": ").Append(p.Name);
            if (p.ExistingId is { } existing) text.Append(" — already exists (#").Append(existing).Append("), skipped");
            var position = p.Index;
            foreach (var child in planned.Where(c => c.ParentIndex is { } at && planned[at].Index == position)) Branch(child, depth + 1);
        }
    }

    // ---- shared ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// The entity map and configuration as the API answers them for this session, read once per step. T559: shared with
    /// <see cref="AgentEntityLinkTools"/>, so every entity write reads the tree the same way.
    /// </summary>
    internal sealed class World
    {
        private World(IReadOnlyList<Entity> all, EntitiesConfiguration configuration)
        {
            All = all;
            Configuration = configuration;
            ById = all.GroupBy(e => e.Id).ToDictionary(g => g.Key, g => g.First());
        }

        public IReadOnlyList<Entity> All { get; }
        public EntitiesConfiguration Configuration { get; }
        public IReadOnlyDictionary<int, Entity> ById { get; }

        /// <param name="classification">The scope of this same step, which classifies by this read instead of downloading
        /// the tree again (<see cref="AgentClassificationScope.ReadEntitiesAsync"/>) and says how it is read; null for the
        /// re-reads after the approval that classify nothing (still absent, the read-back), which the server answers.</param>
        public static async Task<World> ReadAsync(AgentEditServices s, AgentClassificationScope? classification = null,
            CancellationToken ct = default)
        {
            var all = classification is null
                ? await AgentFreshRead.EntityMapAsync(s.Entities, AgentFreshRead.AfterApproval) ?? throw AgentToolErrors.NoAnswerError()
                : await classification.ReadEntitiesAsync(s.Entities, ct);
            var configuration = await s.Entities.GetEntitiesConfigurationAsync() ?? throw AgentToolErrors.NoAnswerError();
            return new World(all, configuration);
        }

        public Entity? Find(int id) => ById.GetValueOrDefault(id);

        public string NameOf(Entity e) => e.EntitiesProperties?.FirstOrDefault(p => p.Type == "name")?.Value ?? "";

        /// <summary>"type “name” (#id)": how the dialog names an entity.</summary>
        public string Describe(int id) => Find(id) is { } e
            ? e.DefinitionName + " “" + Label(AgentWriteDisplay.Line(NameOf(e))) + "” (#" + id.ToString(CultureInfo.InvariantCulture) + ")"
            : "#" + id.ToString(CultureInfo.InvariantCulture);

        /// <summary>Every entity below <paramref name="id"/>; a cycle in the stored map is walked once.</summary>
        public IReadOnlyCollection<int> Descendants(int id) => TreeOrder(id).Skip(1).Select(t => t.Id).ToList();

        /// <summary>The entity, then its descendants depth first, each with its depth.</summary>
        public List<(int Id, int Depth)> TreeOrder(int id)
        {
            var order = new List<(int, int)>();
            var seen = new HashSet<int>();
            void Walk(int current, int depth)
            {
                if (!seen.Add(current)) return;
                order.Add((current, depth));
                foreach (var child in All.Where(e => e.Parent == current).OrderBy(e => e.Id)) Walk(child.Id, depth + 1);
            }
            Walk(id, 0);
            return order;
        }
    }

    /// <summary>A classification view of its own for a step after the user's approval, never the call's loaded one.</summary>
    internal static AgentClassificationScope FreshClassification(AgentToolCall call) => call.ClassificationAfterApproval();

    /// <summary>
    /// Refuses, with nothing written, when any of <paramref name="ids"/> is withheld under <paramref name="classification"/>:
    /// a <see cref="FreshClassification"/> that took the post-approval read (or reads its own now).
    /// </summary>
    internal static async Task EnsureStillVisibleAsync(AgentClassificationScope classification, IEnumerable<int> ids, CancellationToken ct)
    {
        foreach (var id in ids) await classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(id), edit: true, ct);
    }

    /// <summary>T521: "type “name” (#id)", one clean line, for another tool's dialog.</summary>
    internal static string Describe(IReadOnlyList<Entity> all, int id) =>
        all.FirstOrDefault(e => e.Id == id) is { } e
            ? e.DefinitionName + " “" + Label(AgentWriteDisplay.Line(e.EntitiesProperties?.FirstOrDefault(p => p.Type == "name")?.Value))
              + "” (#" + id.ToString(CultureInfo.InvariantCulture) + ")"
            : "#" + id.ToString(CultureInfo.InvariantCulture);

    private static void RefuseProtected(string definition)
    {
        if (AgentEditToolCatalog.ProtectedDefinitions.Contains(definition))
            throw new AgentToolException(AgentToolErrors.Refused,
                "A person's record is personal data and is changed only by the user. Nothing was written.");
    }

    private static void RefuseNotAllowedUnder(World world, string definition, Entity parent)
    {
        if (!(world.Configuration.Definitions.TryGetValue(parent.DefinitionName, out var parentType)
              && parentType.AllowedChildren?.Contains(definition) == true))
            throw new AgentToolException(AgentToolErrors.RefusedByRule,
                "The new parent's type does not allow this entity's type as a child (the Entities screen would not offer " +
                "that parent). Nothing was written.");
    }

    /// <summary>Risks filed under the subtree (their own entity); null when the user may not read risks or the read fails.</summary>
    private static async Task<int?> CountRisksAsync(AgentToolCall call, AgentEditServices s, IReadOnlySet<int> subtree)
    {
        if (!RiskRead.IsHeldBy(call.User)) return null;
        try
        {
            var risks = await s.Risks.GetAllRisksAsync(includeClosed: true);
            return risks?.Count(r => r.EntityId is { } e && subtree.Contains(e));
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>What a single creation made, read back fresh with a classification view that sees the new entity.</summary>
    private static async Task<AgentCreatedItem> ReadBackAsync(AgentToolCall call, AgentEditServices s, int id, CancellationToken ct)
    {
        var classification = FreshClassification(call);
        var fresh = (await TryReadBackAsync(s, classification, ct))?.Find(id);
        if (fresh is null) return new AgentCreatedItem(id, null, Withheld: classification.IsActive);
        var withheld = await classification.IsExcludedAsync(AgentItemLinks.ForEntity(id), ct);
        return new AgentCreatedItem(id, withheld ? null : AgentVersions.Entity(fresh), withheld);
    }

    /// <summary>
    /// The read after a write landed: any failure is "not read back" (null), never a failed call. A cancellation of the
    /// call itself still ends it, as it did when the classification was read on its own after this read.
    /// </summary>
    private static async Task<World?> TryReadBackAsync(AgentEditServices s, AgentClassificationScope classification,
        CancellationToken ct)
    {
        try
        {
            return await World.ReadAsync(s, classification, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static async Task<T?> TryAsync<T>(Func<Task<T>> read) where T : class
    {
        try
        {
            return await read();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string Label(string? value) => AgentResultLimits.Clip(value, AgentResultLimits.TitleLength) ?? "";
}
