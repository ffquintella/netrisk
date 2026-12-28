using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GUIClient.Agents.ReadTools;
using Model.AiGovernance;

namespace GUIClient.Agents.EditTools;

/// <summary>What a link tool did, by ids only (S80 D3): no name, no note, and no count, which would tell of a link that is withheld.</summary>
/// <param name="Outcome">linked, unlinked, or already_linked (nothing written, no dialog).</param>
/// <param name="Version">The model's version, which a link leaves as it was; null when it could not be read back.</param>
public sealed record AgentAiModelRiskLinkResult(string Outcome, int ModelId, int RiskId, string? Version);

// T656 (S80): the risks a model is involved in. Linking edits the risk, as the section's routes say (RequireRiskmanagement):
// both that and the inventory's permission are asked. A link derives flag 11 on the risk; it opens and closes no gate.
public static partial class AgentAiModelTools
{
    public const string LinkToolName = "link_ai_model_risk";
    public const string UnlinkToolName = "unlink_ai_model_risk";

    public const string LinkNoteField = "link_note";

    private const string NoteArgument = "note";

    private const string LinkToolNote =
        " A risk this user cannot see — missing or outside the user's scope — gets one answer. A retired model is evidence: its links " +
        "take no change. The user approves every change on screen and sees the risk by subject; the answer carries ids only.";

    // GET /AiModels/{id} (RequireAiGovernanceRead), GET /Risks and PUT /AiModels/{id}/Risks/{riskId} (RequireRiskmanagement).
    private static IAgentTool Link(AgentEditServices s, AgentWorkspaceServices w) => new AgentEditTool(LinkToolName,
        "Link one existing risk to an AI model, as the AI models section does: the risk then involves the model, and NetRisk derives " +
        "its AI flag (11) from the link. A risk already linked is answered already_linked, with nothing written and no dialog: its " +
        "note stays as it is. The model's risks are listed by " + ReadTool + "." + LinkToolNote,
        AgentWritePermissions.AiModelRiskLink,
        AgentSchema.Object(AgentSchema.Id("model_id", "The AI model."), AgentSchema.Id("risk_id", "The risk id."),
            AgentWorkspaceWrites.Version("AI model", ReadTool),
            AgentWorkspaceWrites.Text(NoteArgument, AiGovernanceLimits.MaxRiskLinkNoteLength, "How the risk involves the model." + CasesOnly)),
        async (call, args, ct) =>
        {
            var id = args.Id("model_id");
            var riskId = args.Id("risk_id");
            var version = args.Version();
            var note = Described(args, NoteArgument, AiGovernanceLimits.MaxRiskLinkNoteLength);

            var model = await ModelAsync(call.Classification, w, id, ct);
            if (AgentVersions.AiModel(model) != version) throw AgentEditArgs.Stale(ReadTool);
            var risk = (await AgentWorkspaceWrites.RisksAsync(call.Classification, s, new[] { riskId }, ct)).Single();

            var item = new AgentItemRef(AgentItemKinds.AiModel, id);
            var label = AgentRiskReviewTools.Label(model.Name);
            if (LinkTo(model, riskId) is not null)
            {
                // Idempotence, and never the route: linking again would replace the link's note, with nothing when none is sent.
                var already = new AgentEditPlan(item, label, Array.Empty<AgentFieldChange>(), AgentRiskLinkTools.AlreadyLinked,
                    _ => Task.FromResult<string?>(null));
                already.ReportResult(new AgentAiModelRiskLinkResult(AgentRiskLinkTools.AlreadyLinked, id, riskId, version));
                return already;
            }
            EnsureNotRetired(model);

            var shown = AgentWorkspaceWrites.Shown(new[] { risk });
            var field = AgentRiskLinkTools.LinkedFieldPrefix + AgentWorkspaceWrites.Number(riskId);
            var changes = new List<AgentFieldChange> { new(field, null, AgentWorkspaceWrites.Named(risk)) };
            if (note is not null) changes.Add(new AgentFieldChange(LinkNoteField, null, note));

            AgentEditPlan? plan = null;
            plan = new AgentEditPlan(item, label, changes, AgentRiskLinkTools.Linked, async cancellation =>
            {
                var fresh = await UnchangedAsync(call, s, w, id, version, riskId, shown, cancellation);
                // A link is not in the model's version: one made meanwhile, with its note, is not to be written over.
                if (LinkTo(fresh, riskId) is not null) throw AgentEditArgs.ChangedSincePrepared(ReadTool);

                await AgentWorkspaceWrites.SendAsync<object>(
                    async () => await w.AiModels.LinkRiskAsync(id, riskId, new AiModelRiskLinkRequest { Note = note }),
                    "NetRisk refused this link: the model was retired.", ReadTool,
                    async () => await w.AiModels.GetModelAsync(id) is { } now ? LinkTo(now, riskId) : null);
                await ReportLinkAsync(plan!, w, item, AgentRiskLinkTools.Linked, riskId, field);
                return null;
            }, version) { SideEffectsKey = LinkSideEffectsKey };
            return plan;
        }, alwaysConfirms: true, resultType: typeof(AgentAiModelRiskLinkResult));

    // GET /AiModels/{id} (RequireAiGovernanceRead), GET /Risks and DELETE /AiModels/{id}/Risks/{riskId} (RequireRiskmanagement).
    private static IAgentTool Unlink(AgentEditServices s, AgentWorkspaceServices w) => new AgentEditTool(UnlinkToolName,
        "Remove one risk's link to an AI model, as the AI models section does; the link must exist now (" + ReadTool + "). Its note " +
        "goes with it, and the AI flag (11) NetRisk derived from the link is reverted when nothing else holds it. The risk and the " +
        "model stay as they are, and the link can be made again. The user ticks that the risk no longer involves the model." + LinkToolNote,
        AgentWritePermissions.AiModelRiskLink,
        AgentSchema.Object(AgentSchema.Id("model_id", "The AI model."), AgentSchema.Id("risk_id", "The risk id."),
            AgentWorkspaceWrites.Version("AI model", ReadTool)),
        async (call, args, ct) =>
        {
            var id = args.Id("model_id");
            var riskId = args.Id("risk_id");
            var version = args.Version();

            var model = await ModelAsync(call.Classification, w, id, ct);
            if (AgentVersions.AiModel(model) != version) throw AgentEditArgs.Stale(ReadTool);
            // Classified before anything is said of the link: whether a withheld risk has one is withheld too.
            var risk = (await AgentWorkspaceWrites.RisksAsync(call.Classification, s, new[] { riskId }, ct)).Single();
            var link = LinkTo(model, riskId) ?? throw new AgentToolException(AgentToolErrors.Invalid,
                $"Risk #{AgentWorkspaceWrites.Number(riskId)} is not linked to this AI model. Nothing was written; read {ReadTool} again.");
            EnsureNotRetired(model); // the server lets it go; a retired model's links are why it is kept

            var shown = AgentWorkspaceWrites.Shown(new[] { risk });
            var field = AgentRiskLinkTools.UnlinkedFieldPrefix + AgentWorkspaceWrites.Number(riskId);
            var changes = new List<AgentFieldChange> { new(field, AgentWorkspaceWrites.Named(risk), null) };
            if (!string.IsNullOrWhiteSpace(link.Note)) changes.Add(new AgentFieldChange(LinkNoteField, link.Note, null));

            var item = new AgentItemRef(AgentItemKinds.AiModel, id);
            AgentEditPlan? plan = null;
            plan = new AgentEditPlan(item, AgentRiskReviewTools.Label(model.Name), changes, AgentRiskLinkTools.Unlinked, async cancellation =>
            {
                var fresh = await UnchangedAsync(call, s, w, id, version, riskId, shown, cancellation);
                // The version does not cover the links: one gone, or whose note changed, is not what the user saw go.
                if (LinkTo(fresh, riskId) is not { } now || now.Note != link.Note) throw AgentEditArgs.ChangedSincePrepared(ReadTool);

                await AgentWorkspaceWrites.SendAsync(() => w.AiModels.UnlinkRiskAsync(id, riskId), "NetRisk refused to remove this link.", ReadTool);
                await ReportLinkAsync(plan!, w, item, AgentRiskLinkTools.Unlinked, riskId, field);
                return null;
            }, version) { SideEffectsKey = UnlinkSideEffectsKey, AcknowledgementKeys = new[] { AckUnlinkKey } };
            return plan;
        }, alwaysConfirms: true, resultType: typeof(AgentAiModelRiskLinkResult));

    // ---- shared ------------------------------------------------------------------------------------------------------

    private static AiModelRiskDto? LinkTo(AiModelDto model, int riskId) => (model.Risks ?? new()).FirstOrDefault(r => r.RiskId == riskId);

    /// <summary>The model and the risk read again after the approval, under a classification view of their own; any difference is stale.</summary>
    private static async Task<AiModelDto> UnchangedAsync(AgentToolCall call, AgentEditServices s, AgentWorkspaceServices w, int id,
        string version, int riskId, string shown, CancellationToken ct)
    {
        var classification = AgentEntityTools.FreshClassification(call);
        var fresh = await ModelAsync(classification, w, id, ct);
        if (AgentVersions.AiModel(fresh) != version) throw AgentEditArgs.ChangedSincePrepared(ReadTool);
        await AgentWorkspaceWrites.RisksUnchangedAsync(classification, s, new[] { riskId }, shown, ReadTool, ct);
        return fresh;
    }

    private static async Task ReportLinkAsync(AgentEditPlan plan, AgentWorkspaceServices w, AgentItemRef item, string outcome, int riskId, string field)
    {
        var after = await AgentWorkspaceWrites.TryReadAsync<AiModelDto>(async () => await w.AiModels.GetModelAsync(item.Id));
        plan.ReportResult(new AgentAiModelRiskLinkResult(outcome, item.Id, riskId, after is null ? null : AgentVersions.AiModel(after)),
            new[] { (item, (IReadOnlyList<string>)new[] { field }) }, item + ": " + field);
    }
}
