using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using DAL.Entities;
using DAL.Enums;
using GUIClient.Agents.ReadTools;
using Model.Governance;

namespace GUIClient.Agents.EditTools;

/// <summary>
/// T628 (S80, decided 2026-12-22): <c>cancel_mitigation_task</c>, the mitigation's "delete" cell, in the style of D8's
/// retire. No screen deletes or cancels a task, and D8 forbids a deletion the screen lacks, so the task is never deleted:
/// it is marked Cancelled through the call the risk governance screen saves a task with (PUT /MitigationTasks). A normal
/// write, always confirmed; not a deletion, since nothing goes with it. A completed task is refused: its evidence stands.
/// </summary>
public static class AgentMitigationTaskTools
{
    public const string CancelToolName = "cancel_mitigation_task";

    /// <summary>The one dialog row: the task's status, before and after.</summary>
    public const string StatusField = "mitigation_task_status";

    /// <summary>The dialog line saying what cancelling does and does not do (three <c>Localization*.resx</c>).</summary>
    public const string SideEffectsKey = "AgentCancelMitigationTaskSideEffectsMSG";

    public static IEnumerable<IAgentTool> Edits(AgentEditServices s)
    {
        yield return Cancel(s);
    }

    private static IAgentTool Cancel(AgentEditServices s) => new AgentEditTool(CancelToolName,
        "Cancel one task of a risk's mitigation plan: NetRisk marks it Cancelled and keeps it in the plan, with its title, " +
        "owner, dates and evidence as they are — a task is never deleted. Takes the risk id, the task id and the task's " +
        "'version' from get_risk_mitigation (tasks). A completed task is refused (its completion and evidence stand), as " +
        "is one already cancelled and any task of a closed risk. The user approves every cancellation on screen.",
        AgentWritePermissions.CancelMitigationTask,
        AgentSchema.Object(
            AgentSchema.Id("risk_id", "The risk whose mitigation plan holds the task."),
            AgentSchema.Id("task_id", "The mitigation task to cancel, from get_risk_mitigation (tasks)."),
            (AgentEditArgs.VersionArgument, new JsonObject
            {
                ["type"] = "string", ["maxLength"] = AgentEditLimits.VersionLength,
                ["description"] = "The task's 'version' from get_risk_mitigation (tasks). A stale version is refused: read again."
            }, true)),
        async (call, args, ct) =>
        {
            var riskId = args.Id("risk_id");
            var taskId = args.Id("task_id");
            var version = args.Version();

            var (risk, _) = await AgentRiskReviewTools.VisibleRiskAsync(call, s, riskId, ct);
            if (string.Equals(risk.Status, AgentRiskReviewTools.ClosedStatus, StringComparison.Ordinal))
                throw new AgentToolException(AgentToolErrors.Invalid,
                    "This risk is closed. Nothing was written: a closed risk's plan is part of what it was closed on, and " +
                    "reopening it stays with the user.");
            var task = await TaskAsync(s, riskId, taskId);
            if (AgentVersions.MitigationTask(task) != version) throw AgentEditArgs.Stale("get_risk_mitigation");
            EnsureCancellable(task);

            var changes = new List<AgentFieldChange>
            {
                new(StatusField, StatusName(task.Status), StatusName(MitigationTaskStatus.Cancelled))
            };
            return new AgentEditPlan(new AgentItemRef(AgentItemKinds.Risk, riskId),
                AgentRiskReviewTools.Label(risk.Subject) + " — " + AgentRiskReviewTools.Label(task.Title), changes, "updated",
                async cancellation =>
                {
                    // Only what the user saw: the risk still open and still visible under a classification view of its own
                    // (T658), the task unchanged; the PUT carries the whole task, so it is built from the copy read now,
                    // every other field as it is (null criterion and evidence keep theirs).
                    var register = await s.Risks.GetAllRisksAsync(includeClosed: true) ?? throw AgentToolErrors.NoAnswerError();
                    var riskNow = register.FirstOrDefault(r => r.Id == riskId) ?? throw AgentToolErrors.NotFoundError("risk");
                    await AgentEntityTools.FreshClassification(call)
                        .EnsureVisibleAsync(AgentItemLinks.ForRisk(riskNow), edit: true, cancellation);
                    if (string.Equals(riskNow.Status, AgentRiskReviewTools.ClosedStatus, StringComparison.Ordinal))
                        throw AgentEditArgs.ChangedSincePrepared("get_risk");
                    var fresh = await TaskAsync(s, riskId, taskId);
                    if (AgentVersions.MitigationTask(fresh) != version) throw AgentEditArgs.ChangedSincePrepared("get_risk_mitigation");
                    var saved = await s.Governance.UpdateTaskAsync(new MitigationTaskRequest
                    {
                        Id = fresh.Id, MitigationId = fresh.MitigationId, Title = fresh.Title, Description = fresh.Description,
                        OwnerId = fresh.OwnerId, DueDate = fresh.DueDate, Status = MitigationTaskStatus.Cancelled
                    });
                    return saved is null ? null : AgentVersions.MitigationTask(saved);
                }, version) { MovesVersion = false, SideEffectsKey = SideEffectsKey }; // the risk's record is as it was
        }, alwaysConfirms: true);

    /// <summary>The task, among the risk's own (the screen's list); a failed read fails the call, never "not found".</summary>
    private static async System.Threading.Tasks.Task<MitigationTask> TaskAsync(AgentEditServices s, int riskId, int taskId)
    {
        var tasks = await s.Governance.GetTasksByRiskAsync(riskId) ?? throw AgentToolErrors.NoAnswerError();
        return tasks.FirstOrDefault(t => t.Id == taskId) ?? throw AgentToolErrors.NotFoundError("mitigation task");
    }

    private static void EnsureCancellable(MitigationTask task)
    {
        switch (task.Status)
        {
            case MitigationTaskStatus.Cancelled:
                throw new AgentToolException(AgentToolErrors.Invalid, "This task is already cancelled. Nothing was written.");
            case MitigationTaskStatus.Completed:
                throw new AgentToolException(AgentToolErrors.RefusedByRule,
                    "This task is completed: its completion and evidence stand, and cancelling it would erase when it was " +
                    "completed. Nothing was written; reopening a completed task stays with the user.");
            case MitigationTaskStatus.Open or MitigationTaskStatus.InProgress:
                return;
            default:
                throw new AgentToolException(AgentToolErrors.Invalid,
                    "This task is in a status NetRisk does not cancel from. Nothing was written; ask the user.");
        }
    }

    /// <summary>The status as get_risk_mitigation names it.</summary>
    public static string StatusName(MitigationTaskStatus status) => status switch
    {
        MitigationTaskStatus.Open => "Open",
        MitigationTaskStatus.InProgress => "InProgress",
        MitigationTaskStatus.Completed => "Completed",
        MitigationTaskStatus.Cancelled => "Cancelled",
        _ => "Unknown"
    };
}
