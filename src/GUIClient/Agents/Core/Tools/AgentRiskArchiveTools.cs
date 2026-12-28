using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using GUIClient.Agents.ReadTools;
using Model.DecisionCycle;
using Model.Risks;
using RiskStatus = Model.Risks.RiskStatus;

namespace GUIClient.Agents.EditTools;

/// <summary>
/// T659 (S80 D9): <c>archive_risk</c> and <c>reopen_risk_archive</c>, the Archive section's writes under the close-risk
/// permission its routes need. Archiving closes the risk, so it asks what <c>close_risk</c> asks: the same rules checked before
/// the user is, the same open-work boxes. The archive's quarterly review is a sign-off (D5) and no tool.
/// </summary>
public static class AgentRiskArchiveTools
{
    public const string ArchiveToolName = "archive_risk";
    public const string ReopenToolName = "reopen_risk_archive";
    private const string ReadTool = "list_risk_archives";

    public const string Archived = "archived";
    public const string Reopened = "reopened";

    public const string StatusField = "status";
    public const string CloseReasonField = "close_reason";
    public const string ReviewRequestedField = "review_requested";

    /// <summary>The archive entry's own rows; the risk screen, which does not show it, names them in its notice.</summary>
    public const string FieldPrefix = "archive ";
    public const string JustificationField = FieldPrefix + "justification";
    public const string ConditionFieldPrefix = FieldPrefix + "reopens on ";
    public const string ReopenReasonField = FieldPrefix + "reopen_reason";

    /// <summary>What stays on the risk, by count: "archive keeps reviews".</summary>
    public const string KeptFieldPrefix = FieldPrefix + "keeps ";

    /// <summary>Dialog lines (three <c>Localization*.resx</c>); the boxes are close_risk's.</summary>
    public const string ArchiveSideEffectsKey = "AgentArchiveRiskSideEffectsMSG";
    public const string ReopenSideEffectsKey = "AgentReopenRiskArchiveSideEffectsMSG";

    public static IReadOnlyList<string> DialogKeys { get; } = new[] { ArchiveSideEffectsKey, ReopenSideEffectsKey };

    /// <summary>The statuses a reopened risk goes back to (<c>RiskArchiveService.Restorable</c>); from any other, New.</summary>
    private static readonly IReadOnlyList<string> Restorable = new[]
    {
        RiskHelper.GetRiskStatusName(RiskStatus.New), RiskHelper.GetRiskStatusName(RiskStatus.MitigationPlanned),
        RiskHelper.GetRiskStatusName(RiskStatus.ManagementReview)
    };

    public static IEnumerable<IAgentTool> Edits(AgentEditServices s)
    {
        if (s.Workspace is not { } w) yield break;
        yield return Archive(s, w);
        yield return Reopen(s, w);
    }

    // ---- archive_risk ------------------------------------------------------------------------------------------------

    private static JsonObject ConditionSchema() => AgentSchema.Object(
        AgentSchema.Choice<ReassessmentTriggerType>("trigger_type", "The kind of event that reopens the archive.") with { Item3 = true },
        AgentWorkspaceWrites.Text("description", DecisionCycleLimits.MaxConditionDescriptionLength, "What exactly would reopen it."));

    // GET /Risks, /Risks/{id}/Mitigation, /RiskFlags/Risks/{id} and GET /Risks/CloseReasons as close_risk; what the dialog
    // counts as kept (RequireRiskmanagement); POST /RiskArchive/Risks/{riskId} (RequireCloseRisk).
    private static IAgentTool Archive(AgentEditServices s, AgentWorkspaceServices w) => new AgentEditTool(ArchiveToolName,
        "Archive one open risk, as the Archive section does: NetRisk closes it with a close reason id from " +
        "list_risk_review_options and a justification (10 to 4,000 characters, at most 20 lines), records that decision, asks for " +
        "the archive's review every three months, and reopens the risk when an event of one of the trigger types named happens. A " +
        "risk with open work (an active mitigation or a review request) is refused unless accept_open_work is true, and then the " +
        "user must also tick each fact on screen. An archiving NetRisk's rules would refuse is refused. The user approves every " +
        "archiving on screen; the archive's own review is a sign-off and stays with the user.",
        AgentWritePermissions.RiskArchive,
        AgentSchema.Object(AgentSchema.Id("risk_id", "The risk id."), AgentWorkspaceWrites.Version("risk", "get_risk"),
            AgentSchema.Id("close_reason_id", "A close reason id from list_risk_review_options."),
            AgentWorkspaceWrites.Text("justification", DecisionCycleLimits.MaxJustificationLength,
                "Why the risk is not worth treating (10 to 4,000 characters, at most 20 lines).", required: true,
                min: AgentWorkspaceWrites.ReasonMinLength),
            ("conditions", new JsonObject
            {
                ["type"] = "array", ["minItems"] = 1, ["maxItems"] = Enum.GetValues<ReassessmentTriggerType>().Length,
                ["description"] = "What reopens the archive: at least one trigger type, each once.", ["items"] = ConditionSchema()
            }, true),
            AgentSchema.Flag("accept_open_work",
                "Archive although the risk still has open work; the user must then tick each open item on screen.")),
        async (call, args, ct) =>
        {
            var id = args.Id("risk_id");
            var version = args.Version();
            var reasonId = args.Id("close_reason_id");
            var justification = AgentWorkspaceWrites.Reason(args, "justification", DecisionCycleLimits.MaxJustificationLength);
            var conditions = Conditions(args);
            var acceptOpenWork = args.Flag("accept_open_work") ?? false;

            var (risk, _) = await AgentRiskReviewTools.VisibleRiskAsync(call, s, id, ct);
            if (await AgentRiskReads.VersionAsync(s.Risks, risk) != version) throw AgentEditArgs.Stale("get_risk");
            if (AgentWorkspaceWrites.IsClosed(risk))
                throw new AgentToolException(AgentToolErrors.Invalid,
                    "This risk is already closed; only an open one is archived. Nothing was written.");
            var closeReason = (await Task.Run(() => s.Risks.GetRiskCloseReasons(), ct) ?? throw AgentToolErrors.NoAnswerError())
                              .FirstOrDefault(r => r.Value == reasonId) ?? throw AgentToolErrors.NotFoundError("close reason");
            await AgentRiskReviewTools.EnsureTheServerWouldCloseAsync(call, s, id);

            var (mitigationOpen, reviewOpen) = await AgentRiskReviewTools.OpenWorkAsync(s, risk);
            if ((mitigationOpen || reviewOpen) && !acceptOpenWork)
                throw new AgentToolException(AgentToolErrors.OpenWork,
                    "This risk still has open work (" + AgentRiskReviewTools.OpenWorkText(mitigationOpen, reviewOpen) + "). Nothing " +
                    "was written. Send accept_open_work: true only if the user wants it archived anyway; they will then have to tick " +
                    "it on screen.");
            var acknowledgements = new List<string>();
            if (mitigationOpen) acknowledgements.Add(AgentRiskReviewTools.ActiveMitigationAcknowledgementKey);
            if (reviewOpen) acknowledgements.Add(AgentRiskReviewTools.ReviewRequestedAcknowledgementKey);

            var changes = new List<AgentFieldChange>
            {
                new(StatusField, AgentRiskReviewTools.Label(risk.Status), AgentRiskReviewTools.ClosedStatus),
                new(CloseReasonField, null, AgentRiskReviewTools.Named(closeReason.Value, closeReason.Name)),
                new(JustificationField, null, justification)
            };
            changes.AddRange(conditions.Select(c => new AgentFieldChange(
                ConditionFieldPrefix + AgentSchema.ChoiceName(c.TriggerType!.Value), null, c.Description ?? "any such event")));
            var fields = changes.Select(c => c.Field).ToList();
            var kept = await KeptAsync(call, s, w, id);
            changes.AddRange(kept);

            var item = new AgentItemRef(AgentItemKinds.Risk, id);
            AgentEditPlan? plan = null;
            plan = new AgentEditPlan(item, AgentRiskReviewTools.Label(risk.Subject), changes, Archived, async cancellation =>
            {
                var fresh = await AgentRiskReviewTools.UnchangedSinceAsync(s, id, version);
                await AgentEntityTools.FreshClassification(call).EnsureVisibleAsync(AgentItemLinks.ForRisk(fresh), edit: true, cancellation);
                // Neither the mitigation's progress, nor Gate A or the latest review, is in the risk's version.
                var (mitigationNow, reviewNow) = await AgentRiskReviewTools.OpenWorkAsync(s, fresh);
                if (mitigationNow && !mitigationOpen || reviewNow && !reviewOpen || !(await KeptAsync(call, s, w, id)).SequenceEqual(kept))
                    throw AgentEditArgs.ChangedSincePrepared("get_risk");
                await AgentRiskReviewTools.EnsureTheServerWouldCloseAsync(call, s, id);

                await AgentWorkspaceWrites.SendAsync(() => w.DecisionCycle.ArchiveAsync(id, new RiskArchiveRequest
                    {
                        Justification = justification, CloseReason = closeReason.Value, Conditions = conditions
                    }),
                    "NetRisk's governance rules refused archiving this risk: a management review, a counter-signature, Gate A, " +
                    "segregation of duties (its owner, manager or submitter may not archive it), or an indicator already in the breach " +
                    "that would reopen it. Ask the user.", ReadTool,
                    async () => (await w.DecisionCycle.GetRiskArchivesAsync(id))?.FirstOrDefault(a => a.State == RiskArchiveState.Live));
                var newVersion = await AgentRiskReviewTools.TryVersion(s, id);
                plan!.ReportResult(new AgentEditResult(Archived, item.Kind, id, newVersion, fields), new[] { item },
                    item + " archived, fields " + string.Join(",", fields), fields);
                return newVersion;
            }, version) { AcknowledgementKeys = acknowledgements, SideEffectsKey = ArchiveSideEffectsKey };
            return plan;
        }, alwaysConfirms: true);

    private static List<RiskArchiveConditionRequest> Conditions(AgentEditArgs args)
    {
        var conditions = args.Objects("conditions", 1, Enum.GetValues<ReassessmentTriggerType>().Length, ConditionSchema())
            .Select(item => new RiskArchiveConditionRequest
            {
                TriggerType = item.OptionalChoice<ReassessmentTriggerType>("trigger_type") ?? throw AgentWorkspaceWrites.Required("trigger_type"),
                Description = item.Text("description", DecisionCycleLimits.MaxConditionDescriptionLength)
            }).ToList();
        return conditions.Select(c => c.TriggerType).Distinct().Count() == conditions.Count
            ? conditions
            : throw AgentRiskReviewTools.Invalid("conditions", "names a trigger type twice");
    }

    /// <summary>
    /// The risk's reviews and links the archive leaves in place, by count, for the user only (S80 D9). The reviews are read only
    /// by a user their policy admits, as close_risk does. A read that fails fails the call.
    /// </summary>
    private static async Task<IReadOnlyList<AgentFieldChange>> KeptAsync(AgentToolCall call, AgentEditServices s, AgentWorkspaceServices w, int id)
    {
        var rows = new List<AgentFieldChange>();
        void Kept(string what, int? count)
        {
            var text = AgentWorkspaceWrites.Number(count ?? throw AgentToolErrors.NoAnswerError());
            rows.Add(new AgentFieldChange(KeptFieldPrefix + what, text, text));
        }

        if (AgentToolPermission.AnyOf(AgentReadToolCatalog.ReviewPermissions).IsHeldBy(call.User))
            Kept("reviews", (await Task.Run(() => s.Risks.GetRiskMgmtReviews(id)))?.Count);
        Kept("acceptances", (await s.Governance.GetAcceptancesAsync(id))?.Count);
        Kept("decisions", (await s.RiskFlags.GetDecisionsAsync(id))?.Count);
        Kept("finding_links", (await s.Risks.GetVulnerabilitiesAsync(id))?.Count);
        Kept("technique_links", (await s.Signals.GetRiskTechniquesAsync(id))?.Count);
        Kept("correlations", (await w.TailRisk.GetCorrelationsAsync(id))?.Count);
        return rows;
    }

    // ---- reopen_risk_archive -------------------------------------------------------------------------------------------

    // GET /RiskArchive/Risks/{riskId} (RequireRiskmanagement) and POST /RiskArchive/Risks/{riskId}/Reopen (RequireCloseRisk).
    private static IAgentTool Reopen(AgentEditServices s, AgentWorkspaceServices w) => new AgentEditTool(ReopenToolName,
        "Reopen one archived risk, as the Archive section does, with a reason (10 to 2,000 characters, at most 20 lines): the risk goes " +
        "back to the status it had and a review of it is requested; the archive entry stays in the history as reopened. Takes the " +
        "'version' of the risk's live entry from " + ReadTool + ". A risk closed without an archive is refused: reopening that one " +
        "stays with the user. The user approves every reopening on screen.",
        AgentWritePermissions.RiskArchive,
        AgentSchema.Object(AgentSchema.Id("risk_id", "The archived risk."), AgentWorkspaceWrites.Version("live archive entry", ReadTool),
            AgentWorkspaceWrites.Text("reason", DecisionCycleLimits.MaxReopenReasonLength,
                "Why the archive is reopened (10 to 2,000 characters, at most 20 lines).", required: true,
                min: AgentWorkspaceWrites.ReasonMinLength)),
        async (call, args, ct) =>
        {
            var id = args.Id("risk_id");
            var version = args.Version();
            var reason = AgentWorkspaceWrites.Reason(args, "reason", DecisionCycleLimits.MaxReopenReasonLength);

            var (risk, _) = await AgentRiskReviewTools.VisibleRiskAsync(call, s, id, ct);
            var live = await LiveAsync(w, id) ?? throw AgentWorkspaceWrites.RefusedByRule(
                "This risk has no live archive: it was never archived, or its archive was already reopened.");
            if (AgentVersions.RiskArchive(live) != version) throw AgentEditArgs.Stale(ReadTool);

            var restored = Restorable.FirstOrDefault(status => string.Equals(status, live.PreviousStatus, StringComparison.OrdinalIgnoreCase))
                           ?? Restorable[0];
            var changes = new List<AgentFieldChange>
            {
                new(StatusField, AgentRiskReviewTools.Label(risk.Status), restored), new(ReopenReasonField, null, reason)
            };
            if (!risk.ReviewRequested) changes.Add(new AgentFieldChange(ReviewRequestedField, null, "yes"));
            var fields = changes.Select(c => c.Field).ToList();
            var riskVersion = await AgentRiskReads.VersionAsync(s.Risks, risk);

            var item = new AgentItemRef(AgentItemKinds.Risk, id);
            AgentEditPlan? plan = null;
            plan = new AgentEditPlan(item, AgentRiskReviewTools.Label(risk.Subject), changes, Reopened, async cancellation =>
            {
                Risk fresh;
                try
                {
                    fresh = await AgentRiskReviewTools.UnchangedSinceAsync(s, id, riskVersion);
                }
                catch (AgentToolException ex) when (ex.Status == AgentToolErrors.Stale)
                {
                    throw AgentEditArgs.ChangedSincePrepared(ReadTool);
                }
                await AgentEntityTools.FreshClassification(call).EnsureVisibleAsync(AgentItemLinks.ForRisk(fresh), edit: true, cancellation);
                if (await LiveAsync(w, id) is not { } now || AgentVersions.RiskArchive(now) != version)
                    throw AgentEditArgs.ChangedSincePrepared(ReadTool);

                await AgentWorkspaceWrites.SendAsync(() => w.DecisionCycle.ReopenArchiveAsync(id, new RiskArchiveReopenRequest { Reason = reason }),
                    "NetRisk refused to reopen this risk: it has no live archive.", ReadTool,
                    async () => (await w.DecisionCycle.GetRiskArchivesAsync(id))?.FirstOrDefault(a => a.Id == live.Id && a.State == RiskArchiveState.Reopened));
                // The risk's own version: what the next change to the reopened risk takes.
                var newVersion = await AgentRiskReviewTools.TryVersion(s, id);
                plan!.ReportResult(new AgentEditResult(Reopened, item.Kind, id, newVersion, fields), new[] { item },
                    item + " archive reopened, fields " + string.Join(",", fields), fields);
                return newVersion;
            }, version) { SideEffectsKey = ReopenSideEffectsKey };
            return plan;
        }, alwaysConfirms: true);

    private static async Task<RiskArchiveDto?> LiveAsync(AgentWorkspaceServices w, int riskId) =>
        (await w.DecisionCycle.GetRiskArchivesAsync(riskId) ?? throw AgentToolErrors.NoAnswerError())
        .FirstOrDefault(a => a.State == RiskArchiveState.Live);
}
