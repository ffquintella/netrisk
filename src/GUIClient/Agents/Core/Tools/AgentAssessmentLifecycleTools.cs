using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using DAL.Enums;
using GUIClient.Agents.ReadTools;
using Model.Assessments;

namespace GUIClient.Agents.EditTools;

/// <summary>
/// M100 (T637–T639, S80): an assessment's whole life for an agent — <c>create_assessment</c> (the Assessments screen's
/// create: a name, nothing else), <c>delete_assessment</c> and <c>delete_assessment_run</c> on the deletion contract, over
/// the screen's assessment delete and the runs list's run delete. What goes with them is counted for the agent (ids, never
/// names) and listed for the user with a box each; it never refuses the deletion (the M97 policy). Await the security team
/// and DPO (S80 O4).
/// </summary>
public static class AgentAssessmentLifecycleTools
{
    public const string CreateToolName = "create_assessment";
    public const string DeleteToolName = "delete_assessment";
    public const string DeleteRunToolName = "delete_assessment_run";

    // Dialog rows: the assessment builder names every "assessment." row in its notice (AgentHighlightScreens.AssessmentBuilder).
    private const string Prefix = AgentAssessmentStructureTools.AssessmentFieldPrefix;
    public const string NameField = Prefix + "name";
    public const string EntityField = Prefix + "entity";
    public const string QuestionsField = Prefix + "questions";
    public const string QuestionsDeletedField = Prefix + "questions_deleted";
    public const string OptionsDeletedField = Prefix + "options_deleted";
    public const string RunsDeletedField = Prefix + "runs_deleted";
    public const string AnswersDeletedField = Prefix + "answers_deleted";
    public const string EvidenceDeletedField = Prefix + "evidence_files_deleted";
    public const string AnswerRiskLinksField = Prefix + "answer_risk_links_removed";
    public const string RunField = Prefix + "run";
    public const string RunStatusField = Prefix + "run_status";
    public const string RunTargetField = Prefix + "run_target";
    public const string RunAnswersDeletedField = Prefix + "run_answers_deleted";
    public const string RunEvidenceDeletedField = Prefix + "run_evidence_files_deleted";
    public const string RunRiskLinksField = Prefix + "run_risk_links_removed";

    /// <summary>Dialog lines and boxes (three <c>Localization*.resx</c>).</summary>
    public const string DeleteSideEffectsKey = "AgentDeleteAssessmentSideEffectsMSG";
    public const string AckDeletePermanentKey = "AgentAckDeleteAssessmentPermanentMSG";
    public const string AckDeleteQuestionsKey = "AgentAckDeleteAssessmentQuestionsMSG";
    public const string AckDeleteRunsKey = "AgentAckDeleteAssessmentRunsMSG";
    public const string AckDeleteSubmittedRunsKey = "AgentAckDeleteAssessmentSubmittedRunsMSG";
    public const string RunSideEffectsKey = "AgentDeleteAssessmentRunSideEffectsMSG";
    public const string AckRunPermanentKey = "AgentAckDeleteAssessmentRunPermanentMSG";
    public const string AckRunAnswersKey = "AgentAckDeleteAssessmentRunAnswersMSG";
    public const string AckRunEvidenceKey = "AgentAckDeleteAssessmentRunEvidenceMSG";
    public const string AckRunSubmittedKey = "AgentAckDeleteAssessmentRunSubmittedMSG";

    public static IReadOnlyList<string> DialogKeys { get; } = new[]
    {
        DeleteSideEffectsKey, AckDeletePermanentKey, AckDeleteQuestionsKey, AckDeleteRunsKey, AckDeleteSubmittedRunsKey,
        RunSideEffectsKey, AckRunPermanentKey, AckRunAnswersKey, AckRunEvidenceKey, AckRunSubmittedKey
    };

    public static IEnumerable<IAgentTool> Edits(AgentEditServices s)
    {
        yield return AgentAssessmentStructureTools.CreateAssessment(s);
        yield return AgentAssessmentStructureTools.DeleteAssessment(s);
        yield return AgentAssessmentRunTools.DeleteRun(s);
    }

    internal static string Count(int n) => n.ToString(CultureInfo.InvariantCulture);
}

public static partial class AgentAssessmentStructureTools
{
    // ---- create_assessment (T637) --------------------------------------------------------------------------------------

    internal static IAgentTool CreateAssessment(AgentEditServices s) => new AgentEditTool(
        AgentAssessmentLifecycleTools.CreateToolName,
        "Create one new assessment (questionnaire) with its name only, as the Assessments screen does: it starts with no " +
        "question, no run and no entity of its own. Add its questions afterwards with create_assessment_questions, each " +
        "approved on its own. A name an assessment you can see already has (case and surrounding spaces aside) is not " +
        "created again: the outcome is already_exists, with its id and structure 'version'. The user approves every new " +
        "assessment on screen first.",
        AgentWritePermissions.CreateAssessment,
        AgentSchema.Object(StoredText("name", AssessmentNameLength,
            "The new assessment's name, one line; no other assessment may have it.", required: true)),
        async (call, args, ct) =>
        {
            var name = OneLine(args, "name", AssessmentNameLength, required: true)!;
            var before = await s.Assessments.GetAssessmentsAsync() ?? throw AgentToolErrors.NoAnswerError();

            // Idempotence: a visible assessment with this name is the one asked for (a retry after a time-out lands here).
            foreach (var same in before.Where(a => SameText(a.Name, name)).OrderBy(a => a.Id))
            {
                if (await call.Classification.IsExcludedAsync(AgentItemLinks.ForAssessment(same.Id), ct)) continue;
                var existing = AgentEditPlan.NewItem(AgentItemKinds.Assessment, AgentStructureText.Label(same.Name),
                    Array.Empty<AgentFieldChange>(), _ => throw new InvalidOperationException("Nothing to create."));
                existing.ReportResult(new AgentEditResult("already_exists", AgentItemKinds.Assessment, same.Id,
                    (await TryReadBackAsync(s.Assessments, same.Id, call.Classification, ct))?.Version, Array.Empty<string>()));
                return existing;
            }
            // Only a withheld assessment has the name: refused without naming it (S73: names are unique, case aside).
            if (before.Any(a => SameText(a.Name, name))) throw RefusedByRule("Another assessment already has this name.");

            var changes = new List<AgentFieldChange>
            {
                new(AgentAssessmentLifecycleTools.NameField, null, name),
                new(AgentAssessmentLifecycleTools.EntityField, null, "none, as the Assessments screen creates it"),
                new(AgentAssessmentLifecycleTools.QuestionsField, null,
                    "none yet: each question is added afterwards and approved on its own")
            };
            return AgentEditPlan.NewItem(AgentItemKinds.Assessment, AgentStructureText.Label(name), changes, async cancellation =>
            {
                // Review M63 #2 for a creation: still no assessment with this name, whoever made it meanwhile.
                var now = await s.Assessments.GetAssessmentsAsync() ?? throw AgentToolErrors.NoAnswerError();
                if (now.Any(a => SameText(a.Name, name)))
                    throw new AgentToolException(AgentToolErrors.Stale,
                        "An assessment with this name was created after your change was prepared. Nothing was written; " +
                        "call again — if you can see it, it is reported as already_exists.");
                var known = now.Select(a => a.Id).ToHashSet();

                Assessment created;
                try
                {
                    created = await ServerAsync(() => s.Assessments.CreateAssessmentAsync(new Assessment { Name = name }));
                }
                catch (Exception ex) when (ex is not AgentToolException)
                {
                    // No answer is not "nothing happened": a new assessment with this name, not listed before, landed.
                    var landed = await LandedAssessmentAsync(s, name, known);
                    if (landed is null && AgentAssessmentRunTools.IsUnconfirmed(ex))
                        throw new AgentToolException(AgentAssessmentRunTools.WriteUnconfirmed,
                            "NetRisk did not answer and no new assessment with this name is listed, so it cannot tell " +
                            "whether it was created. Do not assume nothing changed: call again — if it landed, it is " +
                            "reported as already_exists.");
                    if (landed is null) throw;
                    created = landed;
                }

                // A classification view of its own, read now: the new assessment is in its list (T362 for a creation).
                var classification = FreshClassification(call);
                var withheld = await classification.IsExcludedAsync(AgentItemLinks.ForAssessment(created.Id), cancellation);
                var version = withheld
                    ? null
                    : (await TryReadBackAsync(s.Assessments, created.Id, classification, cancellation))?.Version;
                return new AgentCreatedItem(created.Id, version, withheld, Array.Empty<string>());
            });
        }, createsItems: true);

    /// <summary>An assessment with <paramref name="name"/> that was not listed before the request; null when none or unread.</summary>
    private static async Task<Assessment?> LandedAssessmentAsync(AgentEditServices s, string name, IReadOnlySet<int> known)
    {
        try
        {
            return (await s.Assessments.GetAssessmentsAsync() ?? new List<Assessment>())
                .Where(a => !known.Contains(a.Id) && SameText(a.Name, name)).OrderByDescending(a => a.Id).FirstOrDefault();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Serilog.Log.Warning("Assessment tool: a read back could not be done ({Error})", ex.GetType().Name);
            return null;
        }
    }

    // ---- delete_assessment (T638) --------------------------------------------------------------------------------------

    internal static IAgentTool DeleteAssessment(AgentEditServices s) =>
        AgentDeletionContract.Tool(new AgentDeletionKind<AgentStructureSnapshot, AssessmentDependants>
        {
            ToolName = AgentAssessmentLifecycleTools.DeleteToolName,
            Description =
                "Delete one assessment (questionnaire). NetRisk deletes it physically — it cannot be restored — as the " +
                "Assessments screen's delete does, in one transaction, and with it its questions and their options, its " +
                "runs, every answer given in them and their evidence files, and the links between those runs or answers " +
                "and risks; the risks stay, and findings a submitted run created stay without their run. Takes the " +
                "structure 'version' and its total_dependants (expected_dependant_count) from get_assessment_structure: any " +
                "other count is stale. The user approves every deletion on screen, every time, ticking that it is " +
                "permanent and, when they apply, that its questions, its runs and its submitted runs go.",
            Permission = AgentWritePermissions.DeleteAssessment,
            ItemKind = AgentItemKinds.Assessment, Noun = "assessment", IdArgument = "assessment_id",
            ReadTool = ReadToolName,
            ReadAsync = (id, _) => AgentStructureSnapshot.ReadUnclassifiedAsync(s.Assessments, id),
            // The assessment's own entity and every entity filter root: a withheld one is never deleted nor named (T362),
            // so the version compared next is the one get_assessment_structure handed out (no root withheld).
            Links = st => new AgentItemLinks(st.Questions.Select(q => AgentStructureText.RootOf(q.EntityFilterJson))
                .OfType<int>().Distinct().OrderBy(i => i).ToList(), Array.Empty<int>(), null, st.Id),
            Version = st => st.Version,
            Label = st => st.Label,
            ExpectedCountArgument = "expected_dependant_count", CountedNoun = "dependant", CountField = "total_dependants",
            ExpectedCountDescription =
                "Required: the assessment's total_dependants from get_assessment_structure — its questions, their options " +
                "and its runs, every one of which is deleted with it.",
            ReadDependantsAsync = (_, st, _) => AssessmentDependants.ReadAsync(s.Assessments, st),
            // T362: a run is withheld with the entity or host it assessed: never counted nor named.
            DependantLinks = d => d.Runs.Select(AgentItemLinks.ForRun),
            Count = d => d.Total,
            ItemRows = st => [AgentDeletionContract.Going(AgentAssessmentLifecycleTools.NameField, st.Assessment.Name)],
            DependantRows = d =>
            [
                AgentDeletionContract.Deleted(AgentAssessmentLifecycleTools.QuestionsDeletedField, d.QuestionIds.Count),
                AgentDeletionContract.Deleted(AgentAssessmentLifecycleTools.OptionsDeletedField, d.OptionIds.Count),
                AgentDeletionContract.Deleted(AgentAssessmentLifecycleTools.RunsDeletedField, d.RunIds.Count),
                AgentDeletionContract.Deleted(AgentAssessmentLifecycleTools.AnswersDeletedField, d.Answers),
                AgentDeletionContract.Deleted(AgentAssessmentLifecycleTools.EvidenceDeletedField, d.EvidenceFiles),
                AgentDeletionContract.Deleted(AgentAssessmentLifecycleTools.AnswerRiskLinksField, d.AnswerRiskLinks)
            ],
            PermanentAcknowledgementKey = AgentAssessmentLifecycleTools.AckDeletePermanentKey,
            DependantAcknowledgements = d =>
            {
                var boxes = new List<string>(3);
                if (d.QuestionIds.Count > 0) boxes.Add(AgentAssessmentLifecycleTools.AckDeleteQuestionsKey);
                if (d.RunIds.Count > 0) boxes.Add(AgentAssessmentLifecycleTools.AckDeleteRunsKey);
                if (d.SubmittedRunIds.Count > 0) boxes.Add(AgentAssessmentLifecycleTools.AckDeleteSubmittedRunsKey);
                return boxes;
            },
            SideEffectsKey = AgentAssessmentLifecycleTools.DeleteSideEffectsKey,
            // Awaited, sent once on the mutating client: a refusal keeps its status. The server deletes in one transaction.
            DeleteAsync = (id, _) => s.Assessments.DeleteAssessmentAsync(id)
        });
}

public static partial class AgentAssessmentRunTools
{
    // ---- delete_assessment_run (T639) ------------------------------------------------------------------------------

    /// <summary>A run as the deletion reads it: through its assessment, with its answers and their version.</summary>
    private sealed record RunItem(Assessment Assessment, AssessmentRun Run, RunAnswers Answers, string Version);

    internal static IAgentTool DeleteRun(AgentEditServices s) =>
        AgentDeletionContract.Tool(new AgentDeletionKind<RunItem, AssessmentRunDependants>
        {
            ToolName = AgentAssessmentLifecycleTools.DeleteRunToolName,
            Description =
                "Delete one run of an assessment. NetRisk deletes it physically — it cannot be restored — as the runs list's " +
                "delete does, and with it every answer given in it, their evidence files and comments, and the links between " +
                "the run or its answers and risks; the assessment, its questions and the risks stay, and findings its " +
                "submission created stay without their run. Takes the run's answers 'version' and its total_dependants " +
                "(expected_dependant_count) from get_assessment_run_answers: any other count is stale. The user approves " +
                "every deletion on screen, every time, ticking that it is permanent and, when they apply, that its answers " +
                "and evidence go and that the run was submitted.",
            Permission = AgentWritePermissions.DeleteAssessmentRun,
            ItemKind = AgentItemKinds.Assessment, Noun = "assessment run", IdArgument = "run_id",
            ParentIdArgument = "assessment_id", ParentNoun = "assessment", ChildKind = AgentItemKinds.AssessmentRun,
            ReadTool = AnswersReadTool,
            ReadInParentAsync = async (assessmentId, runId, _) =>
            {
                var assessment = (await s.Assessments.GetAssessmentsAsync() ?? throw AgentToolErrors.NoAnswerError())
                                 .FirstOrDefault(a => a.Id == assessmentId) ?? throw AgentToolErrors.NotFoundError("assessment");
                // The delete route checks the run is the assessment's; this read does too (FreshRun: "run of this assessment").
                var run = FreshRun(s, assessmentId, runId);
                var answers = await ReadAnswersAsync(s, run);
                // Without the evidence counts there is no version to compare: "could not tell" is never "unchanged".
                return new RunItem(assessment, run, answers, answers.Version ?? throw AgentToolErrors.NoAnswerError());
            },
            Links = item => AgentItemLinks.ForRun(item.Run), Version = item => item.Version,
            Label = item => AgentStructureText.Label(item.Assessment.Name) + " — run " + RunLabel(item.Run.Id),
            ExpectedCountArgument = "expected_dependant_count", CountedNoun = "dependant", CountField = "total_dependants",
            ExpectedCountDescription =
                "Required: the run's total_dependants from get_assessment_run_answers — its answers, its evidence files and " +
                "its risk links, every one of which is deleted or removed with it.",
            ReadDependantsAsync = async (_, item, _) =>
                AssessmentRunDependants.Of(item.Run, item.Answers.Current, item.Answers.Legacy,
                    item.Answers.Evidence ?? throw AgentToolErrors.NoAnswerError(),
                    await s.Assessments.GetRunRiskLinksAsync(item.Run.Id) ?? throw AgentToolErrors.NoAnswerError()),
            // T362: an answer naming a withheld entity is never counted nor named.
            DependantLinks = d => d.AnswerEntityIds.Select(id => AgentItemLinks.ForEntity(id)),
            Count = d => d.Total,
            ItemRows = item =>
            [
                AgentDeletionContract.Going(AgentAssessmentLifecycleTools.RunField, RunLabel(item.Run.Id) +
                    (item.Run.RunDate is { } date ? " of " + date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "")),
                AgentDeletionContract.Going(AgentAssessmentLifecycleTools.RunStatusField, AgentReadMap.RunStatus(item.Run.Status)),
                AgentDeletionContract.Going(AgentAssessmentLifecycleTools.RunTargetField, "entity " + RunLabel(item.Run.EntityId) +
                    (item.Run.HostId is { } host ? ", host " + RunLabel(host) : ""))
            ],
            DependantRows = d =>
            [
                AgentDeletionContract.Deleted(AgentAssessmentLifecycleTools.RunAnswersDeletedField,
                    d.AnswerIds.Count + d.LegacyAnswerIds.Count),
                AgentDeletionContract.Deleted(AgentAssessmentLifecycleTools.RunEvidenceDeletedField, d.EvidenceFiles),
                AgentDeletionContract.Deleted(AgentAssessmentLifecycleTools.RunRiskLinksField, d.RiskLinks)
            ],
            PermanentAcknowledgementKey = AgentAssessmentLifecycleTools.AckRunPermanentKey,
            DependantAcknowledgements = d =>
            {
                var boxes = new List<string>(3);
                if (d.AnswerIds.Count + d.LegacyAnswerIds.Count > 0) boxes.Add(AgentAssessmentLifecycleTools.AckRunAnswersKey);
                if (d.EvidenceFiles > 0) boxes.Add(AgentAssessmentLifecycleTools.AckRunEvidenceKey);
                if (d.Submitted) boxes.Add(AgentAssessmentLifecycleTools.AckRunSubmittedKey);
                return boxes;
            },
            SideEffectsKey = AgentAssessmentLifecycleTools.RunSideEffectsKey,
            // Awaited, sent once on the mutating client: a refusal keeps its status (404 for a run of another assessment).
            DeleteInParentAsync = (assessmentId, runId, _) => s.Assessments.DeleteRunAsync(assessmentId, runId)
        });
}

/// <summary>
/// T638: what goes with an assessment — its questions, their options and its runs (the count), with the answers, evidence
/// files and answer risk links the structure usage counts — read with the user's session and compared whole (<see cref="Key"/>).
/// </summary>
public sealed class AssessmentDependants : IEquatable<AssessmentDependants>
{
    private AssessmentDependants(IReadOnlyList<int> questionIds, IReadOnlyList<int> optionIds,
        IReadOnlyList<AssessmentRun> runs, int answers, int evidenceFiles, int answerRiskLinks)
    {
        (QuestionIds, OptionIds, Runs, Answers, EvidenceFiles, AnswerRiskLinks) =
            (questionIds, optionIds, runs, answers, evidenceFiles, answerRiskLinks);
        RunIds = runs.Select(r => r.Id).ToList();
        SubmittedRunIds = runs.Where(r => r.Status == (int)AssessmentStatus.Submitted).Select(r => r.Id).ToList();
        Key = string.Join(";", AgentDependantIds.Join(QuestionIds), AgentDependantIds.Join(OptionIds),
            AgentDependantIds.Join(RunIds), AgentDependantIds.Join(SubmittedRunIds), AgentAssessmentLifecycleTools.Count(answers),
            AgentAssessmentLifecycleTools.Count(evidenceFiles), AgentAssessmentLifecycleTools.Count(answerRiskLinks));
    }

    public IReadOnlyList<int> QuestionIds { get; }
    public IReadOnlyList<int> OptionIds { get; }

    /// <summary>The runs, by id; each carries the entity or host it assessed, which the classification policy may withhold.</summary>
    public IReadOnlyList<AssessmentRun> Runs { get; }

    public IReadOnlyList<int> RunIds { get; }
    public IReadOnlyList<int> SubmittedRunIds { get; }

    /// <summary>The answers given in every run, their evidence files and their risk links (the structure usage's sums).</summary>
    public int Answers { get; }

    public int EvidenceFiles { get; }
    public int AnswerRiskLinks { get; }

    public string Key { get; }

    /// <summary>delete_assessment's expected_dependant_count: every question, option and run.</summary>
    public int Total => QuestionIds.Count + OptionIds.Count + RunIds.Count;

    public bool Equals(AssessmentDependants? other) => other is not null && string.Equals(Key, other.Key, StringComparison.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as AssessmentDependants);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Key);

    /// <summary>For get_assessment_structure: counts and ids, never a name; only the runs the user may see.</summary>
    public AgentAssessmentDependants ToResult(IReadOnlyList<AssessmentRun> visibleRuns)
    {
        var runIds = AgentDependantIds.Sorted(visibleRuns.Select(r => r.Id));
        return new AgentAssessmentDependants(QuestionIds.Count + OptionIds.Count + runIds.Count, QuestionIds.Count,
            AgentDependantIds.Capped(QuestionIds), OptionIds.Count, runIds.Count, AgentDependantIds.Capped(runIds),
            AgentDependantIds.Capped(SubmittedRunIds.Where(runIds.Contains).ToList()), Answers, EvidenceFiles, AnswerRiskLinks);
    }

    /// <summary>Every read fails closed: a failed or refused read fails the call ("could not tell" is never "none").</summary>
    internal static async Task<AssessmentDependants> ReadAsync(IAssessmentsService assessments, AgentStructureSnapshot structure)
    {
        var runs = assessments.GetAssessmentRuns(structure.Id) ?? throw AgentToolErrors.NoAnswerError();
        var usage = await AgentStructureUsage.ReadAsync(assessments, structure.Id);
        var questions = structure.Questions.Select(q => usage.Question(q.Id)).ToList();
        return new AssessmentDependants(AgentDependantIds.Sorted(structure.Questions.Select(q => q.Id)),
            AgentDependantIds.Sorted(structure.Options.Values.SelectMany(o => o).Select(o => o.Id)),
            runs.Where(r => r.AssessmentId == structure.Id).GroupBy(r => r.Id).Select(g => g.First()).OrderBy(r => r.Id).ToList(),
            questions.Sum(q => q.Answers), questions.Sum(q => q.EvidenceFiles), questions.Sum(q => q.RiskLinks));
    }
}

/// <summary>
/// T639: what goes with one run — its answers (current and legacy rows), its evidence files and its risk links, the run's
/// and its answers' — and whether it was submitted, compared whole after the approval (<see cref="Key"/>, the run's own
/// version included, so a comment or a status changed while the dialog was open is stale).
/// </summary>
public sealed class AssessmentRunDependants : IEquatable<AssessmentRunDependants>
{
    private AssessmentRunDependants(IReadOnlyList<int> answerIds, IReadOnlyList<int> legacyAnswerIds,
        IReadOnlyList<int> answerEntityIds, int evidenceFiles, IReadOnlyList<string> visibleRiskLinks, int hiddenRiskLinks,
        bool submitted, string runVersion)
    {
        (AnswerIds, LegacyAnswerIds, AnswerEntityIds, EvidenceFiles, HiddenRiskLinks, Submitted) =
            (answerIds, legacyAnswerIds, answerEntityIds, evidenceFiles, hiddenRiskLinks, submitted);
        VisibleRiskLinks = visibleRiskLinks.Count;
        Key = string.Join(";", AgentDependantIds.Join(AnswerIds), AgentDependantIds.Join(LegacyAnswerIds),
            AgentDependantIds.Join(AnswerEntityIds), AgentAssessmentLifecycleTools.Count(evidenceFiles),
            string.Join(",", visibleRiskLinks), AgentAssessmentLifecycleTools.Count(hiddenRiskLinks),
            submitted ? "submitted" : "", runVersion);
    }

    /// <summary>The run viewer's answer rows (<c>assessment_run_answers</c>), every one, by id.</summary>
    public IReadOnlyList<int> AnswerIds { get; }

    /// <summary>The legacy answer rows (<c>assessment_runs_answers</c>), by id.</summary>
    public IReadOnlyList<int> LegacyAnswerIds { get; }

    /// <summary>The entities the answers name, which the classification policy may withhold.</summary>
    public IReadOnlyList<int> AnswerEntityIds { get; }

    public int EvidenceFiles { get; }

    /// <summary>The links to risks the user may see (the run's and its answers'), and how many others the server withheld.</summary>
    public int VisibleRiskLinks { get; }

    public int HiddenRiskLinks { get; }
    public int RiskLinks => VisibleRiskLinks + HiddenRiskLinks;

    public bool Submitted { get; }

    public string Key { get; }

    /// <summary>delete_assessment_run's expected_dependant_count: every answer row, evidence file and risk link.</summary>
    public int Total => AnswerIds.Count + LegacyAnswerIds.Count + EvidenceFiles + RiskLinks;

    public bool Equals(AssessmentRunDependants? other) =>
        other is not null && string.Equals(Key, other.Key, StringComparison.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as AssessmentRunDependants);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Key);

    /// <summary>For get_assessment_run_answers: counts and ids, never a name or a risk's subject.</summary>
    public AgentAssessmentRunDependants ToResult() =>
        new(Total, AnswerIds.Count, AgentDependantIds.Capped(AnswerIds), LegacyAnswerIds.Count,
            AgentDependantIds.Capped(LegacyAnswerIds), EvidenceFiles, VisibleRiskLinks, HiddenRiskLinks, Submitted);

    /// <summary>From what was read with the user's session: the run, its answer rows, its evidence by question and its links.</summary>
    public static AssessmentRunDependants Of(AssessmentRun run, IEnumerable<AssessmentRunAnswer> current,
        IEnumerable<AssessmentRunsAnswer> legacy, IReadOnlyDictionary<int, int> evidenceByQuestion, AssessmentRunRiskLinks links)
    {
        var answers = current.ToList();
        var visible = links.Run.Risks.Select(r => "r" + AgentAssessmentLifecycleTools.Count(r.RiskId))
            .Concat(links.Answers.SelectMany(a => a.Risks.Select(r =>
                "a" + AgentAssessmentLifecycleTools.Count(a.AnswerId) + ":" + AgentAssessmentLifecycleTools.Count(r.RiskId))))
            .Distinct(StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal).ToList();
        return new AssessmentRunDependants(AgentDependantIds.Sorted(answers.Select(a => a.Id)),
            AgentDependantIds.Sorted(legacy.Select(a => a.Id)),
            AgentDependantIds.Sorted(answers.Where(a => a.EntityId is > 0).Select(a => a.EntityId!.Value)),
            evidenceByQuestion.Values.Sum(), visible, links.Run.HiddenCount + links.Answers.Sum(a => a.HiddenCount),
            run.Status == (int)AssessmentStatus.Submitted, AgentVersions.AssessmentRun(run));
    }
}
