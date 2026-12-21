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
using Model.Exceptions;

namespace GUIClient.Agents.EditTools;

/// <summary>
/// What one family of reference tools adds to or removes from an entity: the T559 application links and the T573 responsible
/// people (S75 D13). Everything else — the reads, the checks, the dialog, the PUT and the answer — is
/// <see cref="AgentEntityReferenceEdits"/>, shared so the security checks of both families cannot drift apart.
/// </summary>
internal sealed record AgentEntityReferenceRule
{
    /// <summary>The one type the references point at, by its definition name (<c>application</c>, <c>person</c>).</summary>
    public required string TargetDefinition { get; init; }

    /// <summary>
    /// Which property keys may hold the references, beyond what every family requires (multi-valued, typed
    /// <c>Definition(TargetDefinition)</c>, on both reviewed property lists). Exactly one key must pass.
    /// </summary>
    public required Func<string, bool> AcceptsKey { get; init; }

    /// <summary>What the configuration sentences call the property: "application link", "responsible".</summary>
    public required string PropertyNoun { get; init; }

    public required string IdsArgument { get; init; }
    public required int MaxPerCall { get; init; }

    /// <summary>The outcome and the per-item status of an addition, a removal, and an item already referenced.</summary>
    public required string Added { get; init; }
    public required string Removed { get; init; }
    public required string Already { get; init; }

    /// <summary>One dialog row per item, so the notice names exactly which reference changed.</summary>
    public required string AddedFieldPrefix { get; init; }
    public required string AlreadyFieldPrefix { get; init; }
    public required string RemovedFieldPrefix { get; init; }

    /// <summary>
    /// A first dialog row naming every item referenced now (shown, never written); null for none. Its value is
    /// <see cref="AgentEntityReferenceEdits.NoneNow"/> when nothing is referenced.
    /// </summary>
    public string? CurrentField { get; init; }

    public required string AddSideEffectsKey { get; init; }
    public required string AlreadySideEffectsKey { get; init; }
    public required string RemoveSideEffectsKey { get; init; }

    /// <summary>The removal's line when no reference at all would remain; null to use <see cref="RemoveSideEffectsKey"/>.</summary>
    public string? RemoveLeavesNoneSideEffectsKey { get; init; }

    /// <summary>The words of the ids-only audit line: "linked", "unlinked", "already linked".</summary>
    public required string AuditAdded { get; init; }
    public required string AuditRemoved { get; init; }
    public required string AuditAlready { get; init; }

    /// <summary>The refusal of the entity's own id among the items, before anything is read; null when not refused there.</summary>
    public string? SelfReferenceSentence { get; init; }

    /// <summary>The refusal of an item id the map does not hold (its number given).</summary>
    public required Func<string, string> MissingSentence { get; init; }

    /// <summary>
    /// The refusal of an item of another type (<c>refused_by_rule</c>), checked after the classification. Null: an item of
    /// another type gets <see cref="MissingSentence"/> as <c>not_found</c>, before the classification — one answer for
    /// both, so the agent learns nothing about an id that is not of the target type.
    /// </summary>
    public Func<string, string>? WrongTypeSentence { get; init; }

    /// <summary>The refusal of a removal of an item that is not referenced now (its number given).</summary>
    public required Func<string, string> NotReferencedSentence { get; init; }

    /// <summary>Made once per call over the map just read: how the dialog names an item, by id.</summary>
    public required Func<AgentEntityTools.World, Func<int, string>> Describer { get; init; }

    /// <summary>The answer: outcome, entity id, version after the write, property key and each item's status, by id.</summary>
    public required Func<string, int, string?, string, IReadOnlyList<(int Id, string Status)>, object> Result { get; init; }
}

/// <summary>
/// T559, generalised by T573 (S75 D13): add or remove references to existing entities in a multi-valued
/// <c>Definition(…)</c> property of one entity, as the Entities screen does — its own <c>PUT /Entities/{id}</c> with the
/// user's session, every other property sent back as stored, so the API decides <c>entities_manage</c> and the subtree
/// scope. Everything the screen or the server would refuse is refused before the user is asked; the entity's and every
/// item's version are checked again after the approval, with a fresh classification view; nothing is created or deleted.
/// </summary>
internal static class AgentEntityReferenceEdits
{
    /// <summary>The <see cref="AgentEntityReferenceRule.CurrentField"/> value when nothing is referenced now.</summary>
    public const string NoneNow = "none";

    /// <summary>The longest <see cref="AgentEntityReferenceRule.CurrentField"/> value; a longer list is clipped.</summary>
    private const int CurrentLength = 2000;

    public static JsonObject Schema(AgentEntityReferenceRule rule, string entityDescription, string idsDescription) =>
        AgentSchema.Object(
            AgentSchema.Id("entity_id", entityDescription),
            (AgentEditArgs.VersionArgument, new JsonObject
            {
                ["type"] = "string", ["maxLength"] = AgentEditLimits.VersionLength,
                ["description"] = "The entity's 'version' from get_entity. A stale version is refused: read again."
            }, true),
            (rule.IdsArgument, new JsonObject
            {
                ["type"] = "array", ["minItems"] = 1, ["maxItems"] = rule.MaxPerCall, ["uniqueItems"] = true,
                ["items"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1 },
                ["description"] = idsDescription
            }, true));

    /// <summary>
    /// Reads the entity map once (the call's classification view shares it), checks everything the screen and the server
    /// would refuse, and prepares one dialog row per item. Nothing is written here.
    /// </summary>
    public static async Task<AgentEditPlan> PrepareAsync(AgentEntityReferenceRule rule, AgentEditServices s, AgentToolCall call,
        AgentEditArgs args, bool add, CancellationToken ct)
    {
        var id = args.Id("entity_id");
        var version = args.Version();
        var requested = args.IdList(rule.IdsArgument, rule.MaxPerCall)
                        ?? throw new AgentToolException(AgentToolErrors.Invalid,
                            $"Argument '{rule.IdsArgument}' is required. Nothing was written.");
        if (rule.SelfReferenceSentence is { } self && requested.Contains(id))
            throw new AgentToolException(AgentToolErrors.Invalid, self);

        var world = await AgentEntityTools.World.ReadAsync(s, call.Classification, ct);
        var entity = world.Find(id) ?? throw new AgentToolException(AgentToolErrors.NotFound,
            "NetRisk has no entity with that id visible to this user. Nothing was written.");
        await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(id), edit: true, ct);
        if (AgentVersions.Entity(entity) != version) throw AgentEditArgs.Stale("get_entity");
        if (AgentEditToolCatalog.ProtectedDefinitions.Contains(entity.DefinitionName))
            throw new AgentToolException(AgentToolErrors.Refused,
                "A person's record is personal data and is changed only by the user. Nothing was written.");
        var (key, definition) = Property(rule, world.Configuration, entity.DefinitionName);
        var configurationVersion = world.Configuration.Version;
        RefuseUnsaveable(definition, entity);
        var current = ReferencedIds(entity, key);
        var describe = rule.Describer(world);

        var labels = new Dictionary<int, string>();
        var versions = new Dictionary<int, string>();
        foreach (var itemId in requested)
        {
            var number = Number(itemId);
            var item = world.Find(itemId);
            if (rule.WrongTypeSentence is null)
            {
                // One answer for a missing id and an id of another type, given before the classification is asked.
                if (item is null || !string.Equals(item.DefinitionName, rule.TargetDefinition, StringComparison.Ordinal))
                    throw new AgentToolException(AgentToolErrors.NotFound, rule.MissingSentence(number));
                await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(itemId), edit: true, ct);
            }
            else
            {
                if (item is null) throw new AgentToolException(AgentToolErrors.NotFound, rule.MissingSentence(number));
                await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(itemId), edit: true, ct);
                if (!string.Equals(item.DefinitionName, rule.TargetDefinition, StringComparison.Ordinal))
                    throw new AgentToolException(AgentToolErrors.RefusedByRule, rule.WrongTypeSentence(number));
            }
            if (!add && !current.Contains(itemId))
                throw new AgentToolException(AgentToolErrors.Invalid, rule.NotReferencedSentence(number));
            labels[itemId] = describe(itemId);
            versions[itemId] = AgentVersions.Entity(item);
        }

        var adding = add ? requested.Where(a => !current.Contains(a)).ToList() : new List<int>();
        var already = add ? requested.Where(current.Contains).ToList() : new List<int>();
        var changes = new List<AgentFieldChange>();
        if (rule.CurrentField is { } currentField)
        {
            // Shown, never written: who holds the property before the change, so the user sees what stays.
            var now = OrderedReferences(entity, key).ToList();
            var text = now.Count == 0
                ? NoneNow
                : AgentResultLimits.Clip(string.Join("; ", now.Select(describe)), CurrentLength) ?? NoneNow;
            changes.Add(new AgentFieldChange(currentField, text, text));
        }
        changes.AddRange(requested.Select(a => !add
            ? new AgentFieldChange(rule.RemovedFieldPrefix + Number(a), labels[a], null)
            : current.Contains(a)
                // Shown, never written: the answer says so only once the user has seen this row.
                ? new AgentFieldChange(rule.AlreadyFieldPrefix + Number(a), labels[a], labels[a])
                : new AgentFieldChange(rule.AddedFieldPrefix + Number(a), null, labels[a])));
        var written = requested.Where(a => !add || adding.Contains(a))
            .Select(a => (add ? rule.AddedFieldPrefix : rule.RemovedFieldPrefix) + Number(a)).ToList();
        var leavesNone = !add && (entity.EntitiesProperties ?? new List<EntitiesProperty>())
            .Where(p => p.Type == key).All(p => ReferenceId(p.Value) is { } value && requested.Contains(value));
        // The server's own refusal (EntitiesService.ValidatePropertyList: "Property … is required"), told before the user is asked.
        if (leavesNone && !definition.Properties[key].Nullable)
            throw new AgentToolException(AgentToolErrors.RefusedByRule,
                $"NetRisk would refuse to save this entity: its required property '{key}' would be left empty. Nothing was " +
                "written; ask the user to change it on the Entities screen.");

        AgentEditPlan? plan = null;
        plan = new AgentEditPlan(new AgentItemRef(AgentItemKinds.Entity, id), Label(world.NameOf(entity)), changes,
            add ? rule.Added : rule.Removed, async cancellation =>
            {
                // The PUT carries the whole property set: built from a copy read now, only if nothing the user was shown
                // changed since — the entity and every item named (a rename moves its version, a deletion removes it).
                var classification = AgentEntityTools.FreshClassification(call);
                var now = await AgentEntityTools.World.ReadAsync(s, classification, cancellation);
                var fresh = now.Find(id) ?? throw AgentEditArgs.ChangedSincePrepared("get_entity");
                if (AgentVersions.Entity(fresh) != version
                    || requested.Any(a => now.Find(a) is not { } item || AgentVersions.Entity(item) != versions[a]))
                    throw AgentEditArgs.ChangedSincePrepared("get_entity");
                // Classified while the dialog was open: a fresh view, not the one this call loaded before asking.
                await AgentEntityTools.EnsureStillVisibleAsync(classification, requested.Prepend(id), cancellation);

                if (add && adding.Count == 0)
                {
                    // Every item was already referenced: the user saw it, nothing is sent; only now is the agent told.
                    plan!.ReportResult(rule.Result(rule.Already, id, version, key,
                            requested.Select(a => (a, rule.Already)).ToList()),
                        Array.Empty<AgentItemRef>(), $"entity {id} {key}: nothing written, {rule.AuditAlready} {Numbers(requested)}");
                    return null;
                }

                // T569: the body follows the configuration this call read (`definition`), so it declares that version; a
                // server now on another refuses it whole rather than clearing what that configuration does not know.
                Entity? saved;
                try
                {
                    saved = await s.Entities.SaveEntityAsync(Dto(fresh, definition, configurationVersion, key, adding,
                        add ? Array.Empty<int>() : requested));
                }
                catch (EntitiesConfigurationChangedException)
                {
                    throw ConfigurationChangedError;
                }
                if (saved is null) throw AgentToolErrors.NoAnswerError();
                var after = (await TryReadAsync(s))?.Find(id);
                var audit = add
                    ? $"entity {id} {key}: {rule.AuditAdded} {Numbers(adding)}"
                      + (already.Count > 0 ? $"; {rule.AuditAlready} {Numbers(already)}" : "")
                    : $"entity {id} {key}: {rule.AuditRemoved} {Numbers(requested)}";
                plan!.ReportResult(rule.Result(add ? rule.Added : rule.Removed, id,
                        after is null ? null : AgentVersions.Entity(after), key,
                        requested.Select(a => (a, !add ? rule.Removed : adding.Contains(a) ? rule.Added : rule.Already)).ToList()),
                    new[] { plan.Item }, audit, written);
                return null;
            }, version)
        {
            SideEffectsKey = !add
                ? leavesNone && rule.RemoveLeavesNoneSideEffectsKey is { } none ? none : rule.RemoveSideEffectsKey
                : adding.Count == 0 ? rule.AlreadySideEffectsKey : rule.AddSideEffectsKey
        };
        return plan;
    }

    /// <summary>
    /// The one property of <paramref name="definitionName"/> that holds the references: multi-valued, typed
    /// <c>Definition(target)</c>, accepted by the rule, and on the reviewed list of entity properties an agent reads (so
    /// get_entity shows it and the entity's version covers it). None, or more than one, is refused: the agent never guesses
    /// the user's field.
    /// </summary>
    private static (string Key, EntityDefinition Definition) Property(AgentEntityReferenceRule rule,
        EntitiesConfiguration configuration, string definitionName)
    {
        if (!configuration.Definitions.TryGetValue(definitionName, out var definition))
            throw new AgentToolException(AgentToolErrors.RefusedByRule,
                $"NetRisk's entity configuration does not declare this entity's type, so the Entities screen offers no " +
                $"{rule.PropertyNoun} for it. Nothing was written.");
        var keys = definition.Properties
            .Where(p => p.Value.Multiple && ReferencedType(p.Value.Type) == rule.TargetDefinition
                        && AgentDataPolicy.EntityReferenceProperties.Contains(p.Key)
                        && AgentDataPolicy.SafeEntityProperties.Contains(p.Key)
                        && rule.AcceptsKey(p.Key))
            .Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal).ToList();
        return keys.Count switch
        {
            1 => (keys[0], definition),
            0 => throw new AgentToolException(AgentToolErrors.RefusedByRule,
                $"NetRisk's entity configuration gives a {definitionName} no {rule.PropertyNoun}, so the Entities screen offers " +
                "none for it. Nothing was written; tell the user."),
            _ => throw new AgentToolException(AgentToolErrors.RefusedByRule,
                $"NetRisk's entity configuration gives a {definitionName} more than one {rule.PropertyNoun}, and this tool " +
                "cannot tell which one the user means. Nothing was written; ask the user.")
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
    /// longer declares is left out, and the server leaves its rows alone), one row per value; only the references change. A
    /// new row is named as the screen names a multi-select value (<c>key-entity-value</c>). It declares
    /// <paramref name="configurationVersion"/>, the configuration <paramref name="definition"/> came from (T569).
    /// </summary>
    private static EntityDto Dto(Entity fresh, EntityDefinition definition, string configurationVersion, string key,
        IReadOnlyCollection<int> add, IReadOnlyCollection<int> remove)
    {
        var rows = (fresh.EntitiesProperties ?? new List<EntitiesProperty>())
            .Where(p => definition.Properties.ContainsKey(p.Type))
            .Where(p => !(p.Type == key && ReferenceId(p.Value) is { } value && remove.Contains(value)))
            .Select(p => new EntitiesPropertyDto { Id = p.Id, Name = p.Name, Type = p.Type, Value = p.Value })
            .ToList();
        rows.AddRange(add.Select(a => new EntitiesPropertyDto
        {
            Type = key, Name = key + "-" + Number(fresh.Id) + "-" + Number(a), Value = Number(a)
        }));
        return new EntityDto
        {
            Id = fresh.Id, DefinitionName = fresh.DefinitionName, Status = fresh.Status, Parent = fresh.Parent,
            EntitiesProperties = rows, ConfigurationVersion = configurationVersion
        };
    }

    /// <summary>
    /// T569: the server refused the PUT because its entity configuration is no longer the one this call read (and the
    /// client service dropped its cached copy, so the next call reads the server's). Nothing was written.
    /// </summary>
    internal static AgentToolException ConfigurationChangedError => new(AgentToolErrors.Stale,
        "NetRisk's entity configuration changed while this change waited, so the server refused it. Nothing was written. " +
        "Read the entity again with get_entity and retry only if your change still applies.");

    private static HashSet<int> ReferencedIds(Entity entity, string key) => OrderedReferences(entity, key).ToHashSet();

    /// <summary>The ids <paramref name="key"/> holds now, in stored order, each once.</summary>
    private static IEnumerable<int> OrderedReferences(Entity entity, string key) =>
        (entity.EntitiesProperties ?? new List<EntitiesProperty>()).Where(p => p.Type == key)
        .Select(p => ReferenceId(p.Value)).OfType<int>().Distinct();

    /// <summary>A reference's stored value as an entity id; null for anything else (kept as it is, never matched).</summary>
    private static int? ReferenceId(string? value) =>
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

    internal static string Number(int id) => id.ToString(CultureInfo.InvariantCulture);

    private static string Numbers(IEnumerable<int> ids) => string.Join(",", ids.Select(Number));

    internal static string Label(string? value) => AgentResultLimits.Clip(value, AgentResultLimits.TitleLength) ?? "";
}
