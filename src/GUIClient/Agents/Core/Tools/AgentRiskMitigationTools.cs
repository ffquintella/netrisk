using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using GUIClient.Agents.ReadTools;
using Model.DTO;
using Model.Exceptions;
using Model.Risks;

namespace GUIClient.Agents.EditTools;

/// <summary>
/// M77 (T498, S67): a risk's mitigation plan. Reads list_risk_mitigation_options; writes plan_risk_mitigation (a risk that
/// has none) and update_risk_mitigation (the descriptive and planning fields of the one it has). Both always confirm, run
/// under a read-write lease, refuse a stale version at prepare and again at the write, refuse every withheld risk (T362),
/// take strategy, effort and cost only from NetRisk's lists and show every field by name. Neither touches a closed risk,
/// the mitigation's owner after it exists or its teams or files, and neither ever raises its progress (see
/// <see cref="ProgressRaisesNoGate"/>): those stay with the user.
/// </summary>
public static class AgentRiskMitigationTools
{
    /// <summary>
    /// S67 D4: an agent never raises a mitigation's progress. NetRisk derives the residual score from it — residual =
    /// inherent × (1 − progress) (<c>MitigationPercentResidualStrategy.EffectiveMitigation</c>, applied by
    /// <c>RiskCalculationService.CalculateResidualRiskAsync</c>) — and the residual is what the risk appetite's ceiling and
    /// dual-approval threshold read (<c>RiskWorkflowService</c>, <c>RiskAcceptancesService</c>). Raising progress could turn
    /// a refused acceptance into one allowed, or one needing a second approver into one that does not; at 100 it also drops
    /// close_risk's open-work acknowledgement. So a plan starts at 0 and an update may only keep or lower the progress.
    /// </summary>
    public const string ProgressRaisesNoGate =
        "Nothing was written: an agent never raises a mitigation's progress. NetRisk derives the risk's residual score from " +
        "it (residual = inherent x (1 - progress)), and the risk appetite's ceiling and dual-approval threshold for accepting " +
        "the risk read that residual, so recording progress stays with the user in NetRisk's desktop mitigation screen.";

    /// <summary>The only progress a new plan may carry (S67 D4).</summary>
    public const int PlanPercent = 0;

    /// <summary>The planned dates an agent may write.</summary>
    public static readonly DateOnly EarliestPlanningDate = new(2000, 1, 1);
    public static readonly DateOnly LatestPlanningDate = new(2100, 12, 31);

    public const string StrategyArgument = "strategy_id";
    public const string EffortArgument = "effort_id";
    public const string CostArgument = "cost_id";
    public const string PlanningDateArgument = "planning_date";
    public const string PercentArgument = "percent_complete";

    /// <summary>The descriptive fields, by argument name — the same names the dialog shows.</summary>
    public static readonly IReadOnlyList<string> TextArguments =
        new[] { "current_solution", "security_requirements", "security_recommendations" };

    /// <summary>The risk statuses a plan may be added to; Closed and anything NetRisk does not know are refused.</summary>
    public static readonly IReadOnlySet<string> PlannableStatuses = new HashSet<string>(StringComparer.Ordinal)
    {
        RiskHelper.GetRiskStatusName(RiskStatus.New), RiskHelper.GetRiskStatusName(RiskStatus.MitigationPlanned),
        RiskHelper.GetRiskStatusName(RiskStatus.ManagementReview)
    };

    /// <summary>What MitigationsService.Create sets the risk's status to, whatever it was (shown as a line of the dialog).</summary>
    public static readonly string PlannedStatus = RiskHelper.GetRiskStatusName(RiskStatus.MitigationPlanned);

    public static IEnumerable<IAgentTool> Reads(AgentReadServices s)
    {
        yield return Options(s);
    }

    public static IEnumerable<IAgentTool> Edits(AgentEditServices s)
    {
        yield return Plan(s);
        yield return Update(s);
    }

    // ---- list_risk_mitigation_options ----------------------------------------------------------------------------------

    // GET /Mitigations/Strategies, /Efforts and /Costs: the class's RequireMitigation with RequireValidUser on each action,
    // mirrored exactly; a read, so the third line may read it.
    private static IAgentTool Options(AgentReadServices s) => new AgentReadTool<AgentRiskMitigationOptions>(
        "list_risk_mitigation_options",
        "The mitigation strategies, efforts and costs NetRisk offers, by id and name: the ids plan_risk_mitigation and " +
        "update_risk_mitigation take for strategy_id, effort_id and cost_id.",
        AgentWritePermissions.MitigationAudience, AgentSchema.Object(),
        async (_, _, _) =>
        {
            var (strategies, efforts, costs) = await ListsAsync(s.Mitigations);
            return new AgentRiskMitigationOptions(OptionsOf(strategies.Select(x => (x.Value, (string?)x.Name))),
                OptionsOf(efforts.Select(x => (x.Value, (string?)x.Name))), OptionsOf(costs.Select(x => (x.Value, (string?)x.Name))));
        });

    private static List<AgentOption> OptionsOf(IEnumerable<(int Id, string? Name)> items) =>
        items.OrderBy(i => i.Id).Take(AgentResultLimits.MaxNestedItems)
            .Select(i => new AgentOption(i.Id, AgentReadMap.Title(i.Name) ?? "")).ToList();

    // ---- plan_risk_mitigation --------------------------------------------------------------------------------------------

    private static readonly (string, JsonObject, bool) RiskVersionArgument =
        (AgentEditArgs.VersionArgument, new JsonObject
        {
            ["type"] = "string", ["maxLength"] = AgentEditLimits.VersionLength,
            ["description"] = "The risk's 'version' from get_risk. A stale version is refused: read again."
        }, true);

    private static readonly (string, JsonObject, bool) MitigationVersionArgument =
        (AgentEditArgs.VersionArgument, new JsonObject
        {
            ["type"] = "string", ["maxLength"] = AgentEditLimits.VersionLength,
            ["description"] = "The mitigation's 'version' from get_risk_mitigation. A stale version is refused: read again."
        }, true);

    private static (string, JsonObject, bool) Date(bool required) =>
        (PlanningDateArgument, new JsonObject
        {
            // A date, not text: bounded by its pattern (and refused unless exactly yyyy-MM-dd by OptionalDate).
            ["type"] = "string", ["format"] = "date", ["pattern"] = "^[0-9]{4}-[0-9]{2}-[0-9]{2}$",
            ["description"] = "The planned date, written yyyy-MM-dd."
        }, required);

    // S67 D4: progress lowers the residual score the risk appetite gates read, so an agent never raises it.
    private static readonly (string, JsonObject, bool) PlanPercent0 =
        AgentSchema.Int(PercentArgument, PlanPercent, PlanPercent,
            "Only 0 (the default): a new plan starts with no progress. Recording progress lowers the risk's residual score, " +
            "which the risk appetite gates read, so it stays with the user.");

    private static readonly (string, JsonObject, bool) UpdatePercent =
        AgentSchema.Int(PercentArgument, 0, 100,
            "The progress, 0 to 100, at most the current one: an agent may keep or lower it, never raise it. Raising progress " +
            "lowers the risk's residual score, which the risk appetite gates read, so it stays with the user.");

    private static (string, JsonObject, bool)[] Texts(string verb) => TextArguments.Select(name =>
        AgentSchema.Text(name, AgentEditLimits.TextLength,
            verb + " " + name.Replace('_', ' ') + ". " + AgentEditToolCatalog.StoredAsUserText)).ToArray();

    private static IAgentTool Plan(AgentEditServices s) => new AgentEditTool("plan_risk_mitigation",
        "Plan the mitigation of one risk that has none: a strategy, an effort and a cost (ids from " +
        "list_risk_mitigation_options), a planned date (yyyy-MM-dd) and, optionally, the current solution, the security " +
        "requirements and recommendations, with the risk's 'version' from get_risk. It starts with no progress (0): " +
        "recording progress lowers the residual score the risk appetite gates read, so it stays with the user. The " +
        "signed-in user becomes the mitigation's owner, as on the screen. NetRisk itself then sets the risk's status to " +
        "'Mitigation Planned', as it does for the screen; the user sees that line too. A risk that already has a mitigation " +
        "is refused (change it with update_risk_mitigation), and so is a closed risk: reopening stays with the user, as do " +
        "the mitigation's teams and files. The user approves every plan on screen.",
        AgentWritePermissions.PlanMitigation,
        AgentSchema.Object(new[]
        {
            AgentSchema.Id("risk_id", "The risk id."), RiskVersionArgument,
            AgentSchema.Id(StrategyArgument, "A mitigation strategy id from list_risk_mitigation_options."),
            AgentSchema.Id(EffortArgument, "A mitigation effort id from list_risk_mitigation_options."),
            AgentSchema.Id(CostArgument, "A mitigation cost id from list_risk_mitigation_options."),
            Date(required: true), PlanPercent0
        }.Concat(Texts("The")).ToArray()),
        async (call, args, ct) =>
        {
            var id = args.Id("risk_id");
            var version = args.Version();
            var strategyId = args.Id(StrategyArgument);
            var effortId = args.Id(EffortArgument);
            var costId = args.Id(CostArgument);
            var date = args.OptionalDate(PlanningDateArgument, EarliestPlanningDate, LatestPlanningDate)
                       ?? throw AgentRiskReviewTools.Invalid(PlanningDateArgument, "is required");
            // S67 D4: any progress above 0 would lower the residual the appetite gates read; refused, never clipped.
            var percent = args.OptionalInt(PercentArgument, 0, 100) ?? PlanPercent;
            if (percent > PlanPercent) throw new AgentToolException(AgentToolErrors.Invalid, ProgressRaisesNoGate);
            var texts = TextArguments.Select(name => (Field: name, Value: args.Text(name, AgentEditLimits.TextLength,
                allowEmpty: true))).ToList();
            var userId = call.User?.UserId ?? throw new AgentToolException("unavailable", "Nobody is signed in to NetRisk.");

            var (risk, _) = await AgentRiskReviewTools.VisibleRiskAsync(call, s, id, ct);
            if (await AgentRiskReads.VersionAsync(s.Risks, risk) != version) throw AgentEditArgs.Stale("get_risk");
            EnsurePlannable(risk);
            if (await ExistingAsync(s, risk) is not null)
                throw new AgentToolException(AgentToolErrors.Invalid,
                    "This risk already has a mitigation. Nothing was written; read it with get_risk_mitigation and change " +
                    "it with update_risk_mitigation.");

            // EditMitigationViewModel's pickers are these lists; an id that is not on them is refused the same way.
            var (strategies, efforts, costs) = await ListsAsync(s.Mitigations);
            var strategy = strategies.FirstOrDefault(x => x.Value == strategyId) ?? throw AgentToolErrors.NotFoundError("mitigation strategy");
            var effort = efforts.FirstOrDefault(x => x.Value == effortId) ?? throw AgentToolErrors.NotFoundError("mitigation effort");
            var cost = costs.FirstOrDefault(x => x.Value == costId) ?? throw AgentToolErrors.NotFoundError("mitigation cost");

            var changes = new List<AgentFieldChange>
            {
                new("mitigation_strategy", null, AgentRiskReviewTools.Named(strategyId, strategy.Name)),
                new("mitigation_effort", null, AgentRiskReviewTools.Named(effortId, effort.Name)),
                new("mitigation_cost", null, AgentRiskReviewTools.Named(costId, cost.Name)),
                new(PlanningDateArgument, null, DateText(date)),
                new(PercentArgument, null, PercentText(percent)),
                new("mitigation_owner", null, "#" + userId.ToString(CultureInfo.InvariantCulture) + " (" + SessionUserLabel(call) + ")")
            };
            changes.AddRange(texts.Where(t => !string.IsNullOrEmpty(t.Value)).Select(t => new AgentFieldChange(t.Field, null, t.Value)));
            // MitigationsService.Create sets the status itself: shown, never chosen by the agent.
            if (!string.Equals(risk.Status, PlannedStatus, StringComparison.Ordinal))
                changes.Add(new AgentFieldChange("status", AgentRiskReviewTools.Label(risk.Status), PlannedStatus));
            string Text(string field) => texts.First(t => t.Field == field).Value ?? "";

            return new AgentEditPlan(new AgentItemRef(AgentItemKinds.Risk, id), AgentRiskReviewTools.Label(risk.Subject), changes,
                "created",
                async _ =>
                {
                    // Review M63 #2: unchanged since the plan was made (the version covers the status and the mitigation
                    // id), still plannable, and still without a mitigation — legacy rows may lack the id, so read again.
                    var fresh = await AgentRiskReviewTools.UnchangedSinceAsync(s, id, version);
                    if (await ExistingAsync(s, fresh) is not null) throw AgentEditArgs.ChangedSincePrepared("get_risk");
                    var now = DateTime.Now;
                    var created = await Task.Run(() => s.Mitigations.Create(new MitigationDto
                    {
                        RiskId = id, SubmissionDate = now, LastUpdate = now, PlanningStrategy = strategyId,
                        MitigationEffort = effortId, MitigationCost = costId, MitigationOwner = userId, SubmittedBy = userId,
                        PlanningDate = date, MitigationPercent = percent, CurrentSolution = Text("current_solution"),
                        SecurityRequirements = Text("security_requirements"),
                        SecurityRecommendations = Text("security_recommendations")
                    }));
                    if (created is null) throw AgentToolErrors.NoAnswerError();
                    return await AgentRiskReviewTools.TryVersion(s, id);
                }, version);
        }, alwaysConfirms: true);

    /// <summary>Closed, or a status NetRisk does not know, is refused: creating a mitigation would move it to Mitigation Planned.</summary>
    private static void EnsurePlannable(Risk risk)
    {
        if (string.Equals(risk.Status, AgentRiskReviewTools.ClosedStatus, StringComparison.Ordinal))
            throw ClosedRisk();
        if (risk.Status is null || !PlannableStatuses.Contains(risk.Status))
            throw new AgentToolException(AgentToolErrors.Invalid,
                "This risk is in a status NetRisk does not plan mitigations from. Nothing was written; ask the user.");
    }

    private static AgentToolException ClosedRisk() => new(AgentToolErrors.Invalid,
        "This risk is closed. Nothing was written: a closed risk's plan is part of what it was closed on, and reopening it " +
        "stays with the user.");

    // ---- update_risk_mitigation ------------------------------------------------------------------------------------------

    private static IAgentTool Update(AgentEditServices s) => new AgentEditTool("update_risk_mitigation",
        "Change the mitigation plan of one risk: its strategy, effort or cost (ids from list_risk_mitigation_options), the " +
        "planned date (yyyy-MM-dd), the current solution, the security requirements and recommendations, and the progress " +
        "— kept or lowered only, never raised. Send at least one, with the 'version' get_risk_mitigation returned. The risk " +
        "itself, its status, the mitigation's owner, teams and files are not changed; raising progress (it lowers the " +
        "residual score the risk appetite gates read) and any change to a closed risk's plan stay with the user. The user " +
        "approves every change on screen, shown by name.",
        AgentWritePermissions.UpdateMitigation,
        AgentSchema.Object(new[]
        {
            AgentSchema.Id("risk_id", "The risk id."), MitigationVersionArgument,
            AgentSchema.OptionalId(StrategyArgument, "A mitigation strategy id from list_risk_mitigation_options."),
            AgentSchema.OptionalId(EffortArgument, "A mitigation effort id from list_risk_mitigation_options."),
            AgentSchema.OptionalId(CostArgument, "A mitigation cost id from list_risk_mitigation_options."),
            Date(required: false), UpdatePercent
        }.Concat(Texts("New")).ToArray()),
        async (call, args, ct) =>
        {
            var id = args.Id("risk_id");
            var version = args.Version();
            var strategyId = args.OptionalId(StrategyArgument);
            var effortId = args.OptionalId(EffortArgument);
            var costId = args.OptionalId(CostArgument);
            var date = args.OptionalDate(PlanningDateArgument, EarliestPlanningDate, LatestPlanningDate);
            var percent = args.OptionalInt(PercentArgument, 0, 100);
            var texts = TextArguments.Select(name => (Field: name, Value: args.Text(name, AgentEditLimits.TextLength,
                allowEmpty: true))).ToList();
            if (strategyId is null && effortId is null && costId is null && date is null && percent is null &&
                texts.All(t => t.Value is null))
                throw new AgentToolException(AgentToolErrors.Invalid, "No field to change was given. Nothing was written.");

            var (risk, _) = await AgentRiskReviewTools.VisibleRiskAsync(call, s, id, ct);
            if (string.Equals(risk.Status, AgentRiskReviewTools.ClosedStatus, StringComparison.Ordinal)) throw ClosedRisk();
            var mitigation = await ExistingAsync(s, risk) ?? throw NoMitigation();
            if (AgentVersions.Mitigation(mitigation) != version) throw AgentEditArgs.Stale("get_risk_mitigation");
            // S67 D4: keep or lower, never raise. The version covers the progress, so the write cannot see a lower one.
            if (percent > mitigation.MitigationPercent) throw new AgentToolException(AgentToolErrors.Invalid, ProgressRaisesNoGate);

            var changes = new List<AgentFieldChange>();
            if (strategyId is not null || effortId is not null || costId is not null)
            {
                var (strategies, efforts, costs) = await ListsAsync(s.Mitigations);
                if (strategyId is { } st)
                {
                    var after = strategies.FirstOrDefault(x => x.Value == st) ?? throw AgentToolErrors.NotFoundError("mitigation strategy");
                    if (mitigation.PlanningStrategy != st)
                        changes.Add(new AgentFieldChange("mitigation_strategy", AgentRiskReviewTools.Named(mitigation.PlanningStrategy,
                            strategies.FirstOrDefault(x => x.Value == mitigation.PlanningStrategy)?.Name),
                            AgentRiskReviewTools.Named(st, after.Name)));
                }
                if (effortId is { } ef)
                {
                    var after = efforts.FirstOrDefault(x => x.Value == ef) ?? throw AgentToolErrors.NotFoundError("mitigation effort");
                    if (mitigation.MitigationEffort != ef)
                        changes.Add(new AgentFieldChange("mitigation_effort", AgentRiskReviewTools.Named(mitigation.MitigationEffort,
                            efforts.FirstOrDefault(x => x.Value == mitigation.MitigationEffort)?.Name),
                            AgentRiskReviewTools.Named(ef, after.Name)));
                }
                if (costId is { } co)
                {
                    var after = costs.FirstOrDefault(x => x.Value == co) ?? throw AgentToolErrors.NotFoundError("mitigation cost");
                    if (mitigation.MitigationCost != co)
                        changes.Add(new AgentFieldChange("mitigation_cost", AgentRiskReviewTools.Named(mitigation.MitigationCost,
                            costs.FirstOrDefault(x => x.Value == mitigation.MitigationCost)?.Name),
                            AgentRiskReviewTools.Named(co, after.Name)));
                }
            }
            if (date is { } d && d != mitigation.PlanningDate)
                changes.Add(new AgentFieldChange(PlanningDateArgument, DateText(mitigation.PlanningDate), DateText(d)));
            if (percent is { } p && p != mitigation.MitigationPercent)
                changes.Add(new AgentFieldChange(PercentArgument, PercentText(mitigation.MitigationPercent), PercentText(p)));
            foreach (var (field, value) in texts.Where(t => t.Value is not null))
            {
                var before = Current(mitigation, field);
                if (!string.Equals(before ?? "", value, StringComparison.Ordinal)) changes.Add(new AgentFieldChange(field, before, value));
            }

            return new AgentEditPlan(new AgentItemRef(AgentItemKinds.Risk, id), AgentRiskReviewTools.Label(risk.Subject), changes,
                "updated",
                async _ =>
                {
                    // Review M63 #2: the PUT carries the whole record, so it is built from a copy read now, and only if
                    // nobody changed the mitigation, or closed the risk, while the dialog was open.
                    var register = await s.Risks.GetAllRisksAsync(includeClosed: true) ?? throw AgentToolErrors.NoAnswerError();
                    var riskNow = register.FirstOrDefault(r => r.Id == id) ?? throw AgentToolErrors.NotFoundError("risk");
                    if (string.Equals(riskNow.Status, AgentRiskReviewTools.ClosedStatus, StringComparison.Ordinal))
                        throw AgentEditArgs.ChangedSincePrepared("get_risk");
                    var fresh = await ExistingAsync(s, riskNow);
                    if (fresh is null || AgentVersions.Mitigation(fresh) != version)
                        throw AgentEditArgs.ChangedSincePrepared("get_risk_mitigation");
                    var dto = Dto(fresh);
                    if (strategyId is { } newStrategy) dto.PlanningStrategy = newStrategy;
                    if (effortId is { } newEffort) dto.MitigationEffort = newEffort;
                    if (costId is { } newCost) dto.MitigationCost = newCost;
                    if (date is { } newDate) dto.PlanningDate = newDate;
                    if (percent is { } newPercent) dto.MitigationPercent = newPercent;
                    foreach (var text in texts.Where(t => t.Value is not null)) Set(dto, text.Field, text.Value!);
                    dto.LastUpdate = DateTime.Now;
                    await Task.Run(() => s.Mitigations.Save(dto));
                    return await TryMitigationVersionAsync(s, riskNow);
                }, version) { MovesVersion = false }; // the risk's own record, and so its version, are as they were
        }, alwaysConfirms: true);

    private static AgentToolException NoMitigation() => new(AgentToolErrors.NotFound,
        "This risk has no mitigation to change. Nothing was written; plan one with plan_risk_mitigation.");

    /// <summary>
    /// The mitigation as the strict read answers it: null only when the server says the risk has none (404). Any other
    /// failure — and a risk naming a mitigation the server then says does not exist — is "could not tell", never "none".
    /// </summary>
    private static async Task<Mitigation?> ExistingAsync(AgentEditServices s, Risk risk)
    {
        Mitigation? mitigation;
        try
        {
            mitigation = await s.Mitigations.GetByRiskIdOrThrowAsync(risk.Id);
        }
        catch (RestComunicationException)
        {
            throw CouldNotTell();
        }
        if (mitigation is null && risk.MitigationId is not null) throw CouldNotTell();
        return mitigation;
    }

    private static AgentToolException CouldNotTell() => new(AgentToolErrors.NoAnswer,
        "NetRisk could not tell whether this risk has a mitigation, so an agent does not write one. Nothing was written.");

    private static async Task<string?> TryMitigationVersionAsync(AgentEditServices s, Risk risk)
    {
        try
        {
            return await s.Mitigations.GetByRiskIdOrThrowAsync(risk.Id) is { } after ? AgentVersions.Mitigation(after) : null;
        }
        catch (Exception)
        {
            return null; // the write landed; only its read-back failed
        }
    }

    private static async Task<(List<PlanningStrategy>, List<MitigationEffort>, List<MitigationCost>)> ListsAsync(
        IMitigationService mitigations) =>
        (await mitigations.GetStrategiesAsync() ?? throw AgentToolErrors.NoAnswerError(),
         await mitigations.GetEffortsAsync() ?? throw AgentToolErrors.NoAnswerError(),
         await mitigations.GetCostsAsync() ?? throw AgentToolErrors.NoAnswerError());

    private static MitigationDto Dto(Mitigation m) => new()
    {
        Id = m.Id, RiskId = m.RiskId, SubmissionDate = m.SubmissionDate, LastUpdate = m.LastUpdate,
        PlanningStrategy = m.PlanningStrategy, MitigationEffort = m.MitigationEffort, MitigationCost = m.MitigationCost,
        MitigationOwner = m.MitigationOwner, CurrentSolution = m.CurrentSolution, SecurityRequirements = m.SecurityRequirements,
        SecurityRecommendations = m.SecurityRecommendations, SubmittedBy = m.SubmittedBy, PlanningDate = m.PlanningDate,
        MitigationPercent = m.MitigationPercent
    };

    private static string? Current(Mitigation m, string field) => field switch
    {
        "current_solution" => m.CurrentSolution,
        "security_requirements" => m.SecurityRequirements,
        "security_recommendations" => m.SecurityRecommendations,
        _ => throw new ArgumentOutOfRangeException(nameof(field))
    };

    private static void Set(MitigationDto dto, string field, string value)
    {
        switch (field)
        {
            case "current_solution": dto.CurrentSolution = value; break;
            case "security_requirements": dto.SecurityRequirements = value; break;
            case "security_recommendations": dto.SecurityRecommendations = value; break;
            default: throw new ArgumentOutOfRangeException(nameof(field));
        }
    }

    private static string DateText(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string PercentText(int percent) => percent.ToString(CultureInfo.InvariantCulture) + "%";

    private static string SessionUserLabel(AgentToolCall call) =>
        AgentResultLimits.Clip(call.User?.UserName ?? call.User?.UserAccount, 80) ?? "";
}
