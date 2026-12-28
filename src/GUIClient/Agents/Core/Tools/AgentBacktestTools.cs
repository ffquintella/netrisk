using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using GUIClient.Agents.ReadTools;
using Model.DecisionCycle;

namespace GUIClient.Agents.EditTools;

/// <summary>
/// T646 (S80 D1): <c>assess_incident_backtest</c>, the Backtesting section's assessment — which registered risks describe an
/// incident, or that none does. It replaces the earlier answer, as the section does; matches outside the user's scope are
/// kept by the server and only counted here. The incident's own record does not change. Always confirmed.
/// </summary>
public static class AgentBacktestTools
{
    public const string AssessToolName = "assess_incident_backtest";
    private const string ReadTool = "get_incident_backtest";

    /// <summary>What the assessment reports once it lands.</summary>
    public const string Assessed = "assessed";

    /// <summary>Every row of the assessment: the Incidents screen, which does not show it, names them in its notice.</summary>
    public const string FieldPrefix = "backtest ";
    public const string RiskFieldPrefix = FieldPrefix + "risk #";
    public const string NoScenarioField = FieldPrefix + "no_corresponding_scenario";
    public const string NoteField = FieldPrefix + "note";
    public const string HiddenField = FieldPrefix + "matches_outside_your_scope";

    /// <summary>Dialog lines and boxes (three <c>Localization*.resx</c>).</summary>
    public const string SideEffectsKey = "AgentAssessBacktestSideEffectsMSG";
    public const string AckReplacesKey = "AgentAckBacktestReplacesMSG";

    public static IReadOnlyList<string> DialogKeys { get; } = new[] { SideEffectsKey, AckReplacesKey };

    public static IEnumerable<IAgentTool> Edits(AgentEditServices s)
    {
        if (s.Workspace is not { } w) yield break;
        yield return Assess(s, w.DecisionCycle);
    }

    // GET and PUT /Backtesting/Incidents/{incidentId} (RequireRiskmanagement; RequireSubmitRisk).
    private static IAgentTool Assess(AgentEditServices s, IDecisionCycleService cycle) => new AgentEditTool(AssessToolName,
        "Record how one incident or near miss compares with the risk register, as the Backtesting section does: the 1 to 50 " +
        "registered risks that describe it, or no_corresponding_scenario when none does — one or the other. It replaces the " +
        "earlier assessment, which the user must tick when there is one; NetRisk computes from the dates whether the incident " +
        "was foreseen. A note left out stays as it is; an empty one clears it. The user approves every assessment on screen.",
        AgentWritePermissions.RiskRegisterWrite,
        AgentSchema.Object(AgentSchema.Id("incident_id", "The incident or near miss."),
            AgentWorkspaceWrites.Version("backtest", ReadTool),
            AgentWorkspaceWrites.RiskIds("risk_ids", "The registered risks that describe it, from search_risks: the whole list.", required: false),
            AgentSchema.Flag("no_corresponding_scenario", "True when no registered risk describes it; not together with risk_ids."),
            AgentWorkspaceWrites.Text("note", DecisionCycleLimits.MaxBacktestNoteLength, "The assessor's note.")),
        async (call, args, ct) =>
        {
            var id = args.Id("incident_id");
            var version = args.Version();
            var riskIds = args.IdList("risk_ids", AgentWorkspaceWrites.MaxRisksPerCall) ?? Array.Empty<int>();
            var noScenario = args.Flag("no_corresponding_scenario") ?? false;
            var note = args.Text("note", DecisionCycleLimits.MaxBacktestNoteLength, allowEmpty: true);
            if (riskIds.Count > 0 == noScenario)
                throw new AgentToolException(AgentToolErrors.Invalid,
                    "Send either risk_ids or no_corresponding_scenario: true, and not both. Nothing was written.");

            var backtest = await BacktestAsync(call.Classification, cycle, id, ct);
            if (AgentVersions.IncidentBacktest(backtest) != version) throw AgentEditArgs.Stale(ReadTool);
            // What the assessment drops is written on too: a withheld match refuses the call, as a withheld risk named does.
            var matched = MatchedIds(backtest);
            var ids = matched.Union(riskIds).OrderBy(i => i).ToList();
            var risks = await AgentWorkspaceWrites.RisksAsync(call.Classification, s, ids, ct);

            var assessed = backtest.Outcome != BacktestOutcome.NotAssessed;
            var saidNone = assessed && matched.Count == 0;
            var newNote = note is null ? backtest.Note : note.Length == 0 ? null : note;
            var changes = new List<AgentFieldChange>();
            foreach (var risk in risks.Where(r => matched.Contains(r.Id) != riskIds.Contains(r.Id)))
            {
                var field = RiskFieldPrefix + AgentWorkspaceWrites.Number(risk.Id);
                var named = AgentWorkspaceWrites.Named(risk);
                changes.Add(riskIds.Contains(risk.Id) ? new AgentFieldChange(field, null, named) : new AgentFieldChange(field, named, null));
            }
            if (noScenario != saidNone) changes.Add(new AgentFieldChange(NoScenarioField, saidNone ? "yes" : null, noScenario ? "yes" : null));
            if (!string.Equals(backtest.Note ?? "", newNote ?? "", StringComparison.Ordinal))
                changes.Add(new AgentFieldChange(NoteField, backtest.Note, newNote));
            var fields = changes.Select(c => c.Field).ToList();
            if (changes.Count > 0 && backtest.HiddenRiskCount > 0)
            {
                var hidden = AgentWorkspaceWrites.Number(backtest.HiddenRiskCount);
                changes.Add(new AgentFieldChange(HiddenField, hidden, hidden + ", kept"));
            }

            var shown = AgentWorkspaceWrites.Shown(risks);
            var item = new AgentItemRef(AgentItemKinds.Incident, id);
            AgentEditPlan? plan = null;
            plan = new AgentEditPlan(item, AgentRiskReviewTools.Label(backtest.IncidentName), changes, Assessed, async cancellation =>
            {
                var classification = AgentEntityTools.FreshClassification(call);
                var now = await BacktestAsync(classification, cycle, id, cancellation);
                if (AgentVersions.IncidentBacktest(now) != version || !MatchedIds(now).SetEquals(matched)
                    || now.HiddenRiskCount != backtest.HiddenRiskCount)
                    throw AgentEditArgs.ChangedSincePrepared(ReadTool);
                await AgentWorkspaceWrites.RisksUnchangedAsync(classification, s, ids, shown, ReadTool, cancellation);

                await AgentWorkspaceWrites.SendAsync(() => cycle.AssessIncidentAsync(id, new BacktestAssessmentRequest
                    {
                        RiskIds = riskIds.ToList(), NoCorrespondingScenario = noScenario, Note = newNote
                    }),
                    "NetRisk refused this assessment.", ReadTool,
                    async () => await cycle.GetIncidentBacktestAsync(id) is { } after && after.AssessedAt != backtest.AssessedAt
                        && MatchedIds(after).SetEquals(riskIds) && (after.Note ?? "") == (newNote ?? "") ? after : null);

                // The version get_incident_backtest hands out, read back: the write's own answer is not yet rounded as stored.
                var stored = await AgentWorkspaceWrites.TryReadAsync<BacktestIncidentDto>(async () => await cycle.GetIncidentBacktestAsync(id));
                var newVersion = stored is null ? null : AgentVersions.IncidentBacktest(stored);
                plan!.ReportResult(new AgentEditResult(Assessed, item.Kind, id, newVersion, fields), new[] { item },
                    item + " fields " + string.Join(",", fields), fields);
                return newVersion;
            }, version)
            {
                // The incident itself does not change: an incident screen's copy of it stays current.
                MovesVersion = false, SideEffectsKey = SideEffectsKey,
                AcknowledgementKeys = assessed ? new[] { AckReplacesKey } : Array.Empty<string>()
            };
            return plan;
        }, alwaysConfirms: true);

    /// <summary>The incident's backtest, read now; refused when the entity it is filed under is withheld (T362).</summary>
    private static async Task<BacktestIncidentDto> BacktestAsync(AgentClassificationScope classification, IDecisionCycleService cycle, int id,
        CancellationToken ct)
    {
        var backtest = await cycle.GetIncidentBacktestAsync(id) ?? throw AgentToolErrors.NoAnswerError();
        await classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(backtest.EntityId), edit: true, ct);
        return backtest;
    }

    private static HashSet<int> MatchedIds(BacktestIncidentDto backtest) => (backtest.Risks ?? new()).Select(r => r.RiskId).ToHashSet();
}
