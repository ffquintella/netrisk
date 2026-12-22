using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using GUIClient.Agents.ReadTools;
using Model.Exceptions;

namespace GUIClient.Agents.EditTools;

/// <summary>
/// T627 (S80 D1–D4, O1 answered 2026-12-22): <c>delete_risk</c>, on the deletion contract. Nothing that goes with the risk
/// refuses it — reviews, a mitigation, acceptances, decisions — the user decided; instead every record that goes is counted
/// for the agent (ids, never names) and listed for the user, with a box for the permanence, one for the mitigation plan and
/// one for the approval and audit records. Gate A still refuses it, as the server does. Awaits the security team and DPO (O4).
/// </summary>
public static class AgentRiskDeletionTools
{
    public const string DeleteToolName = "delete_risk";

    // Dialog rows: one per kind of record the deletion takes (AgentHighlightScreens.Risks names each in the notice).
    public const string ReviewsField = "management_reviews_deleted";
    public const string MitigationField = "mitigation_plan_deleted";
    public const string MitigationTasksField = "mitigation_tasks_deleted";
    public const string AcceptancesField = "acceptances_deleted";
    public const string DecisionsField = "decisions_deleted";
    public const string FlagsField = "declared_flags_deleted";
    public const string TechniquesField = "technique_links_removed";
    public const string FindingsField = "finding_links_removed";
    public const string EntitiesField = "entity_links_removed";

    public static IReadOnlyList<string> Fields { get; } = new[]
    {
        ReviewsField, MitigationField, MitigationTasksField, AcceptancesField, DecisionsField, FlagsField, TechniquesField,
        FindingsField, EntitiesField
    };

    /// <summary>Dialog lines and boxes (three <c>Localization*.resx</c>).</summary>
    public const string SideEffectsKey = "AgentDeleteRiskSideEffectsMSG";
    public const string AckPermanentKey = "AgentAckDeleteRiskPermanentMSG";
    public const string AckMitigationKey = "AgentAckDeleteRiskMitigationMSG";
    public const string AckApprovalRecordsKey = "AgentAckDeleteRiskApprovalRecordsMSG";

    public static IReadOnlyList<string> DialogKeys { get; } =
        new[] { SideEffectsKey, AckPermanentKey, AckMitigationKey, AckApprovalRecordsKey };

    public static IEnumerable<IAgentTool> Edits(AgentEditServices s)
    {
        yield return Delete(s);
    }

    /// <summary>The risk as the deletion reads it: the register row and its version, computed as get_risk does.</summary>
    private sealed record RiskItem(Risk Risk, string Version);

    private static IAgentTool Delete(AgentEditServices s) => AgentDeletionContract.Tool(new AgentDeletionKind<RiskItem, RiskDependants>
    {
        ToolName = DeleteToolName,
        Description =
            "Delete one risk. NetRisk deletes it physically — it cannot be restored — as the Risks screen's delete does, and " +
            "with it its management reviews, its mitigation plan and the plan's tasks, its acceptances, its decisions, its " +
            "declared flags, its technique, finding and entity links, its comments, its review-campaign items and its score. " +
            "Findings, entities and techniques themselves stay. Takes the risk's 'version' and its total_dependants " +
            "(expected_dependant_count) from get_risk: any other count is stale. A risk Gate A holds on is refused, as NetRisk " +
            "refuses it. The user approves every deletion on screen, every time, shown everything that goes and ticking that " +
            "it is permanent, that the mitigation goes with it and that approval and audit records go with it.",
        Permission = AgentWritePermissions.DeleteRisk,
        ItemKind = AgentItemKinds.Risk, Noun = "risk", IdArgument = "risk_id", ReadTool = "get_risk",
        ReadAsync = async (id, _) =>
        {
            var register = await s.Risks.GetAllRisksAsync(includeClosed: true) ?? throw AgentToolErrors.NoAnswerError();
            var risk = register.FirstOrDefault(r => r.Id == id) ?? throw AgentToolErrors.NotFoundError("risk");
            return new RiskItem(risk, await AgentRiskReads.VersionAsync(s.Risks, risk));
        },
        Links = item => AgentItemLinks.ForRisk(item.Risk), Version = item => item.Version,
        Label = item => AgentRiskReviewTools.Label(item.Risk.Subject),
        ExpectedCountArgument = "expected_dependant_count", CountedNoun = "dependant", CountField = "total_dependants",
        ExpectedCountDescription =
            "Required: the risk's total_dependants from get_risk — its reviews, mitigation plan and tasks, acceptances, " +
            "decisions, declared flags and technique, finding and entity links, every one of which goes with it.",
        ReadDependantsAsync = (id, item, _) => RiskDependants.ReadAsync(s.Risks, s.Mitigations, s.Governance, s.RiskFlags,
            s.Signals, item.Risk),
        // A withheld finding or entity is never counted nor named: the deletion is refused as withheld (T362).
        DependantLinks = d => d.Findings.Select(AgentItemLinks.ForFinding).Append(AgentItemLinks.ForEntity(d.EntityId)),
        Count = d => d.Total,
        RefuseDependants = d => d.GateAHolds
            ? new AgentToolException(AgentToolErrors.RefusedByRule,
                "Gate A holds on this risk (a non-discretionary condition), and NetRisk refuses to delete it while it does. " +
                "Nothing was written and the user was not asked.")
            : null,
        ItemRows = item =>
        [
            AgentDeletionContract.Going("subject", item.Risk.Subject), AgentDeletionContract.Going("status", item.Risk.Status)
        ],
        DependantRows = d =>
        [
            AgentDeletionContract.Deleted(ReviewsField, d.ReviewIds.Count),
            AgentDeletionContract.Deleted(MitigationField, d.MitigationId is null ? 0 : 1),
            AgentDeletionContract.Deleted(MitigationTasksField, d.MitigationTaskIds.Count),
            AgentDeletionContract.Deleted(AcceptancesField, d.AcceptanceIds.Count),
            AgentDeletionContract.Deleted(DecisionsField, d.DecisionIds.Count),
            AgentDeletionContract.Deleted(FlagsField, d.DeclaredFlags.Count),
            AgentDeletionContract.Deleted(TechniquesField, d.TechniqueLinkIds.Count),
            AgentDeletionContract.Deleted(FindingsField, d.Findings.Count),
            AgentDeletionContract.Deleted(EntitiesField, d.EntityId is null ? 0 : 1)
        ],
        PermanentAcknowledgementKey = AckPermanentKey,
        DependantAcknowledgements = d =>
        {
            var boxes = new List<string>(2);
            if (d.MitigationId is not null || d.MitigationTaskIds.Count > 0) boxes.Add(AckMitigationKey);
            if (d.ReviewIds.Count + d.AcceptanceIds.Count + d.DecisionIds.Count > 0) boxes.Add(AckApprovalRecordsKey);
            return boxes;
        },
        SideEffectsKey = SideEffectsKey,
        // Awaited, sent once: IRisksService.DeleteRisk is synchronous on the retrying client and hides Gate A's refusal.
        DeleteAsync = (id, _) => s.Risks.DeleteRiskAsync(id)
    });
}

/// <summary>
/// T627: what goes with a risk, read through the screens' own calls with the user's session. Compared whole after the
/// approval by its ids (<see cref="Key"/>), so a record that came or went while the dialog was open makes the call stale.
/// </summary>
public sealed class RiskDependants : IEquatable<RiskDependants>
{
    private RiskDependants(IReadOnlyList<int> reviewIds, int? mitigationId, IReadOnlyList<int> mitigationTaskIds,
        IReadOnlyList<int> acceptanceIds, IReadOnlyList<int> decisionIds, IReadOnlyList<int> declaredFlags,
        IReadOnlyList<int> techniqueLinkIds, IReadOnlyList<Vulnerability> findings, int? entityId, bool gateAHolds)
    {
        (ReviewIds, MitigationId, MitigationTaskIds, AcceptanceIds, DecisionIds) =
            (reviewIds, mitigationId, mitigationTaskIds, acceptanceIds, decisionIds);
        (DeclaredFlags, TechniqueLinkIds, Findings, EntityId, GateAHolds) =
            (declaredFlags, techniqueLinkIds, findings, entityId, gateAHolds);
        Key = string.Join(";", new[]
        {
            Ids(ReviewIds), mitigationId?.ToString(CultureInfo.InvariantCulture) ?? "", Ids(MitigationTaskIds),
            Ids(AcceptanceIds), Ids(DecisionIds), Ids(DeclaredFlags), Ids(TechniqueLinkIds), Ids(Findings.Select(f => f.Id)),
            entityId?.ToString(CultureInfo.InvariantCulture) ?? "", gateAHolds ? "A" : ""
        });
    }

    public IReadOnlyList<int> ReviewIds { get; }
    public int? MitigationId { get; }
    public IReadOnlyList<int> MitigationTaskIds { get; }
    public IReadOnlyList<int> AcceptanceIds { get; }
    public IReadOnlyList<int> DecisionIds { get; }

    /// <summary>The codes of the flags a person declared on the risk (their reason is a record of its own).</summary>
    public IReadOnlyList<int> DeclaredFlags { get; }

    public IReadOnlyList<int> TechniqueLinkIds { get; }
    public IReadOnlyList<Vulnerability> Findings { get; }
    public int? EntityId { get; }
    public bool GateAHolds { get; }

    /// <summary>The ids of everything above, in a fixed order: what two reads are compared by.</summary>
    public string Key { get; }

    /// <summary>delete_risk's expected_dependant_count: every record and link that goes with the risk.</summary>
    public int Total => ReviewIds.Count + (MitigationId is null ? 0 : 1) + MitigationTaskIds.Count + AcceptanceIds.Count +
                        DecisionIds.Count + DeclaredFlags.Count + TechniqueLinkIds.Count + Findings.Count +
                        (EntityId is null ? 0 : 1);

    public bool Equals(RiskDependants? other) => other is not null && string.Equals(Key, other.Key, StringComparison.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as RiskDependants);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Key);

    /// <summary>For get_risk: counts and ids, never a name; only the findings the user may see are counted.</summary>
    public AgentRiskDependants ToResult(IReadOnlyList<Vulnerability> visibleFindings)
    {
        var shown = new RiskDependants(ReviewIds, MitigationId, MitigationTaskIds, AcceptanceIds, DecisionIds, DeclaredFlags,
            TechniqueLinkIds, visibleFindings, EntityId, GateAHolds);
        return new AgentRiskDependants(shown.Total, ReviewIds.Count, Capped(ReviewIds), MitigationId, MitigationTaskIds.Count,
            Capped(MitigationTaskIds), AcceptanceIds.Count, Capped(AcceptanceIds), DecisionIds.Count, Capped(DecisionIds),
            DeclaredFlags.Count, TechniqueLinkIds.Count, visibleFindings.Count, EntityId is null ? 0 : 1);
    }

    /// <summary>
    /// Every read fails closed: a failed or refused read fails the call ("could not tell" is never "none"). The mitigation
    /// is null only when the server says the risk has none (404), and a risk naming one the server denies cannot tell.
    /// </summary>
    public static async Task<RiskDependants> ReadAsync(IRisksService risks, IMitigationService mitigations,
        IRiskGovernanceService governance, IRiskFlagsService flags, IExploitationSignalsService signals, Risk risk)
    {
        var id = risk.Id;
        var reviews = await Task.Run(() => risks.GetRiskMgmtReviews(id)) ?? throw AgentToolErrors.NoAnswerError();
        Mitigation? mitigation;
        try
        {
            mitigation = await mitigations.GetByRiskIdOrThrowAsync(id);
        }
        catch (RestComunicationException)
        {
            throw AgentToolErrors.NoAnswerError();
        }
        if (mitigation is null && risk.MitigationId is not null) throw AgentToolErrors.NoAnswerError();
        var tasks = await governance.GetTasksByRiskAsync(id) ?? throw AgentToolErrors.NoAnswerError();
        var acceptances = await governance.GetAcceptancesAsync(id) ?? throw AgentToolErrors.NoAnswerError();
        var decisions = await flags.GetDecisionsAsync(id) ?? throw AgentToolErrors.NoAnswerError();
        var state = await flags.GetRiskFlagsAsync(id) ?? throw AgentToolErrors.NoAnswerError();
        var techniques = await signals.GetRiskTechniquesAsync(id) ?? throw AgentToolErrors.NoAnswerError();
        var findings = await risks.GetVulnerabilitiesAsync(id) ?? throw AgentToolErrors.NoAnswerError();
        var entityId = await AgentRiskReads.EntityIdAsync(risks, id);

        var declared = (state.Flags ?? new List<Model.RiskFlags.RiskFlagStateDto>()).Append(state.NoLegitimateAcceptance)
            .Where(f => f is { Declared: true }).Select(f => (int)f.Code).Distinct().OrderBy(c => c).ToList();
        return new RiskDependants(Sorted(reviews.Select(r => r.Id)), mitigation?.Id, Sorted(tasks.Select(t => t.Id)),
            Sorted(acceptances.Select(a => a.Id)), Sorted(decisions.Select(d => d.Id)), declared,
            Sorted(techniques.Select(t => t.Id)), findings.OrderBy(f => f.Id).ToList(), entityId, state.GateA?.Holds == true);
    }

    private static List<int> Sorted(IEnumerable<int> ids) => ids.Distinct().OrderBy(i => i).ToList();

    private static IReadOnlyList<int> Capped(IReadOnlyList<int> ids) => ids.Take(AgentResultLimits.MaxNestedItems).ToList();

    private static string Ids(IEnumerable<int> ids) => string.Join(",", ids.Select(i => i.ToString(CultureInfo.InvariantCulture)));
}
