using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using GUIClient.Agents.ReadTools;
using Model.Exceptions;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M78 (T501, S55): the incident-response-plan tools. Each writes only what it names through the ClientServices call the
/// plan, task and incident screens use; refuses a stale version at prepare and at the write, a value outside NetRisk's lists,
/// a dependency cycle and anything a person must decide; shows the user every field by name; and writes nothing on a refusal.
/// </summary>
public partial class AgentEditToolTest
{
    /// <summary>The edit tools and list_response_plan_tasks over the same fixtures, every write approved on screen.</summary>
    private static (AgentReadRig Rig, AgentEditFixtures Fixtures, ScriptedPrompter Prompter) PlanRig(AgentEditFixtures? fixtures = null)
    {
        var f = fixtures ?? new AgentEditFixtures();
        var prompter = Approving();
        var reads = new AgentReadServices(f.Risks, f.Mitigations, f.Findings, f.Incidents, f.Plans, f.Assessments,
            Substitute.For<IAssessmentEvidenceService>(), f.Entities, f.Hosts, f.Users, f.Signals, f.RiskFlags);
        var tools = AgentResponsePlanTools.Reads(reads).Concat(f.Catalog()).ToList();
        return (AgentReadRig.OverTools(tools, AgentClassificationOptions.Off, AgentReadRig.Everything(), edits: f, prompter: prompter),
            f, prompter);
    }

    private static IEnumerable<(string Field, string? Before, string? After)> Lines(WritePrompt prompt) =>
        prompt.Changes.Select(c => (c.Field, c.Before, c.After));

    // ---- list_response_plan_tasks and the plan version ------------------------------------------------------------------

    [Fact]
    public async Task TestListResponsePlanTasksHandsOutTheVersionsTheTaskAndPlanToolsAccept()
    {
        var (rig, f, prompter) = PlanRig();

        var list = await rig.CallAsync("list_response_plan_tasks", new JsonObject { ["plan_id"] = 1 });

        Assert.False(list.IsError, list.Body);
        Assert.Equal(AgentVersions.ResponsePlan(f.PlanOf(1)), (string?)list.Data!["plan_version"]);
        var tasks = list.Data["tasks"]!["items"]!.AsArray();
        Assert.Equal(new[] { 11, 12 }, tasks.Select(t => (int)t!["id"]!));
        Assert.Equal(new[] { 11 }, tasks[1]!["depends_on"]!.AsArray().Select(d => (int)d!));
        Assert.Equal(f.TaskVersion(12), (string?)tasks[1]!["version"]);

        // The version handed out is the one update_response_plan_task takes.
        var update = await rig.CallAsync("update_response_plan_task", new JsonObject
        {
            ["plan_id"] = 1, ["task_id"] = 12, ["version"] = (string?)tasks[1]!["version"], ["priority"] = 5
        });
        Assert.False(update.IsError, update.Body);
        Assert.Equal(5, Assert.Single(f.SavedTasks).Priority);
        Assert.Single(prompter.WritePrompts);
    }

    [Fact]
    public async Task TestGetResponsePlanHandsOutThePlanVersionUpdateResponsePlanAccepts()
    {
        var reads = new AgentReadFixtures();
        var answer = await AgentReadRig.OverFixtures(reads).CallAsync("get_response_plan", new JsonObject { ["plan_id"] = 1 });

        Assert.False(answer.IsError, answer.Body);
        var plan = await reads.Services().ResponsePlans.GetByIdAsync(1, true);
        Assert.Equal(AgentVersions.ResponsePlan(plan), (string?)answer.Data!["version"]);
    }

    [Fact]
    public async Task TestListResponsePlanTasksLeavesOutATaskWhoseAssigneeIsWithheld()
    {
        var world = new ClassifiedWorld();

        var answer = await world.Rig().CallAsync("list_response_plan_tasks", new JsonObject { ["plan_id"] = 1 });

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new[] { 1 }, answer.Data!["tasks"]!["items"]!.AsArray().Select(t => (int)t!["id"]!));
        Assert.Equal(1, (int)answer.Structured["withheld_classified_items"]!);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
    }

    [Fact]
    public void TestTheResponsePlanAndTaskVersionsMoveWithWhatTheyCover()
    {
        var f = new AgentEditFixtures();
        var plan = AgentVersions.ResponsePlan(f.PlanOf(1));
        var task = f.TaskVersion(12);

        f.PlanOf(1).HasBeenApproved = false;
        Assert.NotEqual(plan, AgentVersions.ResponsePlan(f.PlanOf(1)));   // a revoked approval makes the plan's version stale
        f.Edges.Clear();
        Assert.NotEqual(task, f.TaskVersion(12));                        // so does a dependency the task loses
        Assert.NotEqual(AgentVersions.ResponsePlanTask(f.TaskOf(12), new[] { 1, 2 }),
            AgentVersions.ResponsePlanTask(f.TaskOf(12), new[] { 1 }));
        Assert.Equal(AgentVersions.ResponsePlanTask(f.TaskOf(12), new[] { 2, 1 }),
            AgentVersions.ResponsePlanTask(f.TaskOf(12), new[] { 1, 2 })); // order-free
        Assert.NotEqual(AgentVersions.ResponsePlan(f.PlanOf(1)), AgentVersions.ResponsePlanTask(f.TaskOf(11), Array.Empty<int>()));
    }

    // ---- create_response_plan --------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestCreateResponsePlanFilesAnUnapprovedPlanAndLinksItToTheRisk()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync("create_response_plan", With(f.ArgumentsFor("create_response_plan"), "notes", "Drafted by the agent"));

        Assert.False(answer.IsError, answer.Body);
        var sent = Assert.Single(f.CreatedPlans);
        Assert.Equal(("Payroll ransomware playbook", "Contain, eradicate and recover the payroll servers.", "Drafted by the agent"),
            (sent.Name, sent.Description, sent.Notes));
        // Never approved, reviewed, tested or exercised by an agent; the signed-in user creates it.
        Assert.Equal((false, false, false, false, false), (sent.HasBeenApproved, sent.HasBeenReviewed, sent.HasBeenTested,
            sent.HasBeenExercised, sent.HasBeenUpdated));
        Assert.Equal(AgentRig.UserId, sent.CreatedById);
        Assert.Null(sent.ApprovedById);
        await f.Risks.Received(1).AssociateRiskToIncidentResponsePlanAsync(1, 101);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.True(prompt.NewItem);
        Assert.Equal(AgentResponsePlanTools.CreateSideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("name", null, "Payroll ransomware playbook"), ("description", null, "Contain, eradicate and recover the payroll servers."),
            ("notes", null, "Drafted by the agent"), ("status", null, "Awaiting approval"), ("approved", null, "no"),
            ("risk", null, "Ransomware on payroll (#1)")
        }, Lines(prompt));
        Assert.Equal(("created", "response_plan", 101), ((string?)answer.Data!["outcome"], (string?)answer.Data["item_type"],
            (int)answer.Data["item_id"]!));
        Assert.Equal(AgentVersions.ResponsePlan(f.PlanOf(101)), (string?)answer.Data["version"]);
        Assert.DoesNotContain("Drafted by the agent", answer.Body);
    }

    [Fact]
    public async Task TestCreateResponsePlanRefusesARiskThatAlreadyHasAPlanOrChangedSinceItWasRead()
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor("create_response_plan");
        f.Risk.Notes = "Changed by someone else";
        var stale = await rig.CallAsync("create_response_plan", arguments);

        f.Risk.IncidentResponsePlanId = 2;
        var hasOne = await rig.CallAsync("create_response_plan", f.ArgumentsFor("create_response_plan"));

        Assert.Equal(AgentToolErrors.Stale, stale.Status);
        Assert.Equal(AgentToolErrors.Invalid, hasOne.Status);
        Assert.Contains("update_response_plan", (string?)hasOne.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("name", null)]
    [InlineData("description", "   ")]
    [InlineData("name", "255-characters")]
    [InlineData("notes", "password=hunter2")]
    public async Task TestCreateResponsePlanRefusesAMissingOrOutOfBoundsTextWithoutADialog(string argument, string? value)
    {
        var (rig, f, prompter) = Approved();
        var text = value == "255-characters" ? new string('a', AgentResponsePlanTools.NameLength + 1) : value;

        var answer = await rig.CallAsync("create_response_plan", With(f.ArgumentsFor("create_response_plan"), argument, text));

        Assert.Equal(AgentToolErrors.Invalid, answer.Status);
        Assert.DoesNotContain("hunter2", answer.Body);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestCreateResponsePlanRefusesAWithheldRiskWithNothingWritten()
    {
        var world = new ClassifiedWorld();
        var risk = world.Risks.First(r => r.Id == 2);

        var answer = await world.Rig(Approving()).CallAsync("create_response_plan", new JsonObject
        {
            ["risk_id"] = 2, ["version"] = AgentVersions.Risk(risk, null, null), ["name"] = "Clinic playbook", ["description"] = "x"
        });

        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        world.AssertNothingWritten();
    }

    [Fact]
    public async Task TestACreatedPlanWhoseRiskLinkFailsIsReportedCreatedIncomplete()
    {
        var (rig, f, _) = Approved();
        f.Risks.AssociateRiskToIncidentResponsePlanAsync(Arg.Any<int>(), Arg.Any<int>())
            .Returns(Task.FromException(new RestComunicationException("Error linking the plan")));

        var answer = await rig.CallAsync("create_response_plan");

        Assert.False(answer.IsError, answer.Body); // the plan exists: never "nothing was written"
        Assert.Equal(McpDispatcher.CreatedIncomplete, answer.Status);
        Assert.Equal(new[] { "risk" }, answer.Structured["not_written"]!.AsArray().Select(n => (string)n!));
        Assert.Single(f.CreatedPlans);
    }

    // ---- update_response_plan ------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestUpdateResponsePlanChangesOnlyItsTextAndShowsTheUpdateStampTheServerSets()
    {
        var (rig, f, prompter) = Approved();
        var before = f.PlanOf(3);
        var kept = (before.Name, before.Description, before.Status, before.HasBeenApproved, before.HasBeenTested);

        var answer = await rig.CallAsync("update_response_plan");

        Assert.False(answer.IsError, answer.Body);
        var saved = Assert.Single(f.SavedPlans);
        Assert.Equal("Reviewed with the payroll team", saved.Notes);
        Assert.Equal(kept, (saved.Name, saved.Description, saved.Status, saved.HasBeenApproved, saved.HasBeenTested));
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("notes", "Old notes", "Reviewed with the payroll team"), ("has_been_updated", "no", "yes")
        }, Lines(prompt));
        Assert.Equal(AgentResponsePlanTools.UpdateSideEffectsKey, prompt.SideEffectsKey);
        Assert.Null(prompt.Acknowledgements); // a draft: nothing to acknowledge
        Assert.Equal(AgentVersions.ResponsePlan(f.PlanOf(3)), (string?)answer.Data!["version"]);
    }

    [Fact]
    public async Task TestUpdatingAnApprovedPlanAsksTheUserToAcknowledgeThatTheApprovalStays()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync("update_response_plan", new JsonObject
        {
            ["plan_id"] = 1, ["version"] = AgentVersions.ResponsePlan(f.PlanOf(1)), ["description"] = "Contain, eradicate, recover"
        });

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new[] { AgentResponsePlanTools.ApprovedPlanAcknowledgementKey },
            Assert.Single(prompter.WritePrompts).Acknowledgements);
        Assert.Equal((true, 51), (f.PlanOf(1).HasBeenApproved == true, f.PlanOf(1).Status)); // the approval is not touched
    }

    [Fact]
    public async Task TestUpdateResponsePlanRefusesAStaleVersionAMissingOrRefusedPlanAndNoChange()
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor("update_response_plan");
        f.PlanOf(3).HasBeenReviewed = true; // someone reviewed it after the agent read it

        var stale = await rig.CallAsync("update_response_plan", arguments);
        var missing = await rig.CallAsync("update_response_plan", With(arguments, "plan_id", 99));
        var refused = await rig.CallAsync("update_response_plan", With(arguments, "plan_id", 8));
        var nothing = await rig.CallAsync("update_response_plan", new JsonObject { ["plan_id"] = 3, ["version"] = arguments["version"]!.DeepClone() });
        var blank = await rig.CallAsync("update_response_plan", With(arguments, "name", ""));

        Assert.Equal(AgentToolErrors.Stale, stale.Status);
        Assert.Equal(AgentToolErrors.NotFound, missing.Status);
        Assert.Equal(AgentToolErrors.Refused, refused.Status);
        Assert.Equal(AgentToolErrors.Invalid, nothing.Status);
        Assert.Equal(AgentToolErrors.Invalid, blank.Status); // the plan screen refuses an empty name
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    // ---- add_response_plan_task ----------------------------------------------------------------------------------------

    [Fact]
    public async Task TestAddResponsePlanTaskFilesTheTaskThenItsDependencyAndShowsEveryFieldByName()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync("add_response_plan_task");

        Assert.False(answer.IsError, answer.Body);
        var sent = Assert.Single(f.CreatedTasks);
        Assert.Equal((1, "Notify the DPO", "notification", 3, TimeSpan.FromMinutes(30), 0),
            (sent.PlanId, sent.Name, sent.TaskType, sent.AssignedToId, sent.EstimatedDuration, sent.Priority));
        Assert.Equal(("The DPO acknowledged", "No answer in 24 hours", "Notice filed"),
            (sent.SuccessCriteria, sent.FailureCriteria, sent.CompletionCriteria));
        Assert.Equal(AgentRig.UserId, sent.CreatedById);
        Assert.Equal(new[] { "ADD 101->11" }, f.DependencyWrites); // after the task exists
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new AgentItemRef(AgentItemKinds.ResponsePlan, 1), prompt.Item);
        Assert.Equal(AgentResponsePlanTools.TaskSideEffectsKey, prompt.SideEffectsKey);
        var lines = Lines(prompt).ToList();
        Assert.Contains(("task_assignee", null, "Ana (#3)"), lines);
        Assert.Contains(("task_depends_on", null, "Isolate the hosts (#11)"), lines);
        Assert.Contains(("task_status", null, "Awaiting approval"), lines);
        Assert.Contains(("task_estimated_duration", null, "30 min"), lines);
        Assert.All(prompt.Changes, c => Assert.StartsWith(AgentResponsePlanTools.TaskFieldPrefix, c.Field));
        Assert.Equal("created", (string?)answer.Data!["outcome"]);
        Assert.DoesNotContain("Notify the DPO", answer.Body);
    }

    public static TheoryData<string, JsonNode?, string> TaskRefusals() => new()
    {
        { "task_type", null, AgentToolErrors.Invalid },                     // required, as on the task screen
        { "task_type", "sabotage", AgentToolErrors.Invalid },               // not one of the screen's types
        { "success_criteria", null, AgentToolErrors.Invalid },
        { "completion_criteria", "  ", AgentToolErrors.Invalid },
        { "estimated_duration_minutes", null, AgentToolErrors.Invalid },
        { "estimated_duration_minutes", 0, AgentToolErrors.Invalid },
        { "assigned_to_id", null, AgentToolErrors.Invalid },
        { "assigned_to_id", 1, AgentToolErrors.NotFound },                  // an application, not a person or team
        { "assigned_to_id", 99, AgentToolErrors.NotFound },
        { "depends_on_task_ids", new JsonArray(21), AgentToolErrors.NotFound }, // a task of another plan
        { "depends_on_task_ids", new JsonArray(11, 11), AgentToolErrors.Invalid },
        { "depends_on_task_ids", new JsonArray(), AgentToolErrors.Invalid },
        { "plan_id", 99, AgentToolErrors.NotFound },
        { "name", new string('a', AgentResponsePlanTools.NameLength + 1), AgentToolErrors.Invalid },
        { "status", 51, AgentToolErrors.Invalid },                          // undeclared: an agent never sets a status
        { "approved", true, AgentToolErrors.Invalid }
    };

    [Theory]
    [MemberData(nameof(TaskRefusals))]
    public async Task TestAddResponsePlanTaskRefusesWhatTheTaskScreenRefusesWithoutADialog(string argument, JsonNode? value,
        string status)
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync("add_response_plan_task", With(f.ArgumentsFor("add_response_plan_task"), argument, value?.DeepClone()));

        Assert.Equal(status, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestATaskCannotBeBothOptionalAndParallel()
    {
        // IncidentResponsePlansService and the controller refuse it; the tool refuses it before the user is asked.
        var (rig, f, prompter) = Approved();
        var both = With(With(f.ArgumentsFor("add_response_plan_task"), "is_optional", true), "is_parallel", true);

        var added = await rig.CallAsync("add_response_plan_task", both);
        var updated = await rig.CallAsync("update_response_plan_task", With(f.ArgumentsFor("update_response_plan_task"), "is_parallel", true)
            .Let(a => With(a, "is_optional", true)));

        Assert.Equal(AgentToolErrors.Invalid, added.Status);
        Assert.Equal(AgentToolErrors.Invalid, updated.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestATaskWhoseDependencyTheServerRefusesIsWrittenPartially()
    {
        var (rig, f, _) = Approved();
        f.FailingDependencyAdds.Add(11);

        var answer = await rig.CallAsync("add_response_plan_task");

        Assert.False(answer.IsError, answer.Body); // the task exists: never "nothing was written"
        Assert.Equal(McpDispatcher.WrittenPartially, answer.Status);
        Assert.Equal(new[] { "task_depends_on" }, answer.Structured["not_written"]!.AsArray().Select(n => (string)n!));
        Assert.Single(f.CreatedTasks);
    }

    [Fact]
    public async Task TestAddResponsePlanTaskRefusesAPlanChangedWhileTheDialogWasOpen()
    {
        var f = new AgentEditFixtures();
        var late = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                f.PlanTasks[1].RemoveAll(t => t.Id == 11); // the task it waits on was deleted meanwhile
                return Task.FromResult(true);
            }
        };

        var answer = await AgentReadRig.OverAllFixtures(edits: f, prompter: late).CallAsync("add_response_plan_task");

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        AssertNothingWritten(f);
    }

    // ---- update_response_plan_task -------------------------------------------------------------------------------------

    /// <summary>Plan 1 with a third task, and a team the tasks may be reassigned to.</summary>
    private static AgentEditFixtures WithThirdTaskAndATeam()
    {
        var f = new AgentEditFixtures();
        f.PlanTasks[1].Add(AgentEditFixtures.PlanTask(13, 1, "Report to the regulator", 3));
        var team = new Entity
        {
            Id = 4, DefinitionName = "team", Status = "Active",
            EntitiesProperties = new List<EntitiesProperty> { new() { Id = 40, Type = "name", Name = "name-4", Value = "Blue team" } }
        };
        var map = new List<Entity> { f.Entity, f.Billing, f.Person, team }; // the team in Finance's place (id 4)
        f.Entities.GetAllFromServerAsync(Arg.Any<bool>()).Returns(_ => Task.FromResult(map.ToList()));
        f.Entities.GetByIdFromServerAsync(Arg.Any<int>()).Returns(c => map.FirstOrDefault(e => e.Id == c.Arg<int>()));
        return f;
    }

    [Fact]
    public async Task TestUpdateResponsePlanTaskWritesTheTaskThenItsDependenciesAndShowsTheReassignment()
    {
        var (rig, f, prompter) = Approved(WithThirdTaskAndATeam());

        var answer = await rig.CallAsync("update_response_plan_task", new JsonObject
        {
            ["plan_id"] = 1, ["task_id"] = 13, ["version"] = f.TaskVersion(13), ["description"] = "File the notice",
            ["estimated_duration_minutes"] = 90, ["assigned_to_id"] = 4, ["add_depends_on_task_ids"] = new JsonArray(12)
        });

        Assert.False(answer.IsError, answer.Body);
        var saved = Assert.Single(f.SavedTasks);
        Assert.Equal(("File the notice", TimeSpan.FromMinutes(90), 4), (saved.Description, saved.EstimatedDuration, saved.AssignedToId));
        // Everything it does not name is kept: name, criteria, type, status.
        Assert.Equal(("Report to the regulator", "Done", "mitigation", 28), (saved.Name, saved.SuccessCriteria, saved.TaskType, saved.Status));
        Assert.Equal(new[] { "ADD 13->12" }, f.DependencyWrites);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(AgentResponsePlanTools.ReassignSideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("task_description", "Report to the regulator, step by step", "File the notice"),
            ("task_estimated_duration", "60 min", "90 min"), ("task_assignee", "Ana (#3)", "Blue team (#4)"),
            ("task_depends_on_added", null, "Restore from backup (#12)")
        }, Lines(prompt));
    }

    [Fact]
    public async Task TestUpdateResponsePlanTaskUnlinksADependencyItWaitsOn()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync("update_response_plan_task", new JsonObject
        {
            ["plan_id"] = 1, ["task_id"] = 12, ["version"] = f.TaskVersion(12), ["unlink_depends_on_task_ids"] = new JsonArray(11)
        });

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new[] { "REMOVE 12->11" }, f.DependencyWrites);
        Assert.Empty(f.SavedTasks); // only the association: the task's own record is not written
        Assert.Null(Assert.Single(prompter.WritePrompts).SideEffectsKey);
    }

    [Theory]
    [InlineData(11, 12)] // 12 already waits on 11: 11 waiting on 12 closes the loop
    [InlineData(12, 12)] // a task cannot wait on itself
    public async Task TestADependencyThatWouldCloseACycleIsRefusedBeforeTheUserIsAsked(int task, int dependsOn)
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync("update_response_plan_task", new JsonObject
        {
            ["plan_id"] = 1, ["task_id"] = task, ["version"] = f.TaskVersion(task), ["add_depends_on_task_ids"] = new JsonArray(dependsOn)
        });

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Contains("cycle", (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public void TestTheCycleCheckMirrorsTheServersAcrossALongerChain()
    {
        // 3 waits on 2, 2 waits on 1: 1 may not wait on 3; 3 may wait on 1 (already reachable, no loop).
        var waitsOn = new Dictionary<int, List<int>> { [3] = new() { 2 }, [2] = new() { 1 } };

        Assert.True(AgentResponsePlanTools.WouldCloseACycle(waitsOn, 1, 3));
        Assert.False(AgentResponsePlanTools.WouldCloseACycle(waitsOn, 3, 1));
        Assert.True(AgentResponsePlanTools.WouldCloseACycle(waitsOn, 2, 2));
    }

    [Fact]
    public async Task TestACycleTheServerFindsAtTheWriteIsACleanRefusalWithNothingWritten()
    {
        // Someone added an edge after the check: the server's own rule refuses the POST. Its text names tasks: not relayed.
        var (rig, f, _) = Approved(WithThirdTaskAndATeam());
        f.CycleOnTheServer.Add(12);

        var answer = await rig.CallAsync("update_response_plan_task", new JsonObject
        {
            ["plan_id"] = 1, ["task_id"] = 13, ["version"] = f.TaskVersion(13), ["add_depends_on_task_ids"] = new JsonArray(12)
        });

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Equal(2, answer.Structured.Count);
        Assert.DoesNotContain("server text", answer.Body);
        Assert.DoesNotContain("vault:v1", answer.Body);
        Assert.Empty(f.SavedTasks);
    }

    [Fact]
    public async Task TestATaskChangeWhoseDependencyFailsAfterTheTaskLandedIsWrittenPartially()
    {
        var (rig, f, _) = Approved(WithThirdTaskAndATeam());
        f.FailingDependencyAdds.Add(12);

        var answer = await rig.CallAsync("update_response_plan_task", new JsonObject
        {
            ["plan_id"] = 1, ["task_id"] = 13, ["version"] = f.TaskVersion(13), ["notes"] = "Ready",
            ["add_depends_on_task_ids"] = new JsonArray(12)
        });

        Assert.Equal(McpDispatcher.WrittenPartially, answer.Status);
        Assert.Equal(new[] { "task_depends_on_added" }, answer.Structured["not_written"]!.AsArray().Select(n => (string)n!));
        Assert.Equal(new[] { "task_notes" }, answer.Structured["changed_fields"]!.AsArray().Select(n => (string)n!));
        Assert.Single(f.SavedTasks);
    }

    public static TheoryData<string, JsonNode?, string> TaskUpdateRefusals() => new()
    {
        { "task_id", 99, AgentToolErrors.NotFound },
        { "task_id", 21, AgentToolErrors.NotFound },                          // a task of plan 2, sent with plan 1
        { "add_depends_on_task_ids", new JsonArray(11), AgentToolErrors.Invalid },   // already waits on it
        { "unlink_depends_on_task_ids", new JsonArray(99), AgentToolErrors.Invalid }, // does not wait on it
        { "assigned_to_id", 2, AgentToolErrors.NotFound },                    // an application
        { "name", "", AgentToolErrors.Invalid },                              // the task screen refuses an empty name
        { "priority", 101, AgentToolErrors.Invalid }
    };

    [Theory]
    [MemberData(nameof(TaskUpdateRefusals))]
    public async Task TestUpdateResponsePlanTaskRefusesWithoutADialog(string argument, JsonNode? value, string status)
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync("update_response_plan_task",
            With(f.ArgumentsFor("update_response_plan_task"), argument, value?.DeepClone()));

        Assert.Equal(status, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestUpdateResponsePlanTaskRefusesAStaleVersionAnAddAndUnlinkOfTheSameTaskAndNoChange()
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor("update_response_plan_task");
        f.TaskOf(12).AssignedToId = 4; // a person reassigned it after the agent read it

        var stale = await rig.CallAsync("update_response_plan_task", arguments);
        var both = await rig.CallAsync("update_response_plan_task", new JsonObject
        {
            ["plan_id"] = 1, ["task_id"] = 12, ["version"] = f.TaskVersion(12), ["add_depends_on_task_ids"] = new JsonArray(11),
            ["unlink_depends_on_task_ids"] = new JsonArray(11)
        });
        var nothing = await rig.CallAsync("update_response_plan_task", new JsonObject
        {
            ["plan_id"] = 1, ["task_id"] = 12, ["version"] = f.TaskVersion(12)
        });

        Assert.Equal(AgentToolErrors.Stale, stale.Status);
        Assert.Equal(AgentToolErrors.Invalid, both.Status);
        Assert.Equal(AgentToolErrors.Invalid, nothing.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    // ---- start_response_plan_execution ---------------------------------------------------------------------------------

    [Fact]
    public async Task TestStartLinksTheApprovedPlanToTheIncidentAndNamesEveryoneItEmails()
    {
        var (rig, f, prompter) = Approved();
        f.IncidentPlans[1] = new List<int> { 2 }; // a plan already started for this incident stays linked

        var answer = await rig.CallAsync("start_response_plan_execution");

        Assert.False(answer.IsError, answer.Body);
        var start = Assert.Single(f.PlanStarts);
        Assert.Equal(1, start.Incident);
        Assert.Equal(new[] { 2, 1 }, start.Plans); // the plans it had, plus this one: POST replaces the incident's list
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new AgentItemRef(AgentItemKinds.Incident, 1), prompt.Item);
        Assert.Equal(AgentResponsePlanTools.StartSideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("response_plan", null, "Ransomware playbook (#1)"), ("execution", null, "new, started now, with 2 task execution(s)"),
            ("notified_assignees", null, "Isolate the hosts (#11) → Ana (#3)\nRestore from backup (#12) → Ana (#3)")
        }, Lines(prompt));
        // The address is read to check it exists; it is never shown to the user or returned to the agent.
        Assert.DoesNotContain(prompt.Changes, c => (c.After ?? "").Contains("example.test", StringComparison.Ordinal));
        Assert.DoesNotContain("example.test", answer.Body);
        Assert.Equal(("updated", "incident"), ((string?)answer.Data!["outcome"], (string?)answer.Data["item_type"]));
        Assert.Equal(AgentVersions.Incident(f.Incident), (string?)answer.Data["version"]);
        // Never the execution routes themselves (they name another incident and their client misreads the answer).
        await f.Plans.DidNotReceive().CreateExecutionAsync(Arg.Any<IncidentResponsePlanExecution>());
        // T572: the assignee is read by id, never by downloading the whole entity map.
        await f.Entities.Received().GetByIdFromServerAsync(3);
        await f.Entities.DidNotReceive().GetAllFromServerAsync(Arg.Any<bool>());
    }

    public static TheoryData<string, string> StartRefusals() => new()
    {
        { "already_started", AgentToolErrors.Invalid },
        { "not_approved", AgentToolErrors.NotFound },
        { "no_such_plan", AgentToolErrors.NotFound },
        { "no_such_incident", AgentToolErrors.NotFound },
        { "unassigned_task", AgentToolErrors.Invalid },
        { "assignee_without_email", AgentToolErrors.Invalid },
        { "stale_incident", AgentToolErrors.Stale }
    };

    [Theory]
    [MemberData(nameof(StartRefusals))]
    public async Task TestStartRefusesWhatWouldFailOrMisleadBeforeTheUserIsAsked(string refusal, string status)
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor("start_response_plan_execution");
        switch (refusal)
        {
            case "already_started": f.IncidentPlans[1] = new List<int> { 1 }; break;
            case "not_approved": arguments["plan_id"] = 3; break;
            case "no_such_plan": arguments["plan_id"] = 99; break;
            case "no_such_incident": arguments["incident_id"] = 99; break;
            case "unassigned_task": f.TaskOf(12).AssignedToId = 0; break;
            case "assignee_without_email": ((List<EntitiesProperty>)f.Person.EntitiesProperties).RemoveAll(p => p.Type == "email"); break;
            case "stale_incident": f.Incident.Cause = "Changed by someone else"; break;
        }

        var answer = await rig.CallAsync("start_response_plan_execution", arguments);

        Assert.Equal(status, answer.Status);
        Assert.DoesNotContain("example.test", answer.Body);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("revoked")]
    [InlineData("reassigned")]
    [InlineData("linked")]
    public async Task TestStartRefusesAPlanOrIncidentThatChangedWhileTheDialogWasOpen(string change)
    {
        var f = new AgentEditFixtures();
        var late = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                switch (change)
                {
                    case "revoked": f.PlanOf(1).HasBeenApproved = false; break;                  // no longer approved
                    case "reassigned": f.TaskOf(11).AssignedToId = 4; break;                    // someone else is e-mailed
                    case "linked": f.IncidentPlans[1] = new List<int> { 2 }; break;             // the plan list moved
                }
                return Task.FromResult(true);
            }
        };

        var answer = await AgentReadRig.OverAllFixtures(edits: f, prompter: late).CallAsync("start_response_plan_execution");

        Assert.Single(late.WritePrompts);
        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestStartRefusesAPlanWhoseAssigneeIsWithheld()
    {
        // ClassifiedWorld's plan 1: its second task is assigned to the clinic application, which the policy withholds.
        var world = new ClassifiedWorld();
        var incident = world.Incidents.First(i => i.Id == 1);

        var answer = await world.Rig(Approving()).CallAsync("start_response_plan_execution", new JsonObject
        {
            ["incident_id"] = 1, ["version"] = AgentVersions.Incident(incident), ["plan_id"] = 1
        });

        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        world.AssertNothingWritten();
    }

    // ---- the dialog's sentences --------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Localization.resx")]
    [InlineData("Localization.en-US.resx")]
    [InlineData("Localization.pt-BR.resx")]
    public void TestEverySideEffectAndAcknowledgementKeyOfThePlanToolsResolvesIn(string file)
    {
        // A key that resolves nowhere renders as its own name: a dialog that would not say who a start e-mails.
        var values = System.Xml.Linq.XDocument.Load(GUIClient.Tests.Resources.EntityConfigurationSchema.ResourcePath(file)).Root!
            .Elements("data").ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");

        foreach (var key in AgentResponsePlanTools.SideEffectKeys.Concat(AgentResponsePlanTools.AcknowledgementKeys))
            Assert.False(string.IsNullOrWhiteSpace(values.GetValueOrDefault(key)), $"{file} does not declare {key}");
    }
}

internal static class JsonObjectTestExtensions
{
    /// <summary>Applies <paramref name="change"/> to <paramref name="value"/> and returns what it gives (a fluent pipe).</summary>
    public static T Let<T>(this T value, Func<T, T> change) => change(value);
}
