using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using DAL.Entities;
using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using GUIClient.Agents.ReadTools;
using Model.DecisionCycle;
using Model.Exceptions;
using Model.IncidentResponsePlan;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M98 (T629–T631, S80): delete_incident, delete_response_plan and delete_response_plan_task on the deletion contract —
/// what goes with each counted for the agent by id and listed for the user with a box each; a plan a risk points to or an
/// execution is running on refused naming ids only; an attachment NetRisk keeps refusing the deletion it would fail; and
/// everything read again after the approval. Every refusal writes nothing.
/// </summary>
public partial class AgentEditToolTest
{
    private const string DeleteIncident = AgentIncidentDeletionTools.DeleteToolName;
    private const string DeletePlan = AgentResponsePlanDeletionTools.DeletePlanToolName;
    private const string DeletePlanTask = AgentResponsePlanDeletionTools.DeleteTaskToolName;

    private static JsonObject IncidentArguments(AgentEditFixtures f) => new()
    {
        ["incident_id"] = 1, ["version"] = AgentVersions.Incident(f.Incident),
        ["expected_dependant_count"] = f.IncidentPlans.GetValueOrDefault(1)?.Count ?? 0
    };

    private static JsonObject PlanArguments(AgentEditFixtures f, int planId) => new()
    {
        ["plan_id"] = planId, ["version"] = AgentVersions.ResponsePlan(f.PlanOf(planId)),
        ["expected_dependant_count"] = f.PlanDependantCount(planId)
    };

    private static JsonObject PlanTaskArguments(AgentEditFixtures f, int planId, int taskId) => new()
    {
        ["plan_id"] = planId, ["task_id"] = taskId, ["version"] = f.TaskVersion(taskId),
        ["expected_dependant_count"] = f.TaskDependantCount(taskId)
    };

    /// <summary>Plan 2 — approved, with task 21 — executed once, to the end.</summary>
    private static AgentEditFixtures ExecutedPlan()
    {
        var f = new AgentEditFixtures();
        f.PlanExecutions[2] = new List<IncidentResponsePlanExecution> { new() { Id = 5, PlanId = 2, Status = 47 } };
        return f;
    }

    private static Model.Authentication.AuthenticatedUserInfo Lacking(params string[] keys) =>
        AgentRig.DefaultUser(AgentReadRig.AllCatalogKeys().Where(k => !keys.Contains(k)).ToArray());

    private static Model.Authentication.AuthenticatedUserInfo ThirdLineUser() =>
        AgentRig.DefaultUser(AgentReadRig.AllCatalogKeys().Append(ThirdLineAssurance.PermissionKey).ToArray());

    // ---- delete_incident (T629) -----------------------------------------------------------------------------------------

    [Fact]
    public async Task TestDeleteIncidentListsItsPlanLinksAsksBothBoxesAndDeletesThroughTheScreensCall()
    {
        var f = new AgentEditFixtures();
        f.IncidentPlans[1] = new List<int> { 2, 1 };
        var (rig, _, prompter) = Approved(f);

        var answer = await rig.CallAsync(DeleteIncident, IncidentArguments(f));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("name", "2026-7", null), (AgentIncidentDeletionTools.CodeField, AgentReadMap.IncidentCode(f.Incident), null),
            (AgentIncidentDeletionTools.PlanLinksField, "2", "0")
        }, prompt.Changes.Select(c => (c.Field, c.Before, c.After)));
        Assert.Equal(new[] { AgentIncidentDeletionTools.AckPermanentKey, AgentIncidentDeletionTools.AckPlanLinksKey },
            prompt.Acknowledgements);
        Assert.Equal(AgentIncidentDeletionTools.SideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal(new AgentItemRef(AgentItemKinds.Incident, 1), prompt.Item);
        await f.Incidents.Received(1).DeleteAsync(1);
        Assert.Equal(new[] { 1 }, f.DeletedIncidents);
        Assert.Equal("deleted", (string?)answer.Data!["outcome"]);
        Assert.DoesNotContain("Phishing wave", answer.Body, StringComparison.Ordinal); // names to the user only
    }

    [Fact]
    public async Task TestDeleteIncidentWithNoPlanLinkAsksOnlyThePermanenceBox()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(DeleteIncident, f.ArgumentsFor(DeleteIncident));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new[] { AgentIncidentDeletionTools.AckPermanentKey }, Assert.Single(prompter.WritePrompts).Acknowledgements);
        Assert.Equal(new[] { 1 }, f.DeletedIncidents);
    }

    [Fact]
    public async Task TestDeleteIncidentWithAttachmentsIsRefusedBeforeTheUserIsAsked()
    {
        // fk_inc_attachments restricts: the server would refuse; the user removes them on the Incidents screen first.
        var (rig, f, prompter) = Approved();
        f.IncidentAttachments[1] = 2;

        var answer = await rig.CallAsync(DeleteIncident, f.ArgumentsFor(DeleteIncident));

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Contains("2 attachment(s)", (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestDeleteIncidentRefusesAStaleVersionAndAnyOtherOrMissingCount()
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(DeleteIncident);

        var other = await rig.CallAsync(DeleteIncident, With(arguments, "expected_dependant_count", 1));
        var missing = await rig.CallAsync(DeleteIncident,
            new JsonObject { ["incident_id"] = 1, ["version"] = AgentVersions.Incident(f.Incident) });
        f.Incident.Notes = "Changed after the agent read it";
        var stale = await rig.CallAsync(DeleteIncident, arguments);

        Assert.Equal(AgentToolErrors.Stale, other.Status);
        Assert.Equal(AgentToolErrors.Invalid, missing.Status);
        Assert.Equal(AgentToolErrors.Stale, stale.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("incident")]
    [InlineData("link added")]
    [InlineData("link swapped")]
    [InlineData("attachment")]
    public async Task TestDeleteIncidentRefusesWhenTheIncidentOrWhatGoesWithItChangedWhileTheDialogWasOpen(string change)
    {
        var f = new AgentEditFixtures();
        f.IncidentPlans[1] = new List<int> { 2 };
        var prompter = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                switch (change)
                {
                    case "incident": f.Incident.Status = 3; break;
                    case "link added": f.IncidentPlans[1].Add(3); break;
                    case "link swapped": f.IncidentPlans[1][0] = 3; break; // the same count, another plan
                    case "attachment": f.IncidentAttachments[1] = 1; break;
                }
                return Task.FromResult(true);
            }
        };
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        var answer = await rig.CallAsync(DeleteIncident, IncidentArguments(f));

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("declined")]
    [InlineData("links")]
    [InlineData("attachments")]
    public async Task TestDeleteIncidentDeclinedOrUnreadableDeletesNothing(string what)
    {
        // "Could not tell" is never "none": a failed read fails the call before the user is asked.
        var f = new AgentEditFixtures();
        var prompter = what == "declined" ? Declining() : Approving();
        if (what == "links") f.Incidents.GetIncidentResponsPlanIdsByIdAsync(1).Returns(Task.FromResult<List<int>>(null!));
        if (what == "attachments")
            f.Incidents.GetAttachmentsAsync(1).Returns<Task<List<Model.DTO.FileListing>>>(_ =>
                throw new RestComunicationException("Error listing incidents attachments"));
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        var answer = await rig.CallAsync(DeleteIncident, f.ArgumentsFor(DeleteIncident));

        Assert.True(answer.IsError, answer.Body);
        Assert.Equal(what == "declined" ? 1 : 0, prompter.WritePrompts.Count);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestDeleteIncidentTheServerRefusesAfterTheApprovalIsReportedAsRefusedAndNothingIsDeleted()
    {
        var (rig, f, prompter) = Approved();
        f.IncidentDeleteFailure = new RestComunicationException("Error deleting incident",
            new HttpRequestException("Forbidden", null, HttpStatusCode.Forbidden));

        var answer = await rig.CallAsync(DeleteIncident, f.ArgumentsFor(DeleteIncident));

        Assert.Equal(AgentToolErrors.Refused, answer.Status);
        Assert.Single(prompter.WritePrompts);
        Assert.Empty(f.DeletedIncidents);
    }

    [Fact]
    public async Task TestDeleteIncidentGoneBeforeTheDeleteArrivesIsReportedAsNotFound()
    {
        // IncidentsRestService.DeleteAsync answers the server's bare 404 with the status kept (IncidentAndPlanDeleteRestServiceTest).
        var (rig, f, prompter) = Approved();
        f.IncidentDeleteFailure = new InvalidHttpRequestException("Error deleting incident", "/Incidents/1", "DELETE")
            { StatusCode = HttpStatusCode.NotFound };

        var answer = await rig.CallAsync(DeleteIncident, f.ArgumentsFor(DeleteIncident));

        Assert.Equal(AgentToolErrors.NotFound, answer.Status);
        Assert.Single(prompter.WritePrompts);
        Assert.Empty(f.DeletedIncidents);
    }

    [Fact]
    public async Task TestDeleteIncidentNeedsIncidentManagementAndNotTheThirdLine()
    {
        foreach (var user in new[] { Lacking("incident_management"), ThirdLineUser() })
        {
            var f = new AgentEditFixtures();
            var prompter = Approving();
            var rig = AgentReadRig.OverAllFixtures(user: user, edits: f, prompter: prompter);

            var answer = await rig.CallAsync(DeleteIncident, f.ArgumentsFor(DeleteIncident));

            Assert.Equal("forbidden", answer.Status);
            Assert.DoesNotContain(DeleteIncident, await rig.ListAsync());
            Assert.Empty(prompter.WritePrompts);
            AssertNothingWritten(f);
        }
    }

    [Fact]
    public async Task TestGetIncidentCountsWhatDeleteIncidentRemovesOnlyForWhoMayDeleteAndTheCountIsTheOneItTakes()
    {
        var f = new AgentEditFixtures();
        f.IncidentPlans[1] = new List<int> { 2, 1 };

        var read = await ReadsOver(f).CallAsync("get_incident", new JsonObject { ["incident_id"] = 1 });
        var thirdLine = await ReadsOver(f, ThirdLineUser()).CallAsync("get_incident", new JsonObject { ["incident_id"] = 1 });
        f.Incidents.GetAttachmentsAsync(1).Returns(Task.FromResult<List<Model.DTO.FileListing>>(null!));
        var failing = await ReadsOver(f).CallAsync("get_incident", new JsonObject { ["incident_id"] = 1 });
        f.Incidents.GetAttachmentsAsync(1).Returns(Task.FromResult(new List<Model.DTO.FileListing>()));

        Assert.False(read.IsError, read.Body);
        Assert.Equal(2, (int)read.Data!["total_dependants"]!);
        var dependants = read.Data!["dependants"]!;
        Assert.Equal(new[] { 1, 2 }, dependants["response_plan_ids"]!.AsArray().Select(n => (int)n!));
        Assert.Equal((2, 0), ((int)dependants["response_plan_links"]!, (int)dependants["attachments"]!));
        foreach (var answer in new[] { thirdLine, failing })
        {
            Assert.False(answer.IsError, answer.Body); // the rest of the incident still reads
            Assert.Null(answer.Data!["total_dependants"]);
            Assert.Null(answer.Data!["dependants"]);
        }

        var (rig, _, prompter) = Approved(f);
        var deleted = await rig.CallAsync(DeleteIncident, new JsonObject
        {
            ["incident_id"] = 1, ["version"] = (string?)read.Data!["version"], ["expected_dependant_count"] = (int)read.Data!["total_dependants"]!
        });
        Assert.False(deleted.IsError, deleted.Body);
        Assert.Single(prompter.WritePrompts);
    }

    // ---- delete_response_plan (T630) ------------------------------------------------------------------------------------

    [Fact]
    public async Task TestDeleteResponsePlanListsItsTasksAndExecutionsAsksEveryBoxAndDeletesThroughTheScreensCall()
    {
        var f = ExecutedPlan();
        var (rig, _, prompter) = Approved(f);

        var answer = await rig.CallAsync(DeletePlan, PlanArguments(f, 2));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("name", "Payroll fraud playbook", null), (AgentResponsePlanDeletionTools.ApprovedField, "yes", null),
            (AgentResponsePlanDeletionTools.TasksField, "1", "0"), (AgentResponsePlanDeletionTools.ExecutionsField, "1", "0")
        }, prompt.Changes.Select(c => (c.Field, c.Before, c.After)));
        Assert.Equal(new[]
        {
            AgentResponsePlanDeletionTools.AckPlanPermanentKey, AgentResponsePlanDeletionTools.AckPlanApprovedKey,
            AgentResponsePlanDeletionTools.AckPlanTasksKey, AgentResponsePlanDeletionTools.AckPlanExecutionsKey
        }, prompt.Acknowledgements);
        Assert.Equal(AgentResponsePlanDeletionTools.PlanSideEffectsKey, prompt.SideEffectsKey);
        await f.Plans.Received(1).DeleteAsync(2);
        Assert.Equal(new[] { 2 }, f.DeletedPlans);
        Assert.DoesNotContain("Payroll fraud", answer.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestDeleteResponsePlanOfADraftWithNothingAsksOnlyThePermanenceBox()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(DeletePlan, f.ArgumentsFor(DeletePlan)); // plan 3: a draft, no task, no execution

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new[] { AgentResponsePlanDeletionTools.AckPlanPermanentKey }, prompt.Acknowledgements);
        Assert.Equal("no", prompt.Changes.Single(c => c.Field == AgentResponsePlanDeletionTools.ApprovedField).Before);
        Assert.Equal(new[] { 3 }, f.DeletedPlans);
    }

    [Theory]
    [InlineData("risk", "Risk #2 points")]
    [InlineData("closed risk", "Risk #3 points")]
    [InlineData("running", "Execution #6")]
    [InlineData("plan attachment", "1 attachment(s)")]
    [InlineData("task attachment", "2 attachment(s)")]
    public async Task TestDeleteResponsePlanRefusesAPlanInUseOrHoldingAttachmentsNamingIdsOnly(string use, string reason)
    {
        // T630: a plan a risk points to (closed risks included) or an execution is still running on stays with the user.
        var f = ExecutedPlan();
        var (rig, _, prompter) = Approved(f);
        switch (use)
        {
            case "risk": f.OpenRisk.IncidentResponsePlanId = 2; break;
            case "closed risk": f.ClosedRisk.IncidentResponsePlanId = 2; break;
            case "running": f.PlanExecutions[2].Add(new IncidentResponsePlanExecution { Id = 6, PlanId = 2, Status = 1 }); break;
            case "plan attachment": f.PlanAttachments[2] = 1; break;
            case "task attachment": f.TaskAttachments[21] = 2; break;
        }

        var answer = await rig.CallAsync(DeletePlan, PlanArguments(f, 2));

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Contains(reason, (string?)answer.Structured["message"]);
        Assert.DoesNotContain(f.OpenRisk.Subject, answer.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(f.ClosedRisk.Subject, answer.Body, StringComparison.Ordinal);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestDeleteResponsePlanRefusesAStaleVersionAndAnyOtherCount()
    {
        var f = ExecutedPlan();
        var (rig, _, prompter) = Approved(f);
        var arguments = PlanArguments(f, 2);

        var other = await rig.CallAsync(DeletePlan, With(arguments, "expected_dependant_count", 1)); // the tasks alone
        f.PlanOf(2).Notes = "Changed after the agent read it";
        var stale = await rig.CallAsync(DeletePlan, arguments);

        Assert.Equal(AgentToolErrors.Stale, other.Status);
        Assert.Equal(AgentToolErrors.Stale, stale.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("plan")]
    [InlineData("task added")]
    [InlineData("task swapped")]
    [InlineData("execution added")]
    [InlineData("execution restarted")]
    [InlineData("risk")]
    [InlineData("attachment")]
    public async Task TestDeleteResponsePlanRefusesWhenThePlanOrWhatGoesWithItChangedWhileTheDialogWasOpen(string change)
    {
        var f = ExecutedPlan();
        var prompter = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                switch (change)
                {
                    case "plan": f.PlanOf(2).Notes = "Changed by someone else"; break;
                    case "task added": f.PlanTasks[2].Add(AgentEditFixtures.PlanTask(22, 2, "Call the bank", 2)); break;
                    case "task swapped": f.PlanTasks[2][0] = AgentEditFixtures.PlanTask(23, 2, "Freeze payments", 1); break;
                    case "execution added": f.PlanExecutions[2].Add(new IncidentResponsePlanExecution { Id = 7, PlanId = 2, Status = 47 }); break;
                    case "execution restarted": f.PlanExecutions[2][0].Status = 1; break;
                    case "risk": f.Risk.IncidentResponsePlanId = 2; break;
                    case "attachment": f.TaskAttachments[21] = 1; break;
                }
                return Task.FromResult(true);
            }
        };
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        var answer = await rig.CallAsync(DeletePlan, PlanArguments(f, 2));

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("declined")]
    [InlineData("tasks")]
    [InlineData("executions")]
    [InlineData("risks")]
    [InlineData("attachments")]
    public async Task TestDeleteResponsePlanDeclinedOrUnreadableDeletesNothing(string what)
    {
        var f = ExecutedPlan();
        var prompter = what == "declined" ? Declining() : Approving();
        var arguments = PlanArguments(f, 2);
        switch (what)
        {
            case "tasks": f.Plans.GetTasksByPlanIdAsync(2).Returns(Task.FromResult<List<IncidentResponsePlanTask>>(null!)); break;
            case "executions":
                f.Plans.GetExecutionsByPlanIdAsync(2).Returns(Task.FromResult<List<IncidentResponsePlanExecution>>(null!));
                break;
            case "risks": f.Risks.GetAllRisksAsync(Arg.Any<bool>()).Returns(Task.FromResult<List<Risk>>(null!)); break;
            case "attachments": f.Plans.GetAttachmentsAsync(2).Returns(Task.FromResult<List<Model.DTO.FileListing>>(null!)); break;
        }
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        var answer = await rig.CallAsync(DeletePlan, arguments);

        Assert.True(answer.IsError, answer.Body);
        Assert.Equal(what == "declined" ? 1 : 0, prompter.WritePrompts.Count);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestDeleteResponsePlanTheServerRefusesAfterTheApprovalIsReportedAndNothingIsDeleted()
    {
        // An execution's attachment (not read before: no route lists them by plan) restricts the cascade: a 500, atomically.
        var (rig, f, prompter) = Approved();
        f.PlanDeleteFailure = new RestComunicationException("Error deleting incident response plan",
            new HttpRequestException("Internal Server Error", null, HttpStatusCode.InternalServerError));

        var answer = await rig.CallAsync(DeletePlan, f.ArgumentsFor(DeletePlan));

        Assert.Equal(AgentToolErrors.ServerError, answer.Status);
        Assert.Single(prompter.WritePrompts);
        Assert.Empty(f.DeletedPlans);
    }

    [Fact]
    public async Task TestDeleteResponsePlanUsedByARiskTheUserCannotSeeIsRefusedByTheServerAndSaysSoWithoutNamingIt()
    {
        // T658: the risks the tool reads are scoped, so a risk of another entity shows up only as the server's 409.
        var (rig, f, prompter) = Approved();
        f.PlanDeleteFailure = new RestComunicationException("Error deleting incident response plan",
            new HttpRequestException("Risk 4242 uses the plan", null, HttpStatusCode.Conflict));

        var answer = await rig.CallAsync(DeletePlan, f.ArgumentsFor(DeletePlan));

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Contains("a risk this user has no access to points to this response plan", answer.Body, StringComparison.Ordinal);
        Assert.Contains("Nothing was written.", answer.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("4242", answer.Body, StringComparison.Ordinal);
        Assert.Single(prompter.WritePrompts);
        Assert.Empty(f.DeletedPlans);
        Assert.DoesNotContain(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolDeleted);
    }

    [Fact]
    public async Task TestDeleteResponsePlanNeedsTheRisksTheResponsePlansAndTheIrpDeletePermissionAndNotTheThirdLine()
    {
        // DELETE /IncidentResponsePlans/{id}: irp + irp-delete; GET /Risks (who points to the plan): RequireRiskmanagement.
        foreach (var user in new[]
                 {
                     Lacking("irp-delete"), Lacking("riskmanagement"), Lacking(AgentReadToolCatalog.ResponsePlansPermission),
                     ThirdLineUser()
                 })
        {
            var f = new AgentEditFixtures();
            var prompter = Approving();
            var rig = AgentReadRig.OverAllFixtures(user: user, edits: f, prompter: prompter);

            var answer = await rig.CallAsync(DeletePlan, f.ArgumentsFor(DeletePlan));

            Assert.Equal("forbidden", answer.Status);
            Assert.DoesNotContain(DeletePlan, await rig.ListAsync());
            Assert.Empty(prompter.WritePrompts);
            AssertNothingWritten(f);
        }
    }

    [Fact]
    public async Task TestGetResponsePlanCountsWhatDeleteResponsePlanDeletesOnlyForWhoMayDeleteAndTheCountIsTheOneItTakes()
    {
        var f = ExecutedPlan();
        f.PlanExecutions[2].Add(new IncidentResponsePlanExecution { Id = 6, PlanId = 2, Status = 1 }); // still running

        var read = await ReadsOver(f).CallAsync("get_response_plan", new JsonObject { ["plan_id"] = 2 });
        var lacking = await ReadsOver(f, Lacking("irp-delete")).CallAsync("get_response_plan", new JsonObject { ["plan_id"] = 2 });

        Assert.False(read.IsError, read.Body);
        Assert.Equal(3, (int)read.Data!["total_dependants"]!);
        var dependants = read.Data!["dependants"]!;
        Assert.Equal(new[] { 21 }, dependants["task_ids"]!.AsArray().Select(n => (int)n!));
        Assert.Equal(new[] { 5, 6 }, dependants["execution_ids"]!.AsArray().Select(n => (int)n!));
        Assert.Equal(new[] { 6 }, dependants["running_execution_ids"]!.AsArray().Select(n => (int)n!));
        Assert.Empty(dependants["risk_ids"]!.AsArray());
        Assert.False(lacking.IsError, lacking.Body);
        Assert.Null(lacking.Data!["total_dependants"]);
        Assert.Null(lacking.Data!["dependants"]);

        // The read's count is the deletion's; the running execution it named refuses the deletion, by id.
        var (rig, _, prompter) = Approved(f);
        var refused = await rig.CallAsync(DeletePlan, new JsonObject
        {
            ["plan_id"] = 2, ["version"] = (string?)read.Data!["version"], ["expected_dependant_count"] = (int)read.Data!["total_dependants"]!
        });
        Assert.Equal(AgentToolErrors.RefusedByRule, refused.Status);
        Assert.Empty(prompter.WritePrompts);
    }

    // ---- delete_response_plan_task (T631) -------------------------------------------------------------------------------

    [Fact]
    public async Task TestDeleteResponsePlanTaskListsItsDependenciesAsksTheBoxesAndDeletesThroughItsPlan()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(DeletePlanTask, f.ArgumentsFor(DeletePlanTask)); // plan 1's task 11, which 12 waits on

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            (AgentResponsePlanDeletionTools.TaskNameField, "Isolate the hosts", null),
            (AgentResponsePlanDeletionTools.TaskTypeField, "mitigation", null),
            (AgentResponsePlanDeletionTools.TaskDependenciesField, "1", "0")
        }, prompt.Changes.Select(c => (c.Field, c.Before, c.After)));
        Assert.Equal(new[]
        {
            AgentResponsePlanDeletionTools.AckTaskPermanentKey, AgentResponsePlanDeletionTools.AckTaskDependenciesKey,
            AgentResponsePlanDeletionTools.AckTaskApprovedPlanKey
        }, prompt.Acknowledgements);
        Assert.Equal(AgentResponsePlanDeletionTools.TaskSideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal(new AgentItemRef(AgentItemKinds.ResponsePlan, 1), prompt.Item); // shown as its plan's, as its other tools
        Assert.Equal("Ransomware playbook — Isolate the hosts", prompt.ItemLabel);
        await f.Plans.Received(1).DeleteTaskAsync(1, 11);
        Assert.Equal(new[] { (1, 11) }, f.DeletedPlanTasks);
        Assert.DoesNotContain("Isolate the hosts", answer.Body, StringComparison.Ordinal);
        // T658: the answer and the audit name the task that went, not only the plan it was shown under.
        Assert.Equal(("response_plan", 1), ((string?)answer.Data!["item_type"], (int)answer.Data["item_id"]!));
        Assert.Equal(("response_plan_task", 11), ((string?)answer.Data["child_type"], (int)answer.Data["child_id"]!));
        Assert.Contains("response_plan 1 response_plan_task 11",
            Assert.Single(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolDeleted).Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestDeleteResponsePlanTaskOfADraftWithNothingAsksOnlyThePermanenceBoxAndAnExecutedPlanAsksItsBox()
    {
        var f = new AgentEditFixtures();
        f.PlanTasks[3].Add(AgentEditFixtures.PlanTask(31, 3, "Lone step", 1));
        f.PlanExecutions[2] = new List<IncidentResponsePlanExecution> { new() { Id = 5, PlanId = 2, Status = 47 } };
        var (rig, _, prompter) = Approved(f);

        var draft = await rig.CallAsync(DeletePlanTask, PlanTaskArguments(f, 3, 31));
        var executed = await rig.CallAsync(DeletePlanTask, PlanTaskArguments(f, 2, 21));

        Assert.False(draft.IsError, draft.Body);
        Assert.False(executed.IsError, executed.Body);
        Assert.Equal(new[] { AgentResponsePlanDeletionTools.AckTaskPermanentKey }, prompter.WritePrompts[0].Acknowledgements);
        Assert.Equal(new[]
        {
            AgentResponsePlanDeletionTools.AckTaskPermanentKey, AgentResponsePlanDeletionTools.AckTaskExecutionsKey,
            AgentResponsePlanDeletionTools.AckTaskApprovedPlanKey
        }, prompter.WritePrompts[1].Acknowledgements);
        Assert.Equal(new[] { (3, 31), (2, 21) }, f.DeletedPlanTasks);
    }

    [Fact]
    public async Task TestDeleteResponsePlanTaskOfAnotherPlanIsNotFoundAndNothingIsDeleted()
    {
        // DELETE /{id}/Tasks/{taskId} deletes the task whatever the plan id: the tool finds it in the plan named, or not at all.
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(DeletePlanTask, With(f.ArgumentsFor(DeletePlanTask), "plan_id", 2));

        Assert.Equal(AgentToolErrors.NotFound, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestDeleteResponsePlanTaskWithAttachmentsIsRefusedAndAStaleVersionOrCountIsStale()
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(DeletePlanTask);

        var other = await rig.CallAsync(DeletePlanTask, With(arguments, "expected_dependant_count", 0));
        f.TaskAttachments[11] = 1;
        var attached = await rig.CallAsync(DeletePlanTask, arguments);
        f.TaskAttachments.Clear();
        f.TaskOf(11).Notes = "Changed after the agent read it";
        var stale = await rig.CallAsync(DeletePlanTask, arguments);

        Assert.Equal(AgentToolErrors.Stale, other.Status);
        Assert.Equal(AgentToolErrors.RefusedByRule, attached.Status);
        Assert.Equal(AgentToolErrors.Stale, stale.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("task")]
    [InlineData("dependency added")]
    [InlineData("dependency swapped")]
    [InlineData("executed")]
    [InlineData("approval withdrawn")]
    [InlineData("attachment")]
    public async Task TestDeleteResponsePlanTaskRefusesWhenTheTaskOrWhatGoesWithItChangedWhileTheDialogWasOpen(string change)
    {
        var f = new AgentEditFixtures();
        var prompter = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                switch (change)
                {
                    case "task": f.TaskOf(11).Notes = "Changed by someone else"; break;
                    // Another task comes to wait on this one: the task's own version does not move, its count does.
                    case "dependency added":
                        f.PlanTasks[1].Add(AgentEditFixtures.PlanTask(13, 1, "Notify the regulator", 3));
                        f.Edges.Add(new IrpTaskDependency { Id = 3, TaskId = 13, DependsOnTaskId = 11 });
                        break;
                    case "dependency swapped": f.Edges[0] = new IrpTaskDependency { Id = 9, TaskId = 12, DependsOnTaskId = 11 }; break;
                    case "executed": f.PlanExecutions[1] = new List<IncidentResponsePlanExecution> { new() { Id = 5, PlanId = 1, Status = 1 } }; break;
                    case "approval withdrawn": f.PlanOf(1).HasBeenApproved = false; f.PlanOf(1).Status = 28; break;
                    case "attachment": f.TaskAttachments[11] = 1; break;
                }
                return Task.FromResult(true);
            }
        };
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        var answer = await rig.CallAsync(DeletePlanTask, f.ArgumentsFor(DeletePlanTask));

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestDeleteResponsePlanTaskDeclinedDeletesNothing()
    {
        var f = new AgentEditFixtures();
        var prompter = Declining();

        var answer = await AgentReadRig.OverAllFixtures(edits: f, prompter: prompter).CallAsync(DeletePlanTask, f.ArgumentsFor(DeletePlanTask));

        Assert.True(answer.IsError);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestDeleteResponsePlanTaskWithADependencyOnAWithheldTaskIsWithheldBeforeAnythingIsCountedOrAsked()
    {
        // T362: plan 1's visible task 1 waits on task 2, assigned to the withheld clinic application.
        var world = new ClassifiedWorld();
        world.Plans.GetDependenciesAsync(1).Returns(_ => Task.FromResult(new List<IrpTaskDependency>
        {
            new() { Id = 5, TaskId = 1, DependsOnTaskId = 2 }
        }));
        var task = (await world.Plans.GetTasksByPlanIdAsync(1)).Single(t => t.Id == 1);
        var prompter = Approving();

        var answer = await world.Rig(prompter).CallAsync(DeletePlanTask, new JsonObject
        {
            ["plan_id"] = 1, ["task_id"] = 1, ["version"] = AgentVersions.ResponsePlanTask(task, new[] { 2 }),
            ["expected_dependant_count"] = 1
        });

        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        Assert.Empty(prompter.WritePrompts);
        world.AssertNothingWritten();
    }

    [Fact]
    public async Task TestDeleteResponsePlanTaskNeedsTheResponsePlansAndTheIrpDeletePermissionAndNotTheThirdLine()
    {
        // DELETE /{id}/Tasks/{taskId}: irp + irp-delete (the route asks both since T658).
        foreach (var user in new[] { Lacking(AgentReadToolCatalog.ResponsePlansPermission), Lacking("irp-delete"), ThirdLineUser() })
        {
            var f = new AgentEditFixtures();
            var rig = AgentReadRig.OverAllFixtures(user: user, edits: f, prompter: Approving());

            var answer = await rig.CallAsync(DeletePlanTask, f.ArgumentsFor(DeletePlanTask));

            Assert.Equal("forbidden", answer.Status);
            AssertNothingWritten(f);
        }
    }

    [Fact]
    public async Task TestListResponsePlanTasksCountsEachTasksDependenciesOnlyForWhoMayDeleteAndTheCountIsTheOneItTakes()
    {
        var f = new AgentEditFixtures();

        var read = await ReadsOver(f).CallAsync("list_response_plan_tasks", new JsonObject { ["plan_id"] = 1 });
        var thirdLine = await ReadsOver(f, ThirdLineUser()).CallAsync("list_response_plan_tasks", new JsonObject { ["plan_id"] = 1 });

        Assert.False(read.IsError, read.Body);
        var tasks = read.Data!["tasks"]!["items"]!.AsArray();
        Assert.Equal(new[] { (11, 1), (12, 1) }, tasks.Select(t => ((int)t!["id"]!, (int)t["total_dependants"]!)));
        Assert.False(thirdLine.IsError, thirdLine.Body);
        Assert.All(thirdLine.Data!["tasks"]!["items"]!.AsArray(), t => Assert.Null(t!["total_dependants"]));
        var lacking = await ReadsOver(f, Lacking("irp-delete")).CallAsync("list_response_plan_tasks", new JsonObject { ["plan_id"] = 1 });
        Assert.False(lacking.IsError, lacking.Body);
        Assert.All(lacking.Data!["tasks"]!["items"]!.AsArray(), t => Assert.Null(t!["total_dependants"]));

        var (rig, _, prompter) = Approved(f);
        var deleted = await rig.CallAsync(DeletePlanTask, new JsonObject
        {
            ["plan_id"] = 1, ["task_id"] = 12, ["version"] = (string?)tasks[1]!["version"],
            ["expected_dependant_count"] = (int)tasks[1]!["total_dependants"]!
        });
        Assert.False(deleted.IsError, deleted.Body);
        Assert.Equal(new[] { (1, 12) }, f.DeletedPlanTasks);
    }

    // ---- shared -----------------------------------------------------------------------------------------------------------

    [Fact]
    public void TestTheIncidentAndResponsePlanDeletionToolsTakeExactlyTheirArgumentsAndMirrorTheirRoutes()
    {
        var catalog = new AgentEditFixtures().Catalog();
        var expected = new (string Tool, string[] Arguments, string Rule)[]
        {
            (DeleteIncident, new[] { "expected_dependant_count", "incident_id", "version" },
                "permission incident_management and not the third line"),
            (DeletePlan, new[] { "expected_dependant_count", "plan_id", "version" },
                "role Administrator or permission riskmanagement and permission incident-response-plans and permission " +
                "irp-delete and not the third line"),
            (DeletePlanTask, new[] { "expected_dependant_count", "plan_id", "task_id", "version" },
                "permission incident-response-plans and permission irp-delete and not the third line")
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
        }
    }

    [Theory]
    [InlineData(DeleteIncident)]
    [InlineData(DeletePlan)]
    [InlineData(DeletePlanTask)]
    public async Task TestAnIncidentOrResponsePlanDeletionRunsInsideTheAgentsHeaderScope(string tool)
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
    public void TestEveryIncidentAndResponsePlanDeletionDialogKeyResolvesIn(string file)
    {
        // A key that resolves nowhere renders as its own name: a box the user ticks without being told what it means.
        var values = System.Xml.Linq.XDocument.Load(GUIClient.Tests.Resources.EntityConfigurationSchema.ResourcePath(file)).Root!
            .Elements("data").ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");

        foreach (var key in AgentIncidentDeletionTools.DialogKeys.Concat(AgentResponsePlanDeletionTools.DialogKeys))
            Assert.False(string.IsNullOrWhiteSpace(values.GetValueOrDefault(key)), $"{file} does not declare {key}");
    }
}
