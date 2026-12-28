using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using DAL.Enums;
using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using GUIClient.Agents.ReadTools;
using Model.Assessments;
using Model.DTO;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M88 (T564, S74 D4–D7, D12, D13): <c>answer_assessment_questions</c> — every item checked before the user is asked, written
/// in questionnaire order where the run viewer reads it, nothing overwritten or cleared, and nothing stored returned.
/// </summary>
public partial class AgentEditToolTest
{
    /// <summary>
    /// Assessment 1 with a question of every type: 1 and 2 choices (2 answered before, a legacy row), 20 a drop-down that
    /// shows 23 (date) and 24 (number, 0–100) when it is "Sim", 25 text, 26 entity (offers entity 1) and 27 file.
    /// </summary>
    private sealed class RunQuestionnaire
    {
        public List<AssessmentQuestion> Questions { get; } = new()
        {
            Question(1, 1, 1, "Backups-tested?", AssessmentAnswerType.MultipleChoice),
            Question(2, 1, 2, "MFA-enforced?", AssessmentAnswerType.MultipleChoice),
            Question(20, 2, 1, "Pentest-done?", AssessmentAnswerType.Dropdown),
            Question(23, 2, 2, "Pentest-when?", AssessmentAnswerType.Date, Shown(20, "Sim")),
            Question(24, 2, 3, "Highs-found?", AssessmentAnswerType.Number, Shown(20, "Sim"), min: 0, max: 100),
            Question(25, 3, 1, "Scope-tested?", AssessmentAnswerType.Text),
            Question(26, 3, 2, "System-tested?", AssessmentAnswerType.Entity),
            Question(27, 3, 3, "Report-file?", AssessmentAnswerType.File)
        };

        public List<AssessmentAnswer> Options { get; } = new()
        {
            Option(1, 1, "Backups-yes", 0), Option(2, 1, "Backups-no", 5, "No tested backups"), Option(3, 2, "Mfa-yes", 0),
            Option(21, 20, "Sim", 0), Option(22, 20, "Não", 4)
        };

        public RunQuestionnaire(AgentEditFixtures f)
        {
            f.Assessments.GetAssessmentQuestions(1).Returns(_ => Questions.ToList());
            f.Assessments.GetAssessmentAnswers(1).Returns(_ => Options.ToList());
            f.EntityOptions[26] = new List<AssessmentEntityOption> { new() { Id = 1, Name = "Payroll-app", Type = "application" } };
        }

        private static string Shown(int source, string value) =>
            "{\"questionId\":" + source + ",\"operator\":\"equals\",\"value\":\"" + value + "\"}";

        private static AssessmentQuestion Question(int id, int page, int order, string text, AssessmentAnswerType type,
            string? condition = null, decimal? min = null, decimal? max = null) => new()
        {
            Id = id, AssessmentId = 1, PageNumber = page, Order = order, Question = text, AnswerType = type,
            ConditionJson = condition, MinValue = min, MaxValue = max
        };

        private static AssessmentAnswer Option(int id, int question, string text, float score, string? subject = null) => new()
        {
            Id = id, AssessmentId = 1, QuestionId = question, Answer = text, RiskScore = score,
            RiskSubject = subject is null ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(subject)
        };
    }

    private static (AgentReadRig Rig, AgentEditFixtures F, ScriptedPrompter Prompter, RunQuestionnaire Q) AnswersRig(
        Func<WritePrompt, bool>? answer = null)
    {
        var f = new AgentEditFixtures();
        var q = new RunQuestionnaire(f);
        var prompter = new ScriptedPrompter { OnWrite = (p, _) => Task.FromResult(answer?.Invoke(p) ?? true) };
        return (AgentReadRig.OverAllFixtures(edits: f, prompter: prompter), f, prompter, q);
    }

    private static JsonObject RunBatch(AgentEditFixtures f, params JsonObject[] items) => new()
    {
        ["assessment_id"] = 1, ["run_id"] = 1, ["version"] = f.RunAnswersVersion(),
        ["answers"] = new JsonArray(items.Select(i => (JsonNode)i).ToArray())
    };

    private static JsonObject Ans(int questionId, string argument, JsonNode value, string? comment = null)
    {
        var item = new JsonObject { ["question_id"] = questionId, [argument] = value };
        if (comment is not null) item["comment"] = comment;
        return item;
    }

    private static List<int> SavedQuestions(AgentEditFixtures f) => f.Assessments.ReceivedCalls()
        .Where(c => c.GetMethodInfo().Name == nameof(IAssessmentsService.SaveRunAnswerAsync))
        .Select(c => (int)c.GetArguments()[1]!).ToList();

    private static string[] Statuses(ToolAnswer answer) =>
        answer.Data!["items"]!.AsArray().OrderBy(i => (int)i!["position"]!).Select(i => (string)i!["status"]!).ToArray();

    private static JsonObject EveryType() => new()
    {
        ["answers"] = new JsonArray(
            Ans(25, "text", "External perimeter only"), Ans(26, "entity_id", 1), Ans(20, "option_id", 21),
            Ans(23, "date", "2026-12-14"), Ans(24, "number", "3.50"), Ans(1, "option_id", 2, "Report §3.2"))
    };

    [Fact]
    public async Task TestABatchIsWrittenInQuestionnaireOrder()
    {
        // Every type in one approval, sent out of order: written page by page, the rule's source (20) before 23 and 24.
        var (rig, f, prompter, _) = AnswersRig();
        var args = RunBatch(f);
        args["answers"] = EveryType()["answers"]!.DeepClone();

        var answer = await rig.CallAsync("answer_assessment_questions", args);

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new[] { 1, 20, 23, 24, 25, 26 }, SavedQuestions(f));
        // What each PATCH carried: the canonical value the server stores, the option or the entity.
        await f.Assessments.Received(1).SaveRunAnswerAsync(1, 1, AssessmentAnswerValue.Encode("Backups-no"), 2, null);
        await f.Assessments.Received(1).SaveRunAnswerAsync(1, 20, AssessmentAnswerValue.Encode("Sim"), 21, null);
        await f.Assessments.Received(1).SaveRunAnswerAsync(1, 23, AssessmentAnswerValue.Encode("2026-12-14"), null, null);
        await f.Assessments.Received(1).SaveRunAnswerAsync(1, 24, AssessmentAnswerValue.Encode("3.5"), null, null);
        await f.Assessments.Received(1).SaveRunAnswerAsync(1, 25, AssessmentAnswerValue.Encode("External perimeter only"), null, null);
        await f.Assessments.Received(1).SaveRunAnswerAsync(1, 26, AssessmentAnswerValue.Encode("Payroll-app (#1)"), null, 1);
        await f.Evidence.Received(1).SaveCommentAsync(1, 1, "Report §3.2");
        // One dialog, the run record untouched (D11), no submission, the new version returned.
        Assert.Single(prompter.WritePrompts);
        f.Assessments.DidNotReceive().UpdateAssessmentRun(Arg.Any<AssessmentRunDto>());
        Assert.Equal(AgentAssessmentRunTools.Answered, (string?)answer.Data!["outcome"]);
        Assert.Equal(Enumerable.Repeat(AgentAssessmentRunTools.Answered, 6), Statuses(answer));
        Assert.Equal(f.RunAnswersVersion(), (string?)answer.Data["version"]);
        // The dialog's rows follow the same order, each named by the item's position in the agent's list.
        var fields = Assert.Single(prompter.WritePrompts).Changes.Select(c => c.Field).ToList();
        Assert.Equal(new[]
        {
            AgentAssessmentRunTools.RunTargetField, "item_6.question", "item_6.answer", "item_6.comment", "item_3.question",
            "item_3.answer", "item_4.question", "item_4.answer", "item_5.question", "item_5.answer", "item_1.question",
            "item_1.answer", "item_2.question", "item_2.answer", AgentAssessmentRunTools.ProgressImpactField,
            AgentAssessmentRunTools.ScoreImpactField, AgentAssessmentRunTools.FindingsOnSubmitField
        }, fields);
    }

    [Fact]
    public async Task TestASourceAnsweredInTheSameBatchShowsItsDependents()
    {
        // 23 and 24 show only when 20 is "Sim": in the same batch they pass; with "Não" (or alone) they are hidden.
        var (rig, f, prompter, _) = AnswersRig();

        var shown = await rig.CallAsync("answer_assessment_questions",
            RunBatch(f, Ans(23, "date", "2026-12-14"), Ans(20, "option_id", 21)));

        Assert.False(shown.IsError, shown.Body);
        Assert.Equal(new[] { 20, 23 }, SavedQuestions(f));
        Assert.Single(prompter.WritePrompts);
    }

    [Fact]
    public async Task TestAQuestionHiddenByItsRuleIsRefusedBeforeTheUserIsAsked()
    {
        var (rig, f, prompter, _) = AnswersRig();

        var alone = await rig.CallAsync("answer_assessment_questions", RunBatch(f, Ans(23, "date", "2026-12-14")));
        var otherValue = await rig.CallAsync("answer_assessment_questions",
            RunBatch(f, Ans(20, "option_id", 22), Ans(24, "number", "2")));

        Assert.Equal(AgentToolErrors.RefusedByRule, alone.Status);
        Assert.Equal(AgentToolErrors.RefusedByRule, otherValue.Status);
        Assert.Contains("Item 2", (string?)otherValue.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
        // The evidence of a hidden question is refused the same way, before the disk is touched.
        var evidence = await rig.CallAsync("attach_assessment_evidence", With(f.ArgumentsFor("attach_assessment_evidence"),
            "question_id", 23));
        Assert.Equal(AgentToolErrors.RefusedByRule, evidence.Status);
    }

    public static TheoryData<string, string, string> RefusedItems() => new()
    {
        // item JSON, the status, what the message names
        { "{\"question_id\":24,\"number\":\"500\"}", "invalid", "'number'" },              // out of 0–100 (20 "Sim" given)
        { "{\"question_id\":25,\"option_id\":1}", "invalid", "give 'text'" },               // the wrong kind for a text question
        { "{\"question_id\":23,\"date\":\"14/12/2026\"}", "invalid", "'date'" },             // not yyyy-MM-dd
        { "{\"question_id\":24,\"number\":\"1,5\"}", "invalid", "'number'" },                // a comma, never guessed
        { "{\"question_id\":27,\"text\":\"report.pdf\"}", "invalid", "attach_assessment_evidence" }, // a file question
        { "{\"question_id\":2,\"option_id\":22}", "invalid", "'option_id'" },               // another question's option
        { "{\"question_id\":1}", "invalid", "exactly one" },                                // no value
        { "{\"question_id\":1,\"option_id\":2,\"text\":\"x\"}", "invalid", "exactly one" },   // two values
        { "{\"question_id\":25,\"text\":\"\"}", "invalid", "'text'" },                       // empty never clears
        { "{\"question_id\":99,\"text\":\"x\"}", "not_found", "#99" },                       // not in the assessment
        { "{\"question_id\":1,\"option_id\":2}", "refused_by_rule", "both answer question #1" } // a second item on question 1
    };

    [Theory]
    [MemberData(nameof(RefusedItems))]
    public async Task TestEveryItemIsCheckedBeforeAnythingIsWritten(string item, string status, string named)
    {
        // A valid item first: the whole batch is refused before the user is asked, so nothing at all is written.
        var (rig, f, prompter, _) = AnswersRig();
        var args = RunBatch(f, Ans(1, "option_id", 2), Ans(20, "option_id", 21), (JsonObject)JsonNode.Parse(item)!);

        var answer = await rig.CallAsync("answer_assessment_questions", args);

        Assert.Equal(status, answer.Status);
        Assert.Contains(named, (string?)answer.Structured["message"]);
        Assert.Contains("Nothing was written", (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestMoreThanFiftyAnswersAreRefused()
    {
        var (rig, f, prompter, _) = AnswersRig();
        var tooMany = RunBatch(f, Enumerable.Range(1, AgentAssessmentRunTools.MaxAnswersPerCall + 1)
            .Select(i => Ans(1000 + i, "text", "x")).ToArray());
        var none = RunBatch(f);

        var refused = await rig.CallAsync("answer_assessment_questions", tooMany);
        var empty = await rig.CallAsync("answer_assessment_questions", none);

        Assert.Equal(AgentToolErrors.Invalid, refused.Status);
        Assert.Contains("1 to 50", (string?)refused.Structured["message"]);
        Assert.Equal(AgentToolErrors.Invalid, empty.Status);
        Assert.Empty(prompter.WritePrompts);
        f.Assessments.DidNotReceive().GetAssessmentRuns(Arg.Any<int>()); // refused before anything is read
        Assert.Equal(50, (int)f.Catalog().Single(t => t.Name == "answer_assessment_questions").InputSchema()
            ["properties"]!["answers"]!["maxItems"]!);
    }

    [Fact]
    public async Task TestABatchNeverOverwritesOrClearsAnAnswerOrAComment()
    {
        // The viewer answered 1 ("Backups-yes") with a comment, and 25 with a text and no comment.
        var (rig, f, prompter, _) = AnswersRig();
        var one = Draft(1, "Backups-yes", 1);
        one.Comment = "Viewer's note";
        f.DraftAnswers.Add(one);
        f.DraftAnswers.Add(Draft(25, "External", null));

        var otherOption = await rig.CallAsync("answer_assessment_questions", RunBatch(f, Ans(1, "option_id", 2)));
        var otherComment = await rig.CallAsync("answer_assessment_questions", RunBatch(f, Ans(1, "option_id", 1, "Another note")));
        var otherText = await rig.CallAsync("answer_assessment_questions", RunBatch(f, Ans(25, "text", "Internal")));
        var cleared = await rig.CallAsync("answer_assessment_questions", RunBatch(f, Ans(25, "text", "  ")));
        var clearedComment = await rig.CallAsync("answer_assessment_questions", RunBatch(f, Ans(25, "text", "External", "")));

        Assert.Equal(AgentToolErrors.RefusedByRule, otherOption.Status);
        Assert.Equal(AgentToolErrors.RefusedByRule, otherComment.Status);
        Assert.Equal(AgentToolErrors.RefusedByRule, otherText.Status);
        Assert.Equal(AgentToolErrors.Invalid, cleared.Status);
        Assert.Equal(AgentToolErrors.Invalid, clearedComment.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);

        // The same text with a first comment: only the comment is written; the answer row says nothing is written for it.
        var commentOnly = await rig.CallAsync("answer_assessment_questions", RunBatch(f, Ans(25, "text", "External", "§2.1")));
        Assert.False(commentOnly.IsError, commentOnly.Body);
        Assert.Empty(SavedQuestions(f));
        await f.Evidence.Received(1).SaveCommentAsync(1, 25, "§2.1");
        Assert.StartsWith(AgentAssessmentRunTools.NothingWritten,
            Assert.Single(prompter.WritePrompts).Changes.Single(c => c.Field == "item_1.answer").After);
        Assert.Equal(("Backups-yes", "Viewer's note"), (AssessmentAnswerLink.DecodeText(one.AnswerContentJson), one.Comment));
    }

    [Fact]
    public async Task TestARepeatedBatchIsAlreadyAnsweredAndWritesNothing()
    {
        var (rig, f, prompter, _) = AnswersRig();
        var args = RunBatch(f);
        args["answers"] = EveryType()["answers"]!.DeepClone();
        var first = await rig.CallAsync("answer_assessment_questions", args);
        Assert.False(first.IsError, first.Body);
        var writes = f.WriteScopes.Count;

        // The same batch again, at the version the first call returned: every item is stored as given.
        var again = (JsonObject)args.DeepClone();
        again["version"] = (string?)first.Data!["version"];
        var second = await rig.CallAsync("answer_assessment_questions", again);

        Assert.False(second.IsError, second.Body);
        Assert.Equal(AgentAssessmentRunTools.AlreadyAnswered, (string?)second.Data!["outcome"]);
        Assert.Equal(Enumerable.Repeat(AgentAssessmentRunTools.AlreadyAnswered, 6), Statuses(second));
        Assert.Single(prompter.WritePrompts); // no second dialog
        Assert.Equal(writes, f.WriteScopes.Count);
    }

    [Fact]
    public async Task TestAStopMidwayReportsEachItemByPosition()
    {
        // Written 1, 20, 25: 20's PATCH gets no answer and the read-back shows it did not land, so the call stops there.
        var (rig, f, _, _) = AnswersRig();
        f.FailingAnswers.Add(20);

        var answer = await rig.CallAsync("answer_assessment_questions",
            RunBatch(f, Ans(25, "text", "Scope"), Ans(1, "option_id", 2), Ans(20, "option_id", 22)));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(AgentAssessmentRunTools.AnsweredPartially, (string?)answer.Data!["outcome"]);
        Assert.Equal(new[] { AgentAssessmentRunTools.NotAttempted, AgentAssessmentRunTools.Answered, AgentAssessmentRunTools.ItemFailed },
            Statuses(answer));
        Assert.Equal(new[] { 1, 20 }, SavedQuestions(f)); // 25 never sent, nothing retried
        Assert.Equal(f.RunAnswersVersion(), (string?)answer.Data["version"]);

        // A comment the server refuses after its answer landed: the item is answered without its comment, and the call stops.
        var (rig2, f2, _, _) = AnswersRig();
        f2.FailingComments.Add(1);
        var partial = await rig2.CallAsync("answer_assessment_questions",
            RunBatch(f2, Ans(1, "option_id", 2, "§3"), Ans(25, "text", "Scope")));
        Assert.Equal(new[] { AgentAssessmentRunTools.AnsweredWithoutComment, AgentAssessmentRunTools.NotAttempted }, Statuses(partial));
        Assert.DoesNotContain("server text", partial.Body);

        // The first request failing with nothing landed is an error, never "answered_partially".
        var (rig3, f3, _, _) = AnswersRig();
        f3.FailingAnswers.Add(1);
        var failed = await rig3.CallAsync("answer_assessment_questions", RunBatch(f3, Ans(1, "option_id", 2), Ans(25, "text", "Scope")));
        Assert.True(failed.IsError);
        Assert.Empty(f3.DraftAnswers);
    }

    // ---- the answers version (D7) -------------------------------------------------------------------------------------

    [Fact]
    public async Task TestGetAssessmentRunAnswersHandsOutTheVersionEveryRunToolAccepts()
    {
        // The read tool over the same services as the edit tools: its version is the one the batch takes, and the batch's
        // answer is the one the read hands out next.
        var f = new AgentEditFixtures();
        _ = new RunQuestionnaire(f);
        // Evidence hangs off the question's answer row, as the server stores it (S44 D3): a row with no value.
        f.RunEvidence.Add(new AssessmentAnswerEvidence { QuestionId = 27, Name = "report.pdf", UniqueName = "ev-0", Size = 3 });
        f.DraftAnswers.Add(new AssessmentRunAnswer
        {
            Id = 870, AssessmentRunId = 1, AssessmentQuestionId = 27, AnswerContentJson = AssessmentAnswerValue.Encode("")
        });
        var prompter = RunApproval();
        var read = new AgentReadFixtures().Services() with { Assessments = f.Assessments, AssessmentEvidence = f.Evidence };
        var tools = AgentReadToolCatalog.Create(read, Array.Empty<IAgentTool>()).Concat(f.Catalog()).ToList();
        var rig = AgentReadRig.OverTools(tools, AgentClassificationOptions.Off, edits: f, prompter: prompter);
        async Task<JsonNode> Read()
        {
            var read = await rig.CallAsync("get_assessment_run_answers", new JsonObject { ["assessment_id"] = 1, ["run_id"] = 1 });
            Assert.False(read.IsError, read.Body);
            return read.Data!;
        }

        var before = await Read();
        Assert.Equal(f.RunAnswersVersion(), (string?)before["version"]);
        Assert.Equal("open", (string?)before["run_status"]);
        var args = RunBatch(f, Ans(25, "text", "Scope", "§1"));
        args["version"] = (string?)before["version"];
        var answer = await rig.CallAsync("answer_assessment_questions", args);
        Assert.False(answer.IsError, answer.Body);

        var after = await Read();
        Assert.Equal((string?)answer.Data!["version"], (string?)after["version"]);
        var response = after["responses"]!["items"]!.AsArray().Single(r => (int)r!["question_id"]! == 25)!;
        Assert.Equal(("§1", 0), ((string?)response["comment"], (int)response["evidence_count"]!));
        // A file question with only evidence is listed too, so the version digests nothing the read does not return.
        Assert.Contains(after["responses"]!["items"]!.AsArray(), r => (int)r!["question_id"]! == 27 && (int)r["evidence_count"]! == 1);
        // A stale version is refused before the dialog.
        var stale = await rig.CallAsync("answer_assessment_questions", args);
        Assert.Equal(AgentToolErrors.Stale, stale.Status);
        Assert.Single(prompter.WritePrompts);
    }

    [Fact]
    public async Task TestAnAnswerGivenWhileTheDialogWasOpenMakesTheBatchStale()
    {
        AgentEditFixtures? fixtures = null;
        var (rig, f, prompter, _) = AnswersRig(_ =>
        {
            fixtures!.DraftAnswers.Add(Draft(25, "Typed in the viewer", null));
            return true;
        });
        fixtures = f;

        var answer = await rig.CallAsync("answer_assessment_questions", RunBatch(f, Ans(1, "option_id", 2)));

        Assert.Single(prompter.WritePrompts);
        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        Assert.Empty(SavedQuestions(f));
        Assert.Equal("Typed in the viewer", AssessmentAnswerLink.DecodeText(Assert.Single(f.DraftAnswers).AnswerContentJson));
    }

    [Fact]
    public async Task TestAStructureChangeWhileTheDialogWasOpenRefusesTheBatch()
    {
        RunQuestionnaire? questionnaire = null;
        var (rig, f, prompter, q) = AnswersRig(_ =>
        {
            questionnaire!.Options.Single(o => o.Id == 2).RiskScore = 9; // someone rescored the option in the builder
            return true;
        });
        questionnaire = q;

        var answer = await rig.CallAsync("answer_assessment_questions", RunBatch(f, Ans(1, "option_id", 2)));

        Assert.Single(prompter.WritePrompts);
        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        Assert.Contains("get_assessment_structure", (string?)answer.Structured["message"]);
        AssertNothingWritten(f);
    }

    [Fact]
    public void TestTheAnswersVersionMovesWithEveryReturnedFieldAndNotWithProgress()
    {
        var run = new AssessmentRun { Id = 1, AssessmentId = 1, Status = 0, ProgressPercentage = 10, Comments = "c", AnalystId = 2 };
        AssessmentRunAnswer Row() => new()
        {
            Id = 5, AssessmentQuestionId = 1, AnswerContentJson = AssessmentAnswerValue.Encode("A"), AssessmentAnswerId = 1,
            EntityId = null, Comment = "note"
        };
        var legacy = new List<AssessmentRunsAnswer> { new() { Id = 1, QuestionId = 2, AnswerId = 3 } };
        var evidence = new Dictionary<int, int> { [1] = 1 };
        string V(AssessmentRun r, AssessmentRunAnswer a, List<AssessmentRunsAnswer>? l = null, Dictionary<int, int>? e = null) =>
            AgentVersions.AssessmentRunAnswers(r, new[] { a }, l ?? legacy, e ?? evidence);
        var baseline = V(run, Row());

        // Every field the read returns moves it.
        Assert.NotEqual(baseline, V(run, Row().Also(a => a.AnswerContentJson = AssessmentAnswerValue.Encode("B"))));
        Assert.NotEqual(baseline, V(run, Row().Also(a => a.AssessmentAnswerId = 2)));
        Assert.NotEqual(baseline, V(run, Row().Also(a => a.EntityId = 7)));
        Assert.NotEqual(baseline, V(run, Row().Also(a => a.Comment = "other")));
        Assert.NotEqual(baseline, V(run, Row(), e: new Dictionary<int, int> { [1] = 2 }));
        Assert.NotEqual(baseline, V(run, Row(), l: new List<AssessmentRunsAnswer>()));
        Assert.NotEqual(baseline, V(new AssessmentRun { Id = 1, AssessmentId = 1, Status = 1 }, Row()));
        // The viewer's progress, the run's comments, analyst and date do not: they would make every batch stale.
        var moved = new AssessmentRun { Id = 1, AssessmentId = 1, Status = 0, ProgressPercentage = 90, Comments = "x", AnalystId = 9,
            RunDate = new DateTime(2027, 1, 1) };
        Assert.Equal(baseline, V(moved, Row()));
    }

    [Fact]
    public void TestTheAnswersVersionDoesNotDependOnARedactedEntity()
    {
        // S71 D16: an entity withheld from this user is digested as a constant, so trying ids cannot recover it.
        var run = new AssessmentRun { Id = 1, AssessmentId = 1 };
        string V(int? entity) => AgentVersions.AssessmentRunAnswers(run,
            new[] { new AssessmentRunAnswer { Id = 5, AssessmentQuestionId = 26, EntityRedacted = true, EntityId = entity } },
            Array.Empty<AssessmentRunsAnswer>(), new Dictionary<int, int>());

        Assert.Equal(V(null), V(4));
        Assert.Equal(V(4), V(5));
    }

    // ---- entities (D6) ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestAnEntityOutsideTheScopeTheFilterOrThePolicyIsRefusedLikeANonexistentOne()
    {
        var (rig, f, prompter, _) = AnswersRig();
        async Task<string> Refusal(AgentReadRig on, JsonObject args, int id)
        {
            var answer = await on.CallAsync("answer_assessment_questions", args);
            Assert.Equal(AgentToolErrors.Invalid, answer.Status);
            return ((string?)answer.Structured["message"])!.Replace("entity " + id, "entity {id}");
        }

        // 999 does not exist; 2 (Billing) exists but the server does not offer it for this run and question.
        var nonexistent = await Refusal(rig, RunBatch(f, Ans(26, "entity_id", 999)), 999);
        var outside = await Refusal(rig, RunBatch(f, Ans(26, "entity_id", 2)), 2);

        // The server offers the withheld clinic application (20): the agent data policy refuses it the same way.
        var world = new ClassifiedWorld();
        world.AssessmentsService.GetAssessmentQuestions(1).Returns(new List<AssessmentQuestion>
        {
            new() { Id = 1, AssessmentId = 1, Question = "System?", AnswerType = AssessmentAnswerType.Entity }
        });
        world.AssessmentsService.GetEntityOptionsAsync(1, 1, Arg.Any<string?>(), Arg.Any<int?>()).Returns(_ => Task.FromResult(
            new List<AssessmentEntityOption> { new() { Id = 20, Name = ClassifiedWorld.Marker, Type = "application" } }));
        var run = world.Runs.Single(r => r.Id == 1);
        var worldPrompter = RunApproval();
        var withheld = await Refusal(world.Rig(worldPrompter), new JsonObject
        {
            ["assessment_id"] = 1, ["run_id"] = 1,
            ["version"] = AgentVersions.AssessmentRunAnswers(run, new List<AssessmentRunAnswer>(), new List<AssessmentRunsAnswer>(),
                new Dictionary<int, int> { [1] = 1 }),
            ["answers"] = new JsonArray(Ans(1, "entity_id", 20))
        }, 20);

        Assert.Equal(nonexistent, outside);
        Assert.Equal(nonexistent, withheld);
        Assert.DoesNotContain(ClassifiedWorld.Marker, withheld);
        Assert.Empty(prompter.WritePrompts);
        Assert.Empty(worldPrompter.WritePrompts); // refused before the user is asked, not only at the write
        AssertNothingWritten(f);
        world.AssertNothingWritten();
    }

    [Fact]
    public async Task TestTheEntityLabelIsShownToTheUserAndNeverReturnedToTheAgent()
    {
        var (rig, f, prompter, _) = AnswersRig();

        var answer = await rig.CallAsync("answer_assessment_questions", RunBatch(f, Ans(26, "entity_id", 1)));

        Assert.False(answer.IsError, answer.Body);
        Assert.Contains("Payroll-app (#1)", Assert.Single(prompter.WritePrompts).Changes.Single(c => c.Field == "item_1.answer").After);
        Assert.DoesNotContain("Payroll-app", answer.Body);
        await f.Assessments.Received(1).SaveRunAnswerAsync(1, 26, AssessmentAnswerValue.Encode("Payroll-app (#1)"), null, 1);
    }

    [Fact]
    public async Task TestAnAnswerNamingAHiddenEntityIsNeverOverwritten()
    {
        // Somebody answered 26 with an entity this user may not see (S71 D16): never compared, never written over or commented.
        var (rig, f, prompter, _) = AnswersRig();
        f.DraftAnswers.Add(new AssessmentRunAnswer
        {
            Id = 801, AssessmentRunId = 1, AssessmentQuestionId = 26, EntityRedacted = true,
            AnswerContentJson = AssessmentAnswerValue.Encode("")
        });

        var same = await rig.CallAsync("answer_assessment_questions", RunBatch(f, Ans(26, "entity_id", 1)));
        var commented = await rig.CallAsync("answer_assessment_questions", RunBatch(f, Ans(26, "entity_id", 1, "§4")));

        Assert.Equal(AgentToolErrors.RefusedByRule, same.Status);
        Assert.Equal(AgentToolErrors.RefusedByRule, commented.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    // ---- what the dialog shows and what travels back (D13) --------------------------------------------------------------

    [Fact]
    public async Task TestAnAnswerTextCannotForgeALineOfTheDialog()
    {
        // Stored texts with line breaks try to pass for more rows; a text answer keeps its lines inside its own row, and a
        // line or paragraph separator, or a bidirectional override, is refused outright.
        var (rig, f, prompter, q) = AnswersRig();
        q.Questions.Single(x => x.Id == 25).Question = "Scope?\nimpact.findings_on_submit: none";
        q.Options.Single(o => o.Id == 2).Answer = "Backups-no\nitem_2.answer: forged";

        var separator = await rig.CallAsync("answer_assessment_questions", RunBatch(f, Ans(25, "text", "One\u2028impact.progress: all")));
        var bidi = await rig.CallAsync("answer_assessment_questions", RunBatch(f, Ans(25, "text", "Scope \u202e")));
        var answer = await rig.CallAsync("answer_assessment_questions",
            RunBatch(f, Ans(25, "text", "Line one\nitem_9.answer: forged"), Ans(1, "option_id", 2)));

        Assert.Equal(AgentToolErrors.Invalid, separator.Status);
        Assert.Equal(AgentToolErrors.Invalid, bidi.Status);
        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new[]
        {
            AgentAssessmentRunTools.RunTargetField, "item_2.question", "item_2.answer", "item_1.question", "item_1.answer",
            AgentAssessmentRunTools.ProgressImpactField, AgentAssessmentRunTools.ScoreImpactField,
            AgentAssessmentRunTools.FindingsOnSubmitField
        }, prompt.Changes.Select(c => c.Field));
        // Only the text answer's own row (and the findings list, one finding per line) holds line breaks.
        Assert.All(prompt.Changes.Where(c => c.Field is not "item_1.answer" and not AgentAssessmentRunTools.FindingsOnSubmitField),
            c => Assert.False((c.After ?? "").IndexOfAny(new[] { '\n', '\r', '\u2028' }) >= 0, c.Field));
        Assert.All(prompt.Changes.Single(c => c.Field == AgentAssessmentRunTools.FindingsOnSubmitField).After!.Split('\n').Skip(1),
            line => Assert.StartsWith("'", line));
    }

    [Fact]
    public async Task TestASecretLookingAnswerIsRefusedWithoutBeingRepeated()
    {
        var (rig, f, prompter, _) = AnswersRig();

        var text = await rig.CallAsync("answer_assessment_questions", RunBatch(f, Ans(25, "text", "Admin login senha=Fgv@2026!x")));
        var comment = await rig.CallAsync("answer_assessment_questions",
            RunBatch(f, Ans(25, "text", "Scope"), Ans(1, "option_id", 2, "token: eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTYifQ")));

        Assert.Equal(AgentToolErrors.Invalid, text.Status);
        Assert.Equal(AgentToolErrors.Invalid, comment.Status);
        Assert.Contains("Item 1", (string?)text.Structured["message"]);
        Assert.Contains("Item 2", (string?)comment.Structured["message"]);
        Assert.DoesNotContain("Fgv@2026", text.Body);
        Assert.DoesNotContain("eyJhbGci", comment.Body);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestNoRunToolReturnsAStoredValue()
    {
        var (rig, f, _, _) = AnswersRig();
        var args = RunBatch(f);
        args["answers"] = EveryType()["answers"]!.DeepClone();

        var bodies = new List<string>
        {
            (await rig.CallAsync("answer_assessment_questions", args)).Body,
            (await rig.CallAsync("attach_assessment_evidence", With(f.ArgumentsFor("attach_assessment_evidence"), "question_id", 27))).Body,
            (await rig.CallAsync("create_assessment_run")).Body
        };

        Assert.All(bodies, body =>
        {
            foreach (var stored in new[]
                     {
                         "Backups-no", "Backups-tested?", "External perimeter", "Payroll-app", "Report §3.2", "2026-12-14",
                         "Report-file?", "From the external pentest report", AgentTestIntake.Shared.FolderPath!
                     })
                Assert.DoesNotContain(stored, body);
        });
    }

    [Fact]
    public async Task TestTheAnswersDialogListsTheFindingsASubmissionWouldRaise()
    {
        // Stored: 20 "Não" (score 4, no risk subject). The batch: 1 "Backups-no" (score 5, subject "No tested backups") and
        // 25 a text, which raises nothing. A choice with score 0 raises nothing either.
        var (rig, f, prompter, _) = AnswersRig();
        f.DraftAnswers.Add(Draft(20, "Não", 22));
        f.DraftAnswers.Add(Draft(2, "Mfa-yes", 3));

        var answer = await rig.CallAsync("answer_assessment_questions", RunBatch(f, Ans(1, "option_id", 2), Ans(25, "text", "Scope")));

        Assert.False(answer.IsError, answer.Body);
        var changes = Assert.Single(prompter.WritePrompts).Changes;
        var findings = changes.Single(c => c.Field == AgentAssessmentRunTools.FindingsOnSubmitField).After!;
        Assert.StartsWith("submitting the run creates 2 finding(s):", findings);
        Assert.Contains("'No tested backups', severity 5", findings);
        Assert.Contains("'Não', severity 4", findings);
        Assert.DoesNotContain("Mfa-yes", findings);
        // The progress and the score the run would have, over the shown questions as they will stand (23, 24 hidden).
        Assert.StartsWith("2 of 6 shown question(s) answered → 4 of 6; still unanswered: p3: 2",
            changes.Single(c => c.Field == AgentAssessmentRunTools.ProgressImpactField).After);
        Assert.Contains("100%", changes.Single(c => c.Field == AgentAssessmentRunTools.ScoreImpactField).After);
        Assert.Equal(AgentAssessmentRunTools.AnswersSideEffectsKey, Assert.Single(prompter.WritePrompts).SideEffectsKey);
    }

    [Theory]
    [InlineData("answer_assessment_questions")]
    [InlineData("attach_assessment_evidence")]
    [InlineData("submit_assessment_run")]
    public async Task TestTheBatchAndTheEvidenceRefuseASubmittedRunBeforeTheDialogAndAtTheWrite(string tool)
    {
        foreach (var (status, expected) in new[] { (1, AgentAssessmentRunTools.RunSubmitted), (2, AgentToolErrors.RefusedByRule) })
        {
            var f = new AgentEditFixtures();
            f.Run.Status = status;
            var prompter = RunApproval();
            var before = await AgentReadRig.OverAllFixtures(edits: f, prompter: prompter).CallAsync(tool);
            Assert.Equal(expected, before.Status);
            Assert.Empty(prompter.WritePrompts);
            AssertNothingWritten(f);
        }

        var open = new AgentEditFixtures();
        var whileOpen = RunApproval(() => open.Run.Status = 1); // submitted in the viewer while the dialog was open
        var at = await AgentReadRig.OverAllFixtures(edits: open, prompter: whileOpen).CallAsync(tool);
        Assert.Single(whileOpen.WritePrompts);
        Assert.Equal(AgentAssessmentRunTools.RunSubmitted, at.Status);
        AssertNothingWritten(open);
    }
}

/// <summary>A test-only "with" for mutable entities: changes <paramref name="item"/> and returns it.</summary>
internal static class AgentTestMutation
{
    public static T Also<T>(this T item, Action<T> change)
    {
        change(item);
        return item;
    }
}
