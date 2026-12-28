using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using GUIClient.Agents.ReadTools;
using Model.TailRisk;

namespace GUIClient.Agents.EditTools;

/// <summary>
/// T642 (S80 D1, D4): <c>save_risk_correlation</c> and <c>delete_risk_correlation</c>, the Correlations section's save and
/// delete. Like the section, the save is one upsert by pair — a pair has one correlation, whatever the order it is named in —
/// so a pair that already has one takes its 'version'. Always confirmed; both risks shown by name to the user only (D3).
/// </summary>
public static class AgentRiskCorrelationTools
{
    public const string SaveToolName = "save_risk_correlation";
    public const string DeleteToolName = "delete_risk_correlation";
    private const string ReadTool = "list_risk_correlations";

    /// <summary>delete_risk_correlation's expected_dependant_count: the correlation's links to its two risks.</summary>
    public const int RisksInAPair = 2;

    public const string CoefficientField = "coefficient";
    public const string RationaleField = "rationale";

    /// <summary>The row naming each risk of the pair to the user: "risk #5".</summary>
    public const string RiskFieldPrefix = "risk #";

    public static IReadOnlyList<string> Fields { get; } = new[] { CoefficientField, RationaleField };
    public static IReadOnlyList<string> FieldPrefixes { get; } = new[] { RiskFieldPrefix };

    /// <summary>Dialog lines and boxes (three <c>Localization*.resx</c>).</summary>
    public const string SaveSideEffectsKey = "AgentSaveRiskCorrelationSideEffectsMSG";
    public const string DeleteSideEffectsKey = "AgentDeleteRiskCorrelationSideEffectsMSG";
    public const string AckDeletePermanentKey = "AgentAckDeleteRiskCorrelationPermanentMSG";

    public static IReadOnlyList<string> DialogKeys { get; } =
        new[] { SaveSideEffectsKey, DeleteSideEffectsKey, AckDeletePermanentKey };

    public static IEnumerable<IAgentTool> Edits(AgentEditServices s)
    {
        if (s.Workspace is not { } w) yield break;
        yield return Save(s, w.TailRisk);
        yield return Delete(s, w.TailRisk);
    }

    // ---- save_risk_correlation -------------------------------------------------------------------------------------

    // GET and PUT /TailRisk/Correlations (RequireRiskmanagement; RequireSubmitRisk).
    private static IAgentTool Save(AgentEditServices s, ITailRiskService tail) => new AgentEditTool(SaveToolName,
        "Declare or change the correlation between two risks, as the Correlations section's save does: how strongly the two " +
        "move together when risks are aggregated (coefficient, 0 to 1, up to three decimals) and why (rationale). A pair has " +
        "one correlation, in either order. A new pair takes both fields and no 'version'; a pair that already has one takes " +
        "its 'version' from " + ReadTool + ", and a field left out stays as it is. NetRisk refuses a set of correlations that " +
        "cannot hold together. The user approves every change on screen and sees both risks by subject.",
        AgentWritePermissions.RiskRegisterWrite,
        AgentSchema.Object(AgentSchema.Id("risk_a_id", "One risk of the pair."), AgentSchema.Id("risk_b_id", "The other risk."),
            AgentWorkspaceWrites.Version("correlation", ReadTool, required: false,
                "Required when the pair already has a correlation: its 'version' from " + ReadTool + "; left out for a new pair."),
            AgentSchema.Number(CoefficientField, 0, 1, "0 (independent) to 1 (always together), at most three decimals."),
            AgentWorkspaceWrites.Text(RationaleField, TailRiskLimits.MaxRationaleLength, "Why these two scenarios move together.")),
        async (call, args, ct) =>
        {
            var first = args.Id("risk_a_id");
            var second = args.Id("risk_b_id");
            if (first == second) throw AgentRiskReviewTools.Invalid("risk_b_id", "must be another risk than risk_a_id");
            var ids = new[] { Math.Min(first, second), Math.Max(first, second) }; // the pair as the server keeps it
            var version = args.Has(AgentEditArgs.VersionArgument) ? args.Version() : null;
            var coefficient = args.OptionalNumber(CoefficientField, 0, 1, TailRiskLimits.CoefficientDecimals);
            var rationale = args.Text(RationaleField, TailRiskLimits.MaxRationaleLength);

            var risks = await AgentWorkspaceWrites.RisksAsync(call.Classification, s, ids, ct);
            var current = await PairAsync(tail, ids);
            if (current is null && version is not null) throw AgentEditArgs.Stale(ReadTool);
            if (current is not null && version is null)
                throw new AgentToolException(AgentToolErrors.Invalid,
                    $"These two risks already have a correlation: pass its 'version' from {ReadTool} to change it. Nothing was written.");
            if (current is not null && AgentVersions.RiskCorrelation(current) != version) throw AgentEditArgs.Stale(ReadTool);

            var newCoefficient = coefficient ?? current?.Coefficient ?? throw AgentWorkspaceWrites.Required(CoefficientField);
            var newRationale = rationale ?? current?.Rationale ?? throw AgentWorkspaceWrites.Required(RationaleField);
            var label = AgentWorkspaceWrites.Named(risks[0]) + " + " + AgentWorkspaceWrites.Named(risks[1]);
            var shown = AgentWorkspaceWrites.Shown(risks);

            var changes = new List<AgentFieldChange>();
            if (current is null)
                changes.AddRange(risks.Select(r => new AgentFieldChange(RiskField(r), null, AgentWorkspaceWrites.Named(r))));
            if (current is null || current.Coefficient != newCoefficient)
                changes.Add(new AgentFieldChange(CoefficientField,
                    current is null ? null : AgentWorkspaceWrites.Number(current.Coefficient), AgentWorkspaceWrites.Number(newCoefficient)));
            if (current is null || !string.Equals(current.Rationale, newRationale, StringComparison.Ordinal))
                changes.Add(new AgentFieldChange(RationaleField, current?.Rationale, newRationale));
            var fields = changes.Select(c => c.Field).ToList();

            AgentEditPlan? plan = null;
            plan = new AgentEditPlan(new AgentItemRef(AgentItemKinds.RiskCorrelation, current?.Id ?? 0), label, changes,
                current is null ? "created" : "updated", async cancellation =>
                {
                    await AgentWorkspaceWrites.RisksUnchangedAsync(AgentEntityTools.FreshClassification(call), s, ids, shown,
                        ReadTool, cancellation);
                    var now = await PairAsync(tail, ids);
                    if (now is null != current is null || now is not null && AgentVersions.RiskCorrelation(now) != version)
                        throw AgentEditArgs.ChangedSincePrepared(ReadTool);

                    var saved = await AgentWorkspaceWrites.SendAsync(() => tail.SaveCorrelationAsync(new RiskCorrelationRequest
                        {
                            RiskAId = ids[0], RiskBId = ids[1], Coefficient = newCoefficient, Rationale = newRationale
                        }),
                        "NetRisk refused this correlation: together with the others declared it does not describe risks that can " +
                        "move that way, or it would join too many risks in one group.", ReadTool,
                        // The same pair holding exactly these values, on another record or stamp than before: it landed.
                        async () => await PairAsync(tail, ids) is { } found && found.Coefficient == newCoefficient
                            && found.Rationale == newRationale && AgentVersions.RiskCorrelation(found) != version ? found : null);

                    // The version list_risk_correlations hands out, read back: the write's own answer is not yet rounded as stored.
                    var stored = await AgentWorkspaceWrites.TryReadAsync(() => PairAsync(tail, ids));
                    var savedVersion = stored?.Id == saved.Id ? AgentVersions.RiskCorrelation(stored) : null;
                    if (current is null)
                    {
                        var item = new AgentItemRef(AgentItemKinds.RiskCorrelation, saved.Id);
                        plan!.ReportResult(new AgentEditResult("created", item.Kind, item.Id, savedVersion, fields), new[] { item },
                            item + " created, fields " + string.Join(",", fields), fields);
                    }
                    return savedVersion;
                }, version) { ShowsAsNew = current is null, SideEffectsKey = SaveSideEffectsKey };
            return plan;
        }, alwaysConfirms: true);

    // ---- delete_risk_correlation -----------------------------------------------------------------------------------

    /// <summary>A correlation with its two risks, as the deletion reads and shows it.</summary>
    private sealed record Correlation(RiskCorrelationDto Row, IReadOnlyList<Risk> Risks);

    // DELETE /TailRisk/Correlations/{id} (RequireSubmitRisk).
    private static IAgentTool Delete(AgentEditServices s, ITailRiskService tail) => AgentDeletionContract.Tool(
        new AgentDeletionKind<Correlation, CorrelationRisks>
        {
            ToolName = DeleteToolName,
            Description =
                "Delete the correlation declared between two risks, as the Correlations section's delete does: from then on an " +
                "aggregation treats the two as independent. The risks themselves stay as they are. It cannot be restored, only " +
                "declared again. Takes the correlation's 'version' and its total_dependants (expected_dependant_count) from " +
                ReadTool + ". The user approves every deletion on screen, every time.",
            Permission = AgentWritePermissions.RiskRegisterWrite,
            ItemKind = AgentItemKinds.RiskCorrelation, Noun = "correlation", IdArgument = "correlation_id", ReadTool = ReadTool,
            ReadAsync = async (id, _) =>
            {
                var row = (await tail.GetCorrelationsAsync() ?? throw AgentToolErrors.NoAnswerError())
                    .FirstOrDefault(c => c.Id == id) ?? throw AgentToolErrors.NotFoundError("correlation");
                var register = await s.Risks.GetAllRisksAsync(includeClosed: true) ?? throw AgentToolErrors.NoAnswerError();
                // A pair is listed to a user who sees both risks; one missing from the register cannot be shown to them.
                return new Correlation(row, new[] { row.RiskAId, row.RiskBId }.Select(riskId =>
                    register.FirstOrDefault(r => r.Id == riskId) ?? throw AgentToolErrors.NotFoundError("correlation")).ToList());
            },
            Links = c => AgentWorkspaceReadTools.Union(c.Risks.Select(AgentItemLinks.ForRisk)),
            Version = c => AgentVersions.RiskCorrelation(c.Row),
            Label = c => AgentWorkspaceWrites.Named(c.Risks[0]) + " + " + AgentWorkspaceWrites.Named(c.Risks[1]),
            ExpectedCountArgument = "expected_dependant_count", CountedNoun = "dependant", CountField = "total_dependants",
            ExpectedCountDescription =
                "Required: the correlation's total_dependants from " + ReadTool + " — its links to its two risks, which go with it.",
            ReadDependantsAsync = (_, c, _) => Task.FromResult(new CorrelationRisks(c.Risks)),
            Count = d => d.Risks.Count,
            ItemRows = c =>
            [
                AgentDeletionContract.Going(CoefficientField, AgentWorkspaceWrites.Number(c.Row.Coefficient)),
                AgentDeletionContract.Going(RationaleField, c.Row.Rationale)
            ],
            DependantRows = d => d.Risks.Select(r => AgentDeletionContract.Going(RiskField(r), AgentWorkspaceWrites.Named(r))),
            PermanentAcknowledgementKey = AckDeletePermanentKey,
            SideEffectsKey = DeleteSideEffectsKey,
            DeleteAsync = (id, _) => AgentWorkspaceWrites.SendAsync(() => tail.DeleteCorrelationAsync(id),
                "NetRisk refused to delete this correlation.", ReadTool)
        });

    /// <summary>The two risks of a correlation, equal while neither is renamed, moved or closed.</summary>
    private sealed class CorrelationRisks(IReadOnlyList<Risk> risks) : IEquatable<CorrelationRisks>
    {
        private readonly string _shown = AgentWorkspaceWrites.Shown(risks);

        public IReadOnlyList<Risk> Risks { get; } = risks;

        public bool Equals(CorrelationRisks? other) => other is not null && other._shown == _shown;
        public override bool Equals(object? obj) => Equals(obj as CorrelationRisks);
        public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(_shown);
    }

    // ---- shared ----------------------------------------------------------------------------------------------------

    private static string RiskField(Risk risk) => RiskFieldPrefix + AgentWorkspaceWrites.Number(risk.Id);

    /// <summary>The pair's correlation, read now, whatever the order the server lists it in; null when it has none.</summary>
    private static async Task<RiskCorrelationDto?> PairAsync(ITailRiskService tail, IReadOnlyList<int> ids) =>
        (await tail.GetCorrelationsAsync(ids[0]) ?? throw AgentToolErrors.NoAnswerError()).FirstOrDefault(c =>
            c.RiskAId == ids[0] && c.RiskBId == ids[1] || c.RiskAId == ids[1] && c.RiskBId == ids[0]);
}
