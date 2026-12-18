using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DAL.Entities;
using GUIClient.Agents.ReadTools;
using Model.Exceptions;

namespace GUIClient.Agents.EditTools;

/// <summary>One link a risk-link tool wrote or found, by ids only (S76 D9): no subject, title or name.</summary>
/// <param name="Outcome">linked, unlinked, or already_linked (nothing written, no dialog).</param>
/// <param name="ItemType">assessment_run or finding: the item the link hangs off.</param>
/// <param name="QuestionId">The question whose answer holds the link; null for a run's own link and a finding's.</param>
public sealed record AgentRiskLinkResult(string Outcome, string ItemType, int ItemId, int? QuestionId, int RiskId);

/// <summary>
/// T577, T578 (S76, docs/features/agent-risk-link-tools.md): a risk linked to, or unlinked from, an assessment run, one
/// run answer (by question) or a finding, one pair per call, through the endpoints the run viewer and the finding editor
/// use. No version argument (D5): what the dialog showed is recorded and compared after approval. Always confirmed,
/// outside the write budget, ids in and out (D9); an existing link is answered already_linked with no dialog (D6).
/// </summary>
public static partial class AgentRiskLinkTools
{
    public const string LinkRunToolName = "link_risk_to_assessment_run";
    public const string UnlinkRunToolName = "unlink_risk_from_assessment_run";
    public const string LinkAnswerToolName = "link_risk_to_assessment_answer";
    public const string UnlinkAnswerToolName = "unlink_risk_from_assessment_answer";
    public const string LinkFindingToolName = "link_risk_to_finding";
    public const string UnlinkFindingToolName = "unlink_risk_from_finding";

    public const string Linked = "linked";
    public const string Unlinked = "unlinked";
    public const string AlreadyLinked = "already_linked";

    /// <summary>One dialog row per link — <c>linked risk #5</c>, <c>question #2 unlinked risk #5</c> — named in the notice only.</summary>
    public const string LinkedFieldPrefix = "linked risk #";
    public const string UnlinkedFieldPrefix = "unlinked risk #";
    public const string QuestionFieldPrefix = "question #";

    public static IReadOnlyList<string> FieldPrefixes { get; } = new[] { LinkedFieldPrefix, UnlinkedFieldPrefix, QuestionFieldPrefix };

    /// <summary>Dialog lines (three <c>Localization*.resx</c>): what NetRisk does when the change lands.</summary>
    public const string LinkAssessmentSideEffectsKey = "AgentLinkRiskToAssessmentSideEffectsMSG";
    public const string UnlinkAssessmentSideEffectsKey = "AgentUnlinkRiskFromAssessmentSideEffectsMSG";
    public const string LinkFindingSideEffectsKey = "AgentLinkRiskToFindingSideEffectsMSG";
    public const string UnlinkFindingSideEffectsKey = "AgentUnlinkRiskFromFindingSideEffectsMSG";

    public static IReadOnlyList<string> SideEffectKeys { get; } = new[]
    {
        LinkAssessmentSideEffectsKey, UnlinkAssessmentSideEffectsKey, LinkFindingSideEffectsKey, UnlinkFindingSideEffectsKey
    };

    public static IEnumerable<IAgentTool> Edits(AgentEditServices s)
    {
        yield return Assessment(s, LinkRunToolName, toAnswer: false, link: true,
            "Link one existing risk to one assessment run, as the run viewer's Risks panel does (an assessment run that " +
            "found the risk). Only the link is written: the run and the risk stay as they are; it is allowed on a submitted " +
            "run. A risk already linked is answered already_linked, with nothing written and no dialog. Ids from " +
            "list_assessment_runs and search_risks; the run's links are listed by get_assessment_run_answers (risk_links).");
        yield return Assessment(s, UnlinkRunToolName, toAnswer: false, link: false,
            "Remove one risk's link from one assessment run; the link must exist now (get_assessment_run_answers, " +
            "risk_links). Only the link goes: the run and the risk stay, and the link can be made again.");
        yield return Assessment(s, LinkAnswerToolName, toAnswer: true, link: true,
            "Link one existing risk to the answer one assessment run holds for one question (question_id), as the run " +
            "viewer's per-answer Risks row does. The question must have a saved answer in the run (answered, commented or " +
            "with a file); allowed on a submitted run. A risk already linked to that answer is answered already_linked, with " +
            "nothing written and no dialog. Each response of get_assessment_run_answers lists its risk_links.");
        yield return Assessment(s, UnlinkAnswerToolName, toAnswer: true, link: false,
            "Remove one risk's link from the answer one assessment run holds for one question; the link must exist now " +
            "(get_assessment_run_answers, risk_links of that response). Only the link goes: the answer and the risk stay.");
        yield return Finding(s, LinkFindingToolName, link: true,
            "Link one existing risk to one finding (vulnerability), as the finding editor's Risks field does, leaving its " +
            "other risks as they are. A risk already linked is answered already_linked, with nothing written and no dialog. " +
            "The finding's linked risks are get_finding's risk_ids; risk ids come from search_risks.");
        yield return Finding(s, UnlinkFindingToolName, link: false,
            "Remove one risk's link from one finding; the link must exist now (get_finding, risk_ids). Only the link goes: " +
            "the finding and the risk stay, and the link can be made again.");
    }

    private const string CommonNote =
        " A risk this user cannot see — missing or outside the user's scope — gets one answer. The user approves every " +
        "change on screen and sees the risk by subject; the answer carries ids only.";

    // ---- assessment runs and answers (T577) ------------------------------------------------------------------------

    private static IAgentTool Assessment(AgentEditServices s, string name, bool toAnswer, bool link, string description) =>
        new AgentEditTool(name, description + CommonNote, AgentWritePermissions.AssessmentRiskLink,
            toAnswer
                ? AgentSchema.Object(AgentSchema.Id("assessment_id", "The assessment id."), AgentSchema.Id("run_id", "The run id."),
                    AgentSchema.Id("question_id", "The question whose answer in this run holds the link."),
                    AgentSchema.Id("risk_id", "The risk id."))
                : AgentSchema.Object(AgentSchema.Id("assessment_id", "The assessment id."), AgentSchema.Id("run_id", "The run id."),
                    AgentSchema.Id("risk_id", "The risk id.")),
            (call, args, ct) => AssessmentLinkAsync(s, call, args, toAnswer, link, ct),
            alwaysConfirms: true, resultType: typeof(AgentRiskLinkResult));

    /// <summary>What the dialog showed of a run link (D5), read at prepare and again after the approval.</summary>
    private sealed record RunLinkState(AssessmentRun Run, string RunVersion, int? AnswerId, bool IsLinked);

    private static async Task<AgentEditPlan> AssessmentLinkAsync(AgentEditServices s, AgentToolCall call, AgentEditArgs args,
        bool toAnswer, bool link, CancellationToken ct)
    {
        var assessmentId = args.Id("assessment_id");
        var runId = args.Id("run_id");
        int? questionId = toAnswer ? args.Id("question_id") : null;
        var riskId = args.Id("risk_id");

        var state = await RunStateAsync(call.Classification, s, assessmentId, runId, questionId, riskId, ct);
        var (risk, riskVersion) = await RiskAsync(call.Classification, s, riskId, ct);

        var item = new AgentItemRef(AgentItemKinds.AssessmentRun, runId);
        var itemLabel = "#" + Number(runId) + (questionId is { } q ? ", " + QuestionLabel(s, assessmentId, q) : "");
        if (link && state.IsLinked)
            return AlreadyLinkedPlan(item, itemLabel, new AgentRiskLinkResult(AlreadyLinked, AgentItemKinds.AssessmentRun,
                runId, questionId, riskId));
        if (!link && !state.IsLinked)
            throw new AgentToolException(AgentToolErrors.Invalid,
                $"Risk #{Number(riskId)} is not linked to {Target(runId, questionId)}. Nothing was written; read " +
                "get_assessment_run_answers again.");

        var field = Field(questionId, link, riskId);
        AgentEditPlan? plan = null;
        plan = new AgentEditPlan(item, itemLabel, new[] { Change(field, link, risk) }, link ? Linked : Unlinked,
            async cancellation =>
            {
                // D5: the run, the answer row, the link and the risk as the dialog showed them, none classified meanwhile.
                var classification = AgentEntityTools.FreshClassification(call);
                var now = await RunStateAsync(classification, s, assessmentId, runId, questionId, riskId, cancellation);
                if (now.RunVersion != state.RunVersion || now.AnswerId != state.AnswerId || now.IsLinked != state.IsLinked)
                    throw AgentEditArgs.ChangedSincePrepared("get_assessment_run_answers");
                await RiskUnchangedAsync(classification, s, riskId, riskVersion, "get_assessment_run_answers", cancellation);

                await RefusedAsNoRisk(riskId, () => (now.AnswerId, link) switch
                {
                    ({ } answer, true) => s.Assessments.LinkAnswerRiskAsync(runId, answer, riskId),
                    ({ } answer, false) => s.Assessments.UnlinkAnswerRiskAsync(runId, answer, riskId),
                    (null, true) => s.Assessments.LinkRunRiskAsync(runId, riskId),
                    (null, false) => s.Assessments.UnlinkRunRiskAsync(runId, riskId)
                });
                plan!.ReportResult(new AgentRiskLinkResult(link ? Linked : Unlinked, AgentItemKinds.AssessmentRun, runId,
                        questionId, riskId), new[] { item },
                    $"assessment_run {Number(runId)}: {field}", new[] { field });
                return null;
            })
        {
            // A link is neither the run's record nor in its version: an open run dialog's copy stays current.
            MovesVersion = false,
            SideEffectsKey = link ? LinkAssessmentSideEffectsKey : UnlinkAssessmentSideEffectsKey
        };
        return plan;
    }

    /// <summary>The run, refused when withheld (T362) before its answers or links are read, then the answer row and the link.</summary>
    private static async Task<RunLinkState> RunStateAsync(AgentClassificationScope classification, AgentEditServices s,
        int assessmentId, int runId, int? questionId, int riskId, CancellationToken ct)
    {
        var run = (s.Assessments.GetAssessmentRuns(assessmentId) ?? throw AgentToolErrors.NoAnswerError())
                  .FirstOrDefault(r => r.Id == runId) ?? throw AgentToolErrors.NotFoundError("run of this assessment");
        await classification.EnsureVisibleAsync(AgentItemLinks.ForRun(run), edit: true, ct);
        int? answerId = null;
        if (questionId is { } q)
        {
            // D8: the run's saved answer for the question (assessment_run_answers), the row the S72 answer routes take.
            var drafts = await s.Assessments.GetDraftAnswersAsync(runId) ?? throw AgentToolErrors.NoAnswerError();
            answerId = drafts.Where(a => a.AssessmentQuestionId == q).OrderBy(a => a.Id).Select(a => (int?)a.Id).FirstOrDefault()
                       ?? throw new AgentToolException(AgentToolErrors.Invalid,
                           $"Run #{Number(runId)} has no saved answer to question #{Number(q)}: a risk is linked to an " +
                           "answer once it is answered, commented or has a file. Nothing was written.");
        }
        var links = await s.Assessments.GetRunRiskLinksAsync(runId) ?? throw AgentToolErrors.NoAnswerError();
        var list = answerId is { } a ? links.Answers?.FirstOrDefault(l => l.AnswerId == a) : links.Run;
        return new RunLinkState(run, AgentVersions.AssessmentRun(run), answerId,
            list?.Risks?.Any(r => r.RiskId == riskId) == true);
    }

    /// <summary>"question #2 “Text”" for the dialog's item line (the user's only); "question #2" when it cannot be read.</summary>
    private static string QuestionLabel(AgentEditServices s, int assessmentId, int questionId)
    {
        string? text = null;
        try
        {
            text = s.Assessments.GetAssessmentQuestions(assessmentId)?.FirstOrDefault(q => q.Id == questionId)?.Question;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The label only; the change does not depend on it.
        }
        var label = "question #" + Number(questionId);
        return string.IsNullOrWhiteSpace(text) ? label : label + " " + AgentEntityResponsibleTools.Quoted(text);
    }

    private static string Target(int runId, int? questionId) => questionId is { } q
        ? $"the answer to question #{Number(q)} in run #{Number(runId)}"
        : $"run #{Number(runId)}";

    // ---- findings (T578) -------------------------------------------------------------------------------------------

    private static IAgentTool Finding(AgentEditServices s, string name, bool link, string description) =>
        new AgentEditTool(name, description + CommonNote, AgentWritePermissions.FindingRiskLink,
            AgentSchema.Object(AgentSchema.Id("finding_id", "The finding (vulnerability) id."), AgentSchema.Id("risk_id", "The risk id.")),
            (call, args, ct) => FindingLinkAsync(s, call, args, link, ct),
            alwaysConfirms: true, resultType: typeof(AgentRiskLinkResult));

    private static async Task<AgentEditPlan> FindingLinkAsync(AgentEditServices s, AgentToolCall call, AgentEditArgs args,
        bool link, CancellationToken ct)
    {
        var findingId = args.Id("finding_id");
        var riskId = args.Id("risk_id");

        var finding = await FreshFinding(s, findingId);
        await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForFinding(finding), edit: true, ct);
        var (risk, riskVersion) = await RiskAsync(call.Classification, s, riskId, ct);
        var findingVersion = AgentVersions.Finding(finding);
        var isLinked = IsLinked(finding, riskId);

        var item = new AgentItemRef(AgentItemKinds.Finding, findingId);
        var itemLabel = AgentRiskReviewTools.Label(finding.Title);
        if (link && isLinked)
            return AlreadyLinkedPlan(item, itemLabel, new AgentRiskLinkResult(AlreadyLinked, AgentItemKinds.Finding, findingId,
                null, riskId));
        if (!link && !isLinked)
            throw new AgentToolException(AgentToolErrors.Invalid,
                $"Risk #{Number(riskId)} is not linked to finding #{Number(findingId)}. Nothing was written; read get_finding again.");

        var field = Field(null, link, riskId);
        AgentEditPlan? plan = null;
        plan = new AgentEditPlan(item, itemLabel, new[] { Change(field, link, risk) }, link ? Linked : Unlinked,
            async cancellation =>
            {
                // D5: the finding and its link to this risk as the dialog showed them, the risk too, none classified meanwhile.
                var fresh = await FreshFinding(s, findingId);
                if (AgentVersions.Finding(fresh) != findingVersion || IsLinked(fresh, riskId) != isLinked)
                    throw AgentEditArgs.ChangedSincePrepared("get_finding");
                var classification = AgentEntityTools.FreshClassification(call);
                await classification.EnsureVisibleAsync(AgentItemLinks.ForFinding(fresh), edit: true, cancellation);
                await RiskUnchangedAsync(classification, s, riskId, riskVersion, "get_finding", cancellation);

                await RefusedAsNoRisk(riskId, () => link
                    ? s.Findings.LinkRiskAsync(findingId, riskId)
                    : s.Findings.UnlinkRiskAsync(findingId, riskId));
                plan!.ReportResult(new AgentRiskLinkResult(link ? Linked : Unlinked, AgentItemKinds.Finding, findingId, null,
                    riskId), new[] { item }, $"finding {Number(findingId)}: {field}", new[] { field });
                return null;
            })
        {
            // D10: the finding editor sends its whole risk list back on save, so a copy read before this link is stale.
            MovesVersion = true,
            SideEffectsKey = link ? LinkFindingSideEffectsKey : UnlinkFindingSideEffectsKey
        };
        return plan;
    }

    private static async Task<Vulnerability> FreshFinding(AgentEditServices s, int id) =>
        await s.Findings.GetOneAsync(id) ?? throw AgentToolErrors.NotFoundError("finding");

    /// <summary>The risks a finding read returns are the server's, already within the user's scope (S72 D6).</summary>
    private static bool IsLinked(Vulnerability finding, int riskId) =>
        (finding.Risks ?? Array.Empty<Risk>()).Any(r => r.Id == riskId);

    // ---- shared ----------------------------------------------------------------------------------------------------

    /// <summary>D7: one sentence for a risk that is missing and one outside the user's scope (S72 D2, D6).</summary>
    private static string NoRisk(int riskId) => $"NetRisk has no risk #{Number(riskId)} visible to this user. Nothing was written.";

    /// <summary>The risk from the register (closed included): missing and out of scope get one answer; withheld refused (T362).</summary>
    private static async Task<(Risk Risk, string Version)> RiskAsync(AgentClassificationScope classification,
        AgentEditServices s, int riskId, CancellationToken ct)
    {
        var register = await s.Risks.GetAllRisksAsync(includeClosed: true) ?? throw AgentToolErrors.NoAnswerError();
        var risk = register.FirstOrDefault(r => r.Id == riskId) ?? throw new AgentToolException(AgentToolErrors.NotFound, NoRisk(riskId));
        await classification.EnsureVisibleAsync(AgentItemLinks.ForRisk(risk), edit: true, ct);
        return (risk, await AgentRiskReads.VersionAsync(s.Risks, risk));
    }

    /// <summary>The risk read again after the approval: renamed, moved or gone meanwhile is stale; classified, withheld.</summary>
    private static async Task RiskUnchangedAsync(AgentClassificationScope classification, AgentEditServices s, int riskId,
        string version, string readTool, CancellationToken ct)
    {
        var register = await s.Risks.GetAllRisksAsync(includeClosed: true) ?? throw AgentToolErrors.NoAnswerError();
        var fresh = register.FirstOrDefault(r => r.Id == riskId) ?? throw AgentEditArgs.ChangedSincePrepared(readTool);
        if (await AgentRiskReads.VersionAsync(s.Risks, fresh) != version) throw AgentEditArgs.ChangedSincePrepared(readTool);
        await classification.EnsureVisibleAsync(AgentItemLinks.ForRisk(fresh), edit: true, ct);
    }

    /// <summary>The server's refusal of the risk itself (400 riskId, 409 risk_outside_scope) as D7's one sentence.</summary>
    private static async Task RefusedAsNoRisk(int riskId, Func<Task> write)
    {
        try
        {
            await write();
        }
        catch (Exception ex) when (ex is InvalidParameterException or RuleBrokenException)
        {
            throw new AgentToolException(AgentToolErrors.NotFound, NoRisk(riskId));
        }
    }

    private static AgentEditPlan AlreadyLinkedPlan(AgentItemRef item, string itemLabel, AgentRiskLinkResult result)
    {
        // D6: nothing to write and nothing to ask; the agent can already read the link, so no oracle is at stake.
        var plan = new AgentEditPlan(item, itemLabel, Array.Empty<AgentFieldChange>(), AlreadyLinked,
            _ => Task.FromResult<string?>(null));
        plan.ReportResult(result);
        return plan;
    }

    private static string Field(int? questionId, bool link, int riskId) =>
        (questionId is { } q ? QuestionFieldPrefix + Number(q) + " " : "") + (link ? LinkedFieldPrefix : UnlinkedFieldPrefix)
        + Number(riskId);

    /// <summary>The risk as the dialog shows it — “Subject” (#id), one clean line — before or after the link (D9).</summary>
    private static AgentFieldChange Change(string field, bool link, Risk risk)
    {
        var label = AgentEntityResponsibleTools.Quoted(risk.Subject) + " (#" + Number(risk.Id) + ")";
        return link ? new AgentFieldChange(field, null, label) : new AgentFieldChange(field, label, null);
    }

    private static string Number(int id) => id.ToString(CultureInfo.InvariantCulture);
}
