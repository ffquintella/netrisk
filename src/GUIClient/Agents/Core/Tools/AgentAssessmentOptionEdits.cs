using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DAL.Entities;
using GUIClient.Agents.ReadTools;
using Model.Assessments;

namespace GUIClient.Agents.EditTools;

/// <summary>
/// M87 (T553): add_assessment_options, update_assessment_option, delete_assessment_question and delete_assessment_option.
/// A deletion is refused while a rule names its target or a question is nested under it; one that removes answers needs
/// the agent's count and two ticked boxes (D9); the usage is read again at the write so nothing answered while the dialog
/// was open is removed (D10); and what a deletion did is taken from a read-back, never from the status.
/// </summary>
public static partial class AgentAssessmentStructureTools
{
    private static (string, System.Text.Json.Nodes.JsonObject, bool) ExpectedCountArgument(string what) =>
        AgentSchema.Int("expected_answer_count", 0, int.MaxValue,
            $"Required: the {what} count get_assessment_structure showed. A different count now is refused as stale.") with
        {
            Item3 = true
        };

    private static int ExpectedCount(AgentEditArgs args) =>
        args.OptionalInt("expected_answer_count", 0, int.MaxValue)
        ?? throw new AgentToolException(AgentToolErrors.Invalid,
            "Argument 'expected_answer_count' is required: pass the count get_assessment_structure showed. Nothing was written.");

    private static AgentToolException CountDiffers(string what, int now) =>
        new(AgentToolErrors.Stale,
            $"expected_answer_count differs from the {what} count NetRisk holds now ({AgentStructureText.Count(now)}). Nothing " +
            "was written. Read get_assessment_structure again and retry only if the deletion still applies.");

    // ---- delete_assessment_question ---------------------------------------------------------------------------------

    private static IAgentTool DeleteQuestion(AgentEditServices s) => new AgentEditTool("delete_assessment_question",
        "Delete one question of an assessment. NetRisk deletes it physically — it cannot be restored — with its options, " +
        "every answer given to it in any run (submitted runs included), those answers' evidence files and risk links. " +
        "Refused while another question's rule names it or a question is nested under it. Pass expected_answer_count, the " +
        "answers count get_assessment_structure showed. The user approves every deletion on screen, seeing each count, " +
        "and ticks that it is permanent (and, when it has answers, that they are deleted).",
        WritePermission,
        AgentSchema.Object(AssessmentArgument(), AgentSchema.Id("question_id", "The question to delete."), VersionArgument(),
            ExpectedCountArgument("question's answers")),
        async (call, args, ct) =>
        {
            var id = args.Id("assessment_id");
            var questionId = args.Id("question_id");
            var version = args.Version();
            var expected = ExpectedCount(args);
            var structure = await PrepareReadAsync(s, call, id, version, ct);
            var question = structure.Question(questionId);
            if (structure.Graph.DependentsOf(questionId) is { Count: > 0 } dependents)
                throw RefusedByRule("Question(s) " + string.Join(", ", dependents.Select(QuestionRef)) +
                                    " are shown or hidden by this one: clear or change their rules first.");
            // assessment_questions.parent_question_id has no ON DELETE: the server's delete would fail.
            if (structure.NestedUnder(questionId) is { Count: > 0 } nested)
                throw RefusedByRule("Question(s) " + string.Join(", ", nested.Select(QuestionRef)) +
                                    " are nested under this one, which NetRisk cannot delete while they are.");
            var usage = await AgentStructureUsage.ReadAsync(s.Assessments, id);
            var questionUsage = usage.Question(questionId);
            if (questionUsage.Answers != expected) throw CountDiffers("answers", questionUsage.Answers);

            var prefix = QuestionFieldPrefix + questionId.ToString(CultureInfo.InvariantCulture) + ".";
            var options = structure.OptionsOf(questionId);
            var changes = new List<AgentFieldChange>
            {
                new(prefix + "text", AgentStructureText.Line(question.Question), null),
                new(prefix + "answer_type", AssessmentAnswerTypeRules.WireName(question.AnswerType), null),
                new(prefix + "page", Position(question.PageNumber, question.Order), null)
            };
            changes.AddRange(options.Select(o => new AgentFieldChange(
                OptionFieldPrefix + o.Id.ToString(CultureInfo.InvariantCulture) + ".text",
                AgentStructureText.Option(o.Answer, o.RiskScore, AgentStructureText.Subject(o.RiskSubject)), null)));
            changes.AddRange(RunImpact(usage));
            // D9 (b): every count on its own row, zeros included.
            changes.Add(new AgentFieldChange(ImpactPrefix + "answers_deleted", AgentStructureText.Count(questionUsage.Answers), "0"));
            changes.Add(new AgentFieldChange(ImpactPrefix + "runs_with_answers", AgentStructureText.Count(questionUsage.Runs), null));
            changes.Add(new AgentFieldChange(ImpactPrefix + "submitted_runs_with_answers",
                AgentStructureText.Count(questionUsage.SubmittedRuns), null));
            changes.Add(new AgentFieldChange(ImpactPrefix + "evidence_files_deleted", AgentStructureText.Count(questionUsage.EvidenceFiles), "0"));
            changes.Add(new AgentFieldChange(ImpactPrefix + "risk_links_deleted", AgentStructureText.Count(questionUsage.RiskLinks), "0"));

            var acknowledgements = new List<string> { AckPermanentKey };
            if (questionUsage.Answers > 0) acknowledgements.Add(AckAnswersDeletedKey);
            var shownRuns = usage.RunCounts();
            var shownQuestion = AgentStructureUsage.Counts(questionUsage);
            AgentEditPlan? plan = null;
            plan = new AgentEditPlan(Item(id), structure.Label, changes, "deleted", async cancellation =>
            {
                var (fresh, _, _) = await WriteReadAsync(s, call, id, version, shownRuns,
                    u => (shownQuestion, AgentStructureUsage.Counts(u.Question(questionId))), cancellation);
                var optionIds = fresh.OptionsOf(questionId).Select(o => o.Id).ToList();
                Exception? failure = null;
                try
                {
                    await ServerAsync(() => s.Assessments.DeleteQuestionAsync(id, questionId));
                }
                catch (Exception ex) when (!cancellation.IsCancellationRequested)
                {
                    failure = ex;
                }

                // The read-back decides, never the status: the server deletes the options one by one before the question.
                var after = await TryReadBackAsync(s.Assessments, id, FreshClassification(call), cancellation);
                if (after is null)
                {
                    if (failure is null) return null;
                    throw NotConfirmed("question");
                }
                if (!after.ById.ContainsKey(questionId)) return after.Version;
                var remaining = after.OptionsOf(questionId).Select(o => o.Id).ToHashSet();
                if (optionIds.All(remaining.Contains))
                    throw failure ?? new AgentToolException(AgentToolErrors.ServerError,
                        "NetRisk answered the deletion, but the question is still there with all its options. Nothing was deleted.");
                plan!.ReportNotWritten(changes.Select(c => c.Field).Where(f =>
                    f.StartsWith(prefix, StringComparison.Ordinal) || f.StartsWith(ImpactPrefix, StringComparison.Ordinal) ||
                    remaining.Any(o => f == OptionFieldPrefix + o.ToString(CultureInfo.InvariantCulture) + ".text")));
                return after.Version;
            }, version)
            {
                Deletes = true, SideEffectsKey = DeleteQuestionSideEffectsKey, AcknowledgementKeys = acknowledgements
            };
            return plan;
        }, alwaysConfirms: true);

    private static AgentToolException NotConfirmed(string what) =>
        new(AgentToolErrors.ServerError,
            $"NetRisk did not confirm the deletion and the structure could not be read back, so the {what} may be deleted in " +
            "part. Read get_assessment_structure again before anything else, and tell the user.");

    // ---- add_assessment_options -------------------------------------------------------------------------------------

    private static IAgentTool AddOptions(AgentEditServices s) => new AgentEditTool("add_assessment_options",
        $"Add 1 to {MaxOptionsPerQuestion} options to one multiple_choice or dropdown question, after its existing options. " +
        "An option's text must be new to the question (case aside). The user approves the new options on screen, with the " +
        "open runs that can choose them.",
        WritePermission,
        AgentSchema.Object(AssessmentArgument(), AgentSchema.Id("question_id", "The question."), VersionArgument(),
            OptionsArgument("The new options, in order.") with { Item3 = true }),
        async (call, args, ct) =>
        {
            var id = args.Id("assessment_id");
            var questionId = args.Id("question_id");
            var version = args.Version();
            if (!args.Has("options")) throw new AgentToolException(AgentToolErrors.Invalid, "Argument 'options' is required. Nothing was written.");
            var options = ReadOptions(args, "options");
            var structure = await PrepareReadAsync(s, call, id, version, ct);
            var question = structure.Question(questionId);
            if (!AssessmentAnswerTypeRules.HasOptions(question.AnswerType))
                throw RefusedByRule("Options are only for a multiple_choice or dropdown question (S71).");
            var existing = structure.OptionsOf(questionId);
            if (options.FirstOrDefault(o => existing.Any(e => SameText(e.Answer, o.Text))) is { } taken)
                throw RefusedByRule($"The question already has an option “{AgentStructureText.Line(taken.Text)}” (case aside).");
            var usage = await AgentStructureUsage.ReadAsync(s.Assessments, id);

            var next = existing.Count == 0 ? 0 : existing.Max(o => o.Order) + 1;
            var prefix = QuestionFieldPrefix + questionId.ToString(CultureInfo.InvariantCulture) + ".new_option_";
            var changes = new List<AgentFieldChange>();
            for (var k = 0; k < options.Count; k++)
            {
                var row = prefix + (k + 1).ToString(CultureInfo.InvariantCulture);
                changes.Add(new AgentFieldChange(row + ".text", null, options[k].Text));
                changes.Add(new AgentFieldChange(row + ".risk_score", null, AgentStructureText.Count(options[k].Score)));
                if (options[k].Subject.Length > 0) changes.Add(new AgentFieldChange(row + ".risk_subject", null, options[k].Subject));
            }
            changes.AddRange(RunImpact(usage));
            if (usage.Runs.Open > 0)
                changes.Add(new AgentFieldChange(ImpactPrefix + "open_runs_unanswered", null,
                    AgentStructureText.Count(usage.Runs.Open) + " open run(s) can choose the new options; answers already given stay"));

            var shownRuns = usage.RunCounts();
            var label = $"{options.Count} new option(s) of {structure.Describe(questionId)} in “{structure.Label}”";
            return AgentEditPlan.NewItems(AgentItemKinds.Assessment, label, changes, async (plan, cancellation) =>
            {
                var (fresh, _, _) = await WriteReadAsync(s, call, id, version, shownRuns, null, cancellation);
                var before = fresh.OptionsOf(questionId).Select(o => o.Id).ToHashSet();
                var rows = options.Select((o, k) => new AssessmentAnswer
                {
                    AssessmentId = id, QuestionId = questionId, Answer = o.Text, RiskScore = o.Score,
                    RiskSubject = Encoding.UTF8.GetBytes(o.Subject), Order = next + k
                }).ToList();
                var outcome = "created";
                var landed = options.Select((_, k) => k).ToList();
                try
                {
                    await ServerAsync(() => s.Assessments.AddOptionsAsync(id, questionId, rows));
                }
                catch (Exception) when (!cancellation.IsCancellationRequested)
                {
                    // The server saves options one by one: what landed is read back, never assumed either way.
                    var after = await TryReadBackAsync(s.Assessments, id, FreshClassification(call), cancellation);
                    if (after is null) throw OutcomeUnknown("options", "been added");
                    var added = after.OptionsOf(questionId).Where(o => !before.Contains(o.Id)).ToList();
                    if (added.Count == 0) throw;
                    landed = options.Select((o, k) => (o, k)).Where(x => added.Any(a => SameText(a.Answer, x.o.Text)))
                        .Select(x => x.k).ToList();
                    outcome = "created_partially";
                }
                var fields = changes.Select(c => c.Field).Where(f => f.StartsWith(ImpactPrefix, StringComparison.Ordinal)
                    || landed.Any(k => f.StartsWith(prefix + (k + 1).ToString(CultureInfo.InvariantCulture) + ".", StringComparison.Ordinal)))
                    .ToList();
                var readBack = await VersionAfterAsync(s, call, id, cancellation);
                plan.ReportResult(new AgentEditResult(outcome, AgentItemKinds.Assessment, id, readBack, fields), new[] { Item(id) },
                    $"assessment #{id}: {landed.Count} option(s) added to question #{questionId}", fields);
            }, AddSideEffectsKey, itemId: id);
        }, createsItems: true);

    // ---- update_assessment_option -----------------------------------------------------------------------------------

    private static IAgentTool UpdateOption(AgentEditServices s) => new AgentEditTool("update_assessment_option",
        "Change one option of a question: its text, risk score or risk subject. Its order, risk submission, scoring and risk " +
        "owner are kept as stored. A rule testing the old text is shown, never rewritten. The user approves every change " +
        "on screen, with the runs that chose the option.",
        WritePermission,
        AgentSchema.Object(AssessmentArgument(), AgentSchema.Id("question_id", "The option's question."),
            AgentSchema.Id("option_id", "The option, from get_assessment_structure."), VersionArgument(),
            StoredText("text", OptionTextLength, "The new text, one line; unique within the question, case aside."),
            AgentSchema.Int("risk_score", 0, MaxRiskScore, "The new risk score, 0 to 10."),
            StoredText("risk_subject", OptionSubjectLength, "The new risk subject, one line; \"\" clears it.")),
        async (call, args, ct) =>
        {
            var id = args.Id("assessment_id");
            var questionId = args.Id("question_id");
            var optionId = args.Id("option_id");
            var version = args.Version();
            var text = OneLine(args, "text", OptionTextLength);
            var score = args.OptionalInt("risk_score", 0, MaxRiskScore);
            var subjectText = args.Text("risk_subject", OptionSubjectLength, allowEmpty: true);
            if (subjectText is not null && subjectText.Any(c => c is '\n' or '\r' or '\t'))
                throw new AgentToolException(AgentToolErrors.Invalid, "Argument 'risk_subject' must be one line. Nothing was written.");
            if (text is null && score is null && subjectText is null) throw NothingToChange();

            var structure = await PrepareReadAsync(s, call, id, version, ct);
            structure.Question(questionId);
            var option = structure.Option(questionId, optionId);
            if (text is not null && structure.OptionsOf(questionId).Any(o => o.Id != optionId && SameText(o.Answer, text)))
                throw RefusedByRule("Another option of this question already has this text (case aside).");

            var prefix = OptionFieldPrefix + optionId.ToString(CultureInfo.InvariantCulture) + ".";
            var subjectBefore = AgentStructureText.Subject(option.RiskSubject);
            var changes = new List<AgentFieldChange>();
            if (text is not null && !string.Equals(option.Answer, text, StringComparison.Ordinal))
                changes.Add(new AgentFieldChange(prefix + "text", AgentStructureText.Line(option.Answer), text));
            if (score is not null && Math.Abs(option.RiskScore - score.Value) > float.Epsilon)
                changes.Add(new AgentFieldChange(prefix + "risk_score",
                    option.RiskScore.ToString("0.##", CultureInfo.InvariantCulture), AgentStructureText.Count(score.Value)));
            if (subjectText is not null && !string.Equals(subjectBefore, subjectText, StringComparison.Ordinal))
                changes.Add(new AgentFieldChange(prefix + "risk_subject", AgentStructureText.Line(subjectBefore), subjectText));
            if (changes.Count == 0) return Unchanged(structure);

            var usage = await AgentStructureUsage.ReadAsync(s.Assessments, id);
            var optionUsage = usage.Option(optionId);
            changes.AddRange(RunImpact(usage));
            if (optionUsage.Chosen > 0)
                changes.Add(new AgentFieldChange(ImpactPrefix + "option_chosen", null,
                    $"chosen {AgentStructureText.Count(optionUsage.Chosen)} time(s) in {AgentStructureText.Count(optionUsage.Runs)} " +
                    $"run(s), {AgentStructureText.Count(optionUsage.SubmittedRuns)} submitted"));
            // D11: a rule testing the old text is shown, and not rewritten (a case-only rename still matches it).
            var textChanges = changes.Any(c => c.Field == prefix + "text");
            var rules = textChanges && !SameText(option.Answer, text)
                ? structure.Graph.RulesNamingOption(questionId, option.Answer)
                : Array.Empty<int>();
            foreach (var ruleOf in rules)
                changes.Add(new AgentFieldChange(RuleFieldPrefix + ruleOf.ToString(CultureInfo.InvariantCulture),
                    AgentStructureText.Rule(structure, structure.Graph.RuleOf(ruleOf)),
                    "not rewritten: it still tests “" + AgentStructureText.Line(option.Answer) + "”, which no option will have"));
            if (changes.Any(c => c.Field == prefix + "risk_score") && optionUsage.SubmittedRuns > 0)
                changes.Add(new AgentFieldChange(ImpactPrefix + "submitted_scores", null,
                    "submitted runs keep the score they were submitted with until they are reopened"));

            var acknowledge = textChanges && (rules.Count > 0 || optionUsage.Chosen > 0);
            var shownRuns = usage.RunCounts();
            var shownOption = AgentStructureUsage.Counts(optionUsage);
            return new AgentEditPlan(Item(id), structure.Label, changes, "updated", async cancellation =>
            {
                var (fresh, _, _) = await WriteReadAsync(s, call, id, version, shownRuns,
                    u => (shownOption, AgentStructureUsage.Counts(u.Option(optionId))), cancellation);
                // D12: the PUT writes the whole row, so it is the row read now with only the named fields changed — order,
                // submit_risk, scoring id and risk owner kept as stored.
                var stored = fresh.Option(questionId, optionId);
                var row = new AssessmentAnswer
                {
                    Id = stored.Id, AssessmentId = id, QuestionId = questionId, Answer = text ?? stored.Answer,
                    RiskScore = score ?? stored.RiskScore,
                    RiskSubject = subjectText is null ? stored.RiskSubject ?? Array.Empty<byte>() : Encoding.UTF8.GetBytes(subjectText),
                    SubmitRisk = stored.SubmitRisk, AssessmentScoringId = stored.AssessmentScoringId, RiskOwner = stored.RiskOwner,
                    Order = stored.Order
                };
                await ServerAsync(() => s.Assessments.SaveOptionsAsync(id, questionId, new[] { row }));
                return await VersionAfterAsync(s, call, id, cancellation);
            }, version)
            {
                SideEffectsKey = StructureSideEffectsKey,
                AcknowledgementKeys = acknowledge ? new[] { AckOptionTextKey } : Array.Empty<string>()
            };
        }, alwaysConfirms: true);

    // ---- delete_assessment_option -----------------------------------------------------------------------------------

    private static IAgentTool DeleteOption(AgentEditServices s) => new AgentEditTool("delete_assessment_option",
        "Delete one option of a question. NetRisk deletes it physically: legacy answers that chose it are deleted, current " +
        "answers keep their text but lose the option and stop scoring, submitted runs included. Refused while a rule tests " +
        "its text. Pass expected_answer_count, the chosen count get_assessment_structure showed. The user approves every " +
        "deletion on screen, seeing each count, and ticks that it is permanent (and, when it was chosen, the answers' change).",
        WritePermission,
        AgentSchema.Object(AssessmentArgument(), AgentSchema.Id("question_id", "The option's question."),
            AgentSchema.Id("option_id", "The option to delete."), VersionArgument(), ExpectedCountArgument("option's chosen")),
        async (call, args, ct) =>
        {
            var id = args.Id("assessment_id");
            var questionId = args.Id("question_id");
            var optionId = args.Id("option_id");
            var version = args.Version();
            var expected = ExpectedCount(args);
            var structure = await PrepareReadAsync(s, call, id, version, ct);
            structure.Question(questionId);
            var option = structure.Option(questionId, optionId);
            if (structure.Graph.RulesNamingOption(questionId, option.Answer) is { Count: > 0 } rules)
                throw RefusedByRule("The rule(s) of " + string.Join(", ", rules.Select(QuestionRef)) +
                                    " test this option's text: change or clear them first.");
            var usage = await AgentStructureUsage.ReadAsync(s.Assessments, id);
            var optionUsage = usage.Option(optionId);
            if (optionUsage.Chosen != expected) throw CountDiffers("chosen", optionUsage.Chosen);

            var changes = new List<AgentFieldChange>
            {
                new(OptionFieldPrefix + optionId.ToString(CultureInfo.InvariantCulture) + ".text",
                    AgentStructureText.Option(option.Answer, option.RiskScore, AgentStructureText.Subject(option.RiskSubject)) +
                    " — of " + structure.Describe(questionId), null)
            };
            changes.AddRange(RunImpact(usage));
            changes.Add(new AgentFieldChange(ImpactPrefix + "answers_that_chose_it", AgentStructureText.Count(optionUsage.Chosen), null));
            changes.Add(new AgentFieldChange(ImpactPrefix + "runs_that_chose_it", AgentStructureText.Count(optionUsage.Runs), null));
            changes.Add(new AgentFieldChange(ImpactPrefix + "submitted_runs_that_chose_it", AgentStructureText.Count(optionUsage.SubmittedRuns), null));
            changes.Add(new AgentFieldChange(ImpactPrefix + "pending_risks_keeping_its_id", AgentStructureText.Count(optionUsage.PendingRisks), null));
            if (optionUsage.Chosen > 0)
                changes.Add(new AgentFieldChange(ImpactPrefix + "answers", null,
                    "legacy answers deleted; current answers keep their text, lose the option and stop scoring"));

            var acknowledgements = new List<string> { AckPermanentKey };
            if (optionUsage.Chosen > 0) acknowledgements.Add(AckAnswersUnlinkedKey);
            var shownRuns = usage.RunCounts();
            var shownOption = AgentStructureUsage.Counts(optionUsage);
            return new AgentEditPlan(Item(id), structure.Label, changes, "deleted", async cancellation =>
            {
                await WriteReadAsync(s, call, id, version, shownRuns,
                    u => (shownOption, AgentStructureUsage.Counts(u.Option(optionId))), cancellation);
                Exception? failure = null;
                try
                {
                    await ServerAsync(() => s.Assessments.DeleteOptionAsync(id, questionId, optionId));
                }
                catch (Exception ex) when (!cancellation.IsCancellationRequested)
                {
                    failure = ex;
                }
                var after = await TryReadBackAsync(s.Assessments, id, FreshClassification(call), cancellation);
                if (after is null)
                {
                    if (failure is null) return null;
                    throw NotConfirmed("option");
                }
                if (after.OptionsOf(questionId).All(o => o.Id != optionId)) return after.Version;
                throw failure ?? new AgentToolException(AgentToolErrors.ServerError,
                    "NetRisk answered the deletion, but the option is still there. Nothing was deleted.");
            }, version)
            {
                Deletes = true, SideEffectsKey = DeleteOptionSideEffectsKey, AcknowledgementKeys = acknowledgements
            };
        }, alwaysConfirms: true);
}
