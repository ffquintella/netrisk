using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DAL.Enums;
using GUIClient.Agents.ReadTools;
using Model.ThirdParties;
using Tools.Risks;

namespace GUIClient.Agents.EditTools;

/// <summary>What a link tool did, by ids only (S80 D3): no name, and no count, which would tell of a link that is withheld.</summary>
/// <param name="Outcome">linked, unlinked, or already_linked (nothing written, no dialog).</param>
/// <param name="Version">The third party's version now; null when it could not be read back.</param>
public sealed record AgentThirdPartyLinkResult(string Outcome, int ThirdPartyId, int EntityId, string? Version);

// T650 (S80): what a third party supplies — an IT service, a business process or a data record, the only things the register
// links one to. It holds no link between a third party and a risk.
public static partial class AgentThirdPartyTools
{
    public const string LinkToolName = "link_third_party";
    public const string UnlinkToolName = "unlink_third_party";

    public const string LinkedFieldPrefix = "linked entity #";
    public const string UnlinkedFieldPrefix = "unlinked entity #";
    public const string LinkKindField = "link_kind";
    public const string LinkDescriptionField = "link_description";

    private const string LinkNote =
        " The user approves every change on screen and sees the entity by name; the answer carries ids only.";

    /// <summary>What the server links a third party to, and the kind each makes (<c>ThirdPartiesService.LinkableDefinitions</c>).</summary>
    private static ThirdPartyLinkKind? KindOf(string? definition) => definition switch
    {
        RiskChainSchema.ItServiceDefinition => ThirdPartyLinkKind.ItService,
        RiskChainSchema.ProcessDefinition => ThirdPartyLinkKind.BusinessProcess,
        RiskChainSchema.DataDefinition or RiskChainSchema.DataGroupDefinition => ThirdPartyLinkKind.Data,
        _ => null
    };

    // GET /ThirdParties/{id} (RequireThirdPartyRead), GET /Entities/{id} (valid user) and PUT /ThirdParties/{id}/Links/{entityId}
    // ([PermissionAuthorize(third_party_manage)]).
    private static IAgentTool Link(AgentEditServices s, AgentWorkspaceServices w) => new AgentEditTool(LinkToolName,
        "Link a third party to one entity it supplies, as the Third parties section does: an IT service, a business process or a " +
        "data record (definitions itService, businessProcess, organizationData and organizationDataGroup); any other entity is " +
        "refused, and NetRisk links no third party to a risk. A terminated third party takes no link. One already linked is " +
        "answered already_linked, with nothing written and no dialog: its description stays as it is." + LinkNote,
        AgentWritePermissions.ThirdPartyWrite,
        AgentSchema.Object(AgentSchema.Id("third_party_id", "The third party."), AgentSchema.Id("entity_id", "The entity it supplies."),
            AgentWorkspaceWrites.Version("third party", ReadTool),
            AgentWorkspaceWrites.Text(DescriptionField, ThirdPartyLimits.MaxLinkDescriptionLength, "What it supplies there.")),
        async (call, args, ct) =>
        {
            var id = args.Id("third_party_id");
            var entityId = args.Id("entity_id");
            var version = args.Version();
            var description = args.Text(DescriptionField, ThirdPartyLimits.MaxLinkDescriptionLength);

            var party = await PartyAsync(call.Classification, w, id, ct);
            if (AgentVersions.ThirdParty(party) != version) throw AgentEditArgs.Stale(ReadTool);
            var target = await TargetAsync(call.Classification, s, entityId, ct);

            var item = new AgentItemRef(AgentItemKinds.ThirdParty, id);
            var label = AgentRiskReviewTools.Label(party.Name);
            if (LinkTo(party, entityId) is not null)
            {
                // Idempotence, and never the route: linking again would replace the link's description, with nothing when none is sent.
                var already = new AgentEditPlan(item, label, Array.Empty<AgentFieldChange>(), AgentRiskLinkTools.AlreadyLinked,
                    _ => Task.FromResult<string?>(null));
                already.ReportResult(new AgentThirdPartyLinkResult(AgentRiskLinkTools.AlreadyLinked, id, entityId, version));
                return already;
            }
            if (target.Kind is not { } kind)
                throw AgentWorkspaceWrites.RefusedByRule(
                    "A third party is linked to an IT service, a business process or a data record, and this entity is none of them.");
            if (party.Status == ThirdPartyStatus.Terminated)
                throw AgentWorkspaceWrites.RefusedByRule("The relationship with this third party was terminated: it takes no new link.");

            var field = LinkedFieldPrefix + AgentWorkspaceWrites.Number(entityId);
            var changes = new List<AgentFieldChange>
            {
                new(field, null, target.Label), new(LinkKindField, null, AgentSchema.ChoiceName(kind))
            };
            if (description is not null) changes.Add(new AgentFieldChange(LinkDescriptionField, null, description));

            AgentEditPlan? plan = null;
            plan = new AgentEditPlan(item, label, changes, AgentRiskLinkTools.Linked, async cancellation =>
            {
                // The entity is not in the third party's version: one renamed or withheld meanwhile is not what the user saw.
                var classification = AgentEntityTools.FreshClassification(call);
                if (AgentVersions.ThirdParty(await PartyAsync(classification, w, id, cancellation)) != version ||
                    await TargetAsync(classification, s, entityId, cancellation) != target)
                    throw AgentEditArgs.ChangedSincePrepared(ReadTool);

                var after = await AgentWorkspaceWrites.SendAsync(
                    () => w.ThirdParties.LinkAsync(id, entityId, new ThirdPartyLinkRequest { Description = description }),
                    "NetRisk refused this link: the third party is terminated, or the entity is not one a third party is linked to.",
                    ReadTool, async () => await w.ThirdParties.GetThirdPartyAsync(id) is { } now && LinkTo(now, entityId) is not null
                        ? now : null);
                Report(plan!, item, AgentRiskLinkTools.Linked, entityId, field, after);
                return null;
            }, version) { SideEffectsKey = LinkSideEffectsKey };
            return plan;
        }, alwaysConfirms: true, resultType: typeof(AgentThirdPartyLinkResult));

    // GET /ThirdParties/{id} (RequireThirdPartyRead) and DELETE /ThirdParties/{id}/Links/{entityId}
    // ([PermissionAuthorize(third_party_manage)]).
    private static IAgentTool Unlink(AgentWorkspaceServices w) => new AgentEditTool(UnlinkToolName,
        "Remove one third party's link to an entity, as the Third parties section does; the link must exist now (" + ReadTool +
        "). The third party and the entity stay as they are, and the link can be made again. The user ticks that NetRisk stops " +
        "counting the dependency." + LinkNote,
        AgentWritePermissions.ThirdPartyWrite,
        AgentSchema.Object(AgentSchema.Id("third_party_id", "The third party."), AgentSchema.Id("entity_id", "The entity it is linked to."),
            AgentWorkspaceWrites.Version("third party", ReadTool)),
        async (call, args, ct) =>
        {
            var id = args.Id("third_party_id");
            var entityId = args.Id("entity_id");
            var version = args.Version();

            var party = await PartyAsync(call.Classification, w, id, ct);
            if (AgentVersions.ThirdParty(party) != version) throw AgentEditArgs.Stale(ReadTool);
            // Classified before anything is said of the link: whether a withheld entity has one is withheld too.
            await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(entityId), edit: true, ct);
            var link = LinkTo(party, entityId) ?? throw new AgentToolException(AgentToolErrors.Invalid,
                $"Entity #{AgentWorkspaceWrites.Number(entityId)} is not linked to this third party. Nothing was written; read {ReadTool} again.");

            var field = UnlinkedFieldPrefix + AgentWorkspaceWrites.Number(entityId);
            var shown = RowsOf(field, link);
            var item = new AgentItemRef(AgentItemKinds.ThirdParty, id);
            AgentEditPlan? plan = null;
            plan = new AgentEditPlan(item, AgentRiskReviewTools.Label(party.Name), shown, AgentRiskLinkTools.Unlinked, async cancellation =>
            {
                var classification = AgentEntityTools.FreshClassification(call);
                var fresh = await PartyAsync(classification, w, id, cancellation);
                await classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(entityId), edit: true, cancellation);
                // The version covers which entities are linked, not the link's description nor the entity's name.
                if (AgentVersions.ThirdParty(fresh) != version || LinkTo(fresh, entityId) is not { } now ||
                    !RowsOf(field, now).SequenceEqual(shown))
                    throw AgentEditArgs.ChangedSincePrepared(ReadTool);

                await AgentWorkspaceWrites.SendAsync(() => w.ThirdParties.UnlinkAsync(id, entityId), "NetRisk refused to remove this link.",
                    ReadTool);
                // The route answers nothing: the version the next write takes is read back.
                Report(plan!, item, AgentRiskLinkTools.Unlinked, entityId, field,
                    await AgentWorkspaceWrites.TryReadAsync<ThirdPartyDto>(async () => await w.ThirdParties.GetThirdPartyAsync(id)));
                return null;
            }, version) { SideEffectsKey = UnlinkSideEffectsKey, AcknowledgementKeys = new[] { AckUnlinkKey } };
            return plan;
        }, alwaysConfirms: true, resultType: typeof(AgentThirdPartyLinkResult));

    // ---- shared ------------------------------------------------------------------------------------------------------

    private static ThirdPartyLinkDto? LinkTo(ThirdPartyDto party, int entityId) =>
        (party.Links ?? new()).FirstOrDefault(l => l.EntityId == entityId);

    /// <summary>The entity a link names, read now: how the dialog names it and the kind of link it makes; withheld is refused (T362).</summary>
    private static async Task<(string Label, ThirdPartyLinkKind? Kind)> TargetAsync(AgentClassificationScope classification,
        AgentEditServices s, int entityId, CancellationToken ct)
    {
        var entity = await s.Entities.GetByIdFromServerAsync(entityId) ?? throw AgentToolErrors.NotFoundError("entity");
        await classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(entityId), edit: true, ct);
        return (AgentRiskEntityTools.EntityLabel(entity, entityId), KindOf(entity.DefinitionName));
    }

    /// <summary>The rows of a link that goes: the entity by name (its id when NetRisk gives none), the kind and the description.</summary>
    private static List<AgentFieldChange> RowsOf(string field, ThirdPartyLinkDto link)
    {
        var number = "#" + AgentWorkspaceWrites.Number(link.EntityId);
        var rows = new List<AgentFieldChange>
        {
            new(field, AgentWriteDisplay.Line(link.EntityName) is { Length: > 0 } name
                ? AgentRiskReviewTools.Label(name) + " (" + number + ")" : number, null),
            new(LinkKindField, AgentSchema.ChoiceName(link.Kind), null)
        };
        if (!string.IsNullOrWhiteSpace(link.Description)) rows.Add(new AgentFieldChange(LinkDescriptionField, link.Description, null));
        return rows;
    }

    private static void Report(AgentEditPlan plan, AgentItemRef item, string outcome, int entityId, string field, ThirdPartyDto? after) =>
        plan.ReportResult(new AgentThirdPartyLinkResult(outcome, item.Id, entityId, after is null ? null : AgentVersions.ThirdParty(after)),
            new[] { (item, (IReadOnlyList<string>)new[] { field }) }, item + ": " + field);
}
