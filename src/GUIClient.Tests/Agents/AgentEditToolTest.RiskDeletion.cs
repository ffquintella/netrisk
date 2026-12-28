using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using DAL.Enums;
using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using GUIClient.Agents.ReadTools;
using Model.Exceptions;
using Model.RiskFlags;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M97 (T627, T628, S80): delete_risk on the deletion contract — everything that goes counted for the agent by id and
/// listed for the user, the permanence, mitigation and approval-record boxes asked, Gate A refused as the server refuses
/// it, and everything read again after the approval — and cancel_mitigation_task, which marks a task Cancelled and never
/// deletes it. Every refusal writes nothing.
/// </summary>
public partial class AgentEditToolTest
{
    private const string DeleteRisk = AgentRiskDeletionTools.DeleteToolName;
    private const string CancelTask = AgentMitigationTaskTools.CancelToolName;

    /// <summary>
    /// Risk 2 with one of everything delete_risk counts: two reviews, its plan (21) and three tasks, an acceptance, a
    /// decision, a declared flag (6, not a Gate A condition), a technique link, finding 1 and entity 1.
    /// </summary>
    private static AgentEditFixtures LoadedRisk()
    {
        var f = new AgentEditFixtures();
        f.Reviews.AddRange(new[] { new MgmtReview { Id = 7, RiskId = 2 }, new MgmtReview { Id = 8, RiskId = 2 } });
        f.RiskAcceptances[2] = new List<RiskAcceptance> { new() { Id = 41, RiskId = 2, Name = "Accepted for Q1" } };
        f.RiskDecisions[2] = new List<RiskDecisionDto> { new() { Id = 51, RiskId = 2, Reason = "Treat it" } };
        f.FlagsState(2); // seeds the rows
        f.FlagRows[2].Single(r => r.Code == (RiskFlagCode)6).Declared = true;
        f.RiskTechniques[2] = new List<Model.ExploitationSignals.AttackTechniqueDto> { new() { Id = 9, TechniqueId = "T1566" } };
        f.LinkOpenRiskToTheFinding();
        f.RiskEntities[2] = 1;
        return f;
    }

    private static JsonObject DeleteArguments(AgentEditFixtures f, int riskId = 2)
    {
        var risk = new[] { f.Risk, f.OpenRisk, f.ClosedRisk }.Single(r => r.Id == riskId);
        return new JsonObject
        {
            ["risk_id"] = riskId, ["version"] = f.RiskVersion(risk), ["expected_dependant_count"] = f.DependantCount(riskId)
        };
    }

    // ---- delete_risk (T627) ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestDeleteRiskListsEverythingThatGoesAsksEveryBoxAndDeletesThroughTheAwaitedCall()
    {
        var f = LoadedRisk();
        var (rig, _, prompter) = Approved(f);

        var answer = await rig.CallAsync(DeleteRisk, DeleteArguments(f));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("subject", "Payroll fraud", null), ("status", "New", null),
            (AgentRiskDeletionTools.ReviewsField, "2", "0"), (AgentRiskDeletionTools.MitigationField, "1", "0"),
            (AgentRiskDeletionTools.MitigationTasksField, "3", "0"), (AgentRiskDeletionTools.AcceptancesField, "1", "0"),
            (AgentRiskDeletionTools.DecisionsField, "1", "0"), (AgentRiskDeletionTools.FlagsField, "1", "0"),
            (AgentRiskDeletionTools.TechniquesField, "1", "0"), (AgentRiskDeletionTools.FindingsField, "1", "0"),
            (AgentRiskDeletionTools.EntitiesField, "1", "0")
        }, prompt.Changes.Select(c => (c.Field, c.Before, c.After)));
        Assert.Equal(new[]
        {
            AgentRiskDeletionTools.AckPermanentKey, AgentRiskDeletionTools.AckMitigationKey,
            AgentRiskDeletionTools.AckApprovalRecordsKey
        }, prompt.Acknowledgements);
        Assert.Equal(AgentRiskDeletionTools.SideEffectsKey, prompt.SideEffectsKey);
        await f.Risks.Received(1).DeleteRiskAsync(2);
        f.Risks.DidNotReceive().DeleteRisk(Arg.Any<Risk>()); // never the retrying call that hides Gate A's refusal
        Assert.Equal(new[] { 2 }, f.DeletedRisks);
        Assert.Equal("deleted", (string?)answer.Data!["outcome"]);
        // Ids to the agent, names to the user only.
        foreach (var name in new[] { "Payroll fraud", "OpenSSL", "Enable MFA", "Accepted for Q1", "Treat it" })
            Assert.DoesNotContain(name, answer.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestDeleteRiskWithNoPlanNoReviewNoAcceptanceAndNoDecisionAsksOnlyThePermanenceBox()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(DeleteRisk, f.ArgumentsFor(DeleteRisk)); // risk 1: two techniques and its entity

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new[] { AgentRiskDeletionTools.AckPermanentKey }, prompt.Acknowledgements);
        // Every kind is listed, a zero included: the user sees what does not go as well as what does.
        Assert.Equal(AgentRiskDeletionTools.Fields, prompt.Changes.Skip(2).Select(c => c.Field));
        Assert.Equal(new[] { 1 }, f.DeletedRisks);
    }

    [Theory]
    [InlineData("plan")]
    [InlineData("task")]
    public async Task TestDeleteRiskAsksTheMitigationBoxForAPlanOrATaskAlone(string what)
    {
        // The user decided (S80 O1): a mitigation never refuses the deletion; it is named, counted and acknowledged.
        var (rig, f, prompter) = Approved();
        if (what == "plan") f.Mitigation = new Mitigation { Id = 11, RiskId = 1 };
        else f.RiskTasks[1] = new List<MitigationTask> { new() { Id = 35, MitigationId = 11, Title = "Orphan task" } };

        var answer = await rig.CallAsync(DeleteRisk, DeleteArguments(f, 1));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new[] { AgentRiskDeletionTools.AckPermanentKey, AgentRiskDeletionTools.AckMitigationKey },
            Assert.Single(prompter.WritePrompts).Acknowledgements);
    }

    [Theory]
    [InlineData("review")]
    [InlineData("acceptance")]
    [InlineData("decision")]
    public async Task TestDeleteRiskAsksTheApprovalRecordsBoxForAnyReviewAcceptanceOrDecision(string what)
    {
        // The user decided (S80 O1): approval records never refuse the deletion; the user acknowledges they go with it.
        var (rig, f, prompter) = Approved();
        switch (what)
        {
            case "review": f.Reviews.Add(new MgmtReview { Id = 7, RiskId = 1 }); break;
            case "acceptance": f.RiskAcceptances[1] = new List<RiskAcceptance> { new() { Id = 41, RiskId = 1, Name = "a" } }; break;
            case "decision": f.RiskDecisions[1] = new List<RiskDecisionDto> { new() { Id = 51, RiskId = 1 } }; break;
        }

        var answer = await rig.CallAsync(DeleteRisk, DeleteArguments(f, 1));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new[] { AgentRiskDeletionTools.AckPermanentKey, AgentRiskDeletionTools.AckApprovalRecordsKey },
            Assert.Single(prompter.WritePrompts).Acknowledgements);
    }

    [Fact]
    public async Task TestDeleteRiskRefusesARiskGateAHoldsOnBeforeTheUserIsAsked()
    {
        var (rig, f, prompter) = Approved();
        f.GateAHolds = true;

        var answer = await rig.CallAsync(DeleteRisk, f.ArgumentsFor(DeleteRisk));

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Contains("Gate A", (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestDeleteRiskRefusesAStaleVersion()
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(DeleteRisk);
        f.Risk.Notes = "Changed after the agent read it"; // the version the agent holds no longer matches

        var answer = await rig.CallAsync(DeleteRisk, arguments);

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestDeleteRiskRefusesADependantCountOtherThanTheOneItWasGivenOrNone()
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(DeleteRisk);

        var other = await rig.CallAsync(DeleteRisk, With(arguments, "expected_dependant_count", f.DependantCount(1) + 1));
        var missing = await rig.CallAsync(DeleteRisk, new JsonObject { ["risk_id"] = 1, ["version"] = f.RiskVersion(f.Risk) });

        Assert.Equal(AgentToolErrors.Stale, other.Status);
        Assert.Equal(AgentToolErrors.Invalid, missing.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("review")]
    [InlineData("review swapped")]
    [InlineData("plan")]
    [InlineData("task")]
    [InlineData("acceptance")]
    [InlineData("decision")]
    [InlineData("flag")]
    [InlineData("technique")]
    [InlineData("finding")]
    [InlineData("entity")]
    [InlineData("gate a")]
    [InlineData("risk")]
    public async Task TestDeleteRiskRefusesWhenTheRiskOrWhatGoesWithItChangedWhileTheDialogWasOpen(string change)
    {
        var f = LoadedRisk();
        var prompter = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                switch (change)
                {
                    case "review": f.Reviews.Add(new MgmtReview { Id = 9, RiskId = 2 }); break;
                    // The same count, another record: what is compared is the ids, not only how many.
                    case "review swapped": f.Reviews[0] = new MgmtReview { Id = 99, RiskId = 2 }; break;
                    case "plan": f.OpenRiskMitigation.Id = 22; break;
                    case "task": f.RiskTasks[2].RemoveAt(2); break;
                    case "acceptance": f.RiskAcceptances[2].Add(new RiskAcceptance { Id = 42, RiskId = 2, Name = "b" }); break;
                    case "decision": f.RiskDecisions[2].Clear(); break;
                    case "flag": f.FlagRows[2].Single(r => r.Code == (RiskFlagCode)6).Declared = false; break;
                    case "technique": f.RiskTechniques[2].Add(new Model.ExploitationSignals.AttackTechniqueDto { Id = 10 }); break;
                    case "finding": f.SecondFinding.Risks.Add(f.OpenRisk); break;
                    case "entity": f.RiskEntities.Remove(2); break;
                    case "gate a": f.GateAHolds = true; break;
                    case "risk": f.OpenRisk.Subject = "Payroll fraud, renamed"; break;
                }
                return Task.FromResult(true);
            }
        };
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        var answer = await rig.CallAsync(DeleteRisk, DeleteArguments(f));

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestDeleteRiskDeclinedDeletesNothing()
    {
        var f = LoadedRisk();
        var prompter = Declining();
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        var answer = await rig.CallAsync(DeleteRisk, DeleteArguments(f));

        Assert.True(answer.IsError);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("reviews")]
    [InlineData("plan")]
    [InlineData("tasks")]
    [InlineData("acceptances")]
    [InlineData("decisions")]
    [InlineData("findings")]
    public async Task TestDeleteRiskThatCannotReadWhatGoesWithItAsksNothingAndDeletesNothing(string read)
    {
        // "Could not tell" is never "none": a failed or empty answer fails the call before the user is asked.
        var (rig, f, prompter) = Approved();
        switch (read)
        {
            case "reviews": f.Risks.GetRiskMgmtReviews(1).Returns(_ => throw new RestComunicationException("Forbidden")); break;
            case "plan": f.MitigationReadFailure = new RestComunicationException("Server error"); break;
            case "tasks": f.Governance.GetTasksByRiskAsync(1).Returns(Task.FromResult<List<MitigationTask>>(null!)); break;
            case "acceptances": f.Governance.GetAcceptancesAsync(1).Returns(Task.FromResult<List<RiskAcceptance>>(null!)); break;
            case "decisions": f.RiskFlags.GetDecisionsAsync(1).Returns(Task.FromResult<List<RiskDecisionDto>>(null!)); break;
            case "findings": f.Risks.GetVulnerabilitiesAsync(1).Returns(Task.FromResult<List<Vulnerability>>(null!)); break;
        }

        var answer = await rig.CallAsync(DeleteRisk, f.ArgumentsFor(DeleteRisk));

        Assert.True(answer.IsError, answer.Body);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestDeleteRiskOfARiskThatNamesAPlanTheServerDoesNotFindCannotTell()
    {
        var (rig, f, prompter) = Approved();
        f.Risk.MitigationId = 11; // the strict read answers "none" (404) for risk 1

        var answer = await rig.CallAsync(DeleteRisk, With(f.ArgumentsFor(DeleteRisk), "version", f.RiskVersion(f.Risk)));

        Assert.Equal(AgentToolErrors.NoAnswer, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestDeleteRiskTheServerRefusesAfterTheApprovalIsReportedAndNothingIsDeleted()
    {
        // Gate A can come to hold between the last read and the DELETE: the server's 422 is the last word.
        var (rig, f, prompter) = Approved();
        f.RiskDeleteFailure = new RuleBrokenException("gate_a", "Gate A holds on this risk.");

        var answer = await rig.CallAsync(DeleteRisk, f.ArgumentsFor(DeleteRisk));

        Assert.True(answer.IsError, answer.Body);
        Assert.Single(prompter.WritePrompts);
        Assert.Empty(f.DeletedRisks);
    }

    [Fact]
    public async Task TestDeleteRiskNeedsTheDeletePermissionAndAReviewPermission()
    {
        // RequireDeleteRisk on DELETE /Risks/{id}, and RequireMgmtReviewAccess on the review read it never skips.
        var everything = AgentReadRig.AllCatalogKeys();
        var noDelete = AgentRig.DefaultUser(everything.Where(k => k != "delete_risk").ToArray());
        var noReview = AgentRig.DefaultUser(everything.Except(AgentReadToolCatalog.ReviewPermissions).ToArray());

        foreach (var user in new[] { noDelete, noReview })
        {
            var f = new AgentEditFixtures();
            var prompter = Approving();
            var rig = AgentReadRig.OverAllFixtures(user: user, edits: f, prompter: prompter);

            var answer = await rig.CallAsync(DeleteRisk, f.ArgumentsFor(DeleteRisk));

            Assert.Equal("forbidden", answer.Status);
            Assert.DoesNotContain(DeleteRisk, await rig.ListAsync());
            Assert.Empty(prompter.WritePrompts);
            AssertNothingWritten(f);
        }
    }

    [Fact]
    public async Task TestDeleteRiskWithAFindingTheUserMayNotSeeIsWithheldBeforeAnythingIsCountedOrAsked()
    {
        // T362: the withheld module finding (3) linked to the visible risk 1; refused as withheld, never as a wrong count.
        var world = new ClassifiedWorld();
        world.Findings.First(x => x.Id == 3).Risks.Add(world.Risks.First(r => r.Id == 1));
        var prompter = Approving();

        var answer = await world.Rig(prompter).CallAsync(DeleteRisk, world.EditArguments(DeleteRisk, excluded: false));

        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        Assert.Empty(prompter.WritePrompts);
        world.AssertNothingWritten();
    }

    // ---- get_risk counts what delete_risk deletes (T627) ----------------------------------------------------------------

    /// <summary>The read tools over the edit fixtures' services, the governance service included unless left out.</summary>
    private static AgentReadRig ReadsOver(AgentEditFixtures f, Model.Authentication.AuthenticatedUserInfo? user = null,
        bool governance = true)
    {
        var services = new AgentReadServices(f.Risks, f.Mitigations, f.Findings, f.Incidents, f.Plans, f.Assessments,
            f.Evidence, f.Entities, f.Hosts, f.Users, f.Signals, f.RiskFlags)
            { Governance = governance ? f.Governance : null, Documents = f.Documents };
        return AgentReadRig.OverTools(AgentReadToolCatalog.Create(services, Array.Empty<IAgentTool>()), user);
    }

    [Fact]
    public async Task TestGetRiskCountsWhatDeleteRiskDeletesByIdAndTheCountItAnswersIsTheOneDeleteRiskTakes()
    {
        var f = LoadedRisk();
        var read = await ReadsOver(f).CallAsync("get_risk", new JsonObject { ["risk_id"] = 2 });

        Assert.False(read.IsError, read.Body);
        var dependants = read.Data!["dependants"]!;
        Assert.Equal(f.DependantCount(2), (int)read.Data!["total_dependants"]!);
        Assert.Equal(12, f.DependantCount(2));
        Assert.Equal(new[] { 7, 8 }, dependants["review_ids"]!.AsArray().Select(n => (int)n!));
        Assert.Equal(21, (int)dependants["mitigation_id"]!);
        Assert.Equal(new[] { 31, 32, 33 }, dependants["mitigation_task_ids"]!.AsArray().Select(n => (int)n!));
        Assert.Equal(new[] { 41 }, dependants["acceptance_ids"]!.AsArray().Select(n => (int)n!));
        Assert.Equal(new[] { 51 }, dependants["decision_ids"]!.AsArray().Select(n => (int)n!));
        Assert.Equal((1, 1, 1, 1), ((int)dependants["declared_flags"]!, (int)dependants["technique_links"]!,
            (int)dependants["finding_links"]!, (int)dependants["entity_links"]!));
        foreach (var name in new[] { "Enable MFA", "Accepted for Q1", "Treat it", "OpenSSL" })
            Assert.DoesNotContain(name, read.Body, StringComparison.Ordinal);

        var (rig, _, prompter) = Approved(f);
        var arguments = new JsonObject
        {
            ["risk_id"] = 2, ["version"] = (string?)read.Data!["version"], ["expected_dependant_count"] = (int)read.Data!["total_dependants"]!
        };
        var deleted = await rig.CallAsync(DeleteRisk, arguments);

        Assert.False(deleted.IsError, deleted.Body);
        Assert.Single(prompter.WritePrompts);
    }

    [Fact]
    public async Task TestGetRiskLeavesTheDependantsOutForAUserWhoMayNotDeleteOrWhenTheyCannotBeRead()
    {
        var f = LoadedRisk();
        var noDelete = AgentRig.DefaultUser(AgentReadRig.AllCatalogKeys().Where(k => k != "delete_risk").ToArray());

        var lacking = await ReadsOver(f, noDelete).CallAsync("get_risk", new JsonObject { ["risk_id"] = 2 });
        await f.Governance.DidNotReceive().GetTasksByRiskAsync(Arg.Any<int>()); // nothing is read for who may not delete
        var absent = await ReadsOver(f, governance: false).CallAsync("get_risk", new JsonObject { ["risk_id"] = 2 });
        f.Governance.GetAcceptancesAsync(2).Returns(Task.FromResult<List<RiskAcceptance>>(null!));
        var failing = await ReadsOver(f).CallAsync("get_risk", new JsonObject { ["risk_id"] = 2 });

        foreach (var answer in new[] { lacking, absent, failing })
        {
            Assert.False(answer.IsError, answer.Body); // the rest of the risk still reads
            Assert.Null(answer.Data!["total_dependants"]);
            Assert.Null(answer.Data!["dependants"]);
        }
    }

    // ---- cancel_mitigation_task (T628) ----------------------------------------------------------------------------------

    [Fact]
    public async Task TestCancelMitigationTaskMarksTheTaskCancelledKeepsEverythingElseAndAnswersItsNewVersion()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(CancelTask, f.ArgumentsFor(CancelTask));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[] { (AgentMitigationTaskTools.StatusField, "Open", "Cancelled") },
            prompt.Changes.Select(c => (c.Field, c.Before, c.After)));
        Assert.Equal(AgentMitigationTaskTools.SideEffectsKey, prompt.SideEffectsKey);
        Assert.Contains("Enable MFA on the payroll portal", prompt.ItemLabel); // the user sees the task by name
        var sent = Assert.Single(f.TaskUpdates);
        Assert.Equal((31, 21, "Enable MFA on the payroll portal", "Phase 1", (int?)4, (DateTime?)new DateTime(2027, 1, 15),
                (MitigationTaskStatus?)MitigationTaskStatus.Cancelled),
            (sent.Id, sent.MitigationId, sent.Title, sent.Description, sent.OwnerId, sent.DueDate, sent.Status));
        Assert.Null(sent.AcceptanceCriterion); // null keeps the criterion and the evidence as they are
        Assert.Null(sent.CompletionEvidence);
        var task = f.RiskTaskOf(31);
        Assert.Equal((MitigationTaskStatus.Cancelled, "All admins enrolled"), (task.Status, task.AcceptanceCriterion));
        await f.Governance.DidNotReceive().DeleteTaskAsync(Arg.Any<int>()); // never deleted (S80 D8)
        Assert.Equal(AgentVersions.MitigationTask(task), (string?)answer.Data!["version"]);
        Assert.DoesNotContain("Enable MFA", answer.Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(32, AgentToolErrors.RefusedByRule, "completed")]  // its completion and evidence stand
    [InlineData(33, AgentToolErrors.Invalid, "already cancelled")] // named as such, not as an unknown status
    [InlineData(99, AgentToolErrors.NotFound, "")]                 // not a task of this risk's plan
    public async Task TestCancelMitigationTaskRefusesACompletedCancelledOrUnknownTask(int taskId, string status, string reason)
    {
        var (rig, f, prompter) = Approved();
        var version = AgentVersions.MitigationTask(f.RiskTasks[2].FirstOrDefault(t => t.Id == taskId) ?? f.RiskTaskOf(31));

        var answer = await rig.CallAsync(CancelTask, new JsonObject { ["risk_id"] = 2, ["task_id"] = taskId, ["version"] = version });

        Assert.Equal(status, answer.Status);
        Assert.Contains(reason, (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestCancelMitigationTaskRefusesAStaleVersionAndATaskOfAClosedRisk()
    {
        var (rig, f, prompter) = Approved();
        f.RiskTasks[3] = new List<MitigationTask> { new() { Id = 36, MitigationId = 30, Title = "Old task" } };

        var arguments = f.ArgumentsFor(CancelTask);
        f.RiskTaskOf(31).Title = "Enable MFA everywhere"; // the version the agent holds no longer matches
        var stale = await rig.CallAsync(CancelTask, arguments);
        var closed = await rig.CallAsync(CancelTask, new JsonObject
        {
            ["risk_id"] = 3, ["task_id"] = 36, ["version"] = AgentVersions.MitigationTask(f.RiskTaskOf(36))
        });

        Assert.Equal(AgentToolErrors.Stale, stale.Status);
        Assert.Equal(AgentToolErrors.Invalid, closed.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("task")]
    [InlineData("completed")]
    [InlineData("closed")]
    public async Task TestCancelMitigationTaskRefusesWhenTheTaskOrTheRiskChangedWhileTheDialogWasOpen(string change)
    {
        var f = new AgentEditFixtures();
        var prompter = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                var task = f.RiskTaskOf(31);
                switch (change)
                {
                    case "task": task.DueDate = new DateTime(2027, 2, 1); break;
                    case "completed": (task.Status, task.CompletionEvidence) = (MitigationTaskStatus.Completed, "Done"); break;
                    case "closed": f.OpenRisk.Status = "Closed"; break;
                }
                return Task.FromResult(true);
            }
        };
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        var answer = await rig.CallAsync(CancelTask, f.ArgumentsFor(CancelTask));

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestCancelMitigationTaskDeclinedOrUnreadableWritesNothing()
    {
        var f = new AgentEditFixtures();
        var prompter = Declining();
        var declined = await AgentReadRig.OverAllFixtures(edits: f, prompter: prompter).CallAsync(CancelTask, f.ArgumentsFor(CancelTask));
        f.Governance.GetTasksByRiskAsync(2).Returns(Task.FromResult<List<MitigationTask>>(null!));
        var unreadable = await AgentReadRig.OverAllFixtures(edits: f, prompter: Approving()).CallAsync(CancelTask, f.ArgumentsFor(CancelTask));

        Assert.True(declined.IsError);
        Assert.Single(prompter.WritePrompts);
        Assert.Equal(AgentToolErrors.NoAnswer, unreadable.Status);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestCancelMitigationTaskNeedsThePlanMitigationsPermission()
    {
        // PUT /MitigationTasks/{id}: RequirePlanMitigations (the Administrator role or plan_mitigations).
        var f = new AgentEditFixtures();
        var user = AgentRig.DefaultUser(AgentReadRig.AllCatalogKeys().Where(k => k != "plan_mitigations").ToArray());
        var rig = AgentReadRig.OverAllFixtures(user: user, edits: f, prompter: Approving());

        var answer = await rig.CallAsync(CancelTask, f.ArgumentsFor(CancelTask));

        Assert.Equal("forbidden", answer.Status);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestGetRiskMitigationListsTheTasksByIdWithTheVersionCancelMitigationTaskTakes()
    {
        var f = new AgentEditFixtures();

        var answer = await ReadsOver(f).CallAsync("get_risk_mitigation", new JsonObject { ["risk_id"] = 2 });
        var absent = await ReadsOver(f, governance: false).CallAsync("get_risk_mitigation", new JsonObject { ["risk_id"] = 2 });

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(3, (int)answer.Data!["total_tasks"]!);
        var first = answer.Data!["tasks"]![0]!;
        Assert.Equal((31, "Open", AgentVersions.MitigationTask(f.RiskTaskOf(31)), false),
            ((int)first["id"]!, (string?)first["status"], (string?)first["version"], (bool)first["has_completion_evidence"]!));
        Assert.True((bool)answer.Data!["tasks"]![1]!["has_completion_evidence"]!);
        // The evidence, criterion and description are never returned: only whether evidence exists.
        Assert.DoesNotContain("Runbook v1 approved", answer.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("All admins enrolled", answer.Body, StringComparison.Ordinal);
        Assert.False(absent.IsError, absent.Body);
        Assert.Null(absent.Data!["tasks"]);
        Assert.Null(absent.Data!["total_tasks"]);
    }

    // ---- shared -----------------------------------------------------------------------------------------------------------

    [Fact]
    public void TestTheRiskDeletionAndTaskCancellationToolsTakeExactlyTheirArgumentsAndMirrorTheirRoutes()
    {
        // Each schema pinned whole and required whole (nothing optional can be left out to mean "anything"), each rule
        // the AND of the routes the tool calls, every write always confirmed and outside the write budget.
        var catalog = new AgentEditFixtures().Catalog();
        const string riskRule = "role Administrator or permission riskmanagement";
        var expected = new (string Tool, string[] Arguments, string Rule)[]
        {
            (DeleteRisk, new[] { "expected_dependant_count", "risk_id", "version" },
                riskRule + " and permission delete_risk and any of review_insignificant, review_low, review_medium, " +
                "review_high, review_veryhigh and not the third line"),
            (CancelTask, new[] { "risk_id", "task_id", "version" },
                riskRule + " and role Administrator or permission plan_mitigations and not the third line")
        };

        foreach (var (name, arguments, rule) in expected)
        {
            var tool = Assert.IsAssignableFrom<IAgentEditTool>(catalog.Single(t => t.Name == name));
            var schema = tool.InputSchema();
            Assert.Equal(arguments, schema["properties"]!.AsObject().Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal));
            Assert.Equal(arguments, schema["required"]!.AsArray().Select(n => (string)n!).OrderBy(k => k, StringComparer.Ordinal));
            Assert.Equal(rule, tool.Permission.Description);
            Assert.Equal(rule, AgentToolInventory.Reviewed[name].Permission);
            Assert.True(tool.AlwaysConfirms && AgentToolInventory.Reviewed[name].AlwaysConfirms, name);
            Assert.False(tool.CreatesItems || tool.CountsTowardsWriteBudget, name);
            Assert.Equal(typeof(AgentEditResult), tool.ResultType);
        }
    }

    [Theory]
    [InlineData(DeleteRisk)]
    [InlineData(CancelTask)]
    public async Task TestARiskDeletionOrTaskCancellationRunsInsideTheAgentsHeaderScope(string tool)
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
    public void TestEveryRiskDeletionAndTaskCancellationDialogKeyResolvesIn(string file)
    {
        // A key that resolves nowhere renders as its own name: a box the user ticks without being told what it means.
        var values = System.Xml.Linq.XDocument.Load(GUIClient.Tests.Resources.EntityConfigurationSchema.ResourcePath(file)).Root!
            .Elements("data").ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");

        foreach (var key in AgentRiskDeletionTools.DialogKeys.Append(AgentMitigationTaskTools.SideEffectsKey))
            Assert.False(string.IsNullOrWhiteSpace(values.GetValueOrDefault(key)), $"{file} does not declare {key}");
    }
}
