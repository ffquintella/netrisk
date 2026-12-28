using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using DAL.Entities;
using GUIClient.Agents.ReadTools;
using Model.Assessments;
using Model.Exceptions;

namespace GUIClient.Agents.EditTools;

/// <summary>
/// The answer of <c>submit_assessment_run</c> (M88, T568, S74 O1): the run, its versions, its score and the findings the
/// submission created. Ids, counts and the score only — never an answer, an option or a finding's text.
/// </summary>
/// <param name="Outcome">submitted.</param>
/// <param name="FindingsCreated">How many findings it created; null when the server's answer was lost and the run was read
/// submitted afterwards.</param>
/// <param name="FindingIds">Their ids, at most <see cref="AgentAssessmentRunTools.MaxListedFindings"/>; null with the count.</param>
/// <param name="ExistingFindings">How many the run already had, not created again; null with the count.</param>
/// <param name="Score">In [0, 1]; null when nothing scorable was answered.</param>
public sealed record AgentAssessmentSubmissionResult(string Outcome, string ItemType, int ItemId, string? Version,
    string? AnswersVersion, double? Score, int? FindingsCreated, IReadOnlyList<int>? FindingIds, int? ExistingFindings);

/// <summary>
/// M88 (T568, S74 O1 — the owner's answer: an agent may submit, always confirmed): <c>submit_assessment_run</c>, over the
/// one-transaction submission the run viewer uses (T567). The dialog names the run, its progress, its score and every
/// finding, and has two boxes. At the write the run, its answers and the structure are read again, and the server refuses a
/// run that would raise other findings than those shown. What is reported is the run as read back.
/// </summary>
public static partial class AgentAssessmentRunTools
{
    public const string SubmitToolName = "submit_assessment_run";
    public const string Submitted = "submitted";

    /// <summary>The most finding ids an answer names, and presence marks: past it the count alone tells how many.</summary>
    public const int MaxListedFindings = 200;

    /// <summary>Dialog line (three <c>Localization*.resx</c>): what a submission writes, all at once.</summary>
    public const string SubmitSideEffectsKey = "AgentSubmitAssessmentRunSideEffectsMSG";

    /// <summary>The box: the run's answers become read-only.</summary>
    public const string AckSubmitReadOnlyKey = "AgentAckSubmitRunReadOnlyMSG";

    /// <summary>The box: {0} findings will be created (<see cref="AgentEditPlan.AcknowledgementCounts"/>).</summary>
    public const string AckSubmitFindingsKey = "AgentAckSubmitRunFindingsMSG";

    private const string OpenStatus = "Open";
    private const string SubmittedStatus = "Submitted";

    public static IAgentTool SubmitRun(AgentEditServices s) => new AgentEditTool(SubmitToolName,
        "Submit one open assessment run, as the run viewer's Submit button does: NetRisk scores it, creates a finding for " +
        "each chosen option with a positive risk score on a question the run shows, and closes it, all together or not at " +
        "all. Its answers, comments and evidence are read-only afterwards and nothing opens it again, so submit only when " +
        "the user asked for it. The user sees the run, what is still unanswered, its score and the findings, and approves " +
        "every submission on screen, ticking that the answers become read-only and how many findings are created; each one " +
        "spends one write of your access. No risk is created. Pass the run's answers 'version' from " +
        "get_assessment_run_answers: any later answer is stale. A run already submitted is refused (run_submitted). Returns " +
        "the score and the ids of the findings created.",
        AgentWritePermissions.SubmitAssessmentRun,
        AgentSchema.Object(
            AgentSchema.Id("assessment_id", "The assessment id."), AgentSchema.Id("run_id", "The run id."),
            (AgentEditArgs.VersionArgument, new JsonObject
            {
                ["type"] = "string", ["maxLength"] = AgentEditLimits.VersionLength,
                ["description"] = "The run's answers 'version' from get_assessment_run_answers. A stale version is refused: read again."
            }, true)),
        async (call, args, ct) =>
        {
            var userId = call.User?.UserId ?? throw new AgentToolException("unavailable", "Nobody is signed in to NetRisk.");
            var assessmentId = args.Id("assessment_id");
            var runId = args.Id("run_id");
            var version = args.Version();

            var run = FreshRun(s, assessmentId, runId);
            // T362: a withheld run is refused before anything else is read or compared.
            await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForRun(run), edit: true, ct);
            EnsureOpen(run);
            var answers = await ReadAnswersAsync(s, run);
            if (answers.Version is null) throw AgentToolErrors.NoAnswerError();
            if (answers.Version != version) throw AgentEditArgs.Stale(AnswersReadTool);

            var questions = s.Assessments.GetAssessmentQuestions(assessmentId) ?? throw AgentToolErrors.NoAnswerError();
            var options = s.Assessments.GetAssessmentAnswers(assessmentId) ?? throw AgentToolErrors.NoAnswerError();
            var structure = StructureDigest(assessmentId, questions, options);
            // The server's own rule over the answers it stores, so the dialog names what it will create.
            var raised = AssessmentRunFindings.Raised(answers.Current, questions, options);
            var expected = raised.Select(f => f.Option.Id).ToList();
            if (expected.Count > AssessmentRunSubmissionRequest.MaxExpectedOptions)
                throw RefusedByRule("This run raises more findings than an agent may submit; the user submits it in the run viewer.");

            var (answered, shown, unanswered) = Progress(questions, answers.Current,
                questions.Where(q => IsAnswered(answers, q.Id)).Select(q => q.Id).ToHashSet());
            var changes = new List<AgentFieldChange>
            {
                new(RunTargetField, null, await RunTargetAsync(s, call, run, ct)),
                new(StatusField, OpenStatus, SubmittedStatus)
            };
            if (run.AnalystId != userId)
                changes.Add(new AgentFieldChange(AnalystField, run.AnalystId is { } analyst ? "#" + Count(analyst) : null,
                    "#" + Count(userId) + " (" + UserLabel(call) + "), the signed-in user"));
            changes.Add(new AgentFieldChange(ProgressImpactField, null,
                Count(answered) + " of " + Count(shown) + " shown question(s) answered; still unanswered: " + unanswered));
            changes.Add(new AgentFieldChange(ScoreImpactField, null,
                ScoreLine(AssessmentRunScore.OfRun(answers.Current, questions, options))));
            changes.Add(new AgentFieldChange(FindingsOnSubmitField, null, FindingsLine(raised)));
            changes.Add(new AgentFieldChange(AfterSubmitImpactField, null,
                "the run's answers, comments and evidence files can no longer be changed or removed"));

            var digest = answers.Digest;
            // What the submission writes on the run itself, for its screens; the other rows say what follows from it.
            var written = changes.Select(c => c.Field).Where(f => f is StatusField or AnalystField).ToList();
            return AgentEditPlan.NewItems(AgentItemKinds.AssessmentRun, RunLabel(runId), changes, async (plan, cancellation) =>
            {
                // S74 "Version and stale check": the run, its classification, its answers and the structure as the user saw
                // them, with a classification view of its own. The server compares the findings once more, under its lock.
                var classification = call.ClassificationAfterApproval();
                var fresh = FreshRun(s, assessmentId, runId);
                await classification.EnsureVisibleAsync(AgentItemLinks.ForRun(fresh), edit: true, cancellation);
                EnsureOpen(fresh);
                if ((await ReadAnswersAsync(s, fresh)).Digest != digest) throw AgentEditArgs.ChangedSincePrepared(AnswersReadTool);
                if (StructureDigest(assessmentId, s.Assessments.GetAssessmentQuestions(assessmentId) ?? throw AgentToolErrors.NoAnswerError(),
                        s.Assessments.GetAssessmentAnswers(assessmentId) ?? throw AgentToolErrors.NoAnswerError()) != structure)
                    throw StructureChangedError();

                var submission = await SubmitAsync(s, fresh, expected, userId);

                // The run as NetRisk holds it now decides: never "submitted" over a run that reads open.
                var after = TryFreshRun(s, assessmentId, runId);
                if (after is not null && after.Status != (int)AssessmentStatus.Submitted) throw SubmissionUnconfirmed();
                var created = submission?.FindingIds.Take(MaxListedFindings).ToList();
                plan.ReportResult(new AgentAssessmentSubmissionResult(Submitted, AgentItemKinds.AssessmentRun, runId,
                        after is null ? null : AgentVersions.AssessmentRun(after),
                        after is null ? null : (await TryReadAnswersAsync(s, after))?.Version,
                        submission is null ? after?.Score : submission.Score, submission?.FindingIds.Count, created,
                        submission?.ExistingFindings),
                    new[] { (plan.Item, (IReadOnlyList<string>)written) }
                        .Concat((created ?? new List<int>()).Select(id => (new AgentItemRef(AgentItemKinds.Finding, id),
                            (IReadOnlyList<string>)new[] { McpDispatcher.BatchCreatedField }))).ToList(),
                    $"assessment {assessmentId} run {runId}: submitted, " + (submission is null
                        ? "findings not confirmed (the answer was lost)"
                        : $"{submission.FindingIds.Count} finding(s) created, {submission.ExistingFindings} already there"));
            }, SubmitSideEffectsKey, itemId: runId, existingItem: true,
                acknowledgementKeys: new[] { AckSubmitReadOnlyKey, AckSubmitFindingsKey },
                acknowledgementCounts: new Dictionary<string, int> { [AckSubmitFindingsKey] = raised.Count });
        }, createsItems: true, resultType: typeof(AgentAssessmentSubmissionResult));

    /// <summary>
    /// The submission, sent once. The server's typed refusals become the agent's errors (its text is never relayed): after
    /// any of them nothing was written. Without an answer the run is read back: submitted by this user means it landed (null:
    /// what it created is not known); still open, or unreadable, means nobody can tell.
    /// </summary>
    private static async Task<AssessmentRunSubmission?> SubmitAsync(AgentEditServices s, AssessmentRun run,
        IReadOnlyCollection<int> expectedOptionIds, int userId)
    {
        try
        {
            return await s.Assessments.SubmitRunAsync(run.Id, expectedOptionIds) ?? throw AgentToolErrors.NoAnswerError();
        }
        catch (RuleBrokenException ex)
        {
            throw ex.RuleName switch
            {
                AssessmentRunSubmissionRules.RunSubmitted => RunSubmittedError(),
                AssessmentRunSubmissionRules.FindingsChanged => FindingsChangedError(),
                AssessmentRunSubmissionRules.EntityOutsideScope =>
                    RefusedByRule("The run's entity is outside the entities this user may work on, so its findings cannot be created."),
                AssessmentRunSubmissionRules.RunCancelled => RefusedByRule("This run is cancelled, so it cannot be submitted."),
                _ => RefusedByRule("NetRisk's server refused to submit this run.")
            };
        }
        catch (DataNotFoundException)
        {
            throw AgentToolErrors.NotFoundError("run of this assessment");
        }
        catch (InvalidHttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Forbidden)
        {
            throw new AgentToolException(AgentToolErrors.Refused,
                "NetRisk's server refused: this user may not submit a run that creates findings. Nothing was written.");
        }
        catch (Exception ex) when (ex is not InvalidHttpRequestException and not InvalidParameterException)
        {
            Skipped("the submission's answer", ex);
            var after = TryFreshRun(s, run.AssessmentId, run.Id);
            if (after?.Status == (int)AssessmentStatus.Submitted)
                return after.AnalystId == userId ? null : throw RunSubmittedError();
            // A server error it answered, and the run still open: the transaction did not commit.
            if (after is not null && ex is not AgentToolException && !IsUnconfirmed(ex)) throw;
            throw SubmissionUnconfirmed();
        }
    }

    private static AgentToolException FindingsChangedError() => new(AgentToolErrors.Stale,
        "The findings this run raises changed after your change was prepared. Nothing was written. Read " +
        "get_assessment_structure and get_assessment_run_answers again.");

    private static AgentToolException SubmissionUnconfirmed() => new(WriteUnconfirmed,
        "NetRisk did not confirm the submission, so it cannot tell whether the run was submitted. Do not assume nothing " +
        "changed: read list_assessment_runs, and submit again only if the run is still Open.") { MayHaveLanded = true };
}
