using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using DAL.Enums;
using GUIClient.Agents.ReadTools;
using Model.RiskFlags;

namespace GUIClient.Agents.EditTools;

/// <summary>
/// M108 (T663, S80; amends S67's "withdraw a declaration — no"): <c>retract_risk_flag</c>, the counterpart of
/// <c>declare_risk_flag</c> for the flags no gate and no withholding rests on (<see cref="RetractableFlags"/>). A Gate A condition
/// (1, 2, 3 and 12) is never retracted here — lowering a gate is not an agent's (S67, S80 D5) — nor is the sensitive-data flag
/// (5), which the classification policy withholds a risk by (T362): an agent that cleared it would open to itself what it is
/// kept from. Only a declaration is retracted: what NetRisk derives clears when its basis does.
/// </summary>
public static partial class AgentRiskFlagTools
{
    public const string RetractToolName = "retract_risk_flag";

    /// <summary>The dialog row saying whether the flag stays set: a derived half outlives the declaration.</summary>
    public const string IsSetField = "is_set";

    /// <summary>What a retraction does beyond the flag (<c>RiskFlagsService.WithdrawAsync</c>), shown in the dialog.</summary>
    public const string RetractSideEffectsKey = "AgentRetractRiskFlagSideEffectsMSG";

    /// <summary>
    /// The flags an agent may take back, named one by one so a flag added to the catalogue later is not retractable until
    /// someone decides it is; and never one the catalogue calls a Gate A condition, whatever this list says.
    /// </summary>
    public static IReadOnlyList<RiskFlagCode> RetractableFlags { get; } = new[]
    {
        RiskFlagCode.CriticalProcessContinuity, RiskFlagCode.SystemicSinglePointOfFailure, RiskFlagCode.ThirdPartyConcentration,
        RiskFlagCode.LowProbabilityCatastrophic, RiskFlagCode.EmergingRapidGrowth, RiskFlagCode.HighUncertainty,
        RiskFlagCode.ArtificialIntelligence
    }.Where(code => RiskFlagCatalogue.Find(code) is { NonDiscretionary: false }).ToArray();

    internal static bool IsRetractable(RiskFlagCode code) => RetractableFlags.Contains(code);

    private static IAgentTool Retract(AgentEditServices s) => new AgentEditTool(RetractToolName,
        "Take back the declaration of one flag on one risk — flag is the code get_risk_flags lists, 4 or 6 to 11 — with a written " +
        "reason and the risk's flags_version from get_risk_flags. The counterpart of declare_risk_flag, for the flags no gate " +
        "rests on: a Gate A condition (flags 1, 2, 3 and 12) and the sensitive-data flag (5) are refused and stay with the user. " +
        "Only a declared flag has a declaration to take back; a flag NetRisk derives stays set until its basis clears. The " +
        "reason takes the place of the declaration's note. It needs the management-review permission, which declaring does not. " +
        "The user approves every retraction on screen.",
        AgentWritePermissions.RetractRiskFlag,
        AgentSchema.Object(AgentSchema.Id("risk_id", "The risk id."),
            (FlagsVersionArgument, new JsonObject
            {
                ["type"] = "string", ["maxLength"] = AgentEditLimits.VersionLength,
                ["description"] = "The risk's flags_version from get_risk_flags. A stale one is refused: read again."
            }, true),
            (FlagArgument, new JsonObject
            {
                ["type"] = "integer", ["minimum"] = 1, ["maximum"] = (int)RiskFlagCode.NoLegitimateAcceptance,
                ["description"] = "The flag's code, as get_risk_flags lists it: 4 or 6 to 11."
            }, true),
            Reason("Why the flag no longer applies to this risk; stored in place of the declaration's reason")),
        async (call, args, ct) =>
        {
            var id = args.Id("risk_id");
            var flagsVersion = args.Version(FlagsVersionArgument);
            var code = (RiskFlagCode)(args.OptionalInt(FlagArgument, 1, (int)RiskFlagCode.NoLegitimateAcceptance)
                                      ?? throw AgentRiskReviewTools.Invalid(FlagArgument, "is required"));
            var descriptor = RiskFlagCatalogue.Find(code) ?? throw AgentRiskReviewTools.Invalid(FlagArgument, "is not a flag NetRisk declares");
            var reason = ReasonOf(args);

            // By the flag alone, before the risk is read: nothing about the risk decides it.
            if (!IsRetractable(code))
                throw AgentWorkspaceWrites.RefusedByRule(descriptor.NonDiscretionary
                    ? "This flag is a Gate A condition: an agent may raise a gate and never lowers one. The user withdraws it on the risk's flags."
                    : "This flag decides what an agent may read, so an agent never takes it back. The user withdraws it on the risk's flags.");

            var (risk, _) = await AgentRiskReviewTools.VisibleRiskAsync(call, s, id, ct);
            var state = await s.RiskFlags.GetRiskFlagsAsync(id) ?? throw AgentToolErrors.NoAnswerError();
            if (AgentVersions.RiskFlags(id, state) != flagsVersion) throw AgentEditArgs.Stale("get_risk_flags");
            if (Rows(state).FirstOrDefault(f => f.Code == code) is not { Declared: true } current)
                throw new AgentToolException(AgentToolErrors.Invalid,
                    "This flag is not declared on this risk, so there is no declaration to take back. Nothing was written; a flag " +
                    "NetRisk derives clears only when its basis does.");

            var changes = new List<AgentFieldChange>
            {
                new(FlagArgument, FlagLabel(descriptor), FlagLabel(descriptor)),
                new("declared", "yes", "no"),
                new(IsSetField, "yes", current.Derived ? "yes: NetRisk still derives it" : "no"),
                new("reason", current.DeclaredReason, reason)
            };

            return new AgentEditPlan(new AgentItemRef(AgentItemKinds.Risk, id), AgentRiskReviewTools.Label(risk.Subject), changes,
                "updated",
                async cancellation =>
                {
                    // Only what the user saw: the flags unchanged since the plan was made, on a risk still visible, read now.
                    await AgentEntityTools.FreshClassification(call)
                        .EnsureVisibleAsync(AgentItemLinks.ForRisk(risk), edit: true, cancellation);
                    var fresh = await s.RiskFlags.GetRiskFlagsAsync(id) ?? throw AgentToolErrors.NoAnswerError();
                    if (AgentVersions.RiskFlags(id, fresh) != flagsVersion) throw AgentEditArgs.ChangedSincePrepared("get_risk_flags");
                    var after = await AgentWorkspaceWrites.SendAsync(() => s.RiskFlags.WithdrawAsync(id, code, reason),
                        "A rule of NetRisk's server keeps this declaration.", "get_risk_flags",
                        async () => await s.RiskFlags.GetRiskFlagsAsync(id) is { } now
                                    && Rows(now).FirstOrDefault(f => f.Code == code) is { Declared: false } row
                                    && string.Equals(row.DeclaredReason, reason, StringComparison.Ordinal)
                            ? now
                            : null);
                    return AgentVersions.RiskFlags(id, after);
                }, flagsVersion)
            {
                SideEffectsKey = RetractSideEffectsKey
            };
        }, alwaysConfirms: true);
}
