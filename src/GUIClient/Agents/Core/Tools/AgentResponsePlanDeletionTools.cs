using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using GUIClient.Agents.ReadTools;
using Model;
using Model.IncidentResponsePlan;

namespace GUIClient.Agents.EditTools;

/// <summary>
/// T630, T631 (S80 D1–D4): <c>delete_response_plan</c> and <c>delete_response_plan_task</c>, on the deletion contract, over
/// the Risks screen's plan delete and the plan window's task delete. What goes with them — a plan's tasks and executions, a
/// task's dependencies — is counted for the agent (ids, never names) and listed for the user with a box each (the M97
/// policy). A plan a risk points to or an execution is still running on is refused, naming ids only (T630); a risk outside
/// the user's scope is in no register they read, so the server refuses that one after the approval (T658); an attachment
/// NetRisk keeps (a restricting key) refuses either deletion, which would fail. Await the security team and DPO (O4).
/// </summary>
public static class AgentResponsePlanDeletionTools
{
    public const string DeletePlanToolName = "delete_response_plan";
    public const string DeleteTaskToolName = "delete_response_plan_task";

    // Dialog rows. The plan's (AgentHighlightScreens.ResponsePlans names them in the notice); a task's carry the task_ prefix.
    public const string ApprovedField = "approved";
    public const string TasksField = "tasks_deleted";
    public const string ExecutionsField = "executions_deleted";
    public const string TaskNameField = AgentResponsePlanTools.TaskFieldPrefix + "name";
    public const string TaskTypeField = AgentResponsePlanTools.TaskFieldPrefix + "type";
    public const string TaskDependenciesField = AgentResponsePlanTools.TaskFieldPrefix + "dependencies_removed";

    /// <summary>The plan rows the plan window has no control for (the task rows are covered by their prefix).</summary>
    public static IReadOnlyList<string> PlanFields { get; } = new[] { TasksField, ExecutionsField };

    /// <summary>Dialog lines and boxes (three <c>Localization*.resx</c>).</summary>
    public const string PlanSideEffectsKey = "AgentDeleteResponsePlanSideEffectsMSG";
    public const string AckPlanPermanentKey = "AgentAckDeleteResponsePlanPermanentMSG";
    public const string AckPlanApprovedKey = "AgentAckDeleteResponsePlanApprovedMSG";
    public const string AckPlanTasksKey = "AgentAckDeleteResponsePlanTasksMSG";
    public const string AckPlanExecutionsKey = "AgentAckDeleteResponsePlanExecutionsMSG";
    public const string TaskSideEffectsKey = "AgentDeleteResponsePlanTaskSideEffectsMSG";
    public const string AckTaskPermanentKey = "AgentAckDeleteResponsePlanTaskPermanentMSG";
    public const string AckTaskDependenciesKey = "AgentAckDeleteResponsePlanTaskDependenciesMSG";
    public const string AckTaskExecutionsKey = "AgentAckDeleteResponsePlanTaskExecutionsMSG";
    public const string AckTaskApprovedPlanKey = "AgentAckDeleteResponsePlanTaskApprovedPlanMSG";

    public static IReadOnlyList<string> DialogKeys { get; } = new[]
    {
        PlanSideEffectsKey, AckPlanPermanentKey, AckPlanApprovedKey, AckPlanTasksKey, AckPlanExecutionsKey, TaskSideEffectsKey,
        AckTaskPermanentKey, AckTaskDependenciesKey, AckTaskExecutionsKey, AckTaskApprovedPlanKey
    };

    /// <summary>The states an execution ends in; any other means it is still running.</summary>
    public static readonly IReadOnlySet<int> FinishedExecutionStates = new HashSet<int>
    {
        (int)IntStatus.Closed, (int)IntStatus.Stopped, (int)IntStatus.Completed, (int)IntStatus.Failed,
        (int)IntStatus.Cancelled, (int)IntStatus.Done
    };

    public static IEnumerable<IAgentTool> Edits(AgentEditServices s)
    {
        yield return DeletePlan(s);
        yield return DeleteTask(s);
    }

    /// <summary>Whether people approved the plan: the approval flag or the approved status.</summary>
    public static bool IsApproved(IncidentResponsePlan plan) =>
        plan.HasBeenApproved == true || plan.Status == (int)IntStatus.Approved;

    // ---- delete_response_plan (T630) ----------------------------------------------------------------------------------

    private static IAgentTool DeletePlan(AgentEditServices s) =>
        AgentDeletionContract.Tool(new AgentDeletionKind<IncidentResponsePlan, ResponsePlanDependants>
        {
            ToolName = DeletePlanToolName,
            Description =
                "Delete one incident response plan. NetRisk deletes it physically — it cannot be restored — as the Risks " +
                "screen's plan delete does, and with it its tasks, their dependencies and assignee links, its executions with " +
                "every task's record in them, and its links to the incidents that started it; the incidents stay. Takes the " +
                "plan's 'version' and its total_dependants (expected_dependant_count) from get_response_plan: any other count " +
                "is stale. A plan a risk points to, or one with a running execution, is refused naming their ids; so is one " +
                "with attachments, which NetRisk keeps. The user approves every deletion on screen, every time, ticking that it " +
                "is permanent and, when they apply, that an approved plan, its tasks and its executions go.",
            Permission = AgentWritePermissions.DeleteResponsePlan,
            ItemKind = AgentItemKinds.ResponsePlan, Noun = "response plan", IdArgument = "plan_id",
            ReadTool = "get_response_plan",
            ReadAsync = (id, _) => AgentResponsePlanTools.PlanAsync(s.ResponsePlans, id),
            Links = _ => AgentItemLinks.Nothing, Version = AgentVersions.ResponsePlan,
            Label = p => AgentRiskReviewTools.Label(p.Name),
            ExpectedCountArgument = "expected_dependant_count", CountedNoun = "dependant", CountField = "total_dependants",
            ExpectedCountDescription =
                "Required: the plan's total_dependants from get_response_plan — its tasks and its executions, every one of " +
                "which is deleted with it.",
            ReadDependantsAsync = (id, plan, _) => ResponsePlanDependants.ReadAsync(s.ResponsePlans, s.Risks, id, IsApproved(plan)),
            // T362: a task is withheld with its assignee, a risk with its own links: neither is counted nor named.
            DependantLinks = d => d.Tasks.Select(t => AgentItemLinks.ForEntity(t.AssignedToId))
                .Concat(d.Risks.Select(AgentItemLinks.ForRisk)),
            Count = d => d.Total,
            RefuseDependants = Refusal,
            ItemRows = p =>
            [
                AgentDeletionContract.Going("name", p.Name),
                AgentDeletionContract.Going(ApprovedField, IsApproved(p) ? "yes" : "no")
            ],
            DependantRows = d =>
            [
                AgentDeletionContract.Deleted(TasksField, d.TaskIds.Count),
                AgentDeletionContract.Deleted(ExecutionsField, d.ExecutionIds.Count)
            ],
            PermanentAcknowledgementKey = AckPlanPermanentKey,
            DependantAcknowledgements = d =>
            {
                var boxes = new List<string>(3);
                if (d.Approved) boxes.Add(AckPlanApprovedKey);
                if (d.TaskIds.Count > 0) boxes.Add(AckPlanTasksKey);
                if (d.ExecutionIds.Count > 0) boxes.Add(AckPlanExecutionsKey);
                return boxes;
            },
            SideEffectsKey = PlanSideEffectsKey,
            // T658: the register read above is scoped to the user; only the server sees the other risks (409).
            RuleRefusal = "NetRisk refused the deletion: a risk this user has no access to points to this response plan and " +
                          "would lose it. Someone who can see that risk changes its plan first.",
            // Awaited, sent once on the mutating client: a refusal keeps its status.
            DeleteAsync = (id, _) => s.ResponsePlans.DeleteAsync(id)
        });

    /// <summary>T630's refusals, in order: a risk points to the plan, an execution is running, an attachment is kept.</summary>
    private static AgentToolException? Refusal(ResponsePlanDependants d)
    {
        if (d.RiskIds.Count > 0)
            return new AgentToolException(AgentToolErrors.RefusedByRule,
                $"Risk {Ids(d.RiskIds)} points to this response plan. Nothing was written and the user was not asked. The " +
                "plan stays with the user: they delete it from the risk on the Risks screen, or the risk's plan is changed first.");
        if (d.RunningExecutionIds.Count > 0)
            return new AgentToolException(AgentToolErrors.RefusedByRule,
                $"Execution {Ids(d.RunningExecutionIds)} of this response plan is still running. Nothing was written and the " +
                "user was not asked. Retry only once it has ended.");
        if (d.Attachments > 0)
            return new AgentToolException(AgentToolErrors.RefusedByRule,
                $"This response plan or its tasks have {d.Attachments.ToString(CultureInfo.InvariantCulture)} attachment(s), " +
                "which NetRisk keeps: it would refuse the deletion. Nothing was written and the user was not asked.");
        return null;
    }

    // ---- delete_response_plan_task (T631) -----------------------------------------------------------------------------

    /// <summary>A task as the deletion reads it: through its plan, with the plan's tasks and dependency edges.</summary>
    private sealed record TaskItem(IncidentResponsePlan Plan, IncidentResponsePlanTask Task,
        IReadOnlyList<IncidentResponsePlanTask> Tasks, IReadOnlyList<IrpTaskDependency> Edges, string Version);

    private static IAgentTool DeleteTask(AgentEditServices s) =>
        AgentDeletionContract.Tool(new AgentDeletionKind<TaskItem, ResponsePlanTaskDependants>
        {
            ToolName = DeleteTaskToolName,
            Description =
                "Delete one task of an incident response plan. NetRisk deletes it physically — it cannot be restored — as the " +
                "plan window's task delete does, and with it its dependencies in both directions, its assignee links and its " +
                "record in every execution of the plan; the plan and its other tasks stay. Takes the task's 'version' and its " +
                "total_dependants (expected_dependant_count) from list_response_plan_tasks: any other count is stale. A task " +
                "with attachments is refused (NetRisk keeps them). The user approves every deletion on screen, every time, " +
                "ticking that it is permanent and, when they apply, that its dependencies and execution records go and that " +
                "the plan is approved.",
            Permission = AgentWritePermissions.DeleteResponsePlanTask,
            ItemKind = AgentItemKinds.ResponsePlan, Noun = "response plan task", IdArgument = "task_id",
            ParentIdArgument = "plan_id", ParentNoun = "response plan", ChildKind = AgentItemKinds.ResponsePlanTask,
            ReadTool = "list_response_plan_tasks",
            ReadInParentAsync = async (planId, taskId, _) =>
            {
                var plan = await AgentResponsePlanTools.PlanAsync(s.ResponsePlans, planId);
                var (tasks, edges) = await AgentResponsePlanTools.TasksAsync(s.ResponsePlans, planId);
                // The task is found in this plan's own list or it is not found, as the delete route answers it (T658).
                var task = tasks.FirstOrDefault(t => t.Id == taskId) ?? throw AgentToolErrors.NotFoundError("task of this plan");
                return new TaskItem(plan, task, tasks, edges,
                    AgentVersions.ResponsePlanTask(task, AgentResponsePlanTools.DependsOn(edges, taskId)));
            },
            Links = item => AgentItemLinks.ForEntity(item.Task.AssignedToId), Version = item => item.Version,
            Label = item => AgentRiskReviewTools.Label(item.Plan.Name) + " — " + AgentRiskReviewTools.Label(item.Task.Name),
            ExpectedCountArgument = "expected_dependant_count", CountedNoun = "dependant", CountField = "total_dependants",
            ExpectedCountDescription =
                "Required: the task's total_dependants from list_response_plan_tasks — the dependencies between it and other " +
                "tasks, in both directions, every one of which is removed with it.",
            ReadDependantsAsync = (taskId, item, _) =>
                ResponsePlanTaskDependants.ReadAsync(s.ResponsePlans, item.Plan, item.Tasks, item.Edges, taskId),
            // T362: the task at the other end of a dependency is withheld with its assignee; its edge is never counted.
            DependantLinks = d => d.OtherAssigneeIds.Select(id => AgentItemLinks.ForEntity(id)),
            Count = d => d.Total,
            RefuseDependants = d => d.Attachments > 0
                ? new AgentToolException(AgentToolErrors.RefusedByRule,
                    $"This task has {d.Attachments.ToString(CultureInfo.InvariantCulture)} attachment(s), which NetRisk " +
                    "keeps: it would refuse the deletion. Nothing was written and the user was not asked.")
                : null,
            ItemRows = item =>
            [
                AgentDeletionContract.Going(TaskNameField, item.Task.Name),
                AgentDeletionContract.Going(TaskTypeField, item.Task.TaskType)
            ],
            DependantRows = d => [AgentDeletionContract.Deleted(TaskDependenciesField, d.DependencyIds.Count)],
            PermanentAcknowledgementKey = AckTaskPermanentKey,
            DependantAcknowledgements = d =>
            {
                var boxes = new List<string>(3);
                if (d.DependencyIds.Count > 0) boxes.Add(AckTaskDependenciesKey);
                if (d.ExecutionIds.Count > 0) boxes.Add(AckTaskExecutionsKey);
                if (d.PlanApproved) boxes.Add(AckTaskApprovedPlanKey);
                return boxes;
            },
            SideEffectsKey = TaskSideEffectsKey,
            // Awaited, sent once on the mutating client: a refusal keeps its status.
            DeleteInParentAsync = (planId, taskId, _) => s.ResponsePlans.DeleteTaskAsync(planId, taskId)
        });

    private static string Ids(IReadOnlyList<int> ids) =>
        (ids.Count == 1 ? "#" : "s #") + string.Join(", #", AgentDependantIds.Capped(ids)
            .Select(i => i.ToString(CultureInfo.InvariantCulture)));
}

/// <summary>
/// T630: what goes with a response plan (its tasks and executions) and what blocks its deletion (a risk pointing to it, a
/// running execution, an attachment), read with the user's session and compared whole by ids (<see cref="Key"/>).
/// </summary>
public sealed class ResponsePlanDependants : IEquatable<ResponsePlanDependants>
{
    private ResponsePlanDependants(IReadOnlyList<IncidentResponsePlanTask> tasks, IReadOnlyList<int> executionIds,
        IReadOnlyList<int> runningExecutionIds, IReadOnlyList<Risk> risks, int attachments, bool approved)
    {
        (Tasks, ExecutionIds, RunningExecutionIds, Risks, Attachments, Approved) =
            (tasks, executionIds, runningExecutionIds, risks, attachments, approved);
        TaskIds = tasks.Select(t => t.Id).ToList();
        RiskIds = risks.Select(r => r.Id).ToList();
        Key = string.Join(";", AgentDependantIds.Join(TaskIds), AgentDependantIds.Join(ExecutionIds),
            AgentDependantIds.Join(RunningExecutionIds), AgentDependantIds.Join(RiskIds),
            attachments.ToString(CultureInfo.InvariantCulture), approved ? "approved" : "");
    }

    /// <summary>The plan's tasks, by id; each carries its assignee, which the classification policy may withhold.</summary>
    public IReadOnlyList<IncidentResponsePlanTask> Tasks { get; }

    public IReadOnlyList<int> TaskIds { get; }
    public IReadOnlyList<int> ExecutionIds { get; }

    /// <summary>The executions not in an end state (<see cref="AgentResponsePlanDeletionTools.FinishedExecutionStates"/>).</summary>
    public IReadOnlyList<int> RunningExecutionIds { get; }

    /// <summary>The risks whose response plan this is (closed ones included).</summary>
    public IReadOnlyList<Risk> Risks { get; }

    public IReadOnlyList<int> RiskIds { get; }

    /// <summary>The plan's own attachments and its tasks'.</summary>
    public int Attachments { get; }

    /// <summary>Whether the plan is approved (the dialog's box), from the plan read with the rest.</summary>
    public bool Approved { get; }

    public string Key { get; }

    /// <summary>delete_response_plan's expected_dependant_count: every task and every execution.</summary>
    public int Total => TaskIds.Count + ExecutionIds.Count;

    public bool Equals(ResponsePlanDependants? other) => other is not null && string.Equals(Key, other.Key, StringComparison.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as ResponsePlanDependants);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Key);

    /// <summary>For get_response_plan: counts and ids, never a name; only the tasks and risks the user may see.</summary>
    public AgentResponsePlanDependants ToResult(IReadOnlyList<IncidentResponsePlanTask> visibleTasks,
        IReadOnlyList<Risk> visibleRisks)
    {
        var taskIds = visibleTasks.Select(t => t.Id).ToList();
        return new AgentResponsePlanDependants(taskIds.Count + ExecutionIds.Count, taskIds.Count,
            AgentDependantIds.Capped(taskIds), ExecutionIds.Count, AgentDependantIds.Capped(ExecutionIds),
            AgentDependantIds.Capped(RunningExecutionIds), AgentDependantIds.Capped(visibleRisks.Select(r => r.Id).ToList()),
            Attachments);
    }

    /// <summary>Every read fails closed: a failed or refused read fails the call ("could not tell" is never "none").</summary>
    public static async Task<ResponsePlanDependants> ReadAsync(IIncidentResponsePlansService plans, IRisksService risks,
        int planId, bool approved)
    {
        var tasks = await plans.GetTasksByPlanIdAsync(planId) ?? throw AgentToolErrors.NoAnswerError();
        var executions = await plans.GetExecutionsByPlanIdAsync(planId) ?? throw AgentToolErrors.NoAnswerError();
        var register = await risks.GetAllRisksAsync(includeClosed: true) ?? throw AgentToolErrors.NoAnswerError();
        var attachments = (await plans.GetAttachmentsAsync(planId) ?? throw AgentToolErrors.NoAnswerError()).Count;
        foreach (var task in tasks.OrderBy(t => t.Id))
            attachments += (await plans.GetTaskAttachmentsAsync(planId, task.Id) ?? throw AgentToolErrors.NoAnswerError()).Count;

        return new ResponsePlanDependants(tasks.GroupBy(t => t.Id).Select(g => g.First()).OrderBy(t => t.Id).ToList(),
            AgentDependantIds.Sorted(executions.Select(e => e.Id)),
            AgentDependantIds.Sorted(executions
                .Where(e => !AgentResponsePlanDeletionTools.FinishedExecutionStates.Contains(e.Status)).Select(e => e.Id)),
            register.Where(r => r.IncidentResponsePlanId == planId).OrderBy(r => r.Id).ToList(), attachments, approved);
    }
}

/// <summary>
/// T631: what goes with one task of a plan (its dependency edges, both directions) and what the dialog asks about (the plan's
/// executions, its approval), compared whole by ids after the approval (<see cref="Key"/>).
/// </summary>
public sealed class ResponsePlanTaskDependants : IEquatable<ResponsePlanTaskDependants>
{
    private ResponsePlanTaskDependants(IReadOnlyList<int> dependencyIds, IReadOnlyList<int> otherAssigneeIds, int attachments,
        IReadOnlyList<int> executionIds, bool planApproved)
    {
        (DependencyIds, OtherAssigneeIds, Attachments, ExecutionIds, PlanApproved) =
            (dependencyIds, otherAssigneeIds, attachments, executionIds, planApproved);
        Key = string.Join(";", AgentDependantIds.Join(DependencyIds), attachments.ToString(CultureInfo.InvariantCulture),
            AgentDependantIds.Join(ExecutionIds), planApproved ? "approved" : "");
    }

    /// <summary>The dependency edges the task is on, either end (each goes with it).</summary>
    public IReadOnlyList<int> DependencyIds { get; }

    /// <summary>The assignees of the tasks at the other end of those edges, which the classification policy may withhold.</summary>
    public IReadOnlyList<int> OtherAssigneeIds { get; }

    public int Attachments { get; }

    /// <summary>The plan's executions: the task's record in each goes with it.</summary>
    public IReadOnlyList<int> ExecutionIds { get; }

    public bool PlanApproved { get; }

    public string Key { get; }

    /// <summary>delete_response_plan_task's expected_dependant_count: every dependency edge.</summary>
    public int Total => DependencyIds.Count;

    public bool Equals(ResponsePlanTaskDependants? other) =>
        other is not null && string.Equals(Key, other.Key, StringComparison.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as ResponsePlanTaskDependants);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Key);

    /// <summary>The edges touching <paramref name="taskId"/> whose other end is a task in <paramref name="visible"/>.</summary>
    public static int CountVisible(IEnumerable<IrpTaskDependency> edges, int taskId, IReadOnlySet<int> visible) =>
        Touching(edges, taskId).Count(e => visible.Contains(OtherEnd(e, taskId)));

    /// <summary>Every read fails closed: a failed or refused read fails the call ("could not tell" is never "none").</summary>
    public static async Task<ResponsePlanTaskDependants> ReadAsync(IIncidentResponsePlansService plans,
        IncidentResponsePlan plan, IReadOnlyList<IncidentResponsePlanTask> tasks, IReadOnlyList<IrpTaskDependency> edges,
        int taskId)
    {
        var touching = Touching(edges, taskId).ToList();
        // A dependency on a task missing from the plan's list cannot be classified: the call fails closed.
        var others = touching.Select(e => OtherEnd(e, taskId)).Distinct()
            .Select(other => tasks.FirstOrDefault(t => t.Id == other)?.AssignedToId ?? -1).Distinct().OrderBy(i => i).ToList();
        if (others.Contains(-1)) throw AgentToolErrors.NoAnswerError();
        var attachments = await plans.GetTaskAttachmentsAsync(plan.Id, taskId) ?? throw AgentToolErrors.NoAnswerError();
        var executions = await plans.GetExecutionsByPlanIdAsync(plan.Id) ?? throw AgentToolErrors.NoAnswerError();
        return new ResponsePlanTaskDependants(AgentDependantIds.Sorted(touching.Select(e => e.Id)), others, attachments.Count,
            AgentDependantIds.Sorted(executions.Select(e => e.Id)), AgentResponsePlanDeletionTools.IsApproved(plan));
    }

    private static IEnumerable<IrpTaskDependency> Touching(IEnumerable<IrpTaskDependency> edges, int taskId) =>
        edges.Where(e => e.TaskId == taskId || e.DependsOnTaskId == taskId);

    private static int OtherEnd(IrpTaskDependency edge, int taskId) => edge.TaskId == taskId ? edge.DependsOnTaskId : edge.TaskId;
}
