using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using GUIClient.Agents.ReadTools;
using Model.Assessments;
using Model.DTO;
using Model.Exceptions;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M88 (T568, S74 O1): <c>submit_assessment_run</c> — an agent submits a run only through a dialog that names the run and
/// every finding, with two boxes; what was shown is compared again at the write and by the server; the answer is the run as
/// read back; ids and counts only.
/// </summary>
public partial class AgentEditToolTest
{
    private const string SubmitTool = "submit_assessment_run";

    /// <summary>Run 1 with 1 "Backups-no" (5), 2 "Mfa-yes" (0) and 20 "Não" (4) stored: two findings, 23 and 24 hidden.</summary>
    private static (AgentReadRig Rig, AgentEditFixtures F, ScriptedPrompter Prompter, RunQuestionnaire Q) SubmissionRig(
        Func<WritePrompt, bool>? answer = null)
    {
        var world = AnswersRig(answer);
        world.F.DraftAnswers.AddRange(new[] { Draft(1, "Backups-no", 2), Draft(2, "Mfa-yes", 3), Draft(20, "Não", 22) });
        return world;
    }

    private static string? Row(WritePrompt prompt, string field) => prompt.Changes.Single(c => c.Field == field).After;

    [Fact]
    public async Task TestSubmittingARunShowsWhatItDoesAndReportsTheRunAsReadBack()
    {
        var (rig, f, prompter, _) = SubmissionRig();

        var answer = await rig.CallAsync(SubmitTool);

        Assert.False(answer.IsError, answer.Body);
        // Sent once, naming the options shown, and never through the run's update.
        Assert.Equal(new[] { 2, 22 }, Assert.Single(f.Submissions).Expected!.Order());
        f.Assessments.DidNotReceive().UpdateAssessmentRun(Arg.Any<AssessmentRunDto>());

        // The dialog: the run that exists, never "a new item"; what is unanswered, the score, each finding; two boxes.
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.False(prompt.NewItem);
        Assert.Equal(new AgentItemRef(AgentItemKinds.AssessmentRun, 1), prompt.Item);
        Assert.Equal(new[]
        {
            AgentAssessmentRunTools.RunTargetField, AgentAssessmentRunTools.StatusField, AgentAssessmentRunTools.AnalystField,
            AgentAssessmentRunTools.ProgressImpactField, AgentAssessmentRunTools.ScoreImpactField,
            AgentAssessmentRunTools.FindingsOnSubmitField, AgentAssessmentRunTools.AfterSubmitImpactField
        }, prompt.Changes.Select(c => c.Field));
        var status = prompt.Changes.Single(c => c.Field == AgentAssessmentRunTools.StatusField);
        Assert.Equal(("Open", "Submitted"), (status.Before, status.After));
        Assert.Equal("3 of 6 shown question(s) answered; still unanswered: p3: 3", Row(prompt, AgentAssessmentRunTools.ProgressImpactField));
        Assert.StartsWith("100%", Row(prompt, AgentAssessmentRunTools.ScoreImpactField));
        Assert.Equal("submitting the run creates 2 finding(s):\n'No tested backups', severity 5\n'Não', severity 4",
            Row(prompt, AgentAssessmentRunTools.FindingsOnSubmitField));
        Assert.Equal(AgentAssessmentRunTools.SubmitSideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal(new[] { AgentAssessmentRunTools.AckSubmitReadOnlyKey, AgentAssessmentRunTools.AckSubmitFindingsKey }, prompt.Acknowledgements);
        Assert.Equal(2, Assert.Single(prompt.AcknowledgementCounts!, c => c.Key == AgentAssessmentRunTools.AckSubmitFindingsKey).Value);

        // The answer: ids, counts, the score and the versions read after it; no text of the run.
        Assert.Equal(1, f.Run.Status);
        Assert.Equal("submitted", (string?)answer.Data!["outcome"]);
        Assert.Equal((AgentItemKinds.AssessmentRun, 1), ((string?)answer.Data["item_type"], (int)answer.Data["item_id"]!));
        Assert.Equal((2, 0), ((int)answer.Data["findings_created"]!, (int)answer.Data["existing_findings"]!));
        Assert.Equal(new[] { 500, 501 }, answer.Data["finding_ids"]!.AsArray().Select(i => (int)i!));
        Assert.Equal(1d, (double)answer.Data["score"]!);
        Assert.Equal(AgentVersions.AssessmentRun(f.Run), (string?)answer.Data["version"]);
        Assert.Equal(f.RunAnswersVersion(), (string?)answer.Data["answers_version"]);
        Assert.DoesNotContain("Backups", answer.Body);

        // The screens hear the run and each finding.
        Assert.Equal(new[] { AgentAssessmentRunTools.StatusField, AgentAssessmentRunTools.AnalystField },
            rig.Rig.Presence.Unacknowledged(prompt.Item)!.Fields);
        Assert.All(new[] { 500, 501 }, id => Assert.Equal(new[] { McpDispatcher.BatchCreatedField },
            rig.Rig.Presence.Unacknowledged(new AgentItemRef(AgentItemKinds.Finding, id))!.Fields));
    }

    [Fact]
    public async Task TestADeclinedSubmissionWritesNothing()
    {
        var (rig, f, prompter, _) = SubmissionRig(_ => false);

        var answer = await rig.CallAsync(SubmitTool);

        Assert.True(answer.IsError);
        Assert.Single(prompter.WritePrompts);
        Assert.Equal(0, f.Run.Status);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestAHiddenChoiceRaisesNoFindingInTheDialogTheBoxOrTheRequest()
    {
        // Question 28 shows only when 20 is "Sim"; it kept its answer (score 9) after 20 became "Não".
        var (rig, f, prompter, q) = SubmissionRig();
        q.Questions.Add(new AssessmentQuestion
        {
            Id = 28, AssessmentId = 1, PageNumber = 2, Order = 4, Question = "Findings-fixed?", AnswerType = AssessmentAnswerType.MultipleChoice,
            ConditionJson = "{\"questionId\":20,\"operator\":\"equals\",\"value\":\"Sim\"}"
        });
        q.Options.Add(new AssessmentAnswer { Id = 281, AssessmentId = 1, QuestionId = 28, Answer = "Never-fixed", RiskScore = 9 });
        f.DraftAnswers.Add(Draft(28, "Never-fixed", 281));

        Assert.False((await rig.CallAsync(SubmitTool)).IsError);

        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.DoesNotContain("Never-fixed", Row(prompt, AgentAssessmentRunTools.FindingsOnSubmitField));
        Assert.Equal(2, prompt.AcknowledgementCounts![AgentAssessmentRunTools.AckSubmitFindingsKey]);
        Assert.DoesNotContain(281, Assert.Single(f.Submissions).Expected!);
    }

    [Fact]
    public async Task TestARunThatRaisesNothingStillAsksForBothBoxes()
    {
        var (rig, f, prompter, _) = AnswersRig();
        f.Run.AnalystId = AgentRig.UserId; // already the analyst: no analyst row

        var answer = await rig.CallAsync(SubmitTool);

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(2, prompt.Acknowledgements!.Count);
        Assert.Equal(0, prompt.AcknowledgementCounts![AgentAssessmentRunTools.AckSubmitFindingsKey]);
        Assert.StartsWith("submitting the run creates no finding", Row(prompt, AgentAssessmentRunTools.FindingsOnSubmitField));
        Assert.StartsWith("nothing to score", Row(prompt, AgentAssessmentRunTools.ScoreImpactField));
        Assert.DoesNotContain(prompt.Changes, c => c.Field == AgentAssessmentRunTools.AnalystField);
        Assert.Empty(Assert.Single(f.Submissions).Expected!); // "none" is stated, not left open
        Assert.Null(answer.Data!["score"]);
        Assert.Equal(0, (int)answer.Data["findings_created"]!);
    }

    [Fact]
    public async Task TestASubmissionReportsTheFindingsTheRunAlreadyHad()
    {
        var (rig, f, _, _) = SubmissionRig();
        f.FindingsBeforeSubmission = 1;

        var answer = await rig.CallAsync(SubmitTool);

        Assert.Equal((1, 1), ((int)answer.Data!["findings_created"]!, (int)answer.Data["existing_findings"]!));
    }

    /// <summary>A run whose <paramref name="count"/> further questions each hold an option with a risk score of 1.</summary>
    private static (AgentReadRig Rig, AgentEditFixtures F, ScriptedPrompter Prompter) LargeSubmissionRig(int count)
    {
        var (rig, f, prompter, q) = AnswersRig();
        for (var i = 0; i < count; i++)
        {
            q.Questions.Add(new AssessmentQuestion
            {
                Id = 1000 + i, AssessmentId = 1, PageNumber = 9, Order = i, Question = "Q" + i, AnswerType = AssessmentAnswerType.MultipleChoice
            });
            q.Options.Add(new AssessmentAnswer { Id = 10000 + i, AssessmentId = 1, QuestionId = 1000 + i, Answer = "Bad" + i, RiskScore = 1 });
            f.DraftAnswers.Add(Draft(1000 + i, "Bad" + i, 10000 + i));
        }
        return (rig, f, prompter);
    }

    [Fact]
    public async Task TestMoreFindingsThanTheServerComparesAreRefusedBeforeTheUserIsAsked()
    {
        var (rig, f, prompter) = LargeSubmissionRig(AssessmentRunSubmissionRequest.MaxExpectedOptions + 1);

        Assert.Equal(AgentToolErrors.RefusedByRule, (await rig.CallAsync(SubmitTool)).Status);

        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestALargeSubmissionIsCountedWholeAndListedCapped()
    {
        const int raised = AgentAssessmentRunTools.MaxListedFindings + 1;
        var (rig, f, prompter) = LargeSubmissionRig(raised);

        var answer = await rig.CallAsync(SubmitTool);

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(raised, prompt.AcknowledgementCounts![AgentAssessmentRunTools.AckSubmitFindingsKey]);
        Assert.EndsWith("… and " + (raised - 15) + " more", Row(prompt, AgentAssessmentRunTools.FindingsOnSubmitField));
        Assert.Equal(raised, Assert.Single(f.Submissions).Expected!.Count);
        Assert.Equal(raised, (int)answer.Data!["findings_created"]!);
        Assert.Equal(AgentAssessmentRunTools.MaxListedFindings, answer.Data["finding_ids"]!.AsArray().Count);
    }

    [Fact]
    public async Task TestASubmissionIsRefusedBeforeTheUserIsAskedWhenTheAnswersMovedOrCannotBeRead()
    {
        var (rig, f, prompter, _) = SubmissionRig();
        var arguments = f.ArgumentsFor(SubmitTool);
        f.DraftAnswers.Add(Draft(25, "Scope", null)); // answered after the agent read the run

        Assert.Equal(AgentToolErrors.Stale, (await rig.CallAsync(SubmitTool, arguments)).Status);

        // Without the evidence counts there is no version to compare: "could not tell" is never "unchanged".
        f.Evidence.GetRunEvidenceAsync(Arg.Any<int>()).Returns<Task<List<AssessmentAnswerEvidence>>>(_ =>
            throw new HttpRequestException("down"));
        Assert.Equal(AgentToolErrors.NoAnswer, (await rig.CallAsync(SubmitTool)).Status);

        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestAWithheldRunIsRefusedBeforeItsVersionIsComparedOrTheUserIsAsked()
    {
        var world = new ClassifiedWorld();
        var prompter = RunApproval();
        var arguments = With(world.EditArguments(SubmitTool, excluded: true), "version",
            AgentItemVersion.Of(new AgentItemRef(AgentItemKinds.AssessmentRun, 1), "another state"));

        var answer = await world.Rig(prompter).CallAsync(SubmitTool, arguments);

        // Withheld, not stale: the answer says nothing about the run's answers.
        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        world.AssertNothingWritten();
    }

    [Theory]
    [InlineData("score")]
    [InlineData("question")]
    public async Task TestASubmissionIsStaleWhenTheAssessmentChangedWhileTheDialogWasOpen(string what)
    {
        RunQuestionnaire? questionnaire = null;
        var (rig, f, _, q) = SubmissionRig(_ =>
        {
            if (what == "score") questionnaire!.Options.Single(o => o.Id == 3).RiskScore = 2; // "Mfa-yes" now raises too
            else questionnaire!.Questions.Single(x => x.Id == 1).Question = "Backups-restored?";
            return true;
        });
        questionnaire = q;

        var answer = await rig.CallAsync(SubmitTool);

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        Assert.Contains("Nothing was written", (string?)answer.Structured["message"]);
        AssertNothingWritten(f);
    }

    public static TheoryData<string, string> SubmissionRefusals => new()
    {
        { AssessmentRunSubmissionRules.RunSubmitted, AgentAssessmentRunTools.RunSubmitted },
        { AssessmentRunSubmissionRules.FindingsChanged, AgentToolErrors.Stale },
        { AssessmentRunSubmissionRules.RunCancelled, AgentToolErrors.RefusedByRule },
        { AssessmentRunSubmissionRules.EntityOutsideScope, AgentToolErrors.RefusedByRule },
        { "a_later_rule", AgentToolErrors.RefusedByRule },
        { "403", AgentToolErrors.Refused },
        { "404", AgentToolErrors.NotFound }
    };

    [Theory]
    [MemberData(nameof(SubmissionRefusals))]
    public async Task TestTheServersRefusalIsTheAgentsErrorAndNeverItsText(string refusal, string expected)
    {
        var (rig, f, _, _) = SubmissionRig();
        const string text = "SERVER-TEXT about Backups-tested?";
        f.SubmissionFailure = refusal switch
        {
            "403" => new InvalidHttpRequestException(text, "route", "POST") { StatusCode = HttpStatusCode.Forbidden },
            "404" => new DataNotFoundException("assessment_run", text),
            _ => new RuleBrokenException(text, refusal)
        };
        if (refusal == "404") // the run was deleted meanwhile: the list no longer has it
            f.Assessments.GetAssessmentRuns(1).Returns(_ => f.Submissions.Count > 0 ? new List<AssessmentRun>() : new List<AssessmentRun> { f.Run });

        var answer = await rig.CallAsync(SubmitTool);

        Assert.True(answer.IsError);
        Assert.Equal(expected, answer.Status);
        if (expected != AgentToolErrors.NotFound) Assert.Contains("Nothing was written", (string?)answer.Structured["message"]);
        // The two refusals that share a code say which they are.
        if (refusal == AssessmentRunSubmissionRules.RunCancelled) Assert.Contains("cancelled", (string?)answer.Structured["message"]);
        if (refusal == AssessmentRunSubmissionRules.EntityOutsideScope) Assert.Contains("entity", (string?)answer.Structured["message"]);
        Assert.DoesNotContain("SERVER-TEXT", answer.Body);
        Assert.Single(f.Submissions); // sent once
        Assert.Equal(0, f.Run.Status);
    }

    [Fact]
    public async Task TestASubmissionWhoseAnswerWasLostIsDecidedByTheRunReadBack()
    {
        // It landed: reported as submitted, with what it created left unknown rather than guessed.
        var (rig, f, _, _) = SubmissionRig();
        f.SubmissionTimesOutAfterLanding = true;
        var landed = await rig.CallAsync(SubmitTool);
        Assert.False(landed.IsError, landed.Body);
        Assert.Equal("submitted", (string?)landed.Data!["outcome"]);
        Assert.Equal(1d, (double)landed.Data["score"]!);
        Assert.Null(landed.Data["findings_created"]);
        Assert.Null(landed.Data["finding_ids"]);
        Assert.Null(landed.Data["existing_findings"]);
        Assert.Single(f.Submissions);

        // It did not, as far as anybody can tell: never "nothing was written", never sent again, and the run's screens treat
        // their copy as old.
        var (other, g, _, _) = SubmissionRig();
        g.SubmissionTimesOutAfterLanding = false;
        var unknown = await other.CallAsync(SubmitTool);
        Assert.Equal(AgentAssessmentRunTools.WriteUnconfirmed, unknown.Status);
        Assert.Contains("Do not assume nothing changed", (string?)unknown.Structured["message"]);
        Assert.Single(g.Submissions);
        Assert.NotNull(other.Rig.Presence.Unacknowledged(new AgentItemRef(AgentItemKinds.AssessmentRun, 1)));
    }

    [Fact]
    public async Task TestALostAnswerOverARunSomeoneElseSubmittedIsNotTheAgentsSubmission()
    {
        var (rig, f, _, _) = SubmissionRig();
        f.Assessments.When(a => a.SubmitRunAsync(Arg.Any<int>(), Arg.Any<IReadOnlyCollection<int>?>()))
            .Do(_ => (f.Run.Status, f.Run.AnalystId) = (1, AgentRig.UserId + 1));
        f.SubmissionFailure = new TaskCanceledException("The request timed out.");

        Assert.Equal(AgentAssessmentRunTools.RunSubmitted, (await rig.CallAsync(SubmitTool)).Status);
    }

    [Fact]
    public async Task TestAnAnsweredServerErrorOverAnOpenRunIsNotReportedAsUnconfirmed()
    {
        var (rig, f, _, _) = SubmissionRig();
        f.SubmissionFailure = new RestComunicationException("failed",
            new HttpRequestException("failed", null, HttpStatusCode.InternalServerError));

        var answer = await rig.CallAsync(SubmitTool);

        Assert.True(answer.IsError);
        Assert.NotEqual(AgentAssessmentRunTools.WriteUnconfirmed, answer.Status);
        Assert.Null(rig.Rig.Presence.Unacknowledged(new AgentItemRef(AgentItemKinds.AssessmentRun, 1)));
    }

    [Fact]
    public async Task TestARunThatStillReadsOpenIsNeverReportedAsSubmitted()
    {
        // The server answered success, and the run reads open afterwards: the read decides.
        var (rig, f, _, _) = SubmissionRig();
        f.Assessments.SubmitRunAsync(Arg.Any<int>(), Arg.Any<IReadOnlyCollection<int>?>())
            .Returns(Task.FromResult(new AssessmentRunSubmission { RunId = 1, FindingIds = { 500 } }));

        var answer = await rig.CallAsync(SubmitTool);

        Assert.Equal(AgentAssessmentRunTools.WriteUnconfirmed, answer.Status);
        Assert.DoesNotContain("500", answer.Body);
    }
}
