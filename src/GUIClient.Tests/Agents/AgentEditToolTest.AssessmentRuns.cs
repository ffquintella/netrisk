using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using DAL.Entities;
using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using GUIClient.Agents.ReadTools;
using Model.DTO;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M88 (T562, T563, S74): <c>answer_assessment_question</c> writes where the run viewer reads (<c>PATCH runs/{runId}/answers</c>)
/// and reads "answered" from the current and the legacy rows; <c>create_assessment_run</c> opens a run on a target the agent's
/// reads return, with the signed-in user as analyst. Every write waits for the user. The tests named after S74's security
/// table fail on the code before T562/T563.
/// </summary>
public partial class AgentEditToolTest
{
    private static ScriptedPrompter RunApproval(Action? whileOpen = null) => new()
    {
        OnWrite = (_, _) =>
        {
            whileOpen?.Invoke();
            return Task.FromResult(true);
        }
    };

    private static string AnswersVersion(AgentEditFixtures f) =>
        AgentVersions.AssessmentRunAnswers(f.Run, f.DraftAnswers, f.RunAnswers, new Dictionary<int, int>());

    private static AssessmentRunAnswer Draft(int questionId, string text, int? optionId) => new()
    {
        Id = 800 + questionId, AssessmentRunId = 1, AssessmentQuestionId = questionId,
        AnswerContentJson = Model.Assessments.AssessmentAnswerValue.Encode(text), AssessmentAnswerId = optionId
    };

    // ---- answer_assessment_question (T562) -----------------------------------------------------------------------

    [Fact]
    public async Task TestAnswerAssessmentQuestionIsSavedWhereTheRunViewerReadsIt()
    {
        var f = new AgentEditFixtures();
        var prompter = RunApproval();
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        var answer = await rig.CallAsync("answer_assessment_question");

        Assert.False(answer.IsError, answer.Body);
        // The viewer's own PATCH, with the option's text encoded as the server stores it and the option's id.
        await f.Assessments.Received(1).SaveRunAnswerAsync(1, 1, "\"No\"", 2, null);
        var row = Assert.Single(f.DraftAnswers);
        Assert.Equal((1, 2), (row.AssessmentQuestionId, row.AssessmentAnswerId));
        // Never the legacy table the viewer, the score, the rules and the submission do not read (Defects #1).
        f.Assessments.DidNotReceive().CreateRunAnswer(Arg.Any<int>(), Arg.Any<AssessmentRunsAnswerDto>());
        Assert.Equal(AgentAssessmentRunTools.Answered, (string?)answer.Data!["outcome"]);
        Assert.Equal(AnswersVersion(f), (string?)answer.Data["version"]);
        // The run record is not written (D11), and no stored text comes back.
        f.Assessments.DidNotReceive().UpdateAssessmentRun(Arg.Any<AssessmentRunDto>());
        Assert.DoesNotContain("Backups?", answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new[] { AgentAssessmentRunTools.RunTargetField, AgentAssessmentRunTools.QuestionField, AgentAssessmentRunTools.AnswerField },
            prompt.Changes.Select(c => c.Field));
        Assert.Contains("Backups?", prompt.Changes.Single(c => c.Field == AgentAssessmentRunTools.QuestionField).After);
    }

    [Fact]
    public async Task TestAnswerAssessmentQuestionRefusesAQuestionAnsweredInTheRunViewer()
    {
        // The viewer saved "Yes" (option 1) for question 1; today's legacy-only check would not see it.
        var f = new AgentEditFixtures();
        f.DraftAnswers.Add(Draft(1, "Yes", 1));
        var prompter = RunApproval();
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        var other = await rig.CallAsync("answer_assessment_question"); // option 2, "No"
        var same = await rig.CallAsync("answer_assessment_question",
            With(f.ArgumentsFor("answer_assessment_question"), "answer_id", 1));

        Assert.Equal(AgentToolErrors.RefusedByRule, other.Status);
        Assert.Contains("Nothing was written", (string?)other.Structured["message"]);
        Assert.False(same.IsError, same.Body);
        Assert.Equal(AgentAssessmentRunTools.AlreadyAnswered, (string?)same.Data!["outcome"]);
        Assert.Equal(AnswersVersion(f), (string?)same.Data["version"]);
        Assert.Empty(prompter.WritePrompts); // both decided before the user was asked
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestAnswerAssessmentQuestionRefusesAQuestionHiddenByItsRule()
    {
        // Question 1 shows only when question 2's answer is "No"; the viewer has no answer to question 2, so it is hidden.
        var f = new AgentEditFixtures();
        f.Assessments.GetAssessmentQuestions(1).Returns(new List<AssessmentQuestion>
        {
            new() { Id = 1, AssessmentId = 1, Question = "Backups?", ConditionJson = "{\"questionId\":2,\"operator\":\"equals\",\"value\":\"No\"}" },
            new() { Id = 2, AssessmentId = 1, Question = "MFA?" }
        });
        var prompter = RunApproval();
        var hidden = await AgentReadRig.OverAllFixtures(edits: f, prompter: prompter).CallAsync("answer_assessment_question");

        Assert.Equal(AgentToolErrors.RefusedByRule, hidden.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);

        // Once the viewer stores "No" for question 2, question 1 is shown and may be answered.
        f.DraftAnswers.Add(Draft(2, "No", null));
        var shown = await AgentReadRig.OverAllFixtures(edits: f, prompter: prompter).CallAsync("answer_assessment_question");
        Assert.False(shown.IsError, shown.Body);
    }

    [Theory]
    [InlineData(1, "run_submitted")]
    [InlineData(2, "refused_by_rule")]
    public async Task TestEveryRunWriteRefusesASubmittedRunBeforeTheDialog(int status, string expected)
    {
        var f = new AgentEditFixtures();
        f.Run.Status = status; // 1 submitted, 2 cancelled
        var prompter = RunApproval();

        var answer = await AgentReadRig.OverAllFixtures(edits: f, prompter: prompter).CallAsync("answer_assessment_question");

        Assert.Equal(expected, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestARunSubmittedWhileTheDialogWasOpenIsNeverWritten()
    {
        var f = new AgentEditFixtures();
        var prompter = RunApproval(() => f.Run.Status = 1); // the user submitted it in the viewer meanwhile

        var answer = await AgentReadRig.OverAllFixtures(edits: f, prompter: prompter).CallAsync("answer_assessment_question");

        Assert.Single(prompter.WritePrompts);
        Assert.Equal(AgentAssessmentRunTools.RunSubmitted, answer.Status);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestAnAnswerGivenInTheViewerWhileTheDialogWasOpenIsNeverOverwritten()
    {
        var f = new AgentEditFixtures();
        var prompter = RunApproval(() => f.DraftAnswers.Add(Draft(1, "Yes", 1)));

        var answer = await AgentReadRig.OverAllFixtures(edits: f, prompter: prompter).CallAsync("answer_assessment_question");

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        AssertNothingWritten(f);
        Assert.Equal(1, Assert.Single(f.DraftAnswers).AssessmentAnswerId);
    }

    [Theory]
    [InlineData("run_submitted", "run_submitted")]
    [InlineData("entity_outside_scope", "refused_by_rule")]
    public async Task TestTheServersTypedRefusalOfAnAnswerIsTheAgentsErrorWithoutItsText(string rule, string expected)
    {
        var f = new AgentEditFixtures();
        f.Assessments.SaveRunAnswerAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<int?>())
            .Returns<Task<AssessmentRunAnswer>>(_ => throw new Model.Exceptions.RuleBrokenException("server text vault:v1:9:c2VjcmV0", rule));

        var answer = await AgentReadRig.OverAllFixtures(edits: f, prompter: RunApproval()).CallAsync("answer_assessment_question");

        Assert.Equal(expected, answer.Status);
        Assert.DoesNotContain("server text", answer.Body);
        Assert.Empty(f.DraftAnswers);
    }

    // ---- create_assessment_run (T563) ----------------------------------------------------------------------------

    [Fact]
    public async Task TestCreateAssessmentRunMakesTheUserTheAnalyst()
    {
        var f = new AgentEditFixtures();
        var prompter = RunApproval();
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        var answer = await rig.CallAsync("create_assessment_run");
        var forged = await rig.CallAsync("create_assessment_run",
            With(f.ArgumentsFor("create_assessment_run"), "analyst_id", 5));

        Assert.False(answer.IsError, answer.Body);
        // The request names no analyst — the server makes the caller the analyst (T561) — and the run it answers is theirs.
        var sent = Assert.Single(f.RunCreations);
        Assert.Null(sent.AnalystId);
        Assert.Equal((1, 2, (int?)null, (int?)0), (sent.AssessmentId, sent.EntityId, sent.HostId, sent.Status));
        Assert.Equal(AgentRig.UserId, Assert.Single(f.CreatedRuns).AnalystId);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.True(prompt.NewItem);
        Assert.StartsWith("#" + AgentRig.UserId + " (", prompt.Changes.Single(c => c.Field == AgentAssessmentRunTools.AnalystField).After);
        Assert.Equal(new[]
        {
            AgentAssessmentRunTools.AssessmentField, AgentAssessmentRunTools.EntityField, AgentAssessmentRunTools.HostField,
            AgentAssessmentRunTools.AnalystField, AgentAssessmentRunTools.StatusField, AgentAssessmentRunTools.CommentsField,
            AgentAssessmentRunTools.QuestionsImpactField, AgentAssessmentRunTools.VisibilityImpactField
        }, prompt.Changes.Select(c => c.Field));
        Assert.Equal(AgentAssessmentRunTools.Created, (string?)answer.Data!["outcome"]);
        Assert.Equal(40, (int)answer.Data["item_id"]!);
        Assert.Equal(AgentVersions.AssessmentRun(f.CreatedRuns[0]), (string?)answer.Data["version"]);
        Assert.NotNull((string?)answer.Data["answers_version"]);
        Assert.DoesNotContain("From the external pentest report", answer.Body);
        // An analyst is never an argument: refused before anything is read.
        Assert.Equal(AgentToolErrors.Invalid, forged.Status);
        Assert.Single(f.RunCreations);
    }

    [Fact]
    public async Task TestCreateAssessmentRunRefusesAWithheldUnknownOrPersonEntityWithOneAnswer()
    {
        var f = new AgentEditFixtures();
        var prompter = RunApproval();
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);
        async Task<string> Refusal(AgentReadRig on, JsonObject arguments, int id)
        {
            var answer = await on.CallAsync("create_assessment_run", arguments);
            Assert.Equal(AgentToolErrors.NotFound, answer.Status);
            return ((string?)answer.Structured["message"])!.Replace("#" + id, "#{id}");
        }

        var unknown = await Refusal(rig, With(f.ArgumentsFor("create_assessment_run"), "entity_id", 999), 999);
        var person = await Refusal(rig, With(f.ArgumentsFor("create_assessment_run"), "entity_id", 3), 3);
        var world = new ClassifiedWorld();
        var withheld = await Refusal(world.Rig(RunApproval()), world.EditArguments("create_assessment_run", excluded: true), 20);

        Assert.Equal(unknown, person);
        Assert.Equal(unknown, withheld);
        Assert.DoesNotContain("Ana", person);
        Assert.DoesNotContain(ClassifiedWorld.Marker, withheld);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
        world.AssertNothingWritten();
        // A host the reads do not return gets the same answer.
        f.Hosts.GetFilteredAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<string?>())
            .Returns(_ => (new List<Host>(), 0));
        var host = await rig.CallAsync("create_assessment_run", With(f.ArgumentsFor("create_assessment_run"), "host_id", 77));
        Assert.Equal(AgentToolErrors.NotFound, host.Status);
        Assert.Contains("host #77", (string?)host.Structured["message"]);
    }

    [Fact]
    public async Task TestCreateAssessmentRunReportsAnOpenRunOnTheSameTargetAsAlreadyExisting()
    {
        // Run 1 is open on entity 1 with no host.
        var f = new AgentEditFixtures();
        var prompter = RunApproval();

        var answer = await AgentReadRig.OverAllFixtures(edits: f, prompter: prompter)
            .CallAsync("create_assessment_run", With(f.ArgumentsFor("create_assessment_run"), "entity_id", 1));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(AgentAssessmentRunTools.AlreadyExists, (string?)answer.Data!["outcome"]);
        Assert.Equal(1, (int)answer.Data["item_id"]!);
        Assert.Equal(AgentVersions.AssessmentRun(f.Run), (string?)answer.Data["version"]);
        Assert.Empty(prompter.WritePrompts); // before the dialog: the agent can list runs, so this tells it nothing new
        AssertNothingWritten(f);

        // A submitted run on the same target does not stop a new one.
        f.Run.Status = 1;
        var again = await AgentReadRig.OverAllFixtures(edits: f, prompter: prompter)
            .CallAsync("create_assessment_run", With(f.ArgumentsFor("create_assessment_run"), "entity_id", 1));
        Assert.Equal(AgentAssessmentRunTools.Created, (string?)again.Data!["outcome"]);
    }

    [Theory]
    [InlineData(true, "created")]
    [InlineData(false, "write_unconfirmed")]
    public async Task TestCreateAssessmentRunATimeOutIsCreatedOrUnconfirmed(bool landed, string expected)
    {
        var f = new AgentEditFixtures { RunCreationTimesOutAfterLanding = landed };

        var answer = await AgentReadRig.OverAllFixtures(edits: f, prompter: RunApproval()).CallAsync("create_assessment_run");

        if (landed)
        {
            Assert.Equal(expected, (string?)answer.Data!["outcome"]);
            Assert.Equal(40, (int)answer.Data["item_id"]!);
        }
        else
        {
            Assert.Equal(expected, answer.Status);
            Assert.Contains("Do not assume nothing changed", (string?)answer.Structured["message"]);
        }
        Assert.Single(f.RunCreations); // sent once, never retried by the tool
    }

    [Fact]
    public async Task TestARunWriteRefusesARunThatBecameWithheldWhileTheDialogWasOpen()
    {
        // The portal's classification level becomes sensitive while the dialog is open: its run, and a new run on a record
        // that becomes sensitive personal data, are refused at the write with nothing written.
        var answerWorld = new ClassifiedWorld();
        var level = answerWorld.Entities.Single(e => e.Id == 12).EntitiesProperties.Single(p => p.Type == "sensitive");
        var answered = await answerWorld.Rig(RunApproval(() => level.Value = "True"))
            .CallAsync("answer_assessment_question", answerWorld.EditArguments("answer_assessment_question", excluded: false));
        Assert.Equal(AgentToolErrors.Withheld, answered.Status);
        answerWorld.AssertNothingWritten();

        // M88 (T564, T565, T568): the batch, the evidence and the submission the same way.
        foreach (var tool in new[] { "answer_assessment_questions", "attach_assessment_evidence", "submit_assessment_run" })
        {
            var world = new ClassifiedWorld();
            var portal = world.Entities.Single(e => e.Id == 12).EntitiesProperties.Single(p => p.Type == "sensitive");
            var refused = await world.Rig(RunApproval(() => portal.Value = "True"))
                .CallAsync(tool, world.EditArguments(tool, excluded: false));
            Assert.Equal(AgentToolErrors.Withheld, refused.Status);
            world.AssertNothingWritten();
        }

        var runWorld = new ClassifiedWorld();
        var record = runWorld.Records.Single(r => r.EntityId == 31);
        var created = await runWorld.Rig(RunApproval(() => record.PersonalData = DAL.Enums.PersonalDataCategory.SensitivePersonal))
            .CallAsync("create_assessment_run", runWorld.EditArguments("create_assessment_run", excluded: false));
        Assert.Equal(AgentToolErrors.NotFound, created.Status); // D8: the target's one answer
        runWorld.AssertNothingWritten();
    }

    // ---- shared guarantees ---------------------------------------------------------------------------------------

    [Fact]
    public void TestOnlyRunCreationSubmissionAndEvidenceAttemptsSpendTheWriteBudget()
    {
        // S74 D2 / O3: the creation and the submission spend one write each; an answer — one or a batch — spends none; an
        // evidence attempt spends one when it reaches the file, before the dialog (the plan says so, so landing spends no
        // second one).
        var tools = new AgentEditFixtures().Catalog().OfType<IAgentEditTool>().ToDictionary(t => t.Name);
        Assert.True(tools["create_assessment_run"].CountsTowardsWriteBudget);
        Assert.True(tools["attach_assessment_evidence"].CountsTowardsWriteBudget);
        Assert.True(tools["submit_assessment_run"].CountsTowardsWriteBudget);
        Assert.False(tools["answer_assessment_question"].CountsTowardsWriteBudget);
        Assert.False(tools["answer_assessment_questions"].CountsTowardsWriteBudget);
        Assert.All(new[] { "answer_assessment_question", "answer_assessment_questions", "create_assessment_run", "attach_assessment_evidence",
            "submit_assessment_run" }, n => Assert.True(tools[n].AlwaysConfirms, n));
    }

    [Fact]
    public async Task TestEveryAssessmentRunWriteCarriesTheAgentsId()
    {
        var f = new AgentEditFixtures();
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: RunApproval());

        Assert.False((await rig.CallAsync("answer_assessment_question")).IsError);
        Assert.False((await rig.CallAsync("create_assessment_run")).IsError);
        // M88 (T564, T565): the batch (question 1 now answered, so only its comment is written) and the evidence upload.
        Assert.False((await rig.CallAsync("answer_assessment_questions")).IsError);
        Assert.False((await rig.CallAsync("attach_assessment_evidence")).IsError);
        // M88 (T568): the submission, last — nothing can be written to the run after it.
        Assert.False((await rig.CallAsync("submit_assessment_run")).IsError);

        Assert.Equal(new[] { "SaveRunAnswerAsync", "CreateAssessmentRunAsync", "SaveCommentAsync", "UploadAsync", "SubmitRunAsync" },
            f.WriteScopes.Select(w => w.Call));
        Assert.All(f.WriteScopes, w => Assert.Equal(rig.Agent.Id, w.Agent));
    }

    [Fact]
    public async Task TestTheLocalAuditOfARunToolRecordsNoValueNoFileNameAndNoPath()
    {
        var f = new AgentEditFixtures();
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: RunApproval());

        await rig.CallAsync("answer_assessment_question");
        await rig.CallAsync("create_assessment_run");
        await rig.CallAsync("answer_assessment_questions");
        await rig.CallAsync("attach_assessment_evidence");
        await rig.CallAsync("submit_assessment_run");

        var details = rig.Rig.Audit.Events.Select(e => e.Detail).ToList();
        Assert.Contains(details, d => d.Contains("run 40", StringComparison.Ordinal));
        Assert.Contains(details, d => d.Contains("comment(s) written", StringComparison.Ordinal));
        Assert.Contains(details, d => d.Contains("evidence ev-1", StringComparison.Ordinal));
        Assert.Contains(details, d => d.Contains("run 1: submitted, ", StringComparison.Ordinal));
        Assert.All(details, d =>
        {
            Assert.DoesNotContain("From the external pentest report", d);
            Assert.DoesNotContain("Backups?", d);
            Assert.DoesNotContain("Pentest - external", d);
            Assert.DoesNotContain("Billing", d);
            // M88 (T564, T565): never a comment, a file name or a path.
            Assert.DoesNotContain("Report §3.2", d);
            Assert.DoesNotContain(AgentTestIntake.FileName, d);
            Assert.DoesNotContain(AgentTestIntake.Shared.FolderPath!, d);
        });
    }
}
