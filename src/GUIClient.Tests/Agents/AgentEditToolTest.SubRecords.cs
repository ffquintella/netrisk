using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Enums;
using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using GUIClient.Agents.ReadTools;
using Model.Assessments;
using Model.Entities;
using Model.Exceptions;
using Model.RiskFlags;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M108 (T660–T663, S80): the sub-records — a process's documents, an answer's evidence, an incident's timeline entries and a
/// risk's declared flags. Each deletion is reached through its parent, counted against the parent's list, confirmed every time
/// and read again after the approval; a record someone else made is refused before the user is asked; a flag a gate or the
/// classification rests on is never taken back; and no tool returns a file's content. What the deleters share — a lost answer,
/// a refusal by status — is in <c>AgentDeletionContractTest</c>; who may run them in <c>AgentToolsNeverEscalateTest</c>; the
/// data classes in <c>AgentDataClassExclusionTest</c>.
/// </summary>
public partial class AgentEditToolTest
{
    private const string ListDocuments = AgentEntityDocumentTools.ListToolName;
    private const string DeleteDocument = AgentEntityDocumentTools.DeleteToolName;
    private const string DeleteEvidenceFile = AgentAssessmentRunTools.DeleteEvidenceToolName;
    private const string UpdateEntry = AgentIncidentTimelineTools.UpdateToolName;
    private const string DeleteEntry = AgentIncidentTimelineTools.DeleteToolName;
    private const string RetractFlag = AgentRiskFlagTools.RetractToolName;

    /// <summary>The four sub-record tools that delete or rewrite, with the argument that counts, when there is one.</summary>
    public static TheoryData<string, string> SubRecordDeleters() => new()
    {
        { DeleteDocument, "expected_document_count" },
        { DeleteEvidenceFile, "expected_file_count" },
        { DeleteEntry, "expected_entry_count" }
    };

    /// <summary>The rig's user with every permission, and User.Admin when asked.</summary>
    private static Model.Authentication.AuthenticatedUserInfo SignedIn(bool admin)
    {
        var user = AgentReadRig.Everything();
        user.IsAdmin = admin;
        return user;
    }

    /// <summary>A rig whose user approves after <paramref name="meanwhile"/> happened with the dialog open.</summary>
    private static (AgentReadRig Rig, ScriptedPrompter Prompter) ApprovedAfter(AgentEditFixtures f, Action meanwhile)
    {
        var prompter = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                meanwhile();
                return Task.FromResult(true);
            }
        };
        return (AgentReadRig.OverAllFixtures(edits: f, prompter: prompter), prompter);
    }

    private static Exception AnsweredWith(HttpStatusCode status) =>
        new RestComunicationException("Server words", new HttpRequestException("Server words", null, status));

    // ---- what the three deletions share --------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(SubRecordDeleters))]
    public async Task TestASubRecordDeletionRefusesAStaleVersionAnyOtherCountAndAMissingOne(string tool, string count)
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(tool);

        var fewer = await rig.CallAsync(tool, With(arguments, count, (int)arguments[count]! - 1));
        var more = await rig.CallAsync(tool, With(arguments, count, (int)arguments[count]! + 1));
        var missing = await rig.CallAsync(tool, Changed((JsonObject)arguments.DeepClone(), count, "null"));
        var stale = await rig.CallAsync(tool, With(arguments, "version", AgentItemVersion.Prefix + new string('0', 16)));

        Assert.Equal(AgentToolErrors.Stale, fewer.Status);
        Assert.Equal(AgentToolErrors.Stale, more.Status);
        Assert.Equal(AgentToolErrors.Invalid, missing.Status);
        Assert.Equal(AgentToolErrors.Stale, stale.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [MemberData(nameof(SubRecordDeleters))]
    public async Task TestADeclinedSubRecordDeletionDeletesNothing(string tool, string count)
    {
        var f = new AgentEditFixtures();
        var prompter = Declining();
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        var answer = await rig.CallAsync(tool, f.ArgumentsFor(tool));

        Assert.Equal("write_denied", answer.Status);
        Assert.Contains(count, f.ArgumentsFor(tool).Select(a => a.Key));
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, AgentToolErrors.Refused)]
    [InlineData(HttpStatusCode.NotFound, AgentToolErrors.NotFound)]
    [InlineData(HttpStatusCode.UnprocessableEntity, AgentToolErrors.RefusedByRule)]
    public async Task TestASubRecordDeletionTheServerRefusesAfterTheApprovalIsReportedWithoutItsWords(HttpStatusCode status,
        string expected)
    {
        foreach (var tool in new[] { DeleteDocument, DeleteEvidenceFile, DeleteEntry })
        {
            var (rig, f, prompter) = Approved();
            var arguments = f.ArgumentsFor(tool);
            (f.DocumentDeleteFailure, f.EvidenceDeleteFailure, f.TimelineDeleteFailure) =
                (AnsweredWith(status), AnsweredWith(status), AnsweredWith(status));

            var answer = await rig.CallAsync(tool, arguments);

            Assert.Equal((tool, expected), (tool, answer.Status));
            Assert.DoesNotContain("Server words", answer.Body, StringComparison.Ordinal);
            Assert.Single(prompter.WritePrompts);
            Assert.DoesNotContain(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolDeleted);
            Assert.Empty(f.DeletedDocuments);
            Assert.Empty(f.DeletedEvidence);
            Assert.Empty(f.DeletedTimelineEntries);
        }
    }

    [Theory]
    [MemberData(nameof(SubRecordDeleters))]
    public async Task TestASubRecordAddedOrTakenAwayWhileTheDialogWasOpenIsStaleEvenWithTheSameCount(string tool, string count)
    {
        // The dialog said how many stay: another file or entry swapped in keeps the number and is not what the user approved.
        var f = new AgentEditFixtures();
        f.AddDocument(71);
        f.AddDocument(72, name: "Runbook.pdf");
        f.AddEvidence(81);
        f.AddEvidence(82, name: "scan.pdf");
        var arguments = f.ArgumentsFor(tool);
        Assert.Equal(2, (int)arguments[count]!);
        var (rig, prompter) = ApprovedAfter(f, () =>
        {
            f.AttachedDocuments.RemoveAll(d => d.Id == 72);
            f.AddDocument(73, name: "Other.pdf");
            f.RunEvidence.RemoveAll(e => e.Id == 82);
            f.AddEvidence(83, name: "other.pdf");
            f.TimelineEntryOf(62).Id = 63;
        });

        var answer = await rig.CallAsync(tool, arguments);

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestASubRecordOfAnotherParentIsNotFoundAndNeverSaysWhereItIs()
    {
        var f = new AgentEditFixtures();
        var document = f.AddDocument(71);
        f.AddDocument(74, entityId: 6, name: "Elsewhere.pdf");
        var evidence = f.AddEvidence(81);
        f.AddEvidence(84, questionId: 2, name: "elsewhere.pdf");
        f.Timelines[2] = new() { new() { Id = 64, IncidentId = 2, UserId = AgentRig.UserId, Text = "Elsewhere" } };
        var (rig, _, prompter) = Approved(f);

        var answers = new[]
        {
            await rig.CallAsync(DeleteDocument, With(f.DocumentDeletionArguments(), "document_id", 74)),
            await rig.CallAsync(DeleteDocument, With(f.DocumentDeletionArguments(), "document_id", 999)),
            await rig.CallAsync(DeleteEvidenceFile, With(f.EvidenceDeletionArguments(), "evidence_id", 84)),
            await rig.CallAsync(DeleteEvidenceFile, With(f.EvidenceDeletionArguments(), "question_id", 2)), // 81 is question 1's
            await rig.CallAsync(DeleteEntry, With(f.ArgumentsFor(DeleteEntry), "entry_id", 64)),
            await rig.CallAsync(UpdateEntry, With(f.ArgumentsFor(UpdateEntry), "entry_id", 64))
        };

        Assert.All(answers, a => Assert.Equal(AgentToolErrors.NotFound, a.Status));
        Assert.All(answers, a => Assert.DoesNotContain("lsewhere", a.Body, StringComparison.Ordinal));
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
        Assert.Contains(document, f.AttachedDocuments);
        Assert.Contains(evidence, f.RunEvidence);
    }

    [Theory]
    [InlineData("Localization.resx")]
    [InlineData("Localization.en-US.resx")]
    [InlineData("Localization.pt-BR.resx")]
    public void TestEverySubRecordDialogKeyResolvesIn(string file)
    {
        // A key that resolves nowhere renders as its own name: a box the user ticks without being told what it means. The
        // evidence keys are the run tools' own (AssessmentRunCoworkTest).
        var values = System.Xml.Linq.XDocument.Load(GUIClient.Tests.Resources.EntityConfigurationSchema.ResourcePath(file)).Root!
            .Elements("data").ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");
        var keys = AgentEntityDocumentTools.DeletionDialogKeys.Concat(AgentIncidentTimelineTools.DialogKeys)
            .Append(AgentRiskFlagTools.RetractSideEffectsKey).ToList();

        Assert.Equal(6, keys.Distinct().Count());
        foreach (var key in keys)
            Assert.False(string.IsNullOrWhiteSpace(values.GetValueOrDefault(key)), $"{file} does not declare {key}");
    }

    // ---- list_entity_documents, delete_entity_document (T660) -----------------------------------------------------------

    [Fact]
    public async Task TestListEntityDocumentsAnswersIdsAndFileNamesAndNothingElseOfAFile()
    {
        var f = new AgentEditFixtures();
        var second = f.AddDocument(72, name: "Runbook.pdf");
        var first = f.AddDocument(71);
        f.AddDocument(74, entityId: 6, name: "Elsewhere.pdf");

        var answer = await ReadsOver(f).CallAsync(ListDocuments, new JsonObject { ["entity_id"] = 5 });

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("untrusted", (string?)answer.Structured["data_trust"]);
        Assert.Equal((5, 2), ((int)answer.Data!["entity_id"]!, (int)answer.Data["total_documents"]!));
        var items = answer.Data["documents"]!["items"]!.AsArray();
        Assert.Equal(new[] { (71, "Close manual.pdf", AgentVersions.EntityDocument(first)), (72, "Runbook.pdf", AgentVersions.EntityDocument(second)) },
            items.Select(d => ((int)d!["document_id"]!, (string?)d["name"], (string?)d["version"])));
        Assert.All(items, d => Assert.Equal(new[] { "document_id", "name", "version" }, d!.AsObject().Select(p => p.Key)));
        Assert.DoesNotContain("doc-unique-", answer.Body, StringComparison.Ordinal); // the server's file name opens the file
    }

    [Fact]
    public async Task TestTheVersionAndTotalOfListEntityDocumentsAreWhatDeleteEntityDocumentTakes()
    {
        var f = new AgentEditFixtures();
        f.AddDocument(71);
        f.AddDocument(72, name: "Runbook.pdf");
        var listed = (await ReadsOver(f).CallAsync(ListDocuments, new JsonObject { ["entity_id"] = 5 })).Data!;
        var (rig, _, _) = Approved(f);

        var answer = await rig.CallAsync(DeleteDocument, new JsonObject
        {
            ["entity_id"] = 5, ["document_id"] = 72, ["version"] = (string?)listed["documents"]!["items"]![1]!["version"],
            ["expected_document_count"] = (int)listed["total_documents"]!
        });

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal((5, 72), Assert.Single(f.DeletedDocuments));
    }

    [Fact]
    public async Task TestNoToolThatListsOrDeletesAFileReadsOrReturnsItsContent()
    {
        // The list holds an interface with no way to a content; the deletions name the file and never open it.
        Assert.Equal(new[] { nameof(IAgentEntityDocumentList.ListAsync) }, typeof(IAgentEntityDocumentList).GetMethods().Select(m => m.Name));
        Assert.Equal(typeof(IAgentEntityDocumentList), typeof(AgentReadServices).GetProperty(nameof(AgentReadServices.Documents))!.PropertyType);

        var f = new AgentEditFixtures();
        f.AddDocument(71);
        f.EvidenceContents[f.AddEvidence(81).UniqueName] = "%PDF-secret-content"u8.ToArray();
        var reads = ReadsOver(f);
        var answers = new List<ToolAnswer>
        {
            await reads.CallAsync(ListDocuments, new JsonObject { ["entity_id"] = 5 }),
            await reads.CallAsync("list_assessment_evidence", new JsonObject { ["assessment_id"] = 1, ["run_id"] = 1 })
        };
        var (rig, _, prompter) = Approved(f);
        answers.Add(await rig.CallAsync(DeleteDocument, f.DocumentDeletionArguments()));
        answers.Add(await rig.CallAsync(DeleteEvidenceFile, f.EvidenceDeletionArguments()));

        Assert.All(answers, a => Assert.False(a.IsError, a.Body));
        foreach (var secret in new[] { "%PDF", "secret-content", Convert.ToBase64String("%PDF-secret-content"u8)[..12], "-unique-" })
            Assert.All(answers, a => Assert.DoesNotContain(secret, a.Body, StringComparison.Ordinal));
        Assert.All(prompter.WritePrompts.SelectMany(p => p.Changes),
            c => Assert.DoesNotContain("secret-content", c.Before + c.After, StringComparison.Ordinal));
        await f.Documents.DidNotReceive().ContentAsync(Arg.Any<int>(), Arg.Any<string>());
        await f.Evidence.DidNotReceive().GetEvidenceContentAsync(Arg.Any<int>(), Arg.Any<string>());
    }

    [Fact]
    public async Task TestDeleteEntityDocumentShowsTheFileAsksPermanenceAndDeletesItById()
    {
        var f = new AgentEditFixtures();
        f.AddDocument(71);
        f.AddDocument(72, name: "Runbook.pdf");
        var (rig, _, prompter) = Approved(f);

        var answer = await rig.CallAsync(DeleteDocument, f.DocumentDeletionArguments());

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            (AgentEntityDocumentTools.FileField, "Close manual.pdf", null), (AgentEntityDocumentTools.SizeField, "1,536 bytes", null),
            (AgentEntityDocumentTools.AttachedAtField, "2026-12-14 08:15:00 UTC", null),
            (AgentEntityDocumentTools.EntityField, "businessProcess “Month-end close” (#5)", null),
            (AgentEntityDocumentTools.DocumentsField, "2", "1")
        }, Rows(prompt));
        Assert.All(prompt.Changes, c => Assert.Contains(c.Field, AgentEntityDocumentTools.DeletionFields));
        Assert.Equal(new[] { AgentEntityDocumentTools.AckDeletePermanentKey }, prompt.Acknowledgements);
        Assert.Equal(AgentEntityDocumentTools.DeleteSideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal(new AgentItemRef(AgentItemKinds.Entity, 5), prompt.Item);
        Assert.Equal((5, 71), Assert.Single(f.DeletedDocuments));
        Assert.Equal(72, Assert.Single(f.AttachedDocuments).Id);
        Assert.Equal((AgentDeletionContract.Outcome, AgentItemKinds.EntityDocument, 71), ((string?)answer.Data!["outcome"],
            (string?)answer.Data["child_type"], (int)answer.Data["child_id"]!));
        Assert.DoesNotContain("Close manual", answer.Body, StringComparison.Ordinal); // names to the user only
        Assert.Contains(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolDeleted);
        Assert.Equal(new[] { (nameof(IAgentEntityDocumentStore.DeleteAsync), (string?)rig.Agent.Id) }, f.WriteScopes);
    }

    [Fact]
    public async Task TestDocumentsOfAnEntityThatIsNoProcessOrDoesNotExistAreRefused()
    {
        var f = new AgentEditFixtures();
        f.AddDocument(75, entityId: 4, name: "Stray.pdf"); // the Finance unit: only a business process carries documents
        var (rig, _, prompter) = Approved(f);

        var unit = await rig.CallAsync(DeleteDocument, With(With(f.DocumentDeletionArguments(), "entity_id", 4), "document_id", 75));
        var absent = await rig.CallAsync(DeleteDocument, With(f.DocumentDeletionArguments(), "entity_id", 999));

        Assert.Equal(AgentToolErrors.Invalid, unit.Status);
        Assert.Equal(AgentToolErrors.NotFound, absent.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestAClientWithoutTheDocumentsStoreSaysSoAndDeletesNothing()
    {
        var f = new AgentEditFixtures();
        var arguments = f.DocumentDeletionArguments();
        var prompter = Approving();
        var edits = AgentReadRig.OverTools(AgentEditToolCatalog.Create(f.Services() with { Documents = null, AssessmentEvidence = null }),
            AgentClassificationOptions.Off, AgentReadRig.Everything(), edits: f, prompter: prompter);
        var services = new AgentReadServices(f.Risks, f.Mitigations, f.Findings, f.Incidents, f.Plans, f.Assessments, f.Evidence,
            f.Entities, f.Hosts, f.Users, f.Signals, f.RiskFlags);
        var reads = AgentReadRig.OverTools(AgentReadToolCatalog.Create(services, Array.Empty<IAgentTool>()));

        Assert.Equal("unavailable", (await reads.CallAsync(ListDocuments, new JsonObject { ["entity_id"] = 5 })).Status);
        Assert.Equal("unavailable", (await edits.CallAsync(DeleteDocument, arguments)).Status);
        Assert.Equal("unavailable", (await edits.CallAsync(DeleteEvidenceFile, f.EvidenceDeletionArguments())).Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestTheDocumentStoreDeletesTheFileItsIdNamesOnThisProcessAndSendsNothingForAnyOther()
    {
        // No deletion takes the server's file name: the id is resolved in the process's own list.
        var delete = Assert.Single(typeof(IAgentEntityDocumentStore).GetMethods(), m => m.Name.Contains("Delete", StringComparison.Ordinal));
        Assert.All(delete.GetParameters(), p => Assert.Equal(typeof(int), p.ParameterType));

        var documents = Substitute.For<IEntityDocumentsService>();
        documents.GetDocumentsAsync(5).Returns(new List<EntityDocument>
            { new() { Id = 71, UniqueName = "doc-a", EntityId = 5 }, new() { Id = 0, UniqueName = "doc-no-id", EntityId = 5 } });
        documents.GetDocumentsAsync(6).Returns(new List<EntityDocument> { new() { Id = 74, UniqueName = "doc-b", EntityId = 6 } });
        var store = new AgentEntityDocumentStore(documents);

        await Assert.ThrowsAsync<DataNotFoundException>(() => store.DeleteAsync(5, 74)); // process 6's
        await Assert.ThrowsAsync<DataNotFoundException>(() => store.DeleteAsync(5, 0));  // a server that gives no id
        await documents.DidNotReceive().DeleteDocumentAsync(Arg.Any<int>(), Arg.Any<string>());
        await store.DeleteAsync(5, 71);

        await documents.Received(1).DeleteDocumentAsync(5, "doc-a");
        await documents.Received(1).DeleteDocumentAsync(Arg.Any<int>(), Arg.Any<string>());
    }

    // ---- delete_assessment_evidence (T661) ------------------------------------------------------------------------------

    [Fact]
    public async Task TestDeleteAssessmentEvidenceShowsTheFileItsRunAndQuestionAndDeletesOnlyIt()
    {
        var f = new AgentEditFixtures();
        f.AddEvidence(81);
        f.AddEvidence(82, name: "scan.pdf");
        f.AddEvidence(83, questionId: 2, name: "other-answer.pdf");
        var (rig, _, prompter) = Approved(f);

        var answer = await rig.CallAsync(DeleteEvidenceFile, f.EvidenceDeletionArguments());

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            (AgentAssessmentRunTools.EvidenceFileField, "report.pdf", null), (AgentAssessmentRunTools.EvidenceSizeField, "2,048 bytes", null),
            (AgentAssessmentRunTools.EvidenceAttachedAtField, "2026-12-16 09:30:00 UTC", null),
            (AgentAssessmentRunTools.EvidenceRunField, "#1, entity #1", null),
            (AgentAssessmentRunTools.EvidenceQuestionField, "Backups? (#1)", null), (AgentAssessmentRunTools.EvidenceFilesField, "2", "1")
        }, Rows(prompt));
        Assert.Equal(new[] { AgentAssessmentRunTools.AckDeleteEvidencePermanentKey }, prompt.Acknowledgements);
        Assert.Equal(AgentAssessmentRunTools.DeleteEvidenceSideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal(new AgentItemRef(AgentItemKinds.AssessmentRun, 1), prompt.Item);
        Assert.Equal((1, 1, "ev-unique-81"), Assert.Single(f.DeletedEvidence));
        Assert.Equal(new[] { 82, 83 }, f.RunEvidence.Select(e => e.Id));
        Assert.Equal((AgentDeletionContract.Outcome, AgentItemKinds.AssessmentEvidence, 81), ((string?)answer.Data!["outcome"],
            (string?)answer.Data["child_type"], (int)answer.Data["child_id"]!));
        Assert.DoesNotContain("report.pdf", answer.Body, StringComparison.Ordinal);
        Assert.Equal(new[] { (nameof(IAssessmentEvidenceService.DeleteEvidenceAsync), (string?)rig.Agent.Id) }, f.WriteScopes);
    }

    [Fact]
    public async Task TestTheLastEvidenceOfAnAnswerAsksASecondBox()
    {
        var f = new AgentEditFixtures();
        f.AddEvidence(81);
        f.AddEvidence(83, questionId: 2); // another answer's file does not count
        var (rig, _, prompter) = Approved(f);

        var answer = await rig.CallAsync(DeleteEvidenceFile, f.EvidenceDeletionArguments());

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new[] { AgentAssessmentRunTools.AckDeleteEvidencePermanentKey, AgentAssessmentRunTools.AckDeleteLastEvidenceKey },
            Assert.Single(prompter.WritePrompts).Acknowledgements);
    }

    [Theory]
    [InlineData((int)AssessmentStatus.Submitted, AgentAssessmentRunTools.RunSubmitted)]
    [InlineData((int)AssessmentStatus.Cancelled, AgentToolErrors.RefusedByRule)]
    public async Task TestEvidenceOfARunThatIsNotOpenIsRefusedBeforeTheDialogAndAgainAfterIt(int status, string expected)
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.EvidenceDeletionArguments();
        f.Run.Status = status;
        var before = await rig.CallAsync(DeleteEvidenceFile, arguments);
        Assert.Equal(expected, before.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);

        var g = new AgentEditFixtures();
        var (late, asked) = ApprovedAfter(g, () => g.Run.Status = status); // submitted while the user read the dialog
        var after = await late.CallAsync(DeleteEvidenceFile, g.EvidenceDeletionArguments());
        Assert.Equal(expected, after.Status);
        Assert.Single(asked.WritePrompts);
        AssertNothingWritten(g);
    }

    [Fact]
    public async Task TestEvidenceSomeoneElseAttachedIsDeletedOnlyByAnAdministrator()
    {
        foreach (var admin in new[] { false, true })
        {
            var f = new AgentEditFixtures();
            f.AddEvidence(81, owner: 4);
            var prompter = Approving();
            var rig = AgentReadRig.OverAllFixtures(user: SignedIn(admin), edits: f, prompter: prompter);

            var answer = await rig.CallAsync(DeleteEvidenceFile, f.EvidenceDeletionArguments());

            if (admin)
            {
                Assert.False(answer.IsError, answer.Body);
                Assert.Single(f.DeletedEvidence);
                continue;
            }
            Assert.Equal(AgentToolErrors.Refused, answer.Status);
            Assert.Empty(prompter.WritePrompts);
            AssertNothingWritten(f);
        }
    }

    [Fact]
    public async Task TestEvidenceOfAnAnswerNamingAnEntityTheUserMayNotSeeStays()
    {
        var (rig, f, prompter) = Approved();
        f.DraftAnswers.Add(new DAL.Entities.AssessmentRunAnswer
        {
            Id = 901, AssessmentRunId = 1, AssessmentQuestionId = 1, EntityRedacted = true,
            AnswerContentJson = AssessmentAnswerValue.Encode("")
        });

        var answer = await rig.CallAsync(DeleteEvidenceFile, f.EvidenceDeletionArguments());

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestListAssessmentEvidenceAnswersWhatDeleteAssessmentEvidenceTakes()
    {
        var f = new AgentEditFixtures();
        var file = f.AddEvidence(81);
        f.AddEvidence(82, name: "scan.pdf");
        f.AddEvidence(83, questionId: 2, name: "other-answer.pdf");

        var answer = await ReadsOver(f).CallAsync("list_assessment_evidence", new JsonObject { ["assessment_id"] = 1, ["run_id"] = 1 });

        Assert.False(answer.IsError, answer.Body);
        var items = answer.Data!["evidence"]!["items"]!.AsArray();
        Assert.Equal(new[] { (81, 2), (82, 2), (83, 1) }, items.Select(e => ((int)e!["evidence_id"]!, (int)e["answer_files"]!)));
        Assert.Equal(AgentVersions.AssessmentEvidence(1, file), (string?)items[0]!["version"]);
        Assert.DoesNotContain("ev-unique-", answer.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestTheEvidenceStoreDeletesTheFileItsIdNamesOnThisAnswerAndSendsNothingForAnyOther()
    {
        var evidence = Substitute.For<IAssessmentEvidenceService>();
        evidence.GetRunEvidenceAsync(1).Returns(new List<AssessmentAnswerEvidence>
        {
            new() { Id = 81, QuestionId = 1, UniqueName = "ev-a" }, new() { Id = 84, QuestionId = 2, UniqueName = "ev-b" },
            new() { Id = 0, QuestionId = 1, UniqueName = "ev-no-id" }
        });
        var store = new AgentAssessmentEvidenceStore(evidence, Substitute.For<IFilesService>());

        await Assert.ThrowsAsync<DataNotFoundException>(() => store.DeleteAsync(1, 1, 84)); // question 2's
        await Assert.ThrowsAsync<DataNotFoundException>(() => store.DeleteAsync(1, 1, 0));
        await evidence.DidNotReceive().DeleteEvidenceAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string>());
        await store.DeleteAsync(1, 1, 81);

        await evidence.Received(1).DeleteEvidenceAsync(1, 1, "ev-a");
        await evidence.Received(1).DeleteEvidenceAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string>());
    }

    // ---- update_incident_timeline_entry, delete_incident_timeline_entry (T662) -------------------------------------------

    [Fact]
    public async Task TestGetIncidentTellsEachEntrysIdVersionAndWhetherTheUserWroteItAndCountsWhatADeletionCounts()
    {
        var f = new AgentEditFixtures();

        var answer = await ReadsOver(f).CallAsync("get_incident", new JsonObject { ["incident_id"] = 1 });

        Assert.False(answer.IsError, answer.Body);
        var recorded = answer.Data!["timeline"]!["items"]!.AsArray().Where(e => (string?)e!["event"] == "action").ToList();
        Assert.Equal(new[]
        {
            (61, true, "Gateway rule added", AgentVersions.TimelineEntry(f.TimelineEntryOf(61))),
            (62, false, "Users warned", AgentVersions.TimelineEntry(f.TimelineEntryOf(62)))
        }, recorded.Select(e => ((int)e!["entry_id"]!, (bool)e["written_by_you"]!, (string?)e["text"], (string?)e["version"])));
        Assert.Equal(2, (int)answer.Data["total_timeline_entries"]!);
        Assert.Equal((int)f.ArgumentsFor(DeleteEntry)["expected_entry_count"]!, (int)answer.Data["total_timeline_entries"]!);
    }

    [Fact]
    public async Task TestUpdateIncidentTimelineEntryShowsBothTextsAndChangesOnlyTheText()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(UpdateEntry, f.ArgumentsFor(UpdateEntry));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
            { (AgentEditToolCatalog.TimelineEntryField, "Gateway rule added", "Gateway rule added and tested") }, Rows(prompt));
        Assert.Equal(AgentIncidentTimelineTools.UpdateSideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal(new AgentItemRef(AgentItemKinds.Incident, 1), prompt.Item);
        Assert.Equal((1, 61, "Gateway rule added and tested"), Assert.Single(f.TimelineUpdates));
        await f.Incidents.DidNotReceive().UpdateAsync(Arg.Any<DAL.Entities.Incident>());
        Assert.Equal(("updated", AgentItemKinds.IncidentTimelineEntry, 61, AgentVersions.TimelineEntry(f.TimelineEntryOf(61))),
            ((string?)answer.Data!["outcome"], (string?)answer.Data["child_type"], (int)answer.Data["child_id"]!,
                (string?)answer.Data["version"]));
        Assert.Equal(new[] { (nameof(IIncidentsService.UpdateTimelineEntryAsync), (string?)rig.Agent.Id) }, f.WriteScopes);
    }

    [Fact]
    public async Task TestUpdateIncidentTimelineEntryWithTheTextItHasWritesAndAsksNothing()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(UpdateEntry, With(f.ArgumentsFor(UpdateEntry), "text", "Gateway rule added"));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("unchanged", (string?)answer.Data!["outcome"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("stale", AgentToolErrors.Stale)]
    [InlineData("blank", AgentToolErrors.Invalid)]
    [InlineData("long", AgentToolErrors.Invalid)]
    [InlineData("declined", "write_denied")]
    public async Task TestUpdateIncidentTimelineEntryRefusesAStaleVersionABadTextAndADeclinedDialog(string what, string expected)
    {
        var f = new AgentEditFixtures();
        var prompter = what == "declined" ? Declining() : Approving();
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);
        var arguments = f.ArgumentsFor(UpdateEntry);
        if (what == "blank") arguments["text"] = "  ";
        if (what == "long") arguments["text"] = new string('x', AgentEditLimits.ActionNoteLength + 1);
        if (what == "stale") f.TimelineEntryOf(61).Text = "Corrected on the screen";

        var answer = await rig.CallAsync(UpdateEntry, arguments);

        Assert.Equal(expected, answer.Status);
        Assert.Equal(what == "declined" ? 1 : 0, prompter.WritePrompts.Count);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestAnotherPersonsTimelineEntryIsRefusedToEveryoneButItsAuthorAdministratorsIncluded()
    {
        foreach (var admin in new[] { false, true })
        foreach (var tool in new[] { UpdateEntry, DeleteEntry })
        {
            var f = new AgentEditFixtures();
            var prompter = Approving();
            var rig = AgentReadRig.OverAllFixtures(user: SignedIn(admin), edits: f, prompter: prompter);
            var arguments = With(f.ArgumentsFor(tool), "entry_id", 62); // user 4 wrote it
            arguments["version"] = AgentVersions.TimelineEntry(f.TimelineEntryOf(62));

            var answer = await rig.CallAsync(tool, arguments);

            Assert.Equal((tool, admin, AgentToolErrors.Refused), (tool, admin, answer.Status));
            Assert.Contains("only its author", (string?)answer.Structured["message"]);
            Assert.Empty(prompter.WritePrompts);
            AssertNothingWritten(f);
        }
    }

    [Theory]
    [InlineData(UpdateEntry)]
    [InlineData(DeleteEntry)]
    public async Task TestATimelineEntryWithNoAuthorBelongsToNobody(string tool)
    {
        var (rig, f, prompter) = Approved();
        f.TimelineEntryOf(61).UserId = null;

        var answer = await rig.CallAsync(tool, f.ArgumentsFor(tool));

        Assert.Equal(AgentToolErrors.Refused, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData(UpdateEntry)]
    [InlineData(DeleteEntry)]
    public async Task TestATimelineEntryChangedOrGoneWhileTheDialogWasOpenIsNotWritten(string tool)
    {
        var changed = new AgentEditFixtures();
        var (rig, asked) = ApprovedAfter(changed, () => changed.TimelineEntryOf(61).Text = "Corrected on the screen");
        var answer = await rig.CallAsync(tool, changed.ArgumentsFor(tool));
        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        Assert.Single(asked.WritePrompts);
        AssertNothingWritten(changed);

        var gone = new AgentEditFixtures();
        var (second, _) = ApprovedAfter(gone, () => gone.Timelines[1].RemoveAll(e => e.Id == 61));
        Assert.Equal(AgentToolErrors.NotFound, (await second.CallAsync(tool, gone.ArgumentsFor(tool))).Status);
        AssertNothingWritten(gone);
    }

    [Theory]
    [InlineData(true, null)]
    [InlineData(false, AgentAssessmentRunTools.WriteUnconfirmed)]
    public async Task TestATimelineUpdateThatLosesItsAnswerIsReportedOnlyWhenTheNewTextIsThere(bool lands, string? expected)
    {
        var (rig, f, _) = Approved();
        (f.TimelineUpdateFailure, f.TimelineUpdateLands) = (new TaskCanceledException("The request timed out."), lands);

        var answer = await rig.CallAsync(UpdateEntry, f.ArgumentsFor(UpdateEntry));

        Assert.Equal(expected, answer.IsError ? answer.Status : null);
        if (lands) Assert.Equal(AgentVersions.TimelineEntry(f.TimelineEntryOf(61)), (string?)answer.Data!["version"]);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, AgentToolErrors.Refused)]
    [InlineData(HttpStatusCode.UnprocessableEntity, AgentToolErrors.RefusedByRule)]
    public async Task TestATimelineUpdateTheServerRefusesIsReportedWithoutItsWords(HttpStatusCode status, string expected)
    {
        var (rig, f, _) = Approved();
        f.TimelineUpdateFailure = AnsweredWith(status);

        var answer = await rig.CallAsync(UpdateEntry, f.ArgumentsFor(UpdateEntry));

        Assert.Equal(expected, answer.Status);
        Assert.DoesNotContain("Server words", answer.Body, StringComparison.Ordinal);
        Assert.Empty(f.TimelineUpdates);
    }

    [Fact]
    public async Task TestDeleteIncidentTimelineEntryShowsTheTextAndTheCountAndDeletesOnlyIt()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(DeleteEntry, f.ArgumentsFor(DeleteEntry));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            (AgentEditToolCatalog.TimelineEntryField, "Gateway rule added", null),
            (AgentIncidentTimelineTools.RecordedAtField, "2026-12-14 10:05:00 UTC", null),
            (AgentIncidentTimelineTools.EntriesField, "2", "1")
        }, Rows(prompt));
        Assert.Equal(new[] { AgentIncidentTimelineTools.AckPermanentKey }, prompt.Acknowledgements);
        Assert.Equal(AgentIncidentTimelineTools.DeleteSideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal(new AgentItemRef(AgentItemKinds.Incident, 1), prompt.Item);
        Assert.Equal((1, 61), Assert.Single(f.DeletedTimelineEntries));
        Assert.Equal(62, Assert.Single(f.Timelines[1]).Id);
        Assert.Equal((AgentDeletionContract.Outcome, AgentItemKinds.IncidentTimelineEntry, 61), ((string?)answer.Data!["outcome"],
            (string?)answer.Data["child_type"], (int)answer.Data["child_id"]!));
        Assert.DoesNotContain("Gateway rule", answer.Body, StringComparison.Ordinal);
        Assert.Equal(new[] { (nameof(IIncidentsService.DeleteTimelineEntryAsync), (string?)rig.Agent.Id) }, f.WriteScopes);
    }

    // ---- retract_risk_flag (T663) ---------------------------------------------------------------------------------------

    public static TheoryData<RiskFlagCode> RetractableFlags() => new(AgentRiskFlagTools.RetractableFlags);

    [Theory]
    [MemberData(nameof(RetractableFlags))]
    public async Task TestRetractRiskFlagTakesBackEachRetractableDeclarationWithTheReason(RiskFlagCode code)
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(RetractFlag, f.RetractArguments(code));

        Assert.False(answer.IsError, answer.Body);
        var name = (int)code + " " + RiskFlagCatalogue.Find(code)!.Name;
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            (AgentRiskFlagTools.FlagArgument, name, name), ("declared", "yes", "no"), (AgentRiskFlagTools.IsSetField, "yes", "no"),
            ("reason", "Declared at the annual review", "A second site now takes over")
        }, Rows(prompt));
        Assert.Equal(AgentRiskFlagTools.RetractSideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal((1, code, "A second site now takes over"), Assert.Single(f.Withdrawals));
        Assert.Equal(("updated", f.FlagsVersion()), ((string?)answer.Data!["outcome"], (string?)answer.Data["version"]));
        Assert.Equal(new[] { (nameof(IRiskFlagsService.WithdrawAsync), (string?)rig.Agent.Id) }, f.WriteScopes);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(12)]
    public async Task TestRetractRiskFlagNeverTakesBackAGateConditionOrTheSensitiveDataFlag(int code)
    {
        // S67, S80 D5: an agent raises a gate and never lowers one; flag 5 decides what an agent may read (T362). Refused by
        // the flag alone, with nothing of the risk read, even for an administrator and on a flag that is declared.
        var f = new AgentEditFixtures();
        var arguments = f.RetractArguments((RiskFlagCode)code);
        var prompter = Approving();
        var rig = AgentReadRig.OverAllFixtures(user: SignedIn(admin: true), edits: f, prompter: prompter);
        f.RiskFlags.ClearReceivedCalls();

        var answer = await rig.CallAsync(RetractFlag, arguments);

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Contains("The user withdraws it", (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        Assert.Empty(f.RiskFlags.ReceivedCalls());
        AssertNothingWritten(f);
    }

    [Fact]
    public void TestEveryGateConditionOfTheCatalogueIsOutsideTheRetractableFlags()
    {
        // The whole catalogue, so a flag added to it is decided here before an agent may take it back.
        var all = RiskFlagCatalogue.Flags.Select(d => d.Code).Append(RiskFlagCode.NoLegitimateAcceptance).ToList();

        Assert.Equal(new[] { 1, 2, 3, 5, 12 }, all.Where(c => !AgentRiskFlagTools.RetractableFlags.Contains(c)).Select(c => (int)c).Order());
        Assert.All(AgentRiskFlagTools.RetractableFlags, c => Assert.False(RiskFlagCatalogue.Find(c)!.NonDiscretionary));
    }

    [Fact]
    public async Task TestRetractRiskFlagSaysTheFlagStaysSetWhenNetRiskStillDerivesIt()
    {
        var f = new AgentEditFixtures();
        f.Declare(RiskFlagCode.HighUncertainty, derived: true);
        var (rig, _, prompter) = Approved(f);

        var answer = await rig.CallAsync(RetractFlag, f.RetractArguments(RiskFlagCode.HighUncertainty));

        Assert.False(answer.IsError, answer.Body);
        Assert.Contains((AgentRiskFlagTools.IsSetField, "yes", "yes: NetRisk still derives it"), Rows(Assert.Single(prompter.WritePrompts)));
    }

    [Theory]
    [InlineData("not declared", AgentToolErrors.Invalid)]
    [InlineData("derived only", AgentToolErrors.Invalid)]
    [InlineData("short reason", AgentToolErrors.Invalid)]
    [InlineData("long reason", AgentToolErrors.Invalid)]
    [InlineData("no reason", AgentToolErrors.Invalid)]
    [InlineData("no such flag", AgentToolErrors.Invalid)]
    [InlineData("stale", AgentToolErrors.Stale)]
    public async Task TestRetractRiskFlagRefusesBeforeTheDialog(string what, string expected)
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.RetractArguments(RiskFlagCode.SystemicSinglePointOfFailure);
        var row = f.FlagRows[1].Single(r => r.Code == RiskFlagCode.SystemicSinglePointOfFailure);
        switch (what)
        {
            case "not declared":
            case "derived only":
                row.Declared = false;
                row.Derived = what == "derived only";
                arguments["flags_version"] = f.FlagsVersion();
                break;
            case "short reason": arguments["reason"] = "obsolete"; break;
            case "long reason": arguments["reason"] = new string('x', AgentRiskFlagTools.ReasonMaxLength + 1); break;
            case "no reason": arguments.Remove("reason"); break;
            case "no such flag": arguments["flag"] = 13; break;
            case "stale": f.Declare(RiskFlagCode.HighUncertainty); break;
        }

        var answer = await rig.CallAsync(RetractFlag, arguments);

        Assert.Equal(expected, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("declined", "write_denied")]
    [InlineData("changed", AgentToolErrors.Stale)]
    public async Task TestRetractRiskFlagDeclinedOrOvertakenWithTheDialogOpenWritesNothing(string what, string expected)
    {
        var f = new AgentEditFixtures();
        var prompter = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                if (what == "changed") f.Declare(RiskFlagCode.HighUncertainty);
                return Task.FromResult(what != "declined");
            }
        };
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        var answer = await rig.CallAsync(RetractFlag, f.RetractArguments(RiskFlagCode.SystemicSinglePointOfFailure));

        Assert.Equal(expected, answer.Status);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestRetractRiskFlagNeedsAReviewPermission()
    {
        // RiskFlagsController.Withdraw: RequireMgmtReviewAccess. Declaring needs less, so holding that alone is not enough.
        var user = Lacking(AgentReadToolCatalog.ReviewPermissions.ToArray());
        var f = new AgentEditFixtures();
        var prompter = Approving();
        var rig = AgentReadRig.OverAllFixtures(user: user, edits: f, prompter: prompter);

        var answer = await rig.CallAsync(RetractFlag, f.RetractArguments(RiskFlagCode.SystemicSinglePointOfFailure));

        Assert.True(answer.IsError, answer.Body);
        Assert.DoesNotContain(RetractFlag, await rig.ListAsync());
        Assert.Contains("declare_risk_flag", await rig.ListAsync());
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("lost", true, null)]
    [InlineData("lost", false, AgentAssessmentRunTools.WriteUnconfirmed)]
    [InlineData("rule", false, AgentToolErrors.RefusedByRule)]
    [InlineData("forbidden", false, AgentToolErrors.Refused)]
    public async Task TestARetractionTheServerDoesNotConfirmIsReportedAsWhatNetRiskHolds(string what, bool lands, string? expected)
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.RetractArguments(RiskFlagCode.SystemicSinglePointOfFailure);
        f.WithdrawalFailure = what switch
        {
            "rule" => AnsweredWith(HttpStatusCode.UnprocessableEntity),
            "forbidden" => AnsweredWith(HttpStatusCode.Forbidden),
            _ => new TaskCanceledException("The request timed out.")
        };
        f.WithdrawalLands = lands;

        var answer = await rig.CallAsync(RetractFlag, arguments);

        Assert.Equal(expected, answer.IsError ? answer.Status : null);
        Assert.Single(prompter.WritePrompts);
        Assert.DoesNotContain("Server words", answer.Body, StringComparison.Ordinal);
    }
}
