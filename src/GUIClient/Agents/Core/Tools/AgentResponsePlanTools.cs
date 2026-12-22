using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using GUIClient.Agents.ReadTools;
using Microsoft.Extensions.Localization;
using Model.Exceptions;
using Model.IncidentResponsePlan;

namespace GUIClient.Agents.EditTools;

/// <summary>
/// One task of a response plan as list_response_plan_tasks answers it: what update_response_plan_task may change. T631: for
/// a user who may delete tasks, also <see cref="TotalDependants"/> — the dependencies delete_response_plan_task removes with
/// it, either direction, as its expected_dependant_count; else null.
/// </summary>
public sealed record AgentResponsePlanTaskDetail(int Id, string Name, string? Description, string? Notes, int Status,
    int ExecutionOrder, int Priority, string? TaskType, bool? IsOptional, bool? IsParallel, bool? IsSequential,
    TimeSpan? EstimatedDuration, int AssignedToId, string? SuccessCriteria, string? FailureCriteria,
    string? CompletionCriteria, string? VerificationCriteria, string? ConditionToProceed, string? ConditionToSkip,
    IReadOnlyList<int> DependsOn, string Version, int? TotalDependants = null);

/// <summary>A page of a plan's tasks, with the plan's own version (update_response_plan takes it).</summary>
public sealed record AgentResponsePlanTasks(int PlanId, string PlanVersion, AgentPage<AgentResponsePlanTaskDetail> Tasks);

/// <summary>
/// M78 (T501, S55 "Incident response plans through an agent"): one read (list_response_plan_tasks) and five writes — create
/// and update a plan, add and update a task with its dependencies, start an approved plan for an incident. Every write always
/// confirms and checks its version at prepare and at the write. Approvals, task status, task executions and deletes stay
/// with people.
/// </summary>
public static class AgentResponsePlanTools
{
    /// <summary>Every field a task tool names carries this prefix, so the plan's notice can account for them as a family.</summary>
    public const string TaskFieldPrefix = "task_";

    /// <summary>Tasks per page of list_response_plan_tasks: a task carries up to nine texts.</summary>
    public const int TaskPageSize = 10;

    /// <summary>The most dependencies one call adds or removes.</summary>
    public const int MaxDependencies = 10;

    /// <summary>A name: the column is varchar(255) (tasks are also [MaxLength(254)]); refused over this, never cut.</summary>
    public const int NameLength = 254;

    public const int MaxPriority = 100;

    /// <summary>The longest estimated duration an agent may write, in minutes (30 days).</summary>
    public const int MaxDurationMinutes = 43_200;

    public const string CreateSideEffectsKey = "AgentCreateResponsePlanSideEffectsMSG";
    public const string UpdateSideEffectsKey = "AgentUpdateResponsePlanSideEffectsMSG";
    public const string TaskSideEffectsKey = "AgentAddResponsePlanTaskSideEffectsMSG";
    public const string ReassignSideEffectsKey = "AgentReassignResponsePlanTaskSideEffectsMSG";
    public const string StartSideEffectsKey = "AgentStartResponsePlanSideEffectsMSG";

    /// <summary>Ticked by the user before an edit of an approved plan's text can be approved.</summary>
    public const string ApprovedPlanAcknowledgementKey = "AgentAckApprovedResponsePlanMSG";

    /// <summary>Every side-effect key the plan tools hand the dialog; each resolves in the three shipped cultures (tested).</summary>
    public static IReadOnlyList<string> SideEffectKeys { get; } =
        new[] { CreateSideEffectsKey, UpdateSideEffectsKey, TaskSideEffectsKey, ReassignSideEffectsKey, StartSideEffectsKey };

    public static IReadOnlyList<string> AcknowledgementKeys { get; } = new[] { ApprovedPlanAcknowledgementKey };

    /// <summary>The task types the task screen offers (<see cref="IncidentResponsePlanTaskTypes"/>), by stored name.</summary>
    public static IReadOnlyList<string> TaskTypes { get; } =
        IncidentResponsePlanTaskTypes.GetTypes(new StoredNames()).Select(t => t.DbName).ToList();

    /// <summary>The entity types the task screen's assignee picker lists (IncidentResponsePlanTaskViewModel).</summary>
    public static readonly IReadOnlySet<string> AssigneeDefinitions = new HashSet<string>(StringComparer.Ordinal) { "person", "team" };

    public const string AwaitingApproval = "Awaiting approval";

    public static IEnumerable<IAgentTool> Reads(AgentReadServices s)
    {
        yield return Tasks(s);
    }

    public static IEnumerable<IAgentTool> Edits(AgentEditServices s)
    {
        yield return CreatePlan(s);
        yield return UpdatePlan(s);
        yield return AddTask(s);
        yield return UpdateTask(s);
        yield return Start(s);
    }

    // ---- list_response_plan_tasks -------------------------------------------------------------------------------------

    // GET /IncidentResponsePlans/{id}, /{id}/Tasks and /{id}/Dependencies: the class's [PermissionAuthorize(irp)], mirrored.
    // get_response_plan reads its tasks through GET /{id}?includeTasks=true, whose action ignores the flag; this tool reads
    // the tasks route, which answers them.
    private static IAgentTool Tasks(AgentReadServices s) => new AgentReadTool<AgentResponsePlanTasks>(
        "list_response_plan_tasks",
        "The tasks of one incident response plan in execution order, ten per page: each with what " +
        "update_response_plan_task may change, its assignee's entity id, the ids of the tasks it waits on and its own " +
        "'version'; and the plan's 'version', which update_response_plan takes. A task whose assignee the " +
        "data-classification policy withholds is left out and counted. For a user who may delete tasks, each task also " +
        "carries total_dependants — its dependencies in either direction, which delete_response_plan_task takes as " +
        "expected_dependant_count.",
        AgentToolPermission.Granted(AgentReadToolCatalog.ResponsePlansPermission),
        AgentSchema.Object(AgentSchema.Id("plan_id", "The response plan id."),
            AgentSchema.Int("page", 1, AgentResultLimits.MaxPage, "Page number, from 1.")),
        async (call, args, ct) =>
        {
            var id = args.Id("plan_id");
            var page = args.OptionalInt("page", 1, AgentResultLimits.MaxPage) ?? 1;
            var plan = await s.ResponsePlans.GetByIdAsync(id) ?? throw AgentToolErrors.NoAnswerError();
            var (tasks, edges) = await TasksAsync(s.ResponsePlans, id);
            var kept = await call.Classification.KeepAsync(tasks, t => AgentItemLinks.ForEntity(t.AssignedToId), ct);
            var keptIds = kept.Select(t => t.Id).ToHashSet();
            // T631 (S80 D3): delete_response_plan_task's count, for a user who holds its rule; edges to withheld tasks are not counted.
            var deletes = AgentWritePermissions.DeleteResponsePlanTask.IsHeldBy(call.User);
            return new AgentResponsePlanTasks(id, AgentVersions.ResponsePlan(plan),
                AgentPage<AgentResponsePlanTaskDetail>.Of(kept.OrderBy(t => t.ExecutionOrder).ThenBy(t => t.Id), page,
                    TaskPageSize, t => Detail(t, DependsOn(edges, t.Id).Where(keptIds.Contains).ToList(), DependsOn(edges, t.Id))
                        with { TotalDependants = deletes ? ResponsePlanTaskDependants.CountVisible(edges, t.Id, keptIds) : null }));
        });

    private static AgentResponsePlanTaskDetail Detail(IncidentResponsePlanTask t, IReadOnlyList<int> shownDependencies,
        IReadOnlyList<int> allDependencies) =>
        new(t.Id, AgentReadMap.Title(t.Name) ?? "", AgentReadMap.Text(t.Description), AgentReadMap.Text(t.Notes), t.Status,
            t.ExecutionOrder, t.Priority, AgentReadMap.Title(t.TaskType), t.IsOptional, t.IsParallel, t.IsSequential,
            t.EstimatedDuration, t.AssignedToId, AgentReadMap.Text(t.SuccessCriteria), AgentReadMap.Text(t.FailureCriteria),
            AgentReadMap.Text(t.CompletionCriteria), AgentReadMap.Text(t.VerificationCriteria),
            AgentReadMap.Text(t.ConditionToProceed), AgentReadMap.Text(t.ConditionToSkip), shownDependencies,
            AgentVersions.ResponsePlanTask(t, allDependencies));

    // ---- arguments shared by the task tools -----------------------------------------------------------------------

    /// <summary>A task's text arguments: (argument, bound, required on a new task — the task screen's rule).</summary>
    private static readonly (string Argument, int Max, bool Required)[] TaskTexts =
    {
        ("name", NameLength, true), ("description", AgentEditLimits.TextLength, true),
        ("success_criteria", AgentEditLimits.TextLength, true), ("failure_criteria", AgentEditLimits.TextLength, true),
        ("completion_criteria", AgentEditLimits.TextLength, true), ("verification_criteria", AgentEditLimits.TextLength, false),
        ("condition_to_proceed", AgentEditLimits.TextLength, false), ("condition_to_skip", AgentEditLimits.TextLength, false),
        ("notes", AgentEditLimits.TextLength, false)
    };

    private static readonly (string Argument, string Field)[] TaskFlags =
    {
        ("is_optional", "task_optional"), ("is_parallel", "task_parallel"), ("is_sequential", "task_sequential")
    };

    private static (string, JsonObject, bool) Text(string name, int max, string description, bool required = false) =>
        (name, new JsonObject
        {
            ["type"] = "string", ["maxLength"] = max, ["description"] = description + " " + AgentEditToolCatalog.StoredAsUserText
        }, required);

    private static (string, JsonObject, bool) Version(string readTool) =>
        (AgentEditArgs.VersionArgument, new JsonObject
        {
            ["type"] = "string", ["maxLength"] = AgentEditLimits.VersionLength,
            ["description"] = $"The 'version' from {readTool}. A stale version is refused: read again."
        }, true);

    private static (string, JsonObject, bool) IdList(string name, string description) =>
        (name, new JsonObject
        {
            ["type"] = "array", ["minItems"] = 1, ["maxItems"] = MaxDependencies,
            ["items"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1 }, ["description"] = description
        }, false);

    private static IEnumerable<(string, JsonObject, bool)> TaskSchema(bool creating)
    {
        foreach (var (argument, max, required) in TaskTexts)
            yield return Text(argument, max, "The task's " + argument.Replace('_', ' ') + (creating && required ? "; required." : "."),
                creating && required);
        yield return ("task_type", new JsonObject
        {
            ["type"] = "string", ["enum"] = new JsonArray(TaskTypes.Select(t => (JsonNode?)JsonValue.Create(t)).ToArray()),
            ["description"] = "The task type, as the task screen offers it" + (creating ? "; required." : ".")
        }, creating);
        yield return ("estimated_duration_minutes", new JsonObject
        {
            ["type"] = "integer", ["minimum"] = 1, ["maximum"] = MaxDurationMinutes,
            ["description"] = "The estimated duration in minutes" + (creating ? "; required." : ".")
        }, creating);
        yield return AgentSchema.Int("priority", 0, MaxPriority, "The priority, 0 to " + MaxPriority + ".");
        yield return AgentSchema.Flag("is_optional", "Whether the task may be skipped. A task cannot be both optional and parallel.");
        yield return AgentSchema.Flag("is_parallel", "Whether the task runs alongside others. A task cannot be both optional and parallel.");
        yield return AgentSchema.Flag("is_sequential", "Whether the task runs on its own, in order.");
        yield return ("assigned_to_id", new JsonObject
        {
            ["type"] = "integer", ["minimum"] = 1,
            ["description"] = "The person or team entity the task is assigned to (search_entities)" + (creating ? "; required" : "") +
                              ". That entity is e-mailed a report link each time the plan is started for an incident."
        }, creating);
    }

    /// <summary>The task's values as the agent sent them (null where absent), read and screened once.</summary>
    private sealed record TaskValues(Dictionary<string, string?> Texts, string? TaskType, int? DurationMinutes, int? Priority,
        Dictionary<string, bool?> Flags, int? AssigneeId)
    {
        public bool Any => Texts.Values.Any(v => v is not null) || TaskType is not null || DurationMinutes is not null ||
                           Priority is not null || Flags.Values.Any(f => f is not null) || AssigneeId is not null;
    }

    private static TaskValues ReadTask(AgentEditArgs args, bool creating) => new(
        TaskTexts.ToDictionary(t => t.Argument,
            t => args.Text(t.Argument, t.Max, required: creating && t.Required, allowEmpty: !t.Required), StringComparer.Ordinal),
        args.Choice("task_type", TaskTypes)
        ?? (creating ? throw AgentRiskReviewTools.Invalid("task_type", "is required") : (string?)null),
        args.OptionalInt("estimated_duration_minutes", 1, MaxDurationMinutes)
        ?? (creating ? throw AgentRiskReviewTools.Invalid("estimated_duration_minutes", "is required") : (int?)null),
        args.OptionalInt("priority", 0, MaxPriority),
        TaskFlags.ToDictionary(f => f.Argument, f => args.Flag(f.Argument), StringComparer.Ordinal),
        creating ? args.Id("assigned_to_id") : args.OptionalId("assigned_to_id"));

    /// <summary>The server's own rule (IncidentResponsePlansService and the controller): never optional and parallel at once.</summary>
    private static void EnsureNotOptionalAndParallel(bool? optional, bool? parallel)
    {
        if (optional == true && parallel == true)
            throw new AgentToolException(AgentToolErrors.Invalid,
                "A task cannot be both optional and parallel; NetRisk refuses it. Nothing was written.");
    }

    // ---- create_response_plan ------------------------------------------------------------------------------------------

    private static IAgentTool CreatePlan(AgentEditServices s) => new AgentEditTool("create_response_plan",
        "Create one incident response plan for one risk that has none, as the risk screen does: a name and a description " +
        "(both required) and optional notes, with the risk's 'version' from get_risk. NetRisk files the new plan as " +
        "awaiting approval and links it to the risk; it starts with no tasks (add them with add_response_plan_task). " +
        "Approving, reviewing, testing and exercising a plan stay with people. A risk that already has a plan is refused " +
        "(change that plan with update_response_plan, or link another with set_risk_response_plan). The user approves every " +
        "new plan on screen first.",
        AgentWritePermissions.CreateResponsePlan,
        AgentSchema.Object(AgentSchema.Id("risk_id", "The risk the plan is for; it must have no plan yet."), Version("get_risk"),
            Text("name", NameLength, "The plan's name; required.", required: true),
            Text("description", AgentEditLimits.TextLength, "The plan's description; required.", required: true),
            Text("notes", AgentEditLimits.TextLength, "Notes.")),
        async (call, args, ct) =>
        {
            var riskId = args.Id("risk_id");
            var version = args.Version();
            // IncidentResponsePlanViewModel refuses to save without a name and a description.
            var name = args.Text("name", NameLength, required: true)!;
            var description = args.Text("description", AgentEditLimits.TextLength, required: true)!;
            var notes = args.Text("notes", AgentEditLimits.TextLength, allowEmpty: true);
            var userId = call.User?.UserId ?? throw new AgentToolException("unavailable", "Nobody is signed in to NetRisk.");

            var (risk, _) = await AgentRiskReviewTools.VisibleRiskAsync(call, s, riskId, ct);
            if (await AgentRiskReads.VersionAsync(s.Risks, risk) != version) throw AgentEditArgs.Stale("get_risk");
            if (risk.IncidentResponsePlanId is not null)
                throw new AgentToolException(AgentToolErrors.Invalid,
                    "This risk already has a response plan. Nothing was written; change that plan with update_response_plan, " +
                    "or link another one with set_risk_response_plan.");

            var changes = new List<AgentFieldChange> { new("name", null, name), new("description", null, description) };
            if (!string.IsNullOrEmpty(notes)) changes.Add(new AgentFieldChange("notes", null, notes));
            // What IncidentResponsePlansService.CreateAsync sets itself, and the link the risk screen makes: shown, not chosen.
            changes.Add(new AgentFieldChange("status", null, AwaitingApproval));
            changes.Add(new AgentFieldChange("approved", null, "no"));
            changes.Add(new AgentFieldChange("risk", null, AgentRiskReviewTools.Label(risk.Subject) + " (#" + Id(riskId) + ")"));

            return AgentEditPlan.NewItem(AgentItemKinds.ResponsePlan, AgentRiskReviewTools.Label(name), changes, async _ =>
            {
                // Review M63 #2 for a creation: the risk is as the plan was made — still without a plan.
                await AgentRiskReviewTools.UnchangedSinceAsync(s, riskId, version);
                var now = DateTime.Now;
                var created = await s.ResponsePlans.CreateAsync(new IncidentResponsePlan
                {
                    Name = name, Description = description, Notes = Blank(notes), CreationDate = now, LastUpdate = now,
                    CreatedById = userId, UpdatedById = userId, Status = (int)global::Model.IntStatus.New,
                    HasBeenApproved = false, HasBeenExercised = false, HasBeenReviewed = false, HasBeenTested = false,
                    HasBeenUpdated = false
                }) ?? throw AgentToolErrors.NoAnswerError();

                // As the risk screen does, right after the plan: its own call (PATCH /Risks/{id}/IncidentResponsePlan/{planId}).
                var notWritten = new List<string>();
                try
                {
                    await s.Risks.AssociateRiskToIncidentResponsePlanAsync(riskId, created.Id);
                }
                catch (Exception)
                {
                    notWritten.Add("risk");
                }
                // Response plans carry no classification source (T362): a new plan is never withheld.
                return new AgentCreatedItem(created.Id, await TryPlanVersionAsync(s.ResponsePlans, created.Id), false, notWritten);
            }, CreateSideEffectsKey);
        }, createsItems: true);

    // ---- update_response_plan ------------------------------------------------------------------------------------------

    private static IAgentTool UpdatePlan(AgentEditServices s) => new AgentEditTool("update_response_plan",
        "Change the name, description or notes of one incident response plan — at least one — with the plan's 'version' " +
        "from get_response_plan or list_response_plan_tasks. NetRisk marks the plan as updated by the signed-in user. Its " +
        "status, approval, review, test and exercise records, its tasks and the risks linked to it are not changed. When the " +
        "plan is approved its approval stays in place, and the user must tick that fact before approving the change. The " +
        "user approves every change on screen, shown field by field.",
        AgentWritePermissions.ResponsePlan,
        AgentSchema.Object(AgentSchema.Id("plan_id", "The response plan id."),
            Version("get_response_plan or list_response_plan_tasks"),
            Text("name", NameLength, "New name; must not be empty."),
            Text("description", AgentEditLimits.TextLength, "New description; must not be empty."),
            Text("notes", AgentEditLimits.TextLength, "New notes.")),
        async (_, args, _) =>
        {
            var id = args.Id("plan_id");
            var version = args.Version();
            var updates = new (string Field, string? Value, Func<IncidentResponsePlan, string?> Get, Action<IncidentResponsePlan, string> Set)[]
            {
                ("name", args.Text("name", NameLength), p => p.Name, (p, v) => p.Name = v),
                ("description", args.Text("description", AgentEditLimits.TextLength), p => p.Description, (p, v) => p.Description = v),
                ("notes", args.Text("notes", AgentEditLimits.TextLength, allowEmpty: true), p => p.Notes, (p, v) => p.Notes = Blank(v))
            };
            if (updates.All(u => u.Value is null)) throw NothingToChange();

            var plan = await PlanAsync(s.ResponsePlans, id);
            if (AgentVersions.ResponsePlan(plan) != version) throw AgentEditArgs.Stale("get_response_plan");

            var changes = updates.Where(u => u.Value is not null && !string.Equals(u.Get(plan) ?? "", u.Value, StringComparison.Ordinal))
                .Select(u => new AgentFieldChange(u.Field, u.Get(plan), u.Value)).ToList();
            // IncidentResponsePlansService.UpdateAsync sets it on every save: shown, never chosen by the agent.
            if (changes.Count > 0 && plan.HasBeenUpdated != true) changes.Add(new AgentFieldChange("has_been_updated", "no", "yes"));
            var approved = plan.HasBeenApproved == true || plan.Status == (int)global::Model.IntStatus.Approved;

            return new AgentEditPlan(new AgentItemRef(AgentItemKinds.ResponsePlan, id), AgentRiskReviewTools.Label(plan.Name),
                changes, "updated",
                async _ =>
                {
                    // Review M63 #2: the PUT carries the whole record (Adapt onto the stored row), so it is built from a copy
                    // read now, and only if nobody changed the plan while the dialog was open.
                    var fresh = await PlanAsync(s.ResponsePlans, id);
                    if (AgentVersions.ResponsePlan(fresh) != version) throw AgentEditArgs.ChangedSincePrepared("get_response_plan");
                    foreach (var u in updates.Where(u => u.Value is not null)) u.Set(fresh, u.Value!);
                    fresh.LastUpdate = DateTime.Now;
                    if (await s.ResponsePlans.UpdateAsync(fresh) is null) throw AgentToolErrors.NoAnswerError();
                    return await TryPlanVersionAsync(s.ResponsePlans, id);
                }, version)
            {
                SideEffectsKey = UpdateSideEffectsKey,
                AcknowledgementKeys = approved && changes.Count > 0 ? AcknowledgementKeys : Array.Empty<string>()
            };
        }, alwaysConfirms: true);

    // ---- add_response_plan_task ----------------------------------------------------------------------------------------

    private static IAgentTool AddTask(AgentEditServices s) => new AgentEditTool("add_response_plan_task",
        "Add one task to an incident response plan, with what the task screen requires: name, description, success, " +
        "failure and completion criteria, task_type, estimated_duration_minutes and the person or team entity it is " +
        "assigned to (assigned_to_id); optionally the other texts, priority and flags, and up to ten tasks of the same plan " +
        "it waits on (depends_on_task_ids). NetRisk files the task as awaiting approval and sends its task-assigned " +
        "notification naming the assignee. Approving or completing a task stays with people. The user approves every new " +
        "task on screen; read the plan's tasks again with list_response_plan_tasks for the new task's id.",
        AgentWritePermissions.ResponsePlan,
        AgentSchema.Object(new[] { AgentSchema.Id("plan_id", "The response plan id.") }
            .Concat(TaskSchema(creating: true))
            .Append(IdList("depends_on_task_ids", "Tasks of the same plan the new task waits on (ids from list_response_plan_tasks)."))
            .ToArray()),
        async (call, args, ct) =>
        {
            var planId = args.Id("plan_id");
            var values = ReadTask(args, creating: true);
            var dependsOn = args.IdList("depends_on_task_ids", MaxDependencies) ?? Array.Empty<int>();
            EnsureNotOptionalAndParallel(values.Flags["is_optional"], values.Flags["is_parallel"]);
            var userId = call.User?.UserId ?? throw new AgentToolException("unavailable", "Nobody is signed in to NetRisk.");

            var plan = await PlanAsync(s.ResponsePlans, planId);
            var planVersion = AgentVersions.ResponsePlan(plan);
            var (tasks, _) = await TasksAsync(s.ResponsePlans, planId);
            var assignee = await AssigneeAsync(call, s, values.AssigneeId!.Value, ct);
            var targets = await DependencyTargetsAsync(call, tasks, dependsOn, ct);

            var changes = new List<AgentFieldChange>();
            foreach (var (argument, _, _) in TaskTexts)
                if (!string.IsNullOrEmpty(values.Texts[argument]))
                    changes.Add(new AgentFieldChange(TaskFieldPrefix + argument, null, values.Texts[argument]));
            changes.Add(new AgentFieldChange("task_type", null, values.TaskType));
            changes.Add(new AgentFieldChange("task_estimated_duration", null, Minutes(values.DurationMinutes)));
            changes.Add(new AgentFieldChange("task_priority", null, Id(values.Priority ?? 0)));
            foreach (var (argument, field) in TaskFlags)
                if (values.Flags[argument] == true) changes.Add(new AgentFieldChange(field, null, "yes"));
            changes.Add(new AgentFieldChange("task_assignee", null, EntityLabel(assignee)));
            if (targets.Count > 0) changes.Add(new AgentFieldChange("task_depends_on", null, TaskList(targets)));
            // What IncidentResponsePlansService.CreateTaskAsync sets itself: shown, never chosen.
            changes.Add(new AgentFieldChange("task_status", null, AwaitingApproval));

            AgentEditPlan? prepared = null;
            prepared = new AgentEditPlan(new AgentItemRef(AgentItemKinds.ResponsePlan, planId),
                AgentRiskReviewTools.Label(plan.Name) + " — " + AgentRiskReviewTools.Label(values.Texts["name"]), changes, "created",
                async _ =>
                {
                    // Review M63 #2: the plan, and every task the new one waits on, as they were when the dialog opened.
                    if (AgentVersions.ResponsePlan(await PlanAsync(s.ResponsePlans, planId)) != planVersion)
                        throw AgentEditArgs.ChangedSincePrepared("get_response_plan");
                    var (freshTasks, _) = await TasksAsync(s.ResponsePlans, planId);
                    if (dependsOn.Any(d => freshTasks.All(t => t.Id != d)))
                        throw AgentEditArgs.ChangedSincePrepared("list_response_plan_tasks");

                    var now = DateTime.Now;
                    var task = new IncidentResponsePlanTask
                    {
                        PlanId = planId, AssignedToId = values.AssigneeId!.Value, TaskType = values.TaskType,
                        EstimatedDuration = TimeSpan.FromMinutes(values.DurationMinutes!.Value), Priority = values.Priority ?? 0,
                        Status = (int)global::Model.IntStatus.New, CreationDate = now, LastUpdate = now, CreatedById = userId,
                        UpdatedById = userId, IsOptional = values.Flags["is_optional"] ?? false,
                        IsParallel = values.Flags["is_parallel"] ?? false, IsSequential = values.Flags["is_sequential"] ?? false
                    };
                    foreach (var (argument, _, _) in TaskTexts) SetText(task, argument, values.Texts[argument]);
                    var created = await s.ResponsePlans.CreateTaskAsync(task) ?? throw AgentToolErrors.NoAnswerError();

                    // Each dependency is its own POST, after the task exists: one refused leaves the task without the rest.
                    foreach (var dependency in dependsOn)
                    {
                        try
                        {
                            await s.ResponsePlans.AddDependencyAsync(planId, created.Id, dependency);
                        }
                        catch (Exception)
                        {
                            prepared!.ReportNotWritten(new[] { "task_depends_on" });
                            break;
                        }
                    }
                    return null; // the plan's own record is unchanged; the task's version comes from list_response_plan_tasks
                }) { MovesVersion = false, SideEffectsKey = TaskSideEffectsKey };
            return prepared;
        }, alwaysConfirms: true);

    // ---- update_response_plan_task -------------------------------------------------------------------------------------

    private static IAgentTool UpdateTask(AgentEditServices s) => new AgentEditTool("update_response_plan_task",
        "Change one task of an incident response plan, with the task's 'version' from list_response_plan_tasks: any of its " +
        "texts, task_type, estimated_duration_minutes, priority, flags or assignee (assigned_to_id, a person or team " +
        "entity), and the tasks of the same plan it waits on — add_depends_on_task_ids and unlink_depends_on_task_ids, up " +
        "to ten each. A dependency that would close a cycle is refused, as NetRisk refuses it. Send at least one change. " +
        "The task's status, approval, test record and completion stay with people. The user approves every change on " +
        "screen, shown field by field; read the task again for its new version.",
        AgentWritePermissions.ResponsePlan,
        AgentSchema.Object(new[]
            {
                AgentSchema.Id("plan_id", "The response plan id."), AgentSchema.Id("task_id", "The task id (list_response_plan_tasks)."),
                Version("list_response_plan_tasks for this task")
            }
            .Concat(TaskSchema(creating: false))
            .Append(IdList("add_depends_on_task_ids", "Tasks of the same plan this task should also wait on."))
            .Append(IdList("unlink_depends_on_task_ids", "Tasks this task should no longer wait on."))
            .ToArray()),
        async (call, args, ct) =>
        {
            var planId = args.Id("plan_id");
            var taskId = args.Id("task_id");
            var version = args.Version();
            var values = ReadTask(args, creating: false);
            var adds = args.IdList("add_depends_on_task_ids", MaxDependencies) ?? Array.Empty<int>();
            var unlinks = args.IdList("unlink_depends_on_task_ids", MaxDependencies) ?? Array.Empty<int>();
            if (!values.Any && adds.Count == 0 && unlinks.Count == 0) throw NothingToChange();
            if (adds.Intersect(unlinks).Any())
                throw AgentRiskReviewTools.Invalid("unlink_depends_on_task_ids", "names a task also in 'add_depends_on_task_ids'");

            var plan = await PlanAsync(s.ResponsePlans, planId);
            var (tasks, edges) = await TasksAsync(s.ResponsePlans, planId);
            var task = tasks.FirstOrDefault(t => t.Id == taskId) ?? throw AgentToolErrors.NotFoundError("task of this plan");
            // T362: a task is withheld with its assignee, before anything else is compared.
            await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(task.AssignedToId), edit: true, ct);
            var current = DependsOn(edges, taskId);
            if (AgentVersions.ResponsePlanTask(task, current) != version) throw AgentEditArgs.Stale("list_response_plan_tasks");

            EnsureNotOptionalAndParallel(values.Flags["is_optional"] ?? task.IsOptional, values.Flags["is_parallel"] ?? task.IsParallel);
            if (adds.Contains(taskId)) throw Cycle(taskId, taskId);
            var added = await DependencyTargetsAsync(call, tasks, adds, ct);
            var already = adds.FirstOrDefault(a => current.Contains(a));
            if (already > 0)
                throw AgentRiskReviewTools.Invalid("add_depends_on_task_ids", $"names task #{Id(already)}, which this task already waits on");
            var absent = unlinks.FirstOrDefault(u => !current.Contains(u));
            if (absent > 0)
                throw AgentRiskReviewTools.Invalid("unlink_depends_on_task_ids", $"names task #{Id(absent)}, which this task does not wait on");
            // IrpScheduleService.AddDependencyAsync's rule, checked first so a cycle is never put to the user.
            var graph = edges.Where(e => !(e.TaskId == taskId && unlinks.Contains(e.DependsOnTaskId)))
                .GroupBy(e => e.TaskId).ToDictionary(g => g.Key, g => g.Select(e => e.DependsOnTaskId).ToList());
            foreach (var add in adds)
            {
                if (WouldCloseACycle(graph, taskId, add)) throw Cycle(taskId, add);
                if (!graph.TryGetValue(taskId, out var list)) graph[taskId] = list = new List<int>();
                list.Add(add);
            }

            (string? Before, string After)? reassigned = null;
            if (values.AssigneeId is { } assigneeId && assigneeId != task.AssignedToId)
                reassigned = (await EntityLabelOrIdAsync(s, task.AssignedToId), EntityLabel(await AssigneeAsync(call, s, assigneeId, ct)));

            var changes = new List<AgentFieldChange>();
            foreach (var (argument, _, _) in TaskTexts)
                if (values.Texts[argument] is { } text && !string.Equals(GetText(task, argument) ?? "", text, StringComparison.Ordinal))
                    changes.Add(new AgentFieldChange(TaskFieldPrefix + argument, GetText(task, argument), text));
            if (values.TaskType is { } type && !string.Equals(task.TaskType, type, StringComparison.Ordinal))
                changes.Add(new AgentFieldChange("task_type", task.TaskType, type));
            if (values.DurationMinutes is { } minutes && task.EstimatedDuration != TimeSpan.FromMinutes(minutes))
                changes.Add(new AgentFieldChange("task_estimated_duration",
                    task.EstimatedDuration is { } d ? Minutes((int)Math.Round(d.TotalMinutes)) : null, Minutes(minutes)));
            if (values.Priority is { } priority && priority != task.Priority)
                changes.Add(new AgentFieldChange("task_priority", Id(task.Priority), Id(priority)));
            foreach (var (argument, field) in TaskFlags)
            {
                var before = Flag(task, argument) ?? false;
                if (values.Flags[argument] is { } flag && flag != before)
                    changes.Add(new AgentFieldChange(field, before ? "yes" : "no", flag ? "yes" : "no"));
            }
            if (reassigned is { } r) changes.Add(new AgentFieldChange("task_assignee", r.Before, r.After));
            var recordFields = changes.Select(c => c.Field).ToList();
            if (added.Count > 0) changes.Add(new AgentFieldChange("task_depends_on_added", null, TaskList(added)));
            if (unlinks.Count > 0)
                changes.Add(new AgentFieldChange("task_depends_on_removed",
                    TaskList(unlinks.Select(u => tasks.FirstOrDefault(t => t.Id == u) ?? new IncidentResponsePlanTask { Id = u })), null));

            AgentEditPlan? prepared = null;
            prepared = new AgentEditPlan(new AgentItemRef(AgentItemKinds.ResponsePlan, planId),
                AgentRiskReviewTools.Label(plan.Name) + " — " + AgentRiskReviewTools.Label(task.Name), changes, "updated",
                async _ =>
                {
                    // Review M63 #2: the PUT carries the whole task, so it is built from a copy read now, and only if
                    // nobody changed the task or what it waits on while the dialog was open.
                    var (freshTasks, freshEdges) = await TasksAsync(s.ResponsePlans, planId);
                    var fresh = freshTasks.FirstOrDefault(t => t.Id == taskId)
                                ?? throw AgentEditArgs.ChangedSincePrepared("list_response_plan_tasks");
                    if (AgentVersions.ResponsePlanTask(fresh, DependsOn(freshEdges, taskId)) != version)
                        throw AgentEditArgs.ChangedSincePrepared("list_response_plan_tasks");

                    // The fixed order: the task itself, then each dependency added, then each removed. One failing after an
                    // earlier one landed names what did not land (written_partially), never "nothing was written".
                    var steps = new List<(IReadOnlyList<string> Fields, Func<Task> Write)>();
                    if (recordFields.Count > 0)
                        steps.Add((recordFields, async () =>
                        {
                            foreach (var (argument, _, _) in TaskTexts) SetText(fresh, argument, values.Texts[argument]);
                            if (values.TaskType is { } t) fresh.TaskType = t;
                            if (values.DurationMinutes is { } m) fresh.EstimatedDuration = TimeSpan.FromMinutes(m);
                            if (values.Priority is { } p) fresh.Priority = p;
                            if (values.Flags["is_optional"] is { } o) fresh.IsOptional = o;
                            if (values.Flags["is_parallel"] is { } pa) fresh.IsParallel = pa;
                            if (values.Flags["is_sequential"] is { } se) fresh.IsSequential = se;
                            if (values.AssigneeId is { } a) (fresh.AssignedToId, fresh.AssignedTo) = (a, null);
                            (fresh.Plan, fresh.LastUpdate) = (null, DateTime.Now);
                            if (await s.ResponsePlans.UpdateTaskAsync(fresh) is null) throw AgentToolErrors.NoAnswerError();
                        }));
                    foreach (var add in adds)
                        steps.Add((new[] { "task_depends_on_added" }, () => s.ResponsePlans.AddDependencyAsync(planId, taskId, add)));
                    foreach (var unlink in unlinks)
                        steps.Add((new[] { "task_depends_on_removed" }, () => s.ResponsePlans.RemoveDependencyAsync(planId, taskId, unlink)));

                    var landed = false;
                    for (var i = 0; i < steps.Count; i++)
                    {
                        try
                        {
                            await steps[i].Write();
                            landed = true;
                        }
                        catch (RuleBrokenException) when (!landed)
                        {
                            // The server's own cycle check (someone added an edge meanwhile). Its text names tasks: not relayed.
                            throw new AgentToolException(AgentToolErrors.RefusedByRule,
                                "NetRisk refused a dependency of this change: it would create a dependency cycle or names a task " +
                                "outside the plan. Nothing was written; read the tasks again with list_response_plan_tasks.");
                        }
                        catch (Exception) when (landed)
                        {
                            prepared!.ReportNotWritten(steps.Skip(i).SelectMany(step => step.Fields));
                            break;
                        }
                    }
                    return null; // the plan's own record is unchanged; the task's new version comes from list_response_plan_tasks
                }, version) { MovesVersion = false, SideEffectsKey = reassigned is null ? null : ReassignSideEffectsKey };
            return prepared;
        }, alwaysConfirms: true);

    private static AgentToolException Cycle(int taskId, int dependsOn) => new(AgentToolErrors.RefusedByRule,
        $"Task #{Id(taskId)} cannot wait on task #{Id(dependsOn)}: that would create a dependency cycle, which NetRisk " +
        "refuses. Nothing was written.");

    /// <summary>IrpScheduleService.WouldCloseACycle, mirrored: whether <paramref name="dependsOn"/> already reaches the task.</summary>
    internal static bool WouldCloseACycle(IReadOnlyDictionary<int, List<int>> waitsOn, int taskId, int dependsOn)
    {
        var stack = new Stack<int>();
        var seen = new HashSet<int>();
        stack.Push(dependsOn);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (current == taskId) return true;
            if (!seen.Add(current)) continue;
            if (waitsOn.TryGetValue(current, out var predecessors))
                foreach (var predecessor in predecessors) stack.Push(predecessor);
        }
        return false;
    }

    // ---- start_response_plan_execution ---------------------------------------------------------------------------------

    private static IAgentTool Start(AgentEditServices s) => new AgentEditTool("start_response_plan_execution",
        "Start an approved incident response plan for one incident, as the incident screen does: the plan is linked to the " +
        "incident (with the incident's 'version' from get_incident), and NetRisk then starts a new execution of it — one " +
        "task execution per task, a single-use report link e-mailed to each task's assignee, and an alert to the signed-in " +
        "user. A plan already linked to the incident, a plan that is not approved, a task without an assignee and an " +
        "assignee without an e-mail address are refused before the user is asked, because NetRisk would stop midway after " +
        "e-mailing the others. Recording task outcomes, stopping or deleting an execution stay with people. The user " +
        "approves every start on screen, with everyone who will be e-mailed named.",
        AgentWritePermissions.StartResponsePlan,
        AgentSchema.Object(AgentSchema.Id("incident_id", "The incident id."), Version("get_incident"),
            AgentSchema.Id("plan_id", "An approved response plan (search_response_plans).")),
        async (call, args, ct) =>
        {
            var incidentId = args.Id("incident_id");
            var version = args.Version();
            var planId = args.Id("plan_id");

            var incident = await IncidentAsync(s, incidentId);
            await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForIncident(incident), edit: true, ct);
            if (AgentVersions.Incident(incident) != version) throw AgentEditArgs.Stale("get_incident");
            var linked = await s.Incidents.GetIncidentResponsPlanIdsByIdAsync(incidentId) ?? throw AgentToolErrors.NoAnswerError();
            if (linked.Contains(planId))
                throw new AgentToolException(AgentToolErrors.Invalid,
                    "This plan was already started for this incident. Nothing was written; starting it again stays with the user.");
            // The incident screen offers approved plans only (EditIncidentViewModel: GET /IncidentResponsePlans/Approved).
            var plan = (await s.ResponsePlans.GetAllApprovedAsync() ?? throw AgentToolErrors.NoAnswerError())
                       .FirstOrDefault(p => p.Id == planId) ?? throw AgentToolErrors.NotFoundError("approved response plan");
            var (tasks, _) = await TasksAsync(s.ResponsePlans, planId);
            var recipients = await RecipientsAsync(call, s, tasks, ct);

            var changes = new List<AgentFieldChange>
            {
                new("response_plan", null, PlanLabel(plan.Name, planId)),
                new("execution", null, "new, started now, with " + Id(tasks.Count) + " task execution(s)")
            };
            if (recipients.Count > 0)
                changes.Add(new AgentFieldChange("notified_assignees", null, string.Join("\n", recipients.Select(r =>
                    AgentRiskReviewTools.Label(r.Task.Name) + " (#" + Id(r.Task.Id) + ") → " + EntityLabel(r.Assignee)))));
            var fingerprint = Fingerprint(tasks);

            return new AgentEditPlan(new AgentItemRef(AgentItemKinds.Incident, incidentId), AgentRiskReviewTools.Label(incident.Name),
                changes, "updated",
                async _ =>
                {
                    // Review M63 #2: the incident, its plans, the plan's approval and every task and assignee as the user saw them.
                    var fresh = await IncidentAsync(s, incidentId);
                    if (AgentVersions.Incident(fresh) != version) throw AgentEditArgs.ChangedSincePrepared("get_incident");
                    var freshLinked = await s.Incidents.GetIncidentResponsPlanIdsByIdAsync(incidentId)
                                      ?? throw AgentToolErrors.NoAnswerError();
                    if (!freshLinked.OrderBy(x => x).SequenceEqual(linked.OrderBy(x => x)))
                        throw AgentEditArgs.ChangedSincePrepared("get_incident");
                    if ((await s.ResponsePlans.GetAllApprovedAsync() ?? throw AgentToolErrors.NoAnswerError()).All(p => p.Id != planId))
                        throw AgentEditArgs.ChangedSincePrepared("search_response_plans");
                    var (freshTasks, _) = await TasksAsync(s.ResponsePlans, planId);
                    if (Fingerprint(freshTasks) != fingerprint) throw AgentEditArgs.ChangedSincePrepared("list_response_plan_tasks");

                    // POST /Incidents/{id}/IncidentResponsePlans replaces the incident's plan list: every plan it has, plus this
                    // one. IncidentsService starts an execution for the plan that is new to the list, naming this incident.
                    await s.Incidents.AssociateIncidentResponsPlanIdsByIdAsync(incidentId, freshLinked.Append(planId).ToList());
                    return await TryIncidentVersionAsync(s, incidentId);
                }, version) { MovesVersion = false, SideEffectsKey = StartSideEffectsKey }; // the incident's record is unchanged
        }, alwaysConfirms: true);

    /// <summary>
    /// Who will be e-mailed: each task's assignee (IncidentResponsePlansService.CreateTaskExecutionAsync), who must exist, be
    /// visible (T362) and have an e-mail address — without one the server stops midway, after e-mailing the others. The
    /// address itself is never shown or returned.
    /// </summary>
    private static async Task<List<(IncidentResponsePlanTask Task, Entity Assignee)>> RecipientsAsync(AgentToolCall call,
        AgentEditServices s, IReadOnlyList<IncidentResponsePlanTask> tasks, CancellationToken ct)
    {
        var unassigned = tasks.Where(t => t.AssignedToId <= 0).Select(t => "#" + Id(t.Id)).ToList();
        if (unassigned.Count > 0)
            throw new AgentToolException(AgentToolErrors.Invalid,
                $"Task {string.Join(", ", unassigned)} of this plan has no assignee, so NetRisk would stop midway after e-mailing " +
                "the others. Nothing was written; assign it first.");
        var recipients = new List<(IncidentResponsePlanTask, Entity)>();
        if (tasks.Count == 0) return recipients;
        // T572: each assignee read once by id, never the whole entity map.
        var read = new Dictionary<int, Entity?>();
        foreach (var task in tasks.OrderBy(t => t.ExecutionOrder).ThenBy(t => t.Id))
        {
            if (!read.TryGetValue(task.AssignedToId, out var found))
                read[task.AssignedToId] = found = await s.Entities.GetByIdFromServerAsync(task.AssignedToId);
            var assignee = found ?? throw AgentToolErrors.NotFoundError("assignee entity of task #" + Id(task.Id));
            await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(assignee.Id), edit: true, ct);
            if (string.IsNullOrWhiteSpace(assignee.EntitiesProperties?.FirstOrDefault(p => p.Type == "email")?.Value))
                throw new AgentToolException(AgentToolErrors.Invalid,
                    $"The assignee of task #{Id(task.Id)} has no e-mail address in NetRisk, so NetRisk would stop midway after " +
                    "e-mailing the others. Nothing was written; ask the user.");
            recipients.Add((task, assignee));
        }
        return recipients;
    }

    private static string Fingerprint(IEnumerable<IncidentResponsePlanTask> tasks) =>
        string.Join(";", tasks.OrderBy(t => t.Id).Select(t => Id(t.Id) + ":" + Id(t.AssignedToId)));

    private static async Task<Incident> IncidentAsync(AgentEditServices s, int id) =>
        // IIncidentsService has no single-incident read; the list is what the incident screen edits.
        (await s.Incidents.GetAllAsync() ?? throw AgentToolErrors.NoAnswerError()).FirstOrDefault(i => i.Id == id)
        ?? throw AgentToolErrors.NotFoundError("incident");

    private static async Task<string?> TryIncidentVersionAsync(AgentEditServices s, int id)
    {
        try
        {
            return AgentVersions.Incident(await IncidentAsync(s, id));
        }
        catch (Exception)
        {
            return null; // the write landed; only its read-back failed
        }
    }

    // ---- shared ----------------------------------------------------------------------------------------------------

    /// <summary>GET /IncidentResponsePlans/{id}: a missing plan answers not_found, a refused one refused.</summary>
    internal static async Task<IncidentResponsePlan> PlanAsync(IIncidentResponsePlansService plans, int id) =>
        await plans.GetByIdAsync(id) ?? throw AgentToolErrors.NotFoundError("response plan");

    private static async Task<string?> TryPlanVersionAsync(IIncidentResponsePlansService plans, int id)
    {
        try
        {
            return await plans.GetByIdAsync(id) is { } plan ? AgentVersions.ResponsePlan(plan) : null;
        }
        catch (Exception)
        {
            return null; // the write landed; only its read-back failed
        }
    }

    /// <summary>The plan's tasks (GET /{id}/Tasks) and the dependency edges between them (GET /{id}/Dependencies).</summary>
    internal static async Task<(List<IncidentResponsePlanTask> Tasks, List<IrpTaskDependency> Edges)> TasksAsync(
        IIncidentResponsePlansService plans, int planId) =>
        (await plans.GetTasksByPlanIdAsync(planId) ?? throw AgentToolErrors.NoAnswerError(),
         await plans.GetDependenciesAsync(planId) ?? throw AgentToolErrors.NoAnswerError());

    internal static IReadOnlyList<int> DependsOn(IEnumerable<IrpTaskDependency> edges, int taskId) =>
        edges.Where(e => e.TaskId == taskId).Select(e => e.DependsOnTaskId).Distinct().OrderBy(d => d).ToList();

    /// <summary>Each id a task of this plan the user may see (T362: withheld with its assignee), in the order given.</summary>
    private static async Task<List<IncidentResponsePlanTask>> DependencyTargetsAsync(AgentToolCall call,
        IReadOnlyList<IncidentResponsePlanTask> tasks, IReadOnlyList<int> ids, CancellationToken ct)
    {
        var targets = new List<IncidentResponsePlanTask>();
        foreach (var id in ids)
        {
            var target = tasks.FirstOrDefault(t => t.Id == id) ?? throw AgentToolErrors.NotFoundError("task of this plan");
            await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(target.AssignedToId), edit: true, ct);
            targets.Add(target);
        }
        return targets;
    }

    /// <summary>
    /// The assignee the task screen's picker would offer: a person or team entity, read from the API with this session, and
    /// refused when the classification policy withholds it (T362) — before its type is told, so a refusal reveals nothing.
    /// </summary>
    private static async Task<Entity> AssigneeAsync(AgentToolCall call, AgentEditServices s, int id, CancellationToken ct)
    {
        var entity = await s.Entities.GetByIdFromServerAsync(id) ?? throw AgentToolErrors.NotFoundError("person or team entity");
        await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(id), edit: true, ct);
        if (!AssigneeDefinitions.Contains(entity.DefinitionName)) throw AgentToolErrors.NotFoundError("person or team entity");
        return entity;
    }

    private static async Task<string?> EntityLabelOrIdAsync(AgentEditServices s, int id)
    {
        if (id <= 0) return null;
        try
        {
            var entity = await s.Entities.GetByIdFromServerAsync(id);
            return entity is null ? "#" + Id(id) : EntityLabel(entity);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return "#" + Id(id); // the label only; the change does not depend on it
        }
    }

    /// <summary>A person's or team's name for the dialog, the user's own screen; never returned to the agent.</summary>
    private static string EntityLabel(Entity e) =>
        AgentRiskReviewTools.Label(e.EntitiesProperties?.FirstOrDefault(p => p.Type == "name")?.Value) is { Length: > 0 } name
            ? name + " (#" + Id(e.Id) + ")"
            : "#" + Id(e.Id);

    private static string TaskList(IEnumerable<IncidentResponsePlanTask> tasks) =>
        string.Join(", ", tasks.Select(t => AgentRiskReviewTools.Label(t.Name) is { Length: > 0 } n ? n + " (#" + Id(t.Id) + ")" : "#" + Id(t.Id)));

    private static string PlanLabel(string? name, int id) =>
        AgentRiskReviewTools.Label(name) is { Length: > 0 } n ? n + " (#" + Id(id) + ")" : "#" + Id(id);

    private static string? GetText(IncidentResponsePlanTask t, string argument) => argument switch
    {
        "name" => t.Name,
        "description" => t.Description,
        "success_criteria" => t.SuccessCriteria,
        "failure_criteria" => t.FailureCriteria,
        "completion_criteria" => t.CompletionCriteria,
        "verification_criteria" => t.VerificationCriteria,
        "condition_to_proceed" => t.ConditionToProceed,
        "condition_to_skip" => t.ConditionToSkip,
        "notes" => t.Notes,
        _ => throw new ArgumentOutOfRangeException(nameof(argument))
    };

    private static void SetText(IncidentResponsePlanTask t, string argument, string? value)
    {
        if (value is null) return;
        switch (argument)
        {
            case "name": t.Name = value; break;
            case "description": t.Description = value; break;
            case "success_criteria": t.SuccessCriteria = value; break;
            case "failure_criteria": t.FailureCriteria = value; break;
            case "completion_criteria": t.CompletionCriteria = value; break;
            case "verification_criteria": t.VerificationCriteria = Blank(value); break;
            case "condition_to_proceed": t.ConditionToProceed = Blank(value); break;
            case "condition_to_skip": t.ConditionToSkip = Blank(value); break;
            case "notes": t.Notes = Blank(value); break;
            default: throw new ArgumentOutOfRangeException(nameof(argument));
        }
    }

    private static bool? Flag(IncidentResponsePlanTask t, string argument) => argument switch
    {
        "is_optional" => t.IsOptional,
        "is_parallel" => t.IsParallel,
        "is_sequential" => t.IsSequential,
        _ => throw new ArgumentOutOfRangeException(nameof(argument))
    };

    private static string Minutes(int? minutes) => Id(minutes ?? 0) + " min";

    private static string Id(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string? Blank(string? value) => string.IsNullOrEmpty(value) ? null : value;

    private static AgentToolException NothingToChange() =>
        new(AgentToolErrors.Invalid, "No field to change was given. Nothing was written.");

    /// <summary>The task types' stored names: <see cref="IncidentResponsePlanTaskTypes"/> takes a localizer for its labels only.</summary>
    private sealed class StoredNames : IStringLocalizer
    {
        public LocalizedString this[string name] => new(name, name);
        public LocalizedString this[string name, params object[] arguments] => new(name, name);
        public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures) => Array.Empty<LocalizedString>();
    }
}
