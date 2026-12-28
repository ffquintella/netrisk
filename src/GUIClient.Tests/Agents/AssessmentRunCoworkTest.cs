using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using Model.Assessments;
using Model.Exceptions;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M88 (T566, S74 D14): the run viewer in co-work — it hears an agent's write to the run, never saves a debounced draft
/// over an agent's answer, holds its drafts back while one lands, and names why the server did not submit the run (T567).
/// Avalonia-free (<see cref="AssessmentRunCowork"/>); the view-model only wires it.
/// </summary>
public class AssessmentRunCoworkTest
{
    private static readonly AgentItemRef Run = new(AgentItemKinds.AssessmentRun, 1);

    private static AssessmentRunAnswer Row(int questionId, string text, int? optionId = null, string? comment = null) => new()
    {
        Id = 700 + questionId, AssessmentRunId = 1, AssessmentQuestionId = questionId,
        AnswerContentJson = AssessmentAnswerValue.Encode(text), AssessmentAnswerId = optionId, Comment = comment
    };

    private sealed class Server
    {
        public List<AssessmentRunAnswer> Rows { get; } = new();
        public List<AssessmentAnswerEvidence> Files { get; } = new();
        public int Reads { get; private set; }

        public Task<IReadOnlyDictionary<int, AssessmentRunAnswerState>?> ReadAsync()
        {
            Reads++;
            return Task.FromResult<IReadOnlyDictionary<int, AssessmentRunAnswerState>?>(AssessmentRunCowork.Snapshot(Rows, Files));
        }
    }

    [Fact]
    public async Task TestTheViewerShowsAnswersAnAgentWroteAndNeverSavesOverThem()
    {
        var presence = new AgentPresence();
        using var cowork = new AssessmentRunCowork(presence, 1);
        var server = new Server { Rows = { Row(1, "Sim", 21) } };
        cowork.Load(await server.ReadAsync() ?? throw new InvalidOperationException());
        var heard = new List<AgentItemChange>();
        cowork.AgentChanged += heard.Add;

        // No agent change since the viewer's copy: every draft may go and nothing is read again.
        var quiet = await cowork.ReconcileAsync(new[] { 2 }, Array.Empty<int>(), server.ReadAsync);
        Assert.False(quiet.Deferred);
        Assert.Empty(quiet.DroppedAnswers);
        Assert.True(cowork.MaySave());
        Assert.Equal(1, server.Reads);

        // The agent answers 2, comments 3 and attaches a file to 5 — an append that leaves the run's record as it was.
        server.Rows.Add(Row(2, "Não", 22));
        server.Rows.Add(Row(3, "", comment: "§3.2"));
        server.Files.Add(new AssessmentAnswerEvidence { QuestionId = 5, Name = "report.pdf", UniqueName = "ev-1" });
        presence.RecordChange(Run, "Claude", new[] { "item_1.answer", "item_2.comment" }, DateTimeOffset.UtcNow, movesVersion: false);

        Assert.Equal("Claude", Assert.Single(heard).AgentName);
        Assert.False(cowork.MaySave()); // the copy predates the agent's write: no draft goes before a fresh read
        // The viewer held drafts for 2 and 4 (answers) and 3 and 4 (comments): those the agent wrote are dropped.
        var reconciled = await cowork.ReconcileAsync(new[] { 2, 4 }, new[] { 3, 4 }, server.ReadAsync);
        Assert.False(reconciled.Deferred);
        Assert.Equal(new[] { 2 }, reconciled.DroppedAnswers.OrderBy(q => q));
        Assert.Equal(new[] { 3 }, reconciled.DroppedComments.OrderBy(q => q));
        Assert.Equal(new[] { 2, 3, 5 }, reconciled.AgentChanged.OrderBy(q => q)); // what the viewer lights
        Assert.Equal(("Não", 22), (reconciled.Fresh![2].Value, reconciled.Fresh[2].OptionId)); // and shows
        Assert.True(cowork.MaySave()); // the fresh read is the copy now
        Assert.Equal("§3.2", cowork.StateOf(3).Comment);

        // The viewer's own save keeps its copy current; another run's change is not this viewer's.
        cowork.Saved(4, AssessmentRunAnswerState.Empty with { Value = "Mine" });
        presence.RecordChange(new AgentItemRef(AgentItemKinds.AssessmentRun, 2), "Claude", new[] { "item_1.answer" }, DateTimeOffset.UtcNow);
        Assert.True(cowork.MaySave());
        Assert.Single(heard);
    }

    [Fact]
    public async Task TestNothingIsSavedWhileAnAgentsWriteToTheRunIsLanding()
    {
        var presence = new AgentPresence();
        using var cowork = new AssessmentRunCowork(presence, 1);
        var server = new Server();
        cowork.Load(new Dictionary<int, AssessmentRunAnswerState>());

        using (presence.BeginWrite(Run, "Claude", new[] { "item_1.answer" }, DateTimeOffset.UtcNow))
        {
            Assert.False(cowork.MaySave());
            var landing = await cowork.ReconcileAsync(new[] { 1 }, new[] { 1 }, server.ReadAsync);
            Assert.True(landing.Deferred);
            Assert.Equal("Claude", landing.Writing!.AgentName);
            Assert.Empty(landing.DroppedAnswers); // held back, not dropped: they go once the write has landed
            Assert.Equal(0, server.Reads);
        }
        Assert.True(cowork.MaySave()); // nothing landed

        // A read that fails after an agent's change defers too: no draft goes over what the viewer cannot see.
        presence.RecordChange(Run, "Claude", new[] { "item_1.answer" }, DateTimeOffset.UtcNow, movesVersion: false);
        var unread = await cowork.ReconcileAsync(new[] { 1 }, Array.Empty<int>(),
            () => Task.FromResult<IReadOnlyDictionary<int, AssessmentRunAnswerState>?>(null));
        Assert.True(unread.Deferred);
        Assert.False(cowork.MaySave());

        // Without an agent runtime (a test host) nothing is ever held back.
        using var alone = new AssessmentRunCowork(null, 1);
        Assert.True(alone.MaySave());
        Assert.False((await alone.ReconcileAsync(new[] { 1 }, new[] { 1 }, server.ReadAsync)).Deferred);
    }

    [Theory]
    [InlineData("answer_assessment_question")]
    [InlineData("answer_assessment_questions")]
    [InlineData("attach_assessment_evidence")]
    [InlineData("delete_assessment_evidence")] // M108 (T661)
    public async Task TestEveryRunWriteIsInFlightWhileItLandsAndHeardByTheViewer(string tool)
    {
        // The dispatcher marks the run in flight for the whole apply (GuardsInFlight) and records the change when it lands,
        // without making a screen's copy of the run record stale (MovesVersion false, D11).
        var f = new AgentEditFixtures();
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(true) });
        using var cowork = new AssessmentRunCowork(rig.Rig.Presence, 1);
        cowork.Load(new Dictionary<int, AssessmentRunAnswerState>());
        var heard = new List<AgentItemChange>();
        cowork.AgentChanged += heard.Add;
        AgentItemChange? inFlight = null;
        f.Assessments.When(a => a.SaveRunAnswerAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<int?>()))
            .Do(_ => inFlight ??= rig.Rig.Presence.WriteInFlight(Run));
        f.Evidence.When(e => e.SaveCommentAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string?>()))
            .Do(_ => inFlight ??= rig.Rig.Presence.WriteInFlight(Run));
        f.Evidence.When(e => e.UploadEvidenceAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string>(), Arg.Any<byte[]>()))
            .Do(_ => inFlight ??= rig.Rig.Presence.WriteInFlight(Run));
        f.Evidence.When(e => e.DeleteEvidenceAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string>()))
            .Do(_ => inFlight ??= rig.Rig.Presence.WriteInFlight(Run));
        var before = rig.Rig.Time.GetUtcNow().AddSeconds(-1);

        var answer = await rig.CallAsync(tool);

        Assert.False(answer.IsError, answer.Body);
        Assert.NotNull(inFlight);
        Assert.Null(rig.Rig.Presence.WriteInFlight(Run)); // over once landed
        Assert.Single(heard);
        Assert.False(cowork.MaySave());
        Assert.NotNull(rig.Rig.Presence.Unacknowledged(Run)); // lit until the user marks it seen
        Assert.Null(rig.Rig.Presence.ChangedSince(Run, before)); // the run dialog's copy of the run record is not stale
    }

    [Fact]
    public void TestAnAgentsDialogAndASubmissionCountTheSameFindings()
    {
        // T567: one rule (AssessmentRunFindings.Raised) for the server's submission and the desktop's agent dialogs. Question 1
        // "Não" (score 5) raises; a text, a zero-score choice and a choice on a question its rule hides raise nothing.
        var questions = new List<AssessmentQuestion>
        {
            new() { Id = 1, AnswerType = AssessmentAnswerType.MultipleChoice }, new() { Id = 2, AnswerType = AssessmentAnswerType.Text },
            new() { Id = 3, AnswerType = AssessmentAnswerType.Dropdown },
            new()
            {
                Id = 4, AnswerType = AssessmentAnswerType.MultipleChoice,
                ConditionJson = "{\"questionId\":3,\"operator\":\"equals\",\"value\":\"Other\"}"
            }
        };
        var options = new List<AssessmentAnswer>
        {
            new() { Id = 11, QuestionId = 1, Answer = "Sim", RiskScore = 0 },
            new() { Id = 12, QuestionId = 1, Answer = "Não", RiskScore = 5, RiskSubject = Encoding.UTF8.GetBytes("No MFA") },
            new() { Id = 31, QuestionId = 3, Answer = "Ok", RiskScore = 0 }, new() { Id = 41, QuestionId = 4, Answer = "Bad", RiskScore = 9 }
        };
        var rows = new List<AssessmentRunAnswer> { Row(1, "Não", 12), Row(2, "Não"), Row(3, "Ok", 31), Row(4, "Bad", 41) };

        var finding = Assert.Single(AssessmentRunFindings.Raised(rows, questions, options));
        Assert.Equal((1, 12), (finding.Question.Id, finding.Option.Id));
        // The rule holds once question 3 is "Other": the hidden answer kept is shown, and raises.
        rows[2] = Row(3, "Other");
        Assert.Equal(new[] { 12, 41 }, AssessmentRunFindings.Raised(rows, questions, options).Select(r => r.Option.Id));
        // An option named only by its text still raises one.
        Assert.Single(AssessmentRunFindings.Raised(new[] { Row(1, "Não") }, questions, options));
    }

    public static TheoryData<Exception, string> SubmitFailures => new()
    {
        { new RuleBrokenException("text", AssessmentRunSubmissionRules.RunSubmitted), AssessmentRunCowork.AlreadySubmittedKey },
        { new RuleBrokenException("text", AssessmentRunSubmissionRules.RunCancelled), AssessmentRunCowork.RunCancelledKey },
        { new RuleBrokenException("text", AssessmentRunSubmissionRules.EntityOutsideScope), AssessmentRunCowork.SubmitOutsideScopeKey },
        { new DataNotFoundException("assessment_run", "1"), AssessmentRunCowork.SubmitNotFoundKey },
        { new InvalidHttpRequestException("text", "r", "POST") { StatusCode = HttpStatusCode.Forbidden }, AssessmentRunCowork.SubmitForbiddenKey },
        // Not a typed answer: the run may be submitted, so the user is told to look.
        { new InvalidHttpRequestException("text", "r", "POST") { StatusCode = HttpStatusCode.Unauthorized }, AssessmentRunCowork.SubmitFailedKey },
        { new RuleBrokenException("text", "a_later_rule"), AssessmentRunCowork.SubmitFailedKey },
        { new RestComunicationException("text", new TaskCanceledException()), AssessmentRunCowork.SubmitFailedKey },
        { new TaskCanceledException(), AssessmentRunCowork.SubmitFailedKey }
    };

    [Theory]
    [MemberData(nameof(SubmitFailures))]
    public void TestTheViewerNamesWhyTheServerDidNotSubmitTheRun(Exception failure, string key)
    {
        Assert.Equal(key, AssessmentRunCowork.SubmitFailureKey(failure));
        Assert.Contains(key, AssessmentRunCowork.DialogKeys); // so it resolves in the three cultures (below)
    }

    [Fact]
    public async Task TestAnApprovedSubmissionIsInFlightWhileItLandsAndMovesTheRunRecord()
    {
        // T568: unlike an answer, a submission writes the run record: the run dialog's copy is stale after it, and the viewer,
        // which holds its drafts back meanwhile, hears it and turns read-only.
        var f = new AgentEditFixtures();
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(true) });
        using var cowork = new AssessmentRunCowork(rig.Rig.Presence, 1);
        cowork.Load(new Dictionary<int, AssessmentRunAnswerState>());
        var heard = new List<AgentItemChange>();
        cowork.AgentChanged += heard.Add;
        AgentItemChange? inFlight = null;
        var maySave = true;
        f.Assessments.When(a => a.SubmitRunAsync(Arg.Any<int>(), Arg.Any<IReadOnlyCollection<int>?>()))
            .Do(_ => (inFlight, maySave) = (rig.Rig.Presence.WriteInFlight(Run), cowork.MaySave()));
        var before = rig.Rig.Time.GetUtcNow().AddSeconds(-1);

        var answer = await rig.CallAsync("submit_assessment_run");

        Assert.False(answer.IsError, answer.Body);
        Assert.NotNull(inFlight);
        Assert.False(maySave);
        Assert.Null(rig.Rig.Presence.WriteInFlight(Run));
        Assert.Equal(new[] { AgentAssessmentRunTools.StatusField, AgentAssessmentRunTools.AnalystField }, Assert.Single(heard).Fields);
        Assert.NotNull(rig.Rig.Presence.ChangedSince(Run, before));
    }

    [Theory]
    [InlineData("Localization.resx")]
    [InlineData("Localization.en-US.resx")]
    [InlineData("Localization.pt-BR.resx")]
    public void TestEveryAssessmentRunDialogKeyResolvesIn(string file)
    {
        // A key that resolves nowhere renders as its own name: a line of the dialog or the viewer that tells the user nothing.
        var values = System.Xml.Linq.XDocument.Load(GUIClient.Tests.Resources.EntityConfigurationSchema.ResourcePath(file)).Root!
            .Elements("data").ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");
        var keys = AgentAssessmentRunTools.DialogKeys.Concat(AssessmentRunCowork.DialogKeys).ToList();

        Assert.Equal(19, keys.Count); // M108 (T661): plus the evidence deletion's line and two boxes
        foreach (var key in keys)
            Assert.False(string.IsNullOrWhiteSpace(values.GetValueOrDefault(key)), $"{file} does not declare {key}");
        // The two viewer notices that take arguments keep their placeholders in every culture.
        Assert.Contains("{1}", values[AssessmentRunCowork.DraftNotSavedKey]);
        Assert.Contains("{0}", values[AssessmentRunCowork.AgentWritingKey]);
        // T568: the box states how many findings it is about.
        Assert.Contains("{0}", values[AgentAssessmentRunTools.AckSubmitFindingsKey]);
    }
}
