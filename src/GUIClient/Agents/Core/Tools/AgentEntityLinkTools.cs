using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using GUIClient.Agents.ReadTools;
using SharedServices.DataPolicy;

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
/// scope. Only existing applications are linked; nothing is created or deleted. Every write waits for the user. T573: the
/// prepare-and-write body is the shared <see cref="AgentEntityReferenceEdits"/> engine, which also serves
/// <see cref="AgentEntityResponsibleTools"/>.
/// </summary>
public static class AgentEntityLinkTools
{
    public const string LinkToolName = "link_entity_applications";
    public const string UnlinkToolName = "unlink_entity_applications";
    public const string ApplicationIdsArgument = "application_ids";

    /// <summary>The one type these tools link: an application, by its definition name in the entity configuration.</summary>
    public const string TargetDefinition = EntityLinkRules.ApplicationDefinition;

    /// <summary>The most applications one call may link or unlink: one dialog row each (the shared rule, T685).</summary>
    public const int MaxPerCall = EntityLinkRules.ApplicationsMaxPerCall;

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

    /// <summary>
    /// The T559 rule of the shared engine (<see cref="AgentEntityReferenceEdits"/>, S75 D13): the one multi-valued
    /// <c>Definition(application)</c> property of the entity's type that is not risk context — the shared
    /// <see cref="EntityLinkRules.Applications"/> family the systemic API reads too (T685). Its sentences and its checks
    /// are T559's, unchanged by either extraction (<c>AgentEditToolTest.EntityLinks</c> is the regression net).
    /// </summary>
    internal static AgentEntityReferenceRule Rule { get; } = new()
    {
        Family = EntityLinkRules.Applications,
        PropertyNoun = "application link",
        IdsArgument = ApplicationIdsArgument,
        Added = Linked, Removed = Unlinked, Already = AlreadyExists,
        AddedFieldPrefix = LinkedFieldPrefix, AlreadyFieldPrefix = AlreadyLinkedFieldPrefix, RemovedFieldPrefix = UnlinkedFieldPrefix,
        AddSideEffectsKey = LinkSideEffectsKey, AlreadySideEffectsKey = AlreadyLinkedSideEffectsKey,
        RemoveSideEffectsKey = UnlinkSideEffectsKey,
        AuditAdded = "linked", AuditRemoved = "unlinked", AuditAlready = "already linked",
        // An entity is never linked to itself: refused before anything is read.
        SelfReferenceSentence =
            "An entity is never linked to itself: remove its own id from application_ids. Nothing was written.",
        MissingSentence = number => $"NetRisk has no entity #{number} visible to this user. Nothing was written.",
        WrongTypeSentence = number =>
            $"Entity #{number} is not an application; this tool links applications only. Nothing was written.",
        NotReferencedSentence = number =>
            $"Application #{number} is not linked to this entity. Nothing was written; read get_entity again.",
        Describer = world => world.Describe,
        Result = (outcome, id, version, key, items) => new AgentEntityLinkResult(outcome, AgentItemKinds.Entity, id, version, key,
            items.Select(i => new AgentEntityLinkItem(i.Id, i.Status)).ToList())
    };

    private static JsonObject Schema(string idsDescription) => AgentEntityReferenceEdits.Schema(Rule,
        "The entity whose application links change (a business process, a sub-process, an IT service).", idsDescription);

    private static Task<AgentEditPlan> PrepareAsync(AgentEditServices s, AgentToolCall call, AgentEditArgs args, bool link,
        CancellationToken ct) => AgentEntityReferenceEdits.PrepareAsync(Rule, s, call, args, link, ct);
}
