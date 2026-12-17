using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using DAL.Entities;
using GUIClient.Agents.ReadTools;
using Model.DTO;
using Model.Entities;

namespace GUIClient.Agents.EditTools;

/// <summary>One application of a <c>link_entity_applications</c> or <c>unlink_entity_applications</c> answer, by id.</summary>
/// <param name="Status">linked or already_exists (link_entity_applications); unlinked (unlink_entity_applications).</param>
public sealed record AgentEntityLinkItem(int ApplicationId, string Status);

/// <summary>
/// T559: the answer of the application link tools — the entity, its version after the write, the property the links live in
/// and each application by id. No name, and no other property of the entity, is echoed.
/// </summary>
/// <param name="Outcome">linked, unlinked, or already_exists (every application was already linked: nothing written).</param>
public sealed record AgentEntityLinkResult(string Outcome, string ItemType, int ItemId, string? Version, string Property,
    IReadOnlyList<AgentEntityLinkItem> Applications);

/// <summary>
/// T559 (S55 "Application links through an agent"): <c>link_entity_applications</c> and <c>unlink_entity_applications</c>.
/// The link is the Entities screen's own: a multi-valued <c>Definition(application)</c> property of the entity's type in
/// NetRisk's entity configuration (<c>applications</c> on a process, a sub-process or an IT service in 2.10), saved by the
/// screen's <c>PUT /Entities/{id}</c> with the user's session — so the API decides <c>entities_manage</c> and the subtree
/// scope. Only existing applications are linked; nothing is created or deleted. Every write waits for the user.
/// </summary>
public static class AgentEntityLinkTools
{
    public const string LinkToolName = "link_entity_applications";
    public const string UnlinkToolName = "unlink_entity_applications";
    public const string ApplicationIdsArgument = "application_ids";

    /// <summary>The one type these tools link: an application, by its definition name in the entity configuration.</summary>
    public const string TargetDefinition = "application";

    /// <summary>The most applications one call may link or unlink: one dialog row each.</summary>
    public const int MaxPerCall = 20;

    public const string Linked = "linked";
    public const string Unlinked = "unlinked";
    public const string AlreadyExists = "already_exists";

    /// <summary>One dialog row per application, so the notice names exactly which link changed.</summary>
    public const string LinkedFieldPrefix = "linked application #";
    public const string AlreadyLinkedFieldPrefix = "already linked application #";
    public const string UnlinkedFieldPrefix = "unlinked application #";

    public static readonly IReadOnlyList<string> FieldPrefixes = new[] { LinkedFieldPrefix, AlreadyLinkedFieldPrefix, UnlinkedFieldPrefix };

    /// <summary>Dialog lines (three <c>Localization*.resx</c>): what NetRisk does when the change lands.</summary>
    public const string LinkSideEffectsKey = "AgentLinkEntityApplicationsSideEffectsMSG";
    public const string AlreadyLinkedSideEffectsKey = "AgentLinkEntityApplicationsAlreadyLinkedMSG";
    public const string UnlinkSideEffectsKey = "AgentUnlinkEntityApplicationsSideEffectsMSG";

    public static readonly IReadOnlyList<string> SideEffectKeys =
        new[] { LinkSideEffectsKey, AlreadyLinkedSideEffectsKey, UnlinkSideEffectsKey };

    public static IEnumerable<IAgentTool> Edits(AgentEditServices s)
    {
        yield return new AgentEditTool(LinkToolName,
            $"Link 1 to {MaxPerCall} existing applications to one entity, as the Entities screen's applications field " +
            "does: a business process, or another type NetRisk's entity configuration gives an application link (a " +
            "sub-process or an IT service in configuration 2.10). Only the links are added: the applications and every " +
            "other property of the entity stay as they are, and nothing is created. Takes the entity's 'version' from " +
            "get_entity, whose 'applications' properties list the applications linked now; find application ids with " +
            "search_entities (type application). Refused with nothing written and no dialog: a type without an application " +
            "link, an id that is not an application this user can see, the entity itself, a person's record. The user " +
            "approves every change on screen; an application already linked is shown there and answered already_exists " +
            "after the approval, with nothing written for it. To remove a link: unlink_entity_applications.",
            AgentWritePermissions.LinkEntityApplications,
            Schema($"The applications to link: 1 to {MaxPerCall} ids, each once."),
            (call, args, ct) => PrepareAsync(s, call, args, link: true, ct),
            alwaysConfirms: true, resultType: typeof(AgentEntityLinkResult));

        yield return new AgentEditTool(UnlinkToolName,
            $"Remove 1 to {MaxPerCall} application links from one entity, by application id, as the Entities screen's " +
            "applications field does; each must be linked to it now (its 'applications' properties in get_entity). Only " +
            "the link goes: the application stays and can be linked again, and every other property of the entity stays as " +
            "it is. Takes the entity's 'version' from get_entity. The user approves every change on screen.",
            AgentWritePermissions.LinkEntityApplications,
            Schema($"The applications to unlink: 1 to {MaxPerCall} ids, each once, each linked to the entity now."),
            (call, args, ct) => PrepareAsync(s, call, args, link: false, ct),
            alwaysConfirms: true, resultType: typeof(AgentEntityLinkResult));
    }

    private static JsonObject Schema(string idsDescription) => AgentSchema.Object(
        AgentSchema.Id("entity_id", "The entity whose application links change (a business process, a sub-process, an IT service)."),
        (AgentEditArgs.VersionArgument, new JsonObject
        {
            ["type"] = "string", ["maxLength"] = AgentEditLimits.VersionLength,
            ["description"] = "The entity's 'version' from get_entity. A stale version is refused: read again."
        }, true),
        (ApplicationIdsArgument, new JsonObject
        {
            ["type"] = "array", ["minItems"] = 1, ["maxItems"] = MaxPerCall, ["uniqueItems"] = true,
            ["items"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1 },
            ["description"] = idsDescription
        }, true));

    /// <summary>
    /// Reads the entity map once (the call's classification view shares it), checks everything the screen and the server
    /// would refuse, and prepares one dialog row per application. Nothing is written here.
    /// </summary>
    private static async Task<AgentEditPlan> PrepareAsync(AgentEditServices s, AgentToolCall call, AgentEditArgs args, bool link,
        CancellationToken ct)
    {
        var id = args.Id("entity_id");
        var version = args.Version();
        var requested = args.IdList(ApplicationIdsArgument, MaxPerCall)
                        ?? throw new AgentToolException(AgentToolErrors.Invalid,
                            $"Argument '{ApplicationIdsArgument}' is required. Nothing was written.");
        // An entity is never linked to itself: refused before anything is read.
        if (requested.Contains(id))
            throw new AgentToolException(AgentToolErrors.Invalid,
                "An entity is never linked to itself: remove its own id from application_ids. Nothing was written.");

        var world = await AgentEntityTools.World.ReadAsync(s, call.Classification, ct);
        var entity = world.Find(id) ?? throw new AgentToolException(AgentToolErrors.NotFound,
            "NetRisk has no entity with that id visible to this user. Nothing was written.");
        await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(id), edit: true, ct);
        if (AgentVersions.Entity(entity) != version) throw AgentEditArgs.Stale("get_entity");
        if (AgentEditToolCatalog.ProtectedDefinitions.Contains(entity.DefinitionName))
            throw new AgentToolException(AgentToolErrors.Refused,
                "A person's record is personal data and is changed only by the user. Nothing was written.");
        var (key, definition) = LinkProperty(world.Configuration, entity.DefinitionName);
        RefuseUnsaveable(definition, entity);
        var linked = LinkedIds(entity, key);

        var labels = new Dictionary<int, string>();
        var versions = new Dictionary<int, string>();
        foreach (var applicationId in requested)
        {
            var number = applicationId.ToString(CultureInfo.InvariantCulture);
            var application = world.Find(applicationId) ?? throw new AgentToolException(AgentToolErrors.NotFound,
                $"NetRisk has no entity #{number} visible to this user. Nothing was written.");
            await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(applicationId), edit: true, ct);
            if (!string.Equals(application.DefinitionName, TargetDefinition, StringComparison.Ordinal))
                throw new AgentToolException(AgentToolErrors.RefusedByRule,
                    $"Entity #{number} is not an application; this tool links applications only. Nothing was written.");
            if (!link && !linked.Contains(applicationId))
                throw new AgentToolException(AgentToolErrors.Invalid,
                    $"Application #{number} is not linked to this entity. Nothing was written; read get_entity again.");
            labels[applicationId] = world.Describe(applicationId);
            versions[applicationId] = AgentVersions.Entity(application);
        }

        var adding = link ? requested.Where(a => !linked.Contains(a)).ToList() : new List<int>();
        var already = link ? requested.Where(linked.Contains).ToList() : new List<int>();
        var changes = requested.Select(a => !link
                ? new AgentFieldChange(UnlinkedFieldPrefix + Number(a), labels[a], null)
                : linked.Contains(a)
                    // Shown, never written: the answer says already_exists only once the user has seen this row.
                    ? new AgentFieldChange(AlreadyLinkedFieldPrefix + Number(a), labels[a], labels[a])
                    : new AgentFieldChange(LinkedFieldPrefix + Number(a), null, labels[a]))
            .ToList();

        AgentEditPlan? plan = null;
        plan = new AgentEditPlan(new AgentItemRef(AgentItemKinds.Entity, id), Label(world.NameOf(entity)), changes,
            link ? Linked : Unlinked, async cancellation =>
            {
                // The PUT carries the whole property set: built from a copy read now, only if nothing the user was shown
                // changed since — the entity and every application named (a rename moves its version).
                var classification = AgentEntityTools.FreshClassification(call);
                var now = await AgentEntityTools.World.ReadAsync(s, classification, cancellation);
                var fresh = now.Find(id) ?? throw AgentEditArgs.ChangedSincePrepared("get_entity");
                if (AgentVersions.Entity(fresh) != version
                    || requested.Any(a => now.Find(a) is not { } application || AgentVersions.Entity(application) != versions[a]))
                    throw AgentEditArgs.ChangedSincePrepared("get_entity");
                // Classified while the dialog was open: a fresh view, not the one this call loaded before asking.
                await AgentEntityTools.EnsureStillVisibleAsync(classification, requested.Prepend(id), cancellation);

                if (link && adding.Count == 0)
                {
                    // Every application was already linked: the user saw it, nothing is sent; only now is the agent told.
                    plan!.ReportResult(new AgentEntityLinkResult(AlreadyExists, AgentItemKinds.Entity, id, version, key,
                            requested.Select(a => new AgentEntityLinkItem(a, AlreadyExists)).ToList()),
                        Array.Empty<AgentItemRef>(), $"entity {id} {key}: nothing written, already linked {Numbers(requested)}");
                    return null;
                }

                if (await s.Entities.SaveEntityAsync(Dto(fresh, definition, key, adding, link ? Array.Empty<int>() : requested))
                    is null)
                    throw AgentToolErrors.NoAnswerError();
                var after = (await TryReadAsync(s))?.Find(id);
                var written = changes.Where(c => !c.Field.StartsWith(AlreadyLinkedFieldPrefix, StringComparison.Ordinal))
                    .Select(c => c.Field).ToList();
                var audit = link
                    ? $"entity {id} {key}: linked {Numbers(adding)}" + (already.Count > 0 ? $"; already linked {Numbers(already)}" : "")
                    : $"entity {id} {key}: unlinked {Numbers(requested)}";
                plan!.ReportResult(new AgentEntityLinkResult(link ? Linked : Unlinked, AgentItemKinds.Entity, id,
                        after is null ? null : AgentVersions.Entity(after), key,
                        requested.Select(a => new AgentEntityLinkItem(a, !link ? Unlinked : adding.Contains(a) ? Linked : AlreadyExists))
                            .ToList()),
                    new[] { plan.Item }, audit, written);
                return null;
            }, version)
        {
            SideEffectsKey = !link ? UnlinkSideEffectsKey : adding.Count == 0 ? AlreadyLinkedSideEffectsKey : LinkSideEffectsKey
        };
        return plan;
    }

    /// <summary>
    /// The one property of <paramref name="definitionName"/> that holds its application links: multi-valued, typed
    /// <c>Definition(application)</c>, and on the reviewed list of entity properties an agent reads (so get_entity shows it
    /// and the entity's version covers it). None, or more than one, is refused: the agent never guesses the user's field.
    /// </summary>
    private static (string Key, EntityDefinition Definition) LinkProperty(EntitiesConfiguration configuration, string definitionName)
    {
        if (!configuration.Definitions.TryGetValue(definitionName, out var definition))
            throw new AgentToolException(AgentToolErrors.RefusedByRule,
                "NetRisk's entity configuration does not declare this entity's type, so the Entities screen offers no " +
                "application link for it. Nothing was written.");
        var keys = definition.Properties
            .Where(p => p.Value.Multiple && ReferencedType(p.Value.Type) == TargetDefinition
                        && AgentDataPolicy.EntityReferenceProperties.Contains(p.Key)
                        && AgentDataPolicy.SafeEntityProperties.Contains(p.Key)
                        && !RiskContextProperties.IsRiskContext(p.Key))
            .Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal).ToList();
        return keys.Count switch
        {
            1 => (keys[0], definition),
            0 => throw new AgentToolException(AgentToolErrors.RefusedByRule,
                $"NetRisk's entity configuration gives a {definitionName} no application link, so the Entities screen offers " +
                "none for it. Nothing was written; tell the user."),
            _ => throw new AgentToolException(AgentToolErrors.RefusedByRule,
                $"NetRisk's entity configuration gives a {definitionName} more than one application link, and this tool cannot " +
                "tell which one the user means. Nothing was written; ask the user.")
        };
    }

    /// <summary>
    /// The server's own refusal of a PUT (<c>EntitiesService.ValidatePropertyList</c>, <c>ReplaceProperties</c>), checked
    /// before the user is asked: a required property absent, or a single-valued one holding several values.
    /// </summary>
    private static void RefuseUnsaveable(EntityDefinition definition, Entity entity)
    {
        var properties = entity.EntitiesProperties ?? new List<EntitiesProperty>();
        foreach (var (key, type) in definition.Properties.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var count = properties.Count(p => p.Type == key);
            if (!type.Nullable && count == 0)
                throw new AgentToolException(AgentToolErrors.RefusedByRule,
                    $"NetRisk would refuse to save this entity: its required property '{key}' is missing. Nothing was " +
                    "written; ask the user to complete it on the Entities screen.");
            if (!type.Multiple && count > 1)
                throw new AgentToolException(AgentToolErrors.RefusedByRule,
                    $"NetRisk would refuse to save this entity: its property '{key}' holds several values where its type " +
                    "takes one. Nothing was written; ask the user to correct it on the Entities screen.");
        }
    }

    /// <summary>
    /// As <c>EntityFormViewModel.ExecuteSaveAsync</c>: every property the type declares, as stored (a type the definition no
    /// longer declares is left out, and the server leaves its rows alone), one row per value; only the links change. A new
    /// link row is named as the screen names a multi-select value (<c>key-entity-value</c>).
    /// </summary>
    private static EntityDto Dto(Entity fresh, EntityDefinition definition, string key, IReadOnlyCollection<int> add,
        IReadOnlyCollection<int> remove)
    {
        var rows = (fresh.EntitiesProperties ?? new List<EntitiesProperty>())
            .Where(p => definition.Properties.ContainsKey(p.Type))
            .Where(p => !(p.Type == key && LinkId(p.Value) is { } value && remove.Contains(value)))
            .Select(p => new EntitiesPropertyDto { Id = p.Id, Name = p.Name, Type = p.Type, Value = p.Value })
            .ToList();
        rows.AddRange(add.Select(a => new EntitiesPropertyDto
        {
            Type = key, Name = key + "-" + Number(fresh.Id) + "-" + Number(a), Value = Number(a)
        }));
        return new EntityDto
        {
            Id = fresh.Id, DefinitionName = fresh.DefinitionName, Status = fresh.Status, Parent = fresh.Parent,
            EntitiesProperties = rows
        };
    }

    private static HashSet<int> LinkedIds(Entity entity, string key) =>
        (entity.EntitiesProperties ?? new List<EntitiesProperty>()).Where(p => p.Type == key)
        .Select(p => LinkId(p.Value)).OfType<int>().ToHashSet();

    /// <summary>A link's stored value as an entity id; null for anything else (kept as it is, never matched).</summary>
    private static int? LinkId(string? value) =>
        int.TryParse(value?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? id : null;

    private static string? ReferencedType(string? type) =>
        type is not null && type.StartsWith("Definition(", StringComparison.Ordinal) && type.EndsWith(')')
            ? type["Definition(".Length..^1]
            : null;

    /// <summary>The read after a write landed: any failure is "not read back" (a null version), never a failed call.</summary>
    private static async Task<AgentEntityTools.World?> TryReadAsync(AgentEditServices s)
    {
        try
        {
            return await AgentEntityTools.World.ReadAsync(s);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string Number(int id) => id.ToString(CultureInfo.InvariantCulture);

    private static string Numbers(IEnumerable<int> ids) => string.Join(",", ids.Select(Number));

    private static string Label(string? value) => AgentResultLimits.Clip(value, AgentResultLimits.TitleLength) ?? "";
}
