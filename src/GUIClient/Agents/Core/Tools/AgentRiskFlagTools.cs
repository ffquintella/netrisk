using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using DAL.Enums;
using GUIClient.Agents.ReadTools;
using Model.RiskFlags;

namespace GUIClient.Agents.EditTools;

/// <summary>
/// M77 (T499, S67): the gate state of a risk — the eleven mandatory flags, the Gate A condition "no legitimate acceptance"
/// and the review request. An agent reads and explains it (get_risk_flags) and may only ever raise a gate: declare one flag with
/// a written reason (declare_risk_flag) or ask for an out-of-cadence review (request_risk_review). Nothing here withdraws a
/// Gate A condition, re-derives a flag, records a decision, clears a review request or reaches any route that lowers or lifts a
/// gate: those stay with the user (S67 "What an agent may not do to a gate"). M108 (T663) adds the declaration's counterpart
/// for the flags no gate rests on (<c>AgentRiskFlagTools.Retract.cs</c>).
/// </summary>
public static partial class AgentRiskFlagTools
{
    public const string FlagsVersionArgument = "flags_version";
    public const string FlagArgument = "flag";

    /// <summary>A reason: at least this long, so "ok" cannot declare a flag or ask for a review.</summary>
    public const int ReasonMinLength = 10;

    /// <summary>A reason: at most this long (<see cref="RiskFlagCatalogue.MaxReasonLength"/>, the server's own bound).</summary>
    public const int ReasonMaxLength = RiskFlagCatalogue.MaxReasonLength;

    /// <summary>
    /// What declaring a Gate A condition does beyond the flag (RiskFlagsService.RunAsync, DetectOnset, EscalateAsync and
    /// RiskWorkflowService), shown in the confirmation dialog.
    /// </summary>
    public const string GateAFlagSideEffectsKey = "AgentDeclareGateAFlagSideEffectsMSG";

    /// <summary>What declaring any other flag does beyond the flag (RunAsync re-checks the derived halves), shown in the dialog.</summary>
    public const string FlagSideEffectsKey = "AgentDeclareRiskFlagSideEffectsMSG";

    /// <summary>Every side-effect key a gate tool may hand the dialog; each resolves in the three shipped cultures (tested).</summary>
    public static IReadOnlyList<string> SideEffectKeys { get; } =
        new[] { GateAFlagSideEffectsKey, FlagSideEffectsKey, RetractSideEffectsKey };

    public static IEnumerable<IAgentTool> Reads(AgentReadServices s)
    {
        yield return Flags(s);
    }

    public static IEnumerable<IAgentTool> Edits(AgentEditServices s)
    {
        yield return Declare(s);
        yield return Retract(s);
        yield return RequestReview(s);
    }

    // ---- get_risk_flags ------------------------------------------------------------------------------------------------

    // GET /Risks and GET /RiskFlags/Risks/{id} (RiskFlagsController.ReadPolicy = RequireRiskmanagement), mirrored exactly; a
    // read, so the third line may read it. GET /RiskFlags/Risks/{id} reads the stored state and never re-derives (GetAsync).
    private static IAgentTool Flags(AgentReadServices s) => new AgentReadTool<AgentRiskFlags>("get_risk_flags",
        "The gate state of one risk: its eleven mandatory flags and the Gate A condition 'no legitimate acceptance' (code " +
        "12), each with whether it is set and why — declared by a person (their note and when; once a declaration is " +
        "withdrawn the note is why) and/or derived by NetRisk (its basis) — and whether it is a Gate A condition; whether " +
        "Gate A holds now (it blocks accepting, renewing, closing and deleting the risk); the decision in force; and the " +
        "risk's flags_version, which declare_risk_flag and retract_risk_flag take. Reading re-derives nothing.",
        AgentToolPermission.RoleOrPermission("Administrator", "riskmanagement"),
        AgentSchema.Object(AgentSchema.Id("risk_id", "The risk id.")),
        async (call, args, ct) =>
        {
            var id = args.Id("risk_id");
            // IRisksService has no single-risk read; the register list (closed included) is what get_risk reads.
            var register = await s.Risks.GetAllRisksAsync(includeClosed: true) ?? throw AgentToolErrors.NoAnswerError();
            var risk = register.FirstOrDefault(r => r.Id == id) ?? throw AgentToolErrors.NotFoundError("risk");
            await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForRisk(risk), cancellationToken: ct);
            var state = await s.RiskFlags.GetRiskFlagsAsync(id) ?? throw AgentToolErrors.NoAnswerError();
            return Map(id, state);
        });

    internal static AgentRiskFlags Map(int riskId, RiskFlagsStateDto state)
    {
        var flags = Rows(state).Select(f =>
        {
            var descriptor = RiskFlagCatalogue.Find(f.Code)!;
            return new AgentRiskFlag((int)f.Code, descriptor.Number, AgentReadMap.Title(descriptor.Name) ?? "",
                AgentReadMap.Text(descriptor.Description), Origin(descriptor.Derivation), descriptor.NonDiscretionary, f.IsSet,
                f.Declared, AgentReadMap.Text(f.DeclaredReason), f.DeclaredAt, f.DeclaredById, f.Derived,
                AgentReadMap.Text(f.DerivedBasis), AgentReadMap.Text(f.DerivedNote));
        }).ToList();
        var gate = state.GateA ?? new GateAEvaluationDto();
        var decision = state.CurrentDecision is { } d
            ? new AgentRiskDecisionInForce(Snake(d.Decision.ToString()), Snake(d.Source.ToString()), d.DecidedAt)
            : null;
        return new AgentRiskFlags(riskId, flags,
            new AgentRiskGateA(gate.Holds, (gate.Conditions ?? new List<RiskFlagCode>()).Select(c => (int)c).ToList(),
                AgentReadMap.Text(gate.Explanation)),
            decision, AgentVersions.RiskFlags(riskId, state));
    }

    /// <summary>The flags and the Gate A condition the server returned, the catalogue's only, in code order.</summary>
    private static IEnumerable<RiskFlagStateDto> Rows(RiskFlagsStateDto state) =>
        (state.Flags ?? new List<RiskFlagStateDto>()).Append(state.NoLegitimateAcceptance)
        .Where(f => f is not null && RiskFlagCatalogue.IsDefined(f.Code)).OrderBy(f => (int)f.Code);

    private static string Origin(RiskFlagDerivation derivation) =>
        derivation == RiskFlagDerivation.None ? "declared_only" : Snake(derivation.ToString());

    private static string Snake(string name) => JsonNamingPolicy.SnakeCaseLower.ConvertName(name);

    // ---- declare_risk_flag ---------------------------------------------------------------------------------------------

    private static (string, JsonObject, bool) Reason(string what) => ("reason", new JsonObject
    {
        ["type"] = "string", ["minLength"] = ReasonMinLength, ["maxLength"] = ReasonMaxLength,
        ["description"] = what + $" ({ReasonMinLength} to 1,000 characters, at most {AgentEditLimits.MaxLines} lines). " +
                          AgentEditToolCatalog.StoredAsUserText
    }, true);

    private static IAgentTool Declare(AgentEditServices s) => new AgentEditTool("declare_risk_flag",
        "Declare one flag on one risk — flag is the code get_risk_flags lists: 1 to 11, or 12 for the Gate A condition " +
        "'no legitimate acceptance' — with a written reason and the risk's flags_version from get_risk_flags. A declaration " +
        "only adds a condition: withdrawing a Gate A condition, re-deriving the derived flags and recording a decision are " +
        "not offered to an agent (retract_risk_flag takes back the flags no gate rests on). A flag already declared is refused. A Gate A condition (flags 1, 2, 3 and 12) blocks accepting, renewing, " +
        "closing and deleting the risk until someone other than its submitter, owner or manager withdraws it, and when Gate " +
        "A did not hold before NetRisk records an 'act immediately' decision, marks the risk for review and notifies; the " +
        "dialog says so. The user approves every declaration on screen.",
        AgentWritePermissions.DeclareRiskFlag,
        AgentSchema.Object(AgentSchema.Id("risk_id", "The risk id."),
            (FlagsVersionArgument, new JsonObject
            {
                ["type"] = "string", ["maxLength"] = AgentEditLimits.VersionLength,
                ["description"] = "The risk's flags_version from get_risk_flags. A stale one is refused: read again."
            }, true),
            (FlagArgument, new JsonObject
            {
                ["type"] = "integer", ["minimum"] = 1, ["maximum"] = (int)RiskFlagCode.NoLegitimateAcceptance,
                ["description"] = "The flag's code, as get_risk_flags lists it."
            }, true),
            Reason("Why the flag applies to this risk; stored as the declaration's reason")),
        async (call, args, ct) =>
        {
            var id = args.Id("risk_id");
            var flagsVersion = args.Version(FlagsVersionArgument);
            var code = (RiskFlagCode)(args.OptionalInt(FlagArgument, 1, (int)RiskFlagCode.NoLegitimateAcceptance)
                                      ?? throw AgentRiskReviewTools.Invalid(FlagArgument, "is required"));
            var descriptor = RiskFlagCatalogue.Find(code) ?? throw AgentRiskReviewTools.Invalid(FlagArgument, "is not a flag NetRisk declares");
            var reason = ReasonOf(args);

            var (risk, _) = await AgentRiskReviewTools.VisibleRiskAsync(call, s, id, ct);
            var state = await s.RiskFlags.GetRiskFlagsAsync(id) ?? throw AgentToolErrors.NoAnswerError();
            if (AgentVersions.RiskFlags(id, state) != flagsVersion) throw AgentEditArgs.Stale("get_risk_flags");
            var current = Rows(state).FirstOrDefault(f => f.Code == code);
            if (current is { Declared: true })
                throw new AgentToolException(AgentToolErrors.Invalid,
                    "This flag is already declared on this risk. Nothing was written; changing its reason means withdrawing " +
                    "it first, which " + (IsRetractable(code) ? "retract_risk_flag does." : "stays with the user."));

            var changes = new List<AgentFieldChange>
            {
                new(FlagArgument, null, FlagLabel(descriptor)),
                new("declared", "no", "yes"),
                new("reason", null, reason)
            };
            // RiskFlagsService.DetectOnset: Gate A false before the declaration and true after records the automatic decision
            // and marks the risk for review in the same save. Shown, so the user approves what NetRisk will do.
            if (descriptor.NonDiscretionary && state.GateA?.Holds != true)
            {
                changes.Add(new AgentFieldChange("gate_a", "does not hold", "holds"));
                if (!risk.ReviewRequested) changes.Add(new AgentFieldChange("review_requested", "no", "yes"));
            }

            return new AgentEditPlan(new AgentItemRef(AgentItemKinds.Risk, id), AgentRiskReviewTools.Label(risk.Subject), changes,
                "updated",
                async _ =>
                {
                    // Review M63 #2: the flags as they are now, unchanged since the plan was made.
                    var fresh = await s.RiskFlags.GetRiskFlagsAsync(id) ?? throw AgentToolErrors.NoAnswerError();
                    if (AgentVersions.RiskFlags(id, fresh) != flagsVersion) throw AgentEditArgs.ChangedSincePrepared("get_risk_flags");
                    var after = await s.RiskFlags.DeclareAsync(id, code, reason);
                    return after is null ? null : AgentVersions.RiskFlags(id, after);
                }, flagsVersion)
            {
                SideEffectsKey = descriptor.NonDiscretionary ? GateAFlagSideEffectsKey : FlagSideEffectsKey
            };
        }, alwaysConfirms: true);

    private static string FlagLabel(RiskFlagDescriptor descriptor) =>
        ((int)descriptor.Code).ToString(CultureInfo.InvariantCulture) + " " + descriptor.Name +
        (descriptor.NonDiscretionary ? " (Gate A condition)" : "");

    private static string ReasonOf(AgentEditArgs args)
    {
        var reason = args.Text("reason", ReasonMaxLength, required: true)!;
        if (reason.Length < ReasonMinLength)
            throw AgentRiskReviewTools.Invalid("reason", $"must be at least {ReasonMinLength} characters");
        return reason;
    }

    // ---- request_risk_review -------------------------------------------------------------------------------------------

    private static IAgentTool RequestReview(AgentEditServices s) => new AgentEditTool("request_risk_review",
        "Ask for an out-of-cadence management review of one risk, with a written reason and the risk's 'version' from " +
        "get_risk. A risk already waiting for a review is left as it is (NetRisk keeps the first reason). Only a management " +
        "review clears the request; no agent tool does. The user approves every request on screen.",
        AgentWritePermissions.RequestRiskReview,
        AgentSchema.Object(AgentSchema.Id("risk_id", "The risk id."),
            (AgentEditArgs.VersionArgument, new JsonObject
            {
                ["type"] = "string", ["maxLength"] = AgentEditLimits.VersionLength,
                ["description"] = "The risk's 'version' from get_risk. A stale version is refused: read again."
            }, true),
            Reason("Why the risk needs a review now; stored as the request's reason")),
        async (call, args, ct) =>
        {
            var id = args.Id("risk_id");
            var version = args.Version();
            var reason = ReasonOf(args);

            var (risk, _) = await AgentRiskReviewTools.VisibleRiskAsync(call, s, id, ct);
            if (await AgentRiskReads.VersionAsync(s.Risks, risk) != version) throw AgentEditArgs.Stale("get_risk");

            // Already flagged: the server keeps the first reason and timestamp (RisksService.RequestReviewAsync), so there is
            // nothing to change and nothing to ask.
            var changes = risk.ReviewRequested
                ? new List<AgentFieldChange>()
                : new List<AgentFieldChange> { new("review_requested", "no", "yes"), new("reason", null, reason) };

            return new AgentEditPlan(new AgentItemRef(AgentItemKinds.Risk, id), AgentRiskReviewTools.Label(risk.Subject), changes,
                "updated",
                async _ =>
                {
                    await AgentRiskReviewTools.UnchangedSinceAsync(s, id, version);
                    await s.Governance.RequestReviewAsync(id, reason);
                    return await AgentRiskReviewTools.TryVersion(s, id);
                }, version);
        }, alwaysConfirms: true);
}
