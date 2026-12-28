using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DAL.Enums;
using GUIClient.Agents.ReadTools;
using Model.DataCatalogue;
using Tools.Risks;

namespace GUIClient.Agents.EditTools;

/// <summary>What a link tool did, by ids only (S80 D3): no name, and no count, which would tell of a link that is withheld.</summary>
/// <param name="Outcome">linked, unlinked, or already_linked (nothing written, no dialog).</param>
/// <param name="Version">The impact report's version now; null when it could not be read back.</param>
public sealed record AgentDpiaLinkResult(string Outcome, int DpiaId, int EntityId, string? Version);

// T654 (S80): what a draft impact report covers — a data record or a business process, the only things the section links one to.
public static partial class AgentDpiaTools
{
    public const string LinkToolName = "link_dpia";
    public const string UnlinkToolName = "unlink_dpia";

    public const string LinkedFieldPrefix = "linked entity #";
    public const string UnlinkedFieldPrefix = "unlinked entity #";
    public const string LinkKindField = "link_kind";

    /// <summary>The retirement's rows naming what the report covered: "covered entity #5".</summary>
    public const string CoveredFieldPrefix = "covered entity #";

    private const string LinkNote =
        " Only a draft takes a change: an approved report is frozen and a retired one is evidence. The user approves every change on " +
        "screen and sees the entity by name; the answer carries ids only.";

    /// <summary>What the server lets a report cover, and the kind each makes (<c>DataCatalogueService.DpiaTargets</c>).</summary>
    private static DpiaLinkKind? KindOf(string? definition) => definition switch
    {
        RiskChainSchema.DataDefinition => DpiaLinkKind.DataRecord,
        RiskChainSchema.ProcessDefinition => DpiaLinkKind.BusinessProcess,
        _ => null
    };

    // GET /DataCatalogue/Dpias/{id} (RequireDataCatalogueRead), GET /Entities/{id} (valid user) and PUT
    // /DataCatalogue/Dpias/{id}/Links/{entityId} ([PermissionAuthorize(data_catalogue_manage)]).
    private static IAgentTool Link(AgentEditServices s, AgentWorkspaceServices w) => new AgentEditTool(LinkToolName,
        "Say that a draft impact report (DPIA) covers one data record or business process (definitions organizationData and " +
        "businessProcess), as the Data protection impact assessments section does; any other entity is refused. One it already " +
        "covers is answered already_linked, with nothing written and no dialog." + LinkNote,
        AgentWritePermissions.DataCatalogueWrite,
        AgentSchema.Object(AgentSchema.Id("dpia_id", "The impact report."), AgentSchema.Id("entity_id", "The data record or process it covers."),
            AgentWorkspaceWrites.Version("impact report", ReadTool)),
        async (call, args, ct) =>
        {
            var id = args.Id("dpia_id");
            var entityId = args.Id("entity_id");
            var version = args.Version();

            var report = await ReportAsync(w, id);
            if (AgentVersions.Dpia(report) != version) throw AgentEditArgs.Stale(ReadTool);
            var target = await TargetAsync(call.Classification, s, entityId, ct);

            var item = new AgentItemRef(AgentItemKinds.Dpia, id);
            var label = AgentRiskReviewTools.Label(report.Title);
            if (LinkTo(report, entityId) is not null)
            {
                var already = new AgentEditPlan(item, label, Array.Empty<AgentFieldChange>(), AgentRiskLinkTools.AlreadyLinked,
                    _ => Task.FromResult<string?>(null));
                already.ReportResult(new AgentDpiaLinkResult(AgentRiskLinkTools.AlreadyLinked, id, entityId, version));
                return already;
            }
            EnsureDraft(report);
            if (target.Kind is not { } kind)
                throw AgentWorkspaceWrites.RefusedByRule("An impact report covers a data record or a business process, and this entity is neither.");

            var field = LinkedFieldPrefix + AgentWorkspaceWrites.Number(entityId);
            var changes = new List<AgentFieldChange>
            {
                new(field, null, target.Label), new(LinkKindField, null, AgentSchema.ChoiceName(kind))
            };

            AgentEditPlan? plan = null;
            plan = new AgentEditPlan(item, label, changes, AgentRiskLinkTools.Linked, async cancellation =>
            {
                // The entity is not in the report's version: one renamed or withheld meanwhile is not what the user saw.
                if (AgentVersions.Dpia(await ReportAsync(w, id)) != version ||
                    await TargetAsync(AgentEntityTools.FreshClassification(call), s, entityId, cancellation) != target)
                    throw AgentEditArgs.ChangedSincePrepared(ReadTool);

                var after = await AgentWorkspaceWrites.SendAsync(() => w.DataCatalogue.LinkDpiaAsync(id, entityId),
                    "NetRisk refused this link: the impact report is no draft any more, or the entity is not one it may cover.", ReadTool,
                    async () => await w.DataCatalogue.GetDpiaAsync(id) is { } now && LinkTo(now, entityId) is not null ? now : null);
                Report(plan!, item, AgentRiskLinkTools.Linked, entityId, field, after);
                return null;
            }, version) { SideEffectsKey = LinkSideEffectsKey };
            return plan;
        }, alwaysConfirms: true, resultType: typeof(AgentDpiaLinkResult));

    // GET /DataCatalogue/Dpias/{id} (RequireDataCatalogueRead) and DELETE /DataCatalogue/Dpias/{id}/Links/{entityId}
    // ([PermissionAuthorize(data_catalogue_manage)]).
    private static IAgentTool Unlink(AgentWorkspaceServices w) => new AgentEditTool(UnlinkToolName,
        "Say that a draft impact report (DPIA) no longer covers one data record or business process, as the Data protection impact " +
        "assessments section does; the link must exist now (" + ReadTool + "). The entity stays as it is, and the link can be made " +
        "again. The user ticks that the report stops covering it." + LinkNote,
        AgentWritePermissions.DataCatalogueWrite,
        AgentSchema.Object(AgentSchema.Id("dpia_id", "The impact report."), AgentSchema.Id("entity_id", "The entity it covers now."),
            AgentWorkspaceWrites.Version("impact report", ReadTool)),
        async (call, args, ct) =>
        {
            var id = args.Id("dpia_id");
            var entityId = args.Id("entity_id");
            var version = args.Version();

            var report = await ReportAsync(w, id);
            if (AgentVersions.Dpia(report) != version) throw AgentEditArgs.Stale(ReadTool);
            // Classified before anything is said of the link: whether a withheld entity has one is withheld too.
            await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(entityId), edit: true, ct);
            var link = LinkTo(report, entityId) ?? throw new AgentToolException(AgentToolErrors.Invalid,
                $"This impact report does not cover entity #{AgentWorkspaceWrites.Number(entityId)}. Nothing was written; read {ReadTool} again.");
            EnsureDraft(report);

            var field = UnlinkedFieldPrefix + AgentWorkspaceWrites.Number(entityId);
            var shown = new List<AgentFieldChange>
            {
                new(field, NameOf(link), null), new(LinkKindField, AgentSchema.ChoiceName(link.Kind), null)
            };
            var item = new AgentItemRef(AgentItemKinds.Dpia, id);
            AgentEditPlan? plan = null;
            plan = new AgentEditPlan(item, AgentRiskReviewTools.Label(report.Title), shown, AgentRiskLinkTools.Unlinked, async cancellation =>
            {
                var fresh = await ReportAsync(w, id);
                await AgentEntityTools.FreshClassification(call).EnsureVisibleAsync(AgentItemLinks.ForEntity(entityId), edit: true, cancellation);
                // The version covers which entities it covers, not their names.
                if (AgentVersions.Dpia(fresh) != version || LinkTo(fresh, entityId) is not { } now || NameOf(now) != NameOf(link))
                    throw AgentEditArgs.ChangedSincePrepared(ReadTool);

                await AgentWorkspaceWrites.SendAsync(() => w.DataCatalogue.UnlinkDpiaAsync(id, entityId), DraftRefused, ReadTool);
                // The route answers nothing: the version the next write takes is read back.
                Report(plan!, item, AgentRiskLinkTools.Unlinked, entityId, field,
                    await AgentWorkspaceWrites.TryReadAsync<DpiaDto>(async () => await w.DataCatalogue.GetDpiaAsync(id)));
                return null;
            }, version) { SideEffectsKey = UnlinkSideEffectsKey, AcknowledgementKeys = new[] { AckUnlinkKey } };
            return plan;
        }, alwaysConfirms: true, resultType: typeof(AgentDpiaLinkResult));

    // ---- shared ------------------------------------------------------------------------------------------------------

    private static DpiaLinkDto? LinkTo(DpiaDto report, int entityId) =>
        (report.Links ?? new()).FirstOrDefault(l => l.EntityId == entityId);

    /// <summary>What a link names, for the user's dialog: the entity by name, its id when NetRisk gives none.</summary>
    private static string NameOf(DpiaLinkDto link)
    {
        var number = "#" + AgentWorkspaceWrites.Number(link.EntityId);
        return AgentWriteDisplay.Line(link.EntityName) is { Length: > 0 } name ? AgentRiskReviewTools.Label(name) + " (" + number + ")" : number;
    }

    /// <summary>The entity a link names, read now: how the dialog names it and the kind of link it makes; withheld is refused (T362).</summary>
    private static async Task<(string Label, DpiaLinkKind? Kind)> TargetAsync(AgentClassificationScope classification, AgentEditServices s,
        int entityId, CancellationToken ct)
    {
        var entity = await s.Entities.GetByIdFromServerAsync(entityId) ?? throw AgentToolErrors.NotFoundError("entity");
        await classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(entityId), edit: true, ct);
        return (AgentRiskEntityTools.EntityLabel(entity, entityId), KindOf(entity.DefinitionName));
    }

    private static void Report(AgentEditPlan plan, AgentItemRef item, string outcome, int entityId, string field, DpiaDto? after) =>
        plan.ReportResult(new AgentDpiaLinkResult(outcome, item.Id, entityId, after is null ? null : AgentVersions.Dpia(after)),
            new[] { (item, (IReadOnlyList<string>)new[] { field }) }, item + ": " + field);
}
