using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DAL.Entities;
using DAL.Enums;
using GUIClient.Agents.ReadTools;
using Model.Assessments;

namespace GUIClient.Agents.EditTools;

/// <summary>
/// M108 (T661, S80): <c>delete_assessment_evidence</c> — one evidence file of one answer of an open run, on the deletion
/// contract, over the run viewer's own delete (<c>DELETE runs/{runId}/questions/{qid}/evidence/{name}</c>). The run, the question
/// and the file are all named, so an id alone reaches no other answer's file. The server's rules — an open run, the uploader or
/// an administrator, an answer the user may see — are told before the user is asked. Nothing hangs off a file, so what the
/// agent counts is the answer's files (<see cref="AgentSiblings"/>).
/// </summary>
public static partial class AgentAssessmentRunTools
{
    public const string DeleteEvidenceToolName = "delete_assessment_evidence";
    public const string EvidenceListTool = "list_assessment_evidence";

    public const string EvidenceAttachedAtField = EvidenceFieldPrefix + "attached_at";
    public const string EvidenceFilesField = EvidenceFieldPrefix + "files";

    /// <summary>Dialog line and boxes (three <c>Localization*.resx</c>).</summary>
    public const string DeleteEvidenceSideEffectsKey = "AgentDeleteEvidenceSideEffectsMSG";
    public const string AckDeleteEvidencePermanentKey = "AgentAckDeleteEvidencePermanentMSG";
    public const string AckDeleteLastEvidenceKey = "AgentAckDeleteLastEvidenceMSG";

    /// <summary>One file of an answer, with its run, its question, the answer it is evidence of and the answer's files.</summary>
    private sealed record EvidenceItem(AssessmentRun Run, AssessmentAnswerEvidence Evidence, AssessmentQuestion? Question,
        AssessmentRunAnswer? Answer, AgentSiblings Files);

    public static IAgentTool DeleteEvidence(AgentEditServices s) =>
        AgentDeletionContract.Tool(new AgentDeletionKind<EvidenceItem, AgentSiblings>
        {
            ToolName = DeleteEvidenceToolName,
            Description =
                "Delete one evidence file of one answer of an open assessment run. NetRisk deletes the file physically — it " +
                "cannot be restored — as the run viewer does; the answer, its comment and its other files stay. Takes the run, " +
                "the question, the evidence_id and its 'version', and how many files the answer holds (expected_file_count: " +
                "answer_files), all from list_assessment_evidence: any other count is stale. A submitted run's evidence is " +
                "read-only, and a file someone else attached is deleted only by them or an administrator: both are refused. The " +
                "user approves every deletion on screen, every time, and ticks that it is permanent and, when it is the " +
                "answer's only file, that the answer is left without evidence.",
            Permission = AgentWritePermissions.DeleteAssessmentEvidence,
            ItemKind = AgentItemKinds.AssessmentRun, Noun = "evidence file", IdArgument = "evidence_id",
            ParentIdArgument = "run_id", ParentNoun = "assessment run", ChildKind = AgentItemKinds.AssessmentEvidence,
            PathArguments =
            [
                ("assessment_id", "The assessment the run belongs to."),
                ("question_id", "The question whose answer the file is evidence of.")
            ],
            ReadTool = EvidenceListTool,
            // A withheld run never tells which files it holds.
            ReadParentLinksAsync = (path, _) =>
                System.Threading.Tasks.Task.FromResult(AgentItemLinks.ForRun(FreshRun(s, path["assessment_id"], path.Parent))),
            ReadAtPathAsync = async (path, _) =>
            {
                var store = s.AssessmentEvidence ?? throw new AgentToolException("unavailable",
                    "This NetRisk client cannot delete evidence. Nothing was written.");
                var (assessmentId, questionId) = (path["assessment_id"], path["question_id"]);
                var run = FreshRun(s, assessmentId, path.Parent);
                var files = (await store.ListAsync(run.Id) ?? throw AgentToolErrors.NoAnswerError())
                    .Where(e => e.QuestionId == questionId).ToList();
                var evidence = files.FirstOrDefault(e => e.Id == path.Id)
                               ?? throw AgentToolErrors.NotFoundError("evidence file on this answer");
                return new EvidenceItem(run, evidence,
                    (s.Assessments.GetAssessmentQuestions(assessmentId) ?? throw AgentToolErrors.NoAnswerError())
                    .FirstOrDefault(q => q.Id == questionId),
                    (await s.Assessments.GetDraftAnswersAsync(run.Id) ?? throw AgentToolErrors.NoAnswerError())
                    .FirstOrDefault(a => a.AssessmentQuestionId == questionId),
                    AgentSiblings.Of(files.Select(e => e.Id)));
            },
            // T362: the run and, for an entity question, the entity its answer names: evidence of a withheld one stays.
            Links = item => AgentItemLinks.ForRun(item.Run) is var links && item.Answer?.EntityId is { } answered
                ? links with { Entities = links.Entities.Append(answered).Distinct().ToArray() }
                : links,
            Version = item => AgentVersions.AssessmentEvidence(item.Run.Id, item.Evidence),
            Label = item => AgentRiskReviewTools.Label(item.Evidence.Name),
            RefuseItem = item =>
                item.Run.Status == (int)AssessmentStatus.Submitted
                    ? new AgentToolException(RunSubmitted, "This run is submitted, so its evidence is read-only. Nothing was written.")
                : item.Run.Status != (int)AssessmentStatus.Open
                    ? RefusedByRule("This run is cancelled, so its evidence stays as it is.")
                // S71 D18: the server refuses to change an answer naming an entity outside the user's scope.
                : item.Answer is { EntityRedacted: true }
                    ? RefusedByRule("This answer names an entity this user may not see, so its evidence stays as it is.")
                : null,
            // AssessmentRunEvidenceService.DeleteEvidenceAsync: whoever attached it, or an administrator (User.Admin).
            RefuseForUser = (item, user) => user is { IsAdmin: true } || item.Evidence.OwnerId == user?.UserId
                ? null
                : new AgentToolException(AgentToolErrors.Refused,
                    "Someone else attached this file: only they or an administrator may delete it. Nothing was written and the " +
                    "user was not asked."),
            ExpectedCountArgument = "expected_file_count", CountedNoun = "file", CountField = "answer_files",
            ExpectedCountDescription =
                "Required: the file's answer_files from list_assessment_evidence, this one included. Nothing hangs off a file, " +
                "so only the one named is deleted; the count shows the list was read.",
            ReadDependantsAsync = (_, item, _) => System.Threading.Tasks.Task.FromResult(item.Files),
            Count = d => d.Total,
            ItemRows = item =>
            [
                AgentDeletionContract.Going(EvidenceFileField, item.Evidence.Name),
                AgentDeletionContract.Going(EvidenceSizeField,
                    item.Evidence.Size.ToString("N0", CultureInfo.InvariantCulture) + " bytes"),
                AgentDeletionContract.Going(EvidenceAttachedAtField, AgentWorkspaceWrites.Moment(item.Evidence.Timestamp)),
                AgentDeletionContract.Going(EvidenceRunField, RunLabel(item.Run.Id) + ", entity #" + Count(item.Run.EntityId)),
                AgentDeletionContract.Going(EvidenceQuestionField,
                    (item.Question is { } q ? AgentStructureText.Line(q.Question) + " " : "") + "(#" + Count(item.Evidence.QuestionId) + ")")
            ],
            DependantRows = d => [AgentDeletionContract.OneFewer(EvidenceFilesField, d.Total)],
            PermanentAcknowledgementKey = AckDeleteEvidencePermanentKey,
            DependantAcknowledgements = d => d.Total == 1 ? [AckDeleteLastEvidenceKey] : [],
            SideEffectsKey = DeleteEvidenceSideEffectsKey,
            RuleRefusal = "The run was submitted, or its answer now names an entity this user may not see.",
            // Beside the run's own record, as an attached file is; the run viewer holds its drafts back meanwhile (T566).
            MovesVersion = false, GuardsInFlight = true,
            DeleteAtPathAsync = (path, _) => s.AssessmentEvidence!.DeleteAsync(path.Parent, path["question_id"], path.Id)
        });
}
