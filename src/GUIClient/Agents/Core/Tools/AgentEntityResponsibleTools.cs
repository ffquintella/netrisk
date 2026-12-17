using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using GUIClient.Agents.ReadTools;

namespace GUIClient.Agents.EditTools;

/// <summary>One person of an <c>assign_entity_responsible</c> or <c>unassign_entity_responsible</c> answer, by id.</summary>
/// <param name="Status">assigned or already_responsible (assign_entity_responsible); unassigned (unassign_entity_responsible).</param>
public sealed record AgentEntityResponsibleItem(int PersonId, string Status);

/// <summary>
/// T573 (S75): the answer of the responsible tools — the entity, its version after the write, the property and each person
/// by id. No name, no other property of the entity and nothing about a person beyond the id is echoed (S75 D11).
/// </summary>
/// <param name="Outcome">assigned, unassigned, or already_responsible (every person already was: nothing written).</param>
public sealed record AgentEntityResponsibleResult(string Outcome, string ItemType, int ItemId, string? Version, string Property,
    IReadOnlyList<AgentEntityResponsibleItem> People);

/// <summary>
/// T573 (S75, docs/features/agent-entity-responsible-tool.md): <c>assign_entity_responsible</c> and
/// <c>unassign_entity_responsible</c> — the Entities screen's multi-valued <c>responsible</c> (<c>Definition(person)</c>),
/// saved by its own <c>PUT /Entities/{id}</c> through the engine T559 shares (<see cref="AgentEntityReferenceEdits"/>, D13).
/// Existing person records only; ids in and out (D2, D11); names shown to the user only (D8); every write confirmed and
/// outside the write budget (D6). The third amendment of the M63/T354 people-fields rule, for <c>responsible</c> only (D12).
/// </summary>
public static class AgentEntityResponsibleTools
{
    public const string AssignToolName = "assign_entity_responsible";
    public const string UnassignToolName = "unassign_entity_responsible";
    public const string PersonIdsArgument = "person_ids";

    /// <summary>The one type these tools name: a person, by its definition name in the entity configuration.</summary>
    public const string TargetDefinition = "person";

    /// <summary>The one property these tools write (S75 D3): never <c>technicalOwner</c>, <c>leader</c> or <c>members</c>.</summary>
    public const string PropertyKey = "responsible";

    /// <summary>The most people one call may name or remove (S75 D5): one dialog row each.</summary>
    public const int MaxPerCall = 5;

    public const string Assigned = "assigned";
    public const string Unassigned = "unassigned";
    public const string AlreadyResponsible = "already_responsible";

    /// <summary>One dialog row per person, so the notice names exactly which reference changed.</summary>
    public const string AssignedFieldPrefix = "assigned responsible #";
    public const string AlreadyResponsibleFieldPrefix = "already responsible #";
    public const string UnassignedFieldPrefix = "unassigned responsible #";

    /// <summary>The first dialog row: who is responsible before the change (shown, never written).</summary>
    public const string CurrentField = "responsible now";

    public static readonly IReadOnlyList<string> FieldPrefixes =
        new[] { AssignedFieldPrefix, AlreadyResponsibleFieldPrefix, UnassignedFieldPrefix };

    /// <summary>Dialog lines (three <c>Localization*.resx</c>): what NetRisk does when the change lands.</summary>
    public const string AssignSideEffectsKey = "AgentAssignEntityResponsibleSideEffectsMSG";
    public const string AlreadyResponsibleSideEffectsKey = "AgentAssignEntityResponsibleAlreadyMSG";
    public const string UnassignSideEffectsKey = "AgentUnassignEntityResponsibleSideEffectsMSG";
    public const string UnassignLeavesNobodySideEffectsKey = "AgentUnassignEntityResponsibleLeavesNobodyMSG";

    public static readonly IReadOnlyList<string> SideEffectKeys = new[]
    {
        AssignSideEffectsKey, AlreadyResponsibleSideEffectsKey, UnassignSideEffectsKey, UnassignLeavesNobodySideEffectsKey
    };

    /// <summary>The homonym hint (S75 D8): the name of the entity a person's record sits under, after the person's name.</summary>
    public const string UnderSeparator = " — under ";

    public static IEnumerable<IAgentTool> Edits(AgentEditServices s)
    {
        yield return new AgentEditTool(AssignToolName,
            $"Name 1 to {MaxPerCall} people already registered in NetRisk as responsible for one entity, as the Entities " +
            "screen's Responsible field does: an organisation or sub-organisation unit, a data record or group, or an " +
            "application (the types NetRisk's entity configuration gives a 'responsible'). Only those people are added: " +
            "everyone already responsible, and every other property, stays as it is. Takes the entity's 'version' from " +
            "get_entity, whose 'responsible' properties list the person ids responsible now. Find person ids with " +
            "search_entities (type person, part of the name). When more than one person has the name, ask the user and " +
            "never pick. A person NetRisk does not have can be registered with create_person (the name only, under a " +
            "unit; the user approves it), never guessed. " +
            "Refused, with nothing written and no dialog: a person's record, a type without 'responsible', an id that is " +
            "not a person this user can see. The user approves every change on screen and sees each person by name; a " +
            "person already responsible is shown there and answered already_responsible after the approval, with nothing " +
            "written for them. To remove one: unassign_entity_responsible.",
            AgentWritePermissions.EntityResponsible,
            AgentEntityReferenceEdits.Schema(Rule, EntityDescription,
                $"The people to name as responsible: 1 to {MaxPerCall} person ids from search_entities, each once."),
            (call, args, ct) => AgentEntityReferenceEdits.PrepareAsync(Rule, s, call, args, add: true, ct),
            alwaysConfirms: true, resultType: typeof(AgentEntityResponsibleResult));

        yield return new AgentEditTool(UnassignToolName,
            $"Remove 1 to {MaxPerCall} people from the responsible of one entity, by person id, as the Entities screen's " +
            "Responsible field does; each must be responsible for it now (its 'responsible' properties in get_entity). " +
            "Only the reference goes: the person's record stays, and they can be named again; every other property of the " +
            "entity stays as it is. Takes the entity's 'version' from get_entity. The user approves every change on " +
            "screen, and is told when nobody would remain responsible.",
            AgentWritePermissions.EntityResponsible,
            AgentEntityReferenceEdits.Schema(Rule, EntityDescription,
                $"The people to remove as responsible: 1 to {MaxPerCall} person ids, each once, each responsible for the " +
                "entity now."),
            (call, args, ct) => AgentEntityReferenceEdits.PrepareAsync(Rule, s, call, args, add: false, ct),
            alwaysConfirms: true, resultType: typeof(AgentEntityResponsibleResult));
    }

    private const string EntityDescription =
        "The entity whose responsible people change (an organisation or sub-organisation unit, a data record or group, an " +
        "application).";

    /// <summary>
    /// The T573 rule of the shared engine: only a property keyed exactly <c>responsible</c> (S75 D3), and an id that is
    /// missing or not a person gets one answer, before the classification is asked (the M78 <c>AssigneeAsync</c>
    /// precedent). Every sentence carries ids only (D11).
    /// </summary>
    internal static AgentEntityReferenceRule Rule { get; } = new()
    {
        TargetDefinition = TargetDefinition,
        AcceptsKey = key => string.Equals(key, PropertyKey, StringComparison.Ordinal),
        PropertyNoun = "responsible",
        IdsArgument = PersonIdsArgument,
        MaxPerCall = MaxPerCall,
        Added = Assigned, Removed = Unassigned, Already = AlreadyResponsible,
        AddedFieldPrefix = AssignedFieldPrefix, AlreadyFieldPrefix = AlreadyResponsibleFieldPrefix,
        RemovedFieldPrefix = UnassignedFieldPrefix,
        CurrentField = CurrentField,
        AddSideEffectsKey = AssignSideEffectsKey, AlreadySideEffectsKey = AlreadyResponsibleSideEffectsKey,
        RemoveSideEffectsKey = UnassignSideEffectsKey, RemoveLeavesNoneSideEffectsKey = UnassignLeavesNobodySideEffectsKey,
        AuditAdded = "assigned", AuditRemoved = "unassigned", AuditAlready = "already responsible",
        MissingSentence = number => $"NetRisk has no person #{number} visible to this user. Nothing was written.",
        WrongTypeSentence = null,
        NotReferencedSentence = number =>
            $"Person #{number} is not responsible for this entity. Nothing was written; read get_entity again.",
        Describer = PersonDescriber,
        Result = (outcome, id, version, key, items) => new AgentEntityResponsibleResult(outcome, AgentItemKinds.Entity, id,
            version, key, items.Select(i => new AgentEntityResponsibleItem(i.Id, i.Status)).ToList())
    };

    /// <summary>
    /// How the dialog names a person (S75 D8): <c>“Name” (#id)</c>, one clean line between quotes
    /// (<see cref="Quoted"/>), plus — only when another person of the map has the same name (<see cref="NameKey"/>) — the name of the entity the record sits under. Nothing but the name is
    /// read: never an e-mail, a phone, a link type, a link status or a leaving date. Shown to the user only.
    /// </summary>
    private static Func<int, string> PersonDescriber(AgentEntityTools.World world)
    {
        // Counted once per call over the map just read: how many people share each name.
        var names = world.All.Where(e => string.Equals(e.DefinitionName, TargetDefinition, StringComparison.Ordinal))
            .GroupBy(e => NameKey(world.NameOf(e)), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(e => e.Id).Distinct().Count(), StringComparer.Ordinal);
        return id =>
        {
            var number = AgentEntityReferenceEdits.Number(id);
            if (world.Find(id) is not { } person) return "#" + number;
            var label = Quoted(world.NameOf(person)) + " (#" + number + ")";
            if (string.Equals(person.DefinitionName, TargetDefinition, StringComparison.Ordinal)
                && names.GetValueOrDefault(NameKey(world.NameOf(person))) > 1
                && person.Parent is { } parentId && world.Find(parentId) is { } parent)
                label += UnderSeparator + Quoted(world.NameOf(parent));
            return label;
        };
    }

    /// <summary>
    /// A name as the dialog shows it: one clean line between typographic quotes, so what a name holds — a "; ", a "(#3)" —
    /// stays inside the quotes and cannot read as another responsible person. A quotation mark inside the name (it could
    /// close the quotes early) becomes an apostrophe.
    /// </summary>
    internal static string Quoted(string? name)
    {
        var line = AgentEntityReferenceEdits.Label(AgentWriteDisplay.Line(name));
        foreach (var quote in QuoteMarks) line = line.Replace(quote, '\'');
        return "\u201C" + line + "\u201D";
    }

    private const string QuoteMarks = "\u201C\u201D\u201E\u201F\"\uFF02\u275D\u275E\u00AB\u00BB";

    /// <summary>
    /// The key two names are homonyms under: one clean line, compatibility-decomposed, accents and case dropped, and the
    /// Cyrillic and Greek letters that read as Latin ones folded onto them, so a look-alike ("Аna" with a Cyrillic А)
    /// earns the hint too. Conservative: a spare hint only adds a parent's name.
    /// </summary>
    internal static string NameKey(string? name)
    {
        var decomposed = AgentWriteDisplay.Line(name).Normalize(NormalizationForm.FormKD);
        var key = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(c);
            if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark
                or UnicodeCategory.EnclosingMark or UnicodeCategory.Format)
                continue;
            var lower = char.ToLowerInvariant(c);
            key.Append(LookAlikes.TryGetValue(lower, out var latin) ? latin : lower);
        }
        return key.ToString().Trim();
    }

    /// <summary>Lower-case Cyrillic and Greek letters that read as a Latin letter in the dialog's font.</summary>
    private static readonly IReadOnlyDictionary<char, char> LookAlikes = new Dictionary<char, char>
    {
        ['а'] = 'a', ['в'] = 'b', ['е'] = 'e', ['к'] = 'k', ['м'] = 'm', ['н'] = 'h', ['о'] = 'o', ['р'] = 'p', ['с'] = 'c',
        ['т'] = 't', ['у'] = 'y', ['х'] = 'x', ['і'] = 'i', ['ј'] = 'j', ['ѕ'] = 's', ['ԁ'] = 'd', ['һ'] = 'h', ['ӏ'] = 'l',
        ['ԛ'] = 'q', ['ԝ'] = 'w',
        ['α'] = 'a', ['β'] = 'b', ['ε'] = 'e', ['ζ'] = 'z', ['η'] = 'h', ['ι'] = 'i', ['κ'] = 'k', ['μ'] = 'm', ['ν'] = 'v',
        ['ο'] = 'o', ['ρ'] = 'p', ['τ'] = 't', ['υ'] = 'u', ['χ'] = 'x'
    };
}
