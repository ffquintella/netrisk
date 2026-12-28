using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using Model.Assessments;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M88 (T565, S74 D9): <c>attach_assessment_evidence</c> — one local PDF of up to 20 MiB through the T522 reader unchanged,
/// everything about the run checked before the disk is touched, the bytes shown being the bytes sent.
/// </summary>
public partial class AgentEditToolTest
{
    private static (AgentReadRig Rig, AgentEditFixtures F, ScriptedPrompter Prompter) EvidenceRig(
        Func<WritePrompt, bool>? answer = null, AgentIntakeFolder? intake = null)
    {
        var f = new AgentEditFixtures();
        if (intake is not null) f.Intake = intake;
        var prompter = new ScriptedPrompter { OnWrite = (p, _) => Task.FromResult(answer?.Invoke(p) ?? true) };
        return (AgentReadRig.OverAllFixtures(edits: f, prompter: prompter), f, prompter);
    }

    private static JsonObject Evidence(string file, int questionId = 1) => new()
    {
        ["assessment_id"] = 1, ["run_id"] = 1, ["question_id"] = questionId, ["file"] = file
    };

    [Fact]
    public async Task TestAttachAssessmentEvidenceSendsExactlyTheBytesTheUserWasShown()
    {
        var (rig, f, prompter) = EvidenceRig();
        var pdf = AgentTestPdf.Simple();

        var answer = await rig.CallAsync("attach_assessment_evidence");

        Assert.False(answer.IsError, answer.Body);
        var upload = Assert.Single(f.EvidenceUploads);
        Assert.Equal((1, 1, AgentTestIntake.FileName), (upload.Run, upload.Question, upload.Name));
        Assert.Equal(pdf, upload.Content);
        // Through the narrow store's bytes upload: never the client's path upload, never a deletion.
        await f.Evidence.Received(1).UploadEvidenceAsync(1, 1, AgentTestIntake.FileName, Arg.Any<byte[]>());
        await f.Evidence.DidNotReceive().UploadEvidenceAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<Uri>());
        await f.Evidence.DidNotReceive().DeleteEvidenceAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string>());
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.True(prompt.NewItem);
        Assert.Equal(new AgentItemRef(AgentItemKinds.AssessmentRun, 1), prompt.Item);
        Assert.Equal(AgentAssessmentRunTools.EvidenceSideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal(new[]
        {
            AgentAssessmentRunTools.EvidenceFileField, AgentAssessmentRunTools.EvidencePathField, AgentAssessmentRunTools.EvidenceSizeField,
            AgentAssessmentRunTools.EvidenceHashField, AgentAssessmentRunTools.EvidencePagesField, AgentAssessmentRunTools.EvidenceRunField,
            AgentAssessmentRunTools.EvidenceQuestionField, AgentAssessmentRunTools.EvidenceCountField,
            AgentAssessmentRunTools.DownloadImpactField, AgentAssessmentRunTools.AfterSubmitImpactField
        }, prompt.Changes.Select(c => c.Field));
        Assert.StartsWith(Hash(pdf)[..AgentEntityDocumentTools.ShownHashLength],
            prompt.Changes.Single(c => c.Field == AgentAssessmentRunTools.EvidenceHashField).After);
        Assert.Equal("1 of 10 files on this answer", prompt.Changes.Single(c => c.Field == AgentAssessmentRunTools.EvidenceCountField).After);
        // The answer: names, size and hash of what was sent, and the new answers version — never the content or a path.
        Assert.Equal(AgentAssessmentRunTools.Created, (string?)answer.Data!["outcome"]);
        Assert.Equal(("ev-1", AgentTestIntake.FileName, (long)pdf.Length, Hash(pdf), 1),
            ((string?)answer.Data["unique_name"], (string?)answer.Data["file_name"], (long)answer.Data["size"]!,
                (string?)answer.Data["sha256"], (int)answer.Data["question_id"]!));
        Assert.Equal(f.RunAnswersVersion(), (string?)answer.Data["answers_version"]);
        Assert.DoesNotContain(AgentTestIntake.Shared.FolderPath!, answer.Body);
        Assert.DoesNotContain("%PDF", answer.Body);
    }

    [Fact]
    public async Task TestEveryEvidenceRefusalBeforeTheDialogIsTheSameAnswer()
    {
        using var temp = AgentTestIntake.Fresh(("notes.pdf", "PK\u0003\u0004 a zip named .pdf"u8.ToArray()),
            ("scripted.pdf", AgentTestPdf.Simple("/OpenAction << /S /JavaScript /JS (app.alert(1)) >>")),
            ("report.txt", AgentTestPdf.Simple()), ("taken.pdf", AgentTestPdf.Simple()));
        var (rig, f, prompter) = EvidenceRig(intake: temp.Folder);
        // A file named taken.pdf with other bytes is already evidence of this answer: never replaced.
        f.RunEvidence.Add(new AssessmentAnswerEvidence { QuestionId = 1, Name = "taken.pdf", UniqueName = "ev-7", Size = 3 });

        var answers = new List<ToolAnswer>();
        foreach (var file in new[]
                 {
                     Path.Combine(temp.Path, "absent.pdf"), Path.Combine(temp.Path, "notes.pdf"),
                     Path.Combine(temp.Path, "scripted.pdf"), Path.Combine(temp.Path, "report.txt"), "relative/notes.pdf",
                     "taken.pdf", "absent.pdf"
                 })
            answers.Add(await rig.CallAsync("attach_assessment_evidence", Evidence(file)));

        Assert.All(answers, a => Assert.Equal(AgentIntakeFolder.CannotAttachStatus, a.Status));
        Assert.Single(answers.Select(a => (string?)a.Structured["message"]).Distinct());
        Assert.All(answers, a => Assert.DoesNotContain(temp.Path, a.Body));
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestAFileOverTwentyMiBOrNotAnAcceptablePdfOrAnEleventhFileIsRefusedBeforeTheDialog()
    {
        // 20 MiB is evidence's bound (10 MiB stays the process documents'): a file between the two is read and shown — the
        // structural check is replaced here, so only the size decides — and one byte over 20 MiB is refused.
        var big = new byte[(int)AgentIntakeFolder.MaxFileBytes + 1024];
        var tooBig = new byte[(int)AssessmentEvidencePolicy.MaxEvidenceBytes + 1];
        using var temp = AgentTestIntake.Fresh(("big.pdf", big), ("too-big.pdf", tooBig));
        var f = new AgentEditFixtures { Intake = temp.Folder, InspectPdf = (_, _) => new AgentPdfReport(1) };
        var prompter = new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(true) };
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        var over = await rig.CallAsync("attach_assessment_evidence", Evidence("too-big.pdf"));
        Assert.Equal(AgentIntakeFolder.CannotAttachStatus, over.Status);
        Assert.Empty(prompter.WritePrompts);
        var under = await rig.CallAsync("attach_assessment_evidence", Evidence("big.pdf"));
        Assert.False(under.IsError, under.Body);
        Assert.Equal(big.Length, Assert.Single(f.EvidenceUploads).Content.Length);
        var document = await rig.CallAsync("attach_entity_document", Attach(f, "big.pdf"));
        Assert.Equal(AgentIntakeFolder.CannotAttachStatus, document.Status); // the process documents keep 10 MiB

        // An eleventh file, and a server that lists no PDF type: refused by rule, before the disk is touched (the file named
        // does not exist, so a read would answer cannot_attach).
        var (rig2, f2, prompter2) = EvidenceRig();
        for (var i = 0; i < AssessmentEvidencePolicy.MaxEvidencePerAnswer; i++)
            f2.RunEvidence.Add(new AssessmentAnswerEvidence { QuestionId = 1, Name = $"e{i}.pdf", UniqueName = $"e{i}", Size = 1 });
        var eleventh = await rig2.CallAsync("attach_assessment_evidence", Evidence("absent.pdf"));
        var (rig3, f3, prompter3) = EvidenceRig();
        f3.FileTypes.Clear();
        var noPdfType = await rig3.CallAsync("attach_assessment_evidence", Evidence("absent.pdf"));

        Assert.Equal(AgentToolErrors.RefusedByRule, eleventh.Status);
        Assert.Equal(AgentToolErrors.RefusedByRule, noPdfType.Status);
        Assert.Empty(prompter2.WritePrompts);
        Assert.Empty(prompter3.WritePrompts);
        AssertNothingWritten(f2);
        AssertNothingWritten(f3);
    }

    [Fact]
    public async Task TestEvidenceIsCheckedAgainstTheRunBeforeTheDiskIsTouched()
    {
        // Every answer about the run comes before any look at the file: the intake's hooks see nothing.
        var looked = new List<string>();
        var intake = AgentTestIntake.Shared.WithHooks(duringStat: p => looked.Add(p), beforeOpen: p => looked.Add(p));

        var (submittedRig, submitted, _) = EvidenceRig(intake: intake);
        submitted.Run.Status = 1;
        var (rig, f, prompter) = EvidenceRig(intake: intake);

        Assert.Equal(AgentAssessmentRunTools.RunSubmitted, (await submittedRig.CallAsync("attach_assessment_evidence")).Status);
        Assert.Equal(AgentToolErrors.NotFound,
            (await rig.CallAsync("attach_assessment_evidence", Evidence(AgentTestIntake.FileName, questionId: 99))).Status);
        var world = new ClassifiedWorld();
        var withheld = await world.Rig(RunApproval()).CallAsync("attach_assessment_evidence",
            world.EditArguments("attach_assessment_evidence", excluded: true));
        Assert.Equal(AgentToolErrors.Withheld, withheld.Status);
        world.AssertNothingWritten();
        Assert.Empty(looked);
        Assert.Empty(prompter.WritePrompts);

        // With every rule met, the file is looked at (the hooks do see a read): before the dialog and again at the write.
        Assert.False((await rig.CallAsync("attach_assessment_evidence")).IsError);
        Assert.NotEmpty(looked);
        Assert.All(looked, p => Assert.EndsWith(AgentTestIntake.FileName, p));
    }

    [Fact]
    public async Task TestAnEvidenceFileChangedAfterApprovalIsNeverSent()
    {
        using var temp = AgentTestIntake.Fresh(("report.pdf", AgentTestPdf.Simple()));
        var path = temp.Path;
        var (rig, f, prompter) = EvidenceRig(_ =>
        {
            File.WriteAllBytes(Path.Combine(path, "report.pdf"), AgentTestPdf.Simple("/Lang (pt-BR)")); // swapped meanwhile
            return true;
        }, temp.Folder);

        var answer = await rig.CallAsync("attach_assessment_evidence", Evidence("report.pdf"));

        Assert.Single(prompter.WritePrompts);
        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestAnIdenticalEvidenceFileIsAnsweredAlreadyExistsOnlyAfterApproval()
    {
        var pdf = AgentTestPdf.Simple();
        var (rig, f, prompter) = EvidenceRig();
        f.RunEvidence.Add(new AssessmentAnswerEvidence { QuestionId = 1, Name = AgentTestIntake.FileName, UniqueName = "ev-9", Size = pdf.Length });
        f.EvidenceContents["ev-9"] = pdf;

        var answer = await rig.CallAsync("attach_assessment_evidence");

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(AgentAssessmentRunTools.AlreadyExists, (string?)answer.Data!["outcome"]);
        Assert.Equal("ev-9", (string?)answer.Data["unique_name"]);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(AgentAssessmentRunTools.EvidenceAlreadyAttachedKey, prompt.SideEffectsKey);
        Assert.Contains("approving sends nothing", prompt.Changes.Single(c => c.Field == AgentAssessmentRunTools.EvidenceAlreadyAttachedField).After);
        Assert.Empty(f.EvidenceUploads);

        // Declined, the agent learns nothing about it.
        var (declinedRig, declined, _) = EvidenceRig(_ => false);
        declined.RunEvidence.Add(new AssessmentAnswerEvidence { QuestionId = 1, Name = AgentTestIntake.FileName, UniqueName = "ev-9", Size = pdf.Length });
        declined.EvidenceContents["ev-9"] = pdf;
        var refused = await declinedRig.CallAsync("attach_assessment_evidence");
        Assert.True(refused.IsError);
        Assert.DoesNotContain("already", refused.Body);
        Assert.DoesNotContain("ev-9", refused.Body);
    }

    [Theory]
    [InlineData(true, "created")]
    [InlineData(false, "write_unconfirmed")]
    public async Task TestAnEvidenceTimeOutIsCreatedOrUnconfirmed(bool landed, string expected)
    {
        var (rig, f, _) = EvidenceRig();
        f.EvidenceUploadTimesOutAfterLanding = landed;

        var answer = await rig.CallAsync("attach_assessment_evidence");

        if (landed) Assert.Equal(expected, (string?)answer.Data!["outcome"]);
        else
        {
            Assert.Equal(expected, answer.Status);
            Assert.Contains("Do not assume nothing changed", (string?)answer.Structured["message"]);
        }
        Assert.Single(f.EvidenceUploads); // sent once, never retried by the tool
    }

    [Fact]
    public async Task TestTheEvidenceStoreUploadsBytesAndNeverAPathAndDeletesOneFileByItsIdAlone()
    {
        // The tools hold the narrow store, never the evidence client: no method takes a path, a blank comment (which would
        // clear one) is refused before the client is called, and the one delete (M108, T661) takes the ids the tool was given,
        // never the server's file name.
        var methods = typeof(IAgentAssessmentEvidenceStore).GetMethods();
        Assert.DoesNotContain(methods, m => m.GetParameters().Any(p => p.ParameterType == typeof(Uri) || p.ParameterType == typeof(FileInfo)
                                                                    || p.Name!.Contains("path", StringComparison.OrdinalIgnoreCase)));
        var delete = Assert.Single(methods, m => m.Name.Contains("Delete", StringComparison.Ordinal) || m.Name.Contains("Remove", StringComparison.Ordinal));
        Assert.All(delete.GetParameters(), p => Assert.Equal(typeof(int), p.ParameterType));
        Assert.DoesNotContain(typeof(AgentEditServices).GetProperties(), p => p.PropertyType == typeof(IAssessmentEvidenceService));

        var evidence = Substitute.For<IAssessmentEvidenceService>();
        var store = new AgentAssessmentEvidenceStore(evidence, Substitute.For<IFilesService>());
        var content = AgentTestPdf.Simple();
        await store.UploadAsync(1, 2, "report.pdf", content);
        await Assert.ThrowsAnyAsync<ArgumentException>(() => store.CommentAsync(1, 2, "  "));

        await evidence.Received(1).UploadEvidenceAsync(1, 2, "report.pdf", content);
        await evidence.DidNotReceive().UploadEvidenceAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<Uri>());
        await evidence.DidNotReceive().DeleteEvidenceAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string>());
        await evidence.DidNotReceive().SaveCommentAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string?>());
    }
}
