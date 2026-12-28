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
using Model.Exceptions;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M100 (T637–T639, S80): create_assessment (a name only, always approved as a new item) and delete_assessment and
/// delete_assessment_run on the deletion contract — what goes with each counted for the agent by id and listed for the
/// user with a box each, never refusing the deletion; a withheld run, filter root or answer withholding it; and everything
/// read again after the approval. Every refusal writes nothing.
/// </summary>
public partial class AgentEditToolTest
{
    private const string CreateAssessment = AgentAssessmentLifecycleTools.CreateToolName;
    private const string DeleteAssessment = AgentAssessmentLifecycleTools.DeleteToolName;
    private const string DeleteAssessmentRun = AgentAssessmentLifecycleTools.DeleteRunToolName;

    private static JsonObject AssessmentDeletionArguments(AgentEditFixtures f) => new()
    {
        ["assessment_id"] = 1, ["version"] = f.Structure.Version(1), ["expected_dependant_count"] = f.AssessmentDependantCount()
    };

    private static JsonObject RunDeletionArguments(AgentEditFixtures f) => new()
    {
        ["assessment_id"] = 1, ["run_id"] = 1, ["version"] = f.RunAnswersVersion(), ["expected_dependant_count"] = f.RunDependantCount()
    };

    // ---- create_assessment (T637) ---------------------------------------------------------------------------------------

    [Fact]
    public async Task TestCreateAssessmentAsksForTheNewAssessmentAndCreatesItByNameOnly()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(CreateAssessment, f.ArgumentsFor(CreateAssessment));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.True(prompt.NewItem);
        Assert.Equal("Supplier review - 2027", prompt.ItemLabel);
        Assert.Equal(new (string, string?, string?)[]
        {
            (AgentAssessmentLifecycleTools.NameField, null, "Supplier review - 2027"),
            (AgentAssessmentLifecycleTools.EntityField, null, "none, as the Assessments screen creates it"),
            (AgentAssessmentLifecycleTools.QuestionsField, null, "none yet: each question is added afterwards and approved on its own")
        }, prompt.Changes.Select(c => (c.Field, c.Before, c.After)));
        var sent = Assert.Single(f.Structure.SentAssessments);
        Assert.Equal(("Supplier review - 2027", (int?)null, 0), (sent.Name, sent.EntityId, sent.Id));
        Assert.Equal(new[] { "POST assessment Supplier review - 2027" }, f.Structure.Writes);
        Assert.Equal("created", (string?)answer.Data!["outcome"]);
        Assert.Equal(600, (int)answer.Data["item_id"]!);
        Assert.Equal(f.Structure.Version(600), (string?)answer.Data["version"]);
        Assert.DoesNotContain("Supplier review", answer.Body, StringComparison.Ordinal); // no value echoed
    }

    [Fact]
    public async Task TestCreateAssessmentAnswersAVisibleSameNameAsAlreadyExistingWithNoDialog()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(CreateAssessment, new JsonObject { ["name"] = "  PENTEST - external " });

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("already_exists", (string?)answer.Data!["outcome"]);
        Assert.Equal(1, (int)answer.Data["item_id"]!);
        Assert.Equal(f.Structure.Version(1), (string?)answer.Data["version"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestCreateAssessmentRefusesANameOnlyAWithheldAssessmentHasWithoutNamingIt()
    {
        var world = new ClassifiedWorld();
        var prompter = Approving();

        var answer = await world.Rig(prompter).CallAsync(CreateAssessment,
            new JsonObject { ["name"] = ClassifiedWorld.Marker.ToLowerInvariant() + " ASSESSMENT" });

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Contains("Another assessment already has this name.", (string?)answer.Structured["message"]);
        Assert.Null(answer.Structured["item_id"]);
        Assert.Empty(prompter.WritePrompts);
        world.AssertNothingWritten();
    }

    public static TheoryData<string> RefusedAssessmentNames() => new()
    {
        "", "   ", "Line one\nLine two", new string('a', AgentAssessmentStructureTools.AssessmentNameLength + 1)
    };

    [Theory]
    [MemberData(nameof(RefusedAssessmentNames))]
    public async Task TestCreateAssessmentRefusesAMissingMultiLineOrOverlongName(string name)
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(CreateAssessment, new JsonObject { ["name"] = name });

        Assert.Equal(AgentToolErrors.Invalid, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestCreateAssessmentRefusesWhenTheNameWasTakenWhileTheDialogWasOpen()
    {
        var f = new AgentEditFixtures();
        var prompter = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                f.Structure.Assessments[77] = new Assessment { Id = 77, Name = "supplier review - 2027" };
                return Task.FromResult(true);
            }
        };
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        var answer = await rig.CallAsync(CreateAssessment, f.ArgumentsFor(CreateAssessment));

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        Assert.Contains("already_exists", (string?)answer.Structured["message"]);
        Assert.Single(prompter.WritePrompts);
        Assert.Empty(f.Structure.Writes);
    }

    [Fact]
    public async Task TestCreateAssessmentThatLandsAndThenTimesOutIsReportedAsCreated()
    {
        var (rig, f, _) = Approved();
        f.Structure.FailAfter.Add("POST assessment Supplier review - 2027");

        var answer = await rig.CallAsync(CreateAssessment, f.ArgumentsFor(CreateAssessment));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("created", (string?)answer.Data!["outcome"]);
        Assert.Equal(600, (int)answer.Data["item_id"]!);
        Assert.Single(f.Structure.SentAssessments); // never sent again
    }

    [Fact]
    public async Task TestCreateAssessmentWithNoAnswerAndNothingListedIsUnconfirmedNotNothingWritten()
    {
        var (rig, f, _) = Approved();
        f.Assessments.CreateAssessmentAsync(Arg.Any<Assessment>())
            .Returns<Task<Assessment>>(_ => throw new TaskCanceledException("The request timed out."));

        var answer = await rig.CallAsync(CreateAssessment, f.ArgumentsFor(CreateAssessment));

        Assert.Equal(AgentAssessmentRunTools.WriteUnconfirmed, answer.Status);
        Assert.DoesNotContain("Nothing was written", (string?)answer.Structured["message"], StringComparison.Ordinal);
        await f.Assessments.Received(1).CreateAssessmentAsync(Arg.Any<Assessment>());
    }

    public static TheoryData<string, string> CreateAssessmentRefusals() => new()
    {
        { "500", AgentToolErrors.ServerError },
        { "403", AgentToolErrors.Refused },
        { "409", AgentToolErrors.RefusedByRule }
    };

    [Theory]
    [MemberData(nameof(CreateAssessmentRefusals))]
    public async Task TestCreateAssessmentTheServerRefusesIsReportedWithItsStatusAndSentOnce(string status, string expected)
    {
        var (rig, f, _) = Approved();
        Exception failure = status switch
        {
            "500" => AgentStructureFake.Failure("create"),
            "403" => new InvalidHttpRequestException("Error creating the assessment", "/Assessments", "POST")
                { StatusCode = HttpStatusCode.Forbidden },
            _ => new RuleBrokenException("refused", AssessmentStructureRules.ConflictRule)
        };
        f.Assessments.CreateAssessmentAsync(Arg.Any<Assessment>()).Returns<Task<Assessment>>(_ => throw failure);

        var answer = await rig.CallAsync(CreateAssessment, f.ArgumentsFor(CreateAssessment));

        Assert.Equal(expected, answer.Status);
        Assert.DoesNotContain("vault:v1", answer.Body, StringComparison.Ordinal); // the server's text never reaches the agent
        await f.Assessments.Received(1).CreateAssessmentAsync(Arg.Any<Assessment>());
    }

    [Fact]
    public async Task TestCreateAssessmentDeclinedCreatesNothing()
    {
        var f = new AgentEditFixtures();
        var prompter = Declining();

        var answer = await AgentReadRig.OverAllFixtures(edits: f, prompter: prompter)
            .CallAsync(CreateAssessment, f.ArgumentsFor(CreateAssessment));

        Assert.True(answer.IsError, answer.Body);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestCreateAssessmentTheServerFilesUnderAWithheldEntityReturnsNoIdOrVersion()
    {
        // A user with a single entity claim gets every new assessment filed there (Track 2): here the clinic application.
        var world = new ClassifiedWorld();
        world.Structure.CreatedAssessmentEntity = 20;
        var rig = world.Rig(Approving());

        var answer = await rig.CallAsync(CreateAssessment, world.EditArguments(CreateAssessment, excluded: false));

        Assert.False(answer.IsError, answer.Body); // it exists: never "nothing was written"
        Assert.Equal(McpDispatcher.CreatedWithheld, answer.Status);
        Assert.Null(answer.Structured["item_id"]);
        Assert.Null(answer.Structured["version"]);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        Assert.Single(world.Structure.SentAssessments);
    }

    // ---- delete_assessment (T638) ---------------------------------------------------------------------------------------

    [Fact]
    public async Task TestDeleteAssessmentListsWhatGoesWithItAsksTheBoxesAndDeletesThroughTheScreensCall()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(DeleteAssessment, AssessmentDeletionArguments(f));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            (AgentAssessmentLifecycleTools.NameField, "Pentest - external", null),
            (AgentAssessmentLifecycleTools.QuestionsDeletedField, "4", "0"),
            (AgentAssessmentLifecycleTools.OptionsDeletedField, "2", "0"),
            (AgentAssessmentLifecycleTools.RunsDeletedField, "1", "0"),
            (AgentAssessmentLifecycleTools.AnswersDeletedField, "2", "0"),
            (AgentAssessmentLifecycleTools.EvidenceDeletedField, "1", "0"),
            (AgentAssessmentLifecycleTools.AnswerRiskLinksField, "1", "0")
        }, prompt.Changes.Select(c => (c.Field, c.Before, c.After)));
        Assert.Equal(new[]
        {
            AgentAssessmentLifecycleTools.AckDeletePermanentKey, AgentAssessmentLifecycleTools.AckDeleteQuestionsKey,
            AgentAssessmentLifecycleTools.AckDeleteRunsKey
        }, prompt.Acknowledgements);
        Assert.Equal(AgentAssessmentLifecycleTools.DeleteSideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal(new AgentItemRef(AgentItemKinds.Assessment, 1), prompt.Item);
        await f.Assessments.Received(1).DeleteAssessmentAsync(1);
        Assert.Equal(new[] { "DELETE assessment 1" }, f.Structure.Writes);
        Assert.False(f.Structure.Assessments.ContainsKey(1));
        Assert.Equal("deleted", (string?)answer.Data!["outcome"]);
        Assert.DoesNotContain("Pentest", answer.Body, StringComparison.Ordinal); // names to the user only
    }

    [Fact]
    public async Task TestDeleteAssessmentWithASubmittedRunAsksItsBoxAndAnEmptyOneOnlyThePermanenceBox()
    {
        var f = new AgentEditFixtures();
        f.Run.Status = (int)AssessmentStatus.Submitted;
        f.Structure.Assessments[2] = new Assessment { Id = 2, Name = "Blank questionnaire", Created = new DateTime(2026, 12, 1) };
        f.Assessments.GetAssessmentRuns(2).Returns(_ => new List<AssessmentRun>());
        var (rig, _, prompter) = Approved(f);

        var submitted = await rig.CallAsync(DeleteAssessment, AssessmentDeletionArguments(f));
        var empty = await rig.CallAsync(DeleteAssessment, new JsonObject
        {
            ["assessment_id"] = 2, ["version"] = f.Structure.Version(2), ["expected_dependant_count"] = 0
        });

        Assert.False(submitted.IsError, submitted.Body);
        Assert.False(empty.IsError, empty.Body);
        Assert.Equal(new[]
        {
            AgentAssessmentLifecycleTools.AckDeletePermanentKey, AgentAssessmentLifecycleTools.AckDeleteQuestionsKey,
            AgentAssessmentLifecycleTools.AckDeleteRunsKey, AgentAssessmentLifecycleTools.AckDeleteSubmittedRunsKey
        }, prompter.WritePrompts[0].Acknowledgements);
        Assert.Equal(new[] { AgentAssessmentLifecycleTools.AckDeletePermanentKey }, prompter.WritePrompts[1].Acknowledgements);
        Assert.Equal(new[] { "DELETE assessment 1", "DELETE assessment 2" }, f.Structure.Writes);
    }

    [Fact]
    public async Task TestDeleteAssessmentRefusesAStaleVersionAndAnyOtherOrMissingCount()
    {
        var (rig, f, prompter) = Approved();
        var arguments = AssessmentDeletionArguments(f);

        var other = await rig.CallAsync(DeleteAssessment, With(arguments, "expected_dependant_count", 6)); // the runs forgotten
        var missing = await rig.CallAsync(DeleteAssessment,
            new JsonObject { ["assessment_id"] = 1, ["version"] = f.Structure.Version(1) });
        f.Structure.Assessments[1].Name = "Renamed after the agent read it";
        var stale = await rig.CallAsync(DeleteAssessment, arguments);

        Assert.Equal(AgentToolErrors.Stale, other.Status);
        Assert.Equal(AgentToolErrors.Invalid, missing.Status);
        Assert.Equal(AgentToolErrors.Stale, stale.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("assessment")]
    [InlineData("question added")]
    [InlineData("run added")]
    [InlineData("run submitted")]
    [InlineData("answers")]
    [InlineData("evidence")]
    public async Task TestDeleteAssessmentRefusesWhenItOrWhatGoesWithItChangedWhileTheDialogWasOpen(string change)
    {
        var f = new AgentEditFixtures();
        var prompter = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                switch (change)
                {
                    case "assessment": f.Structure.Assessments[1].Name = "Renamed by someone else"; break;
                    case "question added":
                        f.Structure.Questions.Add(AgentStructureFake.Question(14, 1, 3, 0, "Who signed off?", AssessmentAnswerType.Text));
                        break;
                    case "run added": f.CreatedRuns.Add(new AssessmentRun { Id = 41, AssessmentId = 1, EntityId = 1 }); break;
                    // The same questions, options and runs; only the state of a run moved — the dependants compared whole.
                    case "run submitted": f.Run.Status = (int)AssessmentStatus.Submitted; break;
                    case "answers": f.Structure.QuestionUsage[12].Answers = 3; break;
                    case "evidence": f.Structure.QuestionUsage[12].EvidenceFiles = 2; break;
                }
                return Task.FromResult(true);
            }
        };
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        var answer = await rig.CallAsync(DeleteAssessment, AssessmentDeletionArguments(f));

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("declined")]
    [InlineData("runs")]
    [InlineData("usage")]
    [InlineData("questions")]
    public async Task TestDeleteAssessmentDeclinedOrUnreadableDeletesNothing(string what)
    {
        // "Could not tell" is never "none": a failed read fails the call before the user is asked.
        var f = new AgentEditFixtures();
        var prompter = what == "declined" ? Declining() : Approving();
        var arguments = AssessmentDeletionArguments(f);
        switch (what)
        {
            case "runs": f.Assessments.GetAssessmentRuns(1).Returns(_ => null!); break;
            case "usage":
                f.Assessments.GetStructureUsageAsync(1).Returns<Task<AssessmentStructureUsage>>(_ => throw AgentStructureFake.Failure("usage"));
                break;
            case "questions": f.Structure.QuestionsFailure = AgentStructureFake.Failure("questions"); break;
        }
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        var answer = await rig.CallAsync(DeleteAssessment, arguments);

        Assert.True(answer.IsError, answer.Body);
        Assert.Equal(what == "declined" ? 1 : 0, prompter.WritePrompts.Count);
        Assert.DoesNotContain("vault:v1", answer.Body, StringComparison.Ordinal);
        AssertNothingWritten(f);
    }

    public static TheoryData<string, string> AssessmentDeleteRefusals() => new()
    {
        { "403", AgentToolErrors.Refused },
        { "404", AgentToolErrors.NotFound },
        { "500", AgentToolErrors.ServerError }
    };

    [Theory]
    [MemberData(nameof(AssessmentDeleteRefusals))]
    public async Task TestDeleteAssessmentTheServerRefusesAfterTheApprovalIsReportedAndNothingIsDeleted(string status, string expected)
    {
        var (rig, f, prompter) = Approved();
        if (status == "500") f.Structure.FailBefore.Add("DELETE assessment 1");
        else
            f.Assessments.DeleteAssessmentAsync(Arg.Is(1)).Returns(_ => Task.FromException(status == "403"
                ? new InvalidHttpRequestException("Error deleting the assessment", "/Assessments/1", "DELETE")
                    { StatusCode = HttpStatusCode.Forbidden }
                : new DataNotFoundException("assessment_structure", "/Assessments/1")));

        var answer = await rig.CallAsync(DeleteAssessment, AssessmentDeletionArguments(f));

        Assert.Equal(expected, answer.Status);
        Assert.Single(prompter.WritePrompts);
        Assert.True(f.Structure.Assessments.ContainsKey(1));
        Assert.DoesNotContain("vault:v1", answer.Body, StringComparison.Ordinal);
        await f.Assessments.Received(1).DeleteAssessmentAsync(1); // sent once, never retried
    }

    [Fact]
    public async Task TestDeleteAssessmentWithAWithheldRunIsRefusedAsWithheld()
    {
        // T362: the portal review's run 2 assessed the withheld clinic application; it is never counted, named or deleted.
        var world = new ClassifiedWorld();
        var prompter = Approving();
        var questions = world.Structure.QuestionsOf(1).ToList();

        var answer = await world.Rig(prompter).CallAsync(DeleteAssessment, new JsonObject
        {
            ["assessment_id"] = 1, ["version"] = world.Structure.Version(1),
            ["expected_dependant_count"] = questions.Count + questions.Sum(q => q.AssessmentAnswers.Count) + 2
        });

        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        Assert.Empty(prompter.WritePrompts);
        world.AssertNothingWritten();
    }

    [Fact]
    public async Task TestDeleteAssessmentWithAQuestionFilteredUnderAWithheldEntityIsRefusedAsWithheld()
    {
        var world = new ClassifiedWorld();
        world.Runs.First(r => r.Id == 2).AssessmentId = 2; // only the filter root is withheld
        world.Structure.QuestionOf(12).EntityFilterJson = "{\"rootEntityId\":20,\"types\":[\"applicationModule\"]}";
        var prompter = Approving();

        var answer = await world.Rig(prompter).CallAsync(DeleteAssessment, world.AssessmentDeletionArguments(excluded: false));

        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        Assert.Empty(prompter.WritePrompts);
        world.AssertNothingWritten();
    }

    [Fact]
    public async Task TestDeleteAssessmentNeedsTheAssessmentsClaimAndNotTheThirdLine()
    {
        foreach (var user in new[] { Lacking("assessments"), ThirdLineUser() })
        {
            var f = new AgentEditFixtures();
            var prompter = Approving();
            var rig = AgentReadRig.OverAllFixtures(user: user, edits: f, prompter: prompter);

            var answer = await rig.CallAsync(DeleteAssessment, AssessmentDeletionArguments(f));

            Assert.Equal("forbidden", answer.Status);
            Assert.DoesNotContain(DeleteAssessment, await rig.ListAsync());
            Assert.Empty(prompter.WritePrompts);
            AssertNothingWritten(f);
        }
    }

    [Fact]
    public async Task TestGetAssessmentStructureCountsWhatDeleteAssessmentDeletesOnlyForWhoMayDeleteAndTheCountIsTheOneItTakes()
    {
        var f = new AgentEditFixtures();
        f.Run.Status = (int)AssessmentStatus.Submitted;
        var arguments = new JsonObject { ["assessment_id"] = 1 };

        var read = await ReadsOver(f).CallAsync(AgentAssessmentStructureTools.ReadToolName, arguments.DeepClone().AsObject());
        var thirdLine = await ReadsOver(f, ThirdLineUser())
            .CallAsync(AgentAssessmentStructureTools.ReadToolName, arguments.DeepClone().AsObject());
        f.Assessments.GetAssessmentRuns(1).Returns(_ => null!);
        var failing = await ReadsOver(f).CallAsync(AgentAssessmentStructureTools.ReadToolName, arguments.DeepClone().AsObject());
        f.Assessments.GetAssessmentRuns(1).Returns(_ => new List<AssessmentRun> { f.Run }.Concat(f.CreatedRuns).ToList());

        Assert.False(read.IsError, read.Body);
        Assert.Equal(7, (int)read.Data!["total_dependants"]!);
        var dependants = read.Data!["dependants"]!;
        Assert.Equal(new[] { 10, 11, 12, 13 }, dependants["question_ids"]!.AsArray().Select(n => (int)n!));
        Assert.Equal(new[] { 1 }, dependants["run_ids"]!.AsArray().Select(n => (int)n!));
        Assert.Equal(new[] { 1 }, dependants["submitted_run_ids"]!.AsArray().Select(n => (int)n!));
        Assert.Equal((4, 2, 1, 2, 1, 1), ((int)dependants["questions"]!, (int)dependants["options"]!, (int)dependants["runs"]!,
            (int)dependants["answers"]!, (int)dependants["evidence_files"]!, (int)dependants["answer_risk_links"]!));
        foreach (var answer in new[] { thirdLine, failing })
        {
            Assert.False(answer.IsError, answer.Body); // the rest of the structure still reads
            Assert.Null(answer.Data!["total_dependants"]);
            Assert.Null(answer.Data!["dependants"]);
        }

        var (rig, _, prompter) = Approved(f);
        var deleted = await rig.CallAsync(DeleteAssessment, new JsonObject
        {
            ["assessment_id"] = 1, ["version"] = (string?)read.Data!["version"],
            ["expected_dependant_count"] = (int)read.Data!["total_dependants"]!
        });
        Assert.False(deleted.IsError, deleted.Body);
        Assert.Single(prompter.WritePrompts);
        Assert.Equal(new[] { "DELETE assessment 1" }, f.Structure.Writes);
    }

    // ---- delete_assessment_run (T639) ----------------------------------------------------------------------------------

    [Fact]
    public async Task TestDeleteAssessmentRunListsItsAnswersAndLinksAsksTheBoxesAndDeletesThroughItsAssessment()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(DeleteAssessmentRun, RunDeletionArguments(f));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            (AgentAssessmentLifecycleTools.RunField, "#1", null),
            (AgentAssessmentLifecycleTools.RunStatusField, "open", null),
            (AgentAssessmentLifecycleTools.RunTargetField, "entity #1", null),
            (AgentAssessmentLifecycleTools.RunAnswersDeletedField, "1", "0"),
            (AgentAssessmentLifecycleTools.RunEvidenceDeletedField, "0", "0"),
            (AgentAssessmentLifecycleTools.RunRiskLinksField, "2", "0")
        }, prompt.Changes.Select(c => (c.Field, c.Before, c.After)));
        Assert.Equal(new[] { AgentAssessmentLifecycleTools.AckRunPermanentKey, AgentAssessmentLifecycleTools.AckRunAnswersKey },
            prompt.Acknowledgements);
        Assert.Equal(AgentAssessmentLifecycleTools.RunSideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal(new AgentItemRef(AgentItemKinds.Assessment, 1), prompt.Item); // shown as its assessment's
        Assert.Equal("Pentest - external — run #1", prompt.ItemLabel);
        await f.Assessments.Received(1).DeleteRunAsync(1, 1);
        Assert.Equal(new[] { (1, 1) }, f.DeletedRuns);
        // T658: the answer and the audit name the run that went, not only the assessment it was shown under.
        Assert.Equal(("assessment", 1), ((string?)answer.Data!["item_type"], (int)answer.Data["item_id"]!));
        Assert.Equal(("assessment_run", 1), ((string?)answer.Data["child_type"], (int)answer.Data["child_id"]!));
        Assert.Contains("assessment 1 assessment_run 1",
            Assert.Single(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolDeleted).Detail, StringComparison.Ordinal);
        Assert.Equal("deleted", (string?)answer.Data!["outcome"]);
        Assert.DoesNotContain("Pentest", answer.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestDeleteAssessmentRunOfASubmittedRunWithEvidenceAsksEveryBoxAndAnEmptyRunOnlyThePermanenceBox()
    {
        var f = new AgentEditFixtures();
        f.Run.Status = (int)AssessmentStatus.Submitted;
        f.Run.RunDate = new DateTime(2026, 11, 3);
        f.RunEvidence.Add(new AssessmentAnswerEvidence { QuestionId = 2, Name = "report.pdf", UniqueName = "ev-1", Size = 3 });
        var (rig, _, prompter) = Approved(f);

        var submitted = await rig.CallAsync(DeleteAssessmentRun, RunDeletionArguments(f));
        f.GoneRuns.Clear(); // the same run again, open and empty
        f.RunAnswers.Clear();
        f.RunEvidence.Clear();
        f.RiskLinks.Clear();
        f.Run.Status = (int)AssessmentStatus.Open;
        var empty = await rig.CallAsync(DeleteAssessmentRun, RunDeletionArguments(f));

        Assert.False(submitted.IsError, submitted.Body);
        Assert.False(empty.IsError, empty.Body);
        Assert.Equal(new[]
        {
            AgentAssessmentLifecycleTools.AckRunPermanentKey, AgentAssessmentLifecycleTools.AckRunAnswersKey,
            AgentAssessmentLifecycleTools.AckRunEvidenceKey, AgentAssessmentLifecycleTools.AckRunSubmittedKey
        }, prompter.WritePrompts[0].Acknowledgements);
        Assert.Contains((AgentAssessmentLifecycleTools.RunField, "#1 of 2026-11-03"),
            prompter.WritePrompts[0].Changes.Select(c => (c.Field, c.Before)));
        Assert.Equal(new[] { AgentAssessmentLifecycleTools.AckRunPermanentKey }, prompter.WritePrompts[1].Acknowledgements);
        Assert.Equal(new[] { (1, 1), (1, 1) }, f.DeletedRuns);
    }

    [Fact]
    public async Task TestDeleteAssessmentRunOfAnotherAssessmentOrOfNoneIsNotFoundAndNothingIsDeleted()
    {
        // DELETE …/runs/{runId} now answers 404 for a run of another assessment (M100); the tool finds it there, or not at all.
        var (rig, f, prompter) = Approved();
        f.Structure.Assessments[2] = new Assessment { Id = 2, Name = "Another questionnaire" };
        f.Assessments.GetAssessmentRuns(2).Returns(_ => new List<AssessmentRun>());

        var other = await rig.CallAsync(DeleteAssessmentRun, With(RunDeletionArguments(f), "assessment_id", 2));
        var none = await rig.CallAsync(DeleteAssessmentRun, With(RunDeletionArguments(f), "assessment_id", 3));

        Assert.Equal(AgentToolErrors.NotFound, other.Status);
        Assert.Equal(AgentToolErrors.NotFound, none.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestDeleteAssessmentRunRefusesAStaleVersionAndAnyOtherOrMissingCount()
    {
        var (rig, f, prompter) = Approved();
        var arguments = RunDeletionArguments(f);

        var other = await rig.CallAsync(DeleteAssessmentRun, With(arguments, "expected_dependant_count", 1)); // the answers alone
        var missing = await rig.CallAsync(DeleteAssessmentRun, new JsonObject
        {
            ["assessment_id"] = 1, ["run_id"] = 1, ["version"] = f.RunAnswersVersion()
        });
        f.Run.Status = (int)AssessmentStatus.Submitted; // in the answers version; the run's comments are not (S74 D7)
        var stale = await rig.CallAsync(DeleteAssessmentRun, arguments);

        Assert.Equal(AgentToolErrors.Stale, other.Status);
        Assert.Equal(AgentToolErrors.Invalid, missing.Status);
        Assert.Equal(AgentToolErrors.Stale, stale.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("run")]
    [InlineData("submitted")]
    [InlineData("answer added")]
    [InlineData("evidence added")]
    [InlineData("link added")]
    [InlineData("link swapped")]
    public async Task TestDeleteAssessmentRunRefusesWhenTheRunOrWhatGoesWithItChangedWhileTheDialogWasOpen(string change)
    {
        var f = new AgentEditFixtures();
        var prompter = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                switch (change)
                {
                    case "run": f.Run.Comments = "Changed by someone else"; break;
                    case "submitted": f.Run.Status = (int)AssessmentStatus.Submitted; break;
                    case "answer added": f.AnswerQuestionTwo(); break;
                    case "evidence added":
                        f.RunEvidence.Add(new AssessmentAnswerEvidence { QuestionId = 2, Name = "a.pdf", UniqueName = "ev-9", Size = 1 });
                        break;
                    case "link added": f.RiskLinks.Add((1, null, 3)); break;
                    // The same count and the same answers version, another risk: the dependants compared whole.
                    case "link swapped": f.RiskLinks[0] = (1, null, 3); break;
                }
                return Task.FromResult(true);
            }
        };
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        var answer = await rig.CallAsync(DeleteAssessmentRun, RunDeletionArguments(f));

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("declined")]
    [InlineData("evidence")]
    [InlineData("links")]
    [InlineData("answers")]
    public async Task TestDeleteAssessmentRunDeclinedOrUnreadableDeletesNothing(string what)
    {
        var f = new AgentEditFixtures();
        var prompter = what == "declined" ? Declining() : Approving();
        var arguments = RunDeletionArguments(f);
        switch (what)
        {
            case "evidence":
                f.Evidence.GetRunEvidenceAsync(1).Returns<Task<List<AssessmentAnswerEvidence>>>(_ =>
                    throw new RestComunicationException("Error listing the run evidence"));
                break;
            case "links": f.Assessments.GetRunRiskLinksAsync(1).Returns(Task.FromResult<AssessmentRunRiskLinks?>(null)); break;
            case "answers": f.Assessments.GetDraftAnswersAsync(1).Returns(Task.FromResult<List<AssessmentRunAnswer>?>(null)); break;
        }
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        var answer = await rig.CallAsync(DeleteAssessmentRun, arguments);

        Assert.True(answer.IsError, answer.Body);
        Assert.Equal(what == "declined" ? 1 : 0, prompter.WritePrompts.Count);
        AssertNothingWritten(f);
    }

    [Theory]
    [MemberData(nameof(AssessmentDeleteRefusals))]
    public async Task TestDeleteAssessmentRunTheServerRefusesAfterTheApprovalIsReportedAndNothingIsDeleted(string status, string expected)
    {
        var (rig, f, prompter) = Approved();
        f.RunDeleteFailure = status switch
        {
            "403" => new InvalidHttpRequestException("Error deleting the assessment run", "/Assessments/1/runs/1", "DELETE")
                { StatusCode = HttpStatusCode.Forbidden },
            "404" => new DataNotFoundException("assessment_run", "/Assessments/1/runs/1"),
            _ => new RestComunicationException("Error deleting the assessment run",
                new HttpRequestException("Internal Server Error", null, HttpStatusCode.InternalServerError))
        };

        var answer = await rig.CallAsync(DeleteAssessmentRun, RunDeletionArguments(f));

        Assert.Equal(expected, answer.Status);
        Assert.Single(prompter.WritePrompts);
        Assert.Empty(f.DeletedRuns);
        await f.Assessments.Received(1).DeleteRunAsync(1, 1); // sent once, never retried
    }

    [Fact]
    public async Task TestDeleteAssessmentRunWithAnAnswerNamingAWithheldEntityIsRefusedAsWithheld()
    {
        // T362: the portal run's entity answer names the clinic application: never counted nor named.
        var world = new ClassifiedWorld();
        world.DraftRows.Add(new AssessmentRunAnswer { Id = 31, AssessmentRunId = 1, AssessmentQuestionId = 13, EntityId = 20 });
        var run = world.Runs.First(r => r.Id == 1);
        var prompter = Approving();

        var answer = await world.Rig(prompter).CallAsync(DeleteAssessmentRun, new JsonObject
        {
            ["assessment_id"] = 1, ["run_id"] = 1,
            ["version"] = AgentVersions.AssessmentRunAnswers(run, world.DraftRows.ToList(), new List<AssessmentRunsAnswer>(),
                new Dictionary<int, int> { [1] = 1 }),
            ["expected_dependant_count"] = 2
        });

        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        Assert.Empty(prompter.WritePrompts);
        world.AssertNothingWritten();
    }

    [Fact]
    public async Task TestDeleteAssessmentRunNeedsTheAssessmentsClaimAndNotTheThirdLine()
    {
        foreach (var user in new[] { Lacking("assessments"), ThirdLineUser() })
        {
            var f = new AgentEditFixtures();
            var prompter = Approving();
            var rig = AgentReadRig.OverAllFixtures(user: user, edits: f, prompter: prompter);

            var answer = await rig.CallAsync(DeleteAssessmentRun, RunDeletionArguments(f));

            Assert.Equal("forbidden", answer.Status);
            Assert.DoesNotContain(DeleteAssessmentRun, await rig.ListAsync());
            Assert.Empty(prompter.WritePrompts);
            AssertNothingWritten(f);
        }
    }

    [Fact]
    public async Task TestGetAssessmentRunAnswersCountsWhatDeleteAssessmentRunRemovesOnlyForWhoMayDeleteAndTheCountIsTheOneItTakes()
    {
        var f = new AgentEditFixtures();
        var arguments = new JsonObject { ["assessment_id"] = 1, ["run_id"] = 1 };

        var read = await ReadsOver(f).CallAsync("get_assessment_run_answers", arguments.DeepClone().AsObject());
        var thirdLine = await ReadsOver(f, ThirdLineUser()).CallAsync("get_assessment_run_answers", arguments.DeepClone().AsObject());
        f.Assessments.GetRunRiskLinksAsync(1).Returns(Task.FromResult<AssessmentRunRiskLinks?>(null));
        var failing = await ReadsOver(f).CallAsync("get_assessment_run_answers", arguments.DeepClone().AsObject());
        f.Assessments.GetRunRiskLinksAsync(1).Returns(Task.FromResult<AssessmentRunRiskLinks?>(new AssessmentRunRiskLinks
        {
            RunId = 1,
            Run = new AssessmentRiskLinkList { Risks = [new AssessmentLinkedRisk { RiskId = 2 }] },
            Answers = [new AssessmentAnswerRiskLinks { AnswerId = AgentEditFixtures.LinkedAnswerId, Risks = [new AssessmentLinkedRisk { RiskId = 2 }] }]
        }));

        Assert.False(read.IsError, read.Body);
        Assert.Equal(3, (int)read.Data!["total_dependants"]!);
        var dependants = read.Data!["dependants"]!;
        Assert.Equal(new[] { 1 }, dependants["legacy_answer_ids"]!.AsArray().Select(n => (int)n!));
        Assert.Empty(dependants["answer_ids"]!.AsArray());
        Assert.Equal((0, 1, 0, 2, 0, false), ((int)dependants["answers"]!, (int)dependants["legacy_answers"]!,
            (int)dependants["evidence_files"]!, (int)dependants["risk_links"]!, (int)dependants["hidden_risk_links"]!,
            (bool)dependants["submitted"]!));
        foreach (var answer in new[] { thirdLine, failing })
        {
            Assert.False(answer.IsError, answer.Body); // the rest of the run still reads
            Assert.Null(answer.Data!["total_dependants"]);
            Assert.Null(answer.Data!["dependants"]);
        }

        var (rig, _, prompter) = Approved(f);
        var deleted = await rig.CallAsync(DeleteAssessmentRun, new JsonObject
        {
            ["assessment_id"] = 1, ["run_id"] = 1, ["version"] = (string?)read.Data!["version"],
            ["expected_dependant_count"] = (int)read.Data!["total_dependants"]!
        });
        Assert.False(deleted.IsError, deleted.Body);
        Assert.Single(prompter.WritePrompts);
        Assert.Equal(new[] { (1, 1) }, f.DeletedRuns);
    }

    // ---- shared -----------------------------------------------------------------------------------------------------------

    [Fact]
    public void TestTheAssessmentLifecycleToolsTakeExactlyTheirArgumentsAndMirrorTheirRoutes()
    {
        const string rule = "claim assessments and not the third line";
        var catalog = new AgentEditFixtures().Catalog();
        var expected = new (string Tool, string[] Arguments, bool Creates)[]
        {
            (CreateAssessment, new[] { "name" }, true),
            (DeleteAssessment, new[] { "assessment_id", "expected_dependant_count", "version" }, false),
            (DeleteAssessmentRun, new[] { "assessment_id", "expected_dependant_count", "run_id", "version" }, false)
        };

        foreach (var (name, arguments, creates) in expected)
        {
            var tool = Assert.IsAssignableFrom<IAgentEditTool>(catalog.Single(t => t.Name == name));
            var schema = tool.InputSchema();
            Assert.Equal(arguments, schema["properties"]!.AsObject().Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal));
            Assert.Equal(arguments, schema["required"]!.AsArray().Select(n => (string)n!).OrderBy(k => k, StringComparer.Ordinal));
            Assert.Equal(rule, tool.Permission.Description);
            Assert.Equal(rule, AgentToolInventory.Reviewed[name].Permission);
            Assert.True(tool.AlwaysConfirms && AgentToolInventory.Reviewed[name].AlwaysConfirms, name);
            Assert.Equal(creates, tool.CreatesItems);
        }
    }

    [Theory]
    [InlineData(CreateAssessment)]
    [InlineData(DeleteAssessment)]
    [InlineData(DeleteAssessmentRun)]
    public async Task TestAnAssessmentCreationOrDeletionRunsInsideTheAgentsHeaderScope(string tool)
    {
        // T358: every write carries the agent's id (X-NetRisk-Agent), so the server log attributes it.
        var (rig, f, _) = Approved();

        var answer = await rig.CallAsync(tool, f.ArgumentsFor(tool));

        Assert.False(answer.IsError, answer.Body);
        var write = Assert.Single(f.WriteScopes);
        Assert.Equal(rig.Agent.Id, write.Agent);
    }

    [Theory]
    [InlineData("Localization.resx")]
    [InlineData("Localization.en-US.resx")]
    [InlineData("Localization.pt-BR.resx")]
    public void TestEveryAssessmentDeletionDialogKeyResolvesIn(string file)
    {
        // A key that resolves nowhere renders as its own name: a box the user ticks without being told what it means.
        var values = System.Xml.Linq.XDocument.Load(GUIClient.Tests.Resources.EntityConfigurationSchema.ResourcePath(file)).Root!
            .Elements("data").ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");

        foreach (var key in AgentAssessmentLifecycleTools.DialogKeys)
            Assert.False(string.IsNullOrWhiteSpace(values.GetValueOrDefault(key)), $"{file} does not declare {key}");
    }
}
