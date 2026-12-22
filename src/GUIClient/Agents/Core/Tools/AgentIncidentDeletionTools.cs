using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using GUIClient.Agents.ReadTools;

namespace GUIClient.Agents.EditTools;

/// <summary>
/// T629 (S80 D1–D4): <c>delete_incident</c>, on the deletion contract, over the Incidents screen's delete
/// (<see cref="IIncidentsService.DeleteAsync"/>). The response plan links that go with it do not refuse it (the M97 policy):
/// they are counted for the agent (ids, never names) and listed for the user, with a box. An incident that still holds
/// attachments is refused: NetRisk keeps them (a restricting key), so the deletion would fail. Awaits the security team and
/// DPO (O4).
/// </summary>
public static class AgentIncidentDeletionTools
{
    public const string DeleteToolName = "delete_incident";

    // Dialog rows (AgentHighlightScreens.Incidents names each in the notice).
    public const string CodeField = "code";
    public const string PlanLinksField = "response_plan_links_removed";

    public static IReadOnlyList<string> Fields { get; } = new[] { CodeField, PlanLinksField };

    /// <summary>Dialog lines and boxes (three <c>Localization*.resx</c>).</summary>
    public const string SideEffectsKey = "AgentDeleteIncidentSideEffectsMSG";
    public const string AckPermanentKey = "AgentAckDeleteIncidentPermanentMSG";
    public const string AckPlanLinksKey = "AgentAckDeleteIncidentPlanLinksMSG";

    public static IReadOnlyList<string> DialogKeys { get; } = new[] { SideEffectsKey, AckPermanentKey, AckPlanLinksKey };

    public static IEnumerable<IAgentTool> Edits(AgentEditServices s)
    {
        yield return Delete(s);
    }

    private static IAgentTool Delete(AgentEditServices s) =>
        AgentDeletionContract.Tool(new AgentDeletionKind<Incident, IncidentDependants>
        {
            ToolName = DeleteToolName,
            Description =
                "Delete one incident. NetRisk deletes it physically — it cannot be restored — as the Incidents screen's delete " +
                "does, and with it its timeline, its links to response plans, its issue-tracker links and its backtest " +
                "assessments. The response plans, their executions, risks and entities stay. Takes the incident's 'version' and " +
                "its total_dependants (expected_dependant_count) from get_incident: any other count is stale. An incident that " +
                "still has attachments is refused (NetRisk keeps them, so the deletion would fail) and stays with the user. The " +
                "user approves every deletion on screen, every time, and ticks that it is permanent.",
            Permission = AgentWritePermissions.DeleteIncident,
            ItemKind = AgentItemKinds.Incident, Noun = "incident", IdArgument = "incident_id", ReadTool = "get_incident",
            // IIncidentsService has no single-incident read; the list is what the incident screen deletes from.
            ReadAsync = async (id, _) =>
                (await s.Incidents.GetAllAsync() ?? throw AgentToolErrors.NoAnswerError()).FirstOrDefault(i => i.Id == id)
                ?? throw AgentToolErrors.NotFoundError("incident"),
            Links = AgentItemLinks.ForIncident, Version = AgentVersions.Incident,
            Label = i => AgentRiskReviewTools.Label(i.Name),
            ExpectedCountArgument = "expected_dependant_count", CountedNoun = "dependant", CountField = "total_dependants",
            ExpectedCountDescription =
                "Required: the incident's total_dependants from get_incident — its links to response plans, every one of " +
                "which is removed with it.",
            ReadDependantsAsync = (id, _, _) => IncidentDependants.ReadAsync(s.Incidents, id),
            Count = d => d.Total,
            RefuseDependants = d => d.Attachments > 0
                ? new AgentToolException(AgentToolErrors.RefusedByRule,
                    $"This incident has {d.Attachments.ToString(CultureInfo.InvariantCulture)} attachment(s), which NetRisk " +
                    "keeps: it would refuse the deletion. Nothing was written and the user was not asked. The user removes " +
                    "the attachments, or deletes the incident, on the Incidents screen.")
                : null,
            ItemRows = i =>
            [
                AgentDeletionContract.Going("name", i.Name), AgentDeletionContract.Going(CodeField, AgentReadMap.IncidentCode(i))
            ],
            DependantRows = d => [AgentDeletionContract.Deleted(PlanLinksField, d.ResponsePlanIds.Count)],
            PermanentAcknowledgementKey = AckPermanentKey,
            DependantAcknowledgements = d => d.ResponsePlanIds.Count > 0 ? [AckPlanLinksKey] : [],
            SideEffectsKey = SideEffectsKey,
            // Awaited, sent once on the mutating client: a refusal keeps its status.
            DeleteAsync = (id, _) => s.Incidents.DeleteAsync(id)
        });
}

/// <summary>
/// T629: what goes with an incident and what blocks its deletion, read through the incident screen's calls with the user's
/// session and compared whole after the approval by its ids (<see cref="Key"/>).
/// </summary>
public sealed class IncidentDependants : IEquatable<IncidentDependants>
{
    private IncidentDependants(IReadOnlyList<int> responsePlanIds, int attachments)
    {
        (ResponsePlanIds, Attachments) = (responsePlanIds, attachments);
        Key = AgentDependantIds.Join(ResponsePlanIds) + ";" + attachments.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>The plans linked to the incident (GET /Incidents/{id}/IncidentResponsePlans): the links go, the plans stay.</summary>
    public IReadOnlyList<int> ResponsePlanIds { get; }

    /// <summary>The incident's attachments (GET /Incidents/{id}/Attachments): any refuses the deletion.</summary>
    public int Attachments { get; }

    public string Key { get; }

    /// <summary>delete_incident's expected_dependant_count.</summary>
    public int Total => ResponsePlanIds.Count;

    public bool Equals(IncidentDependants? other) => other is not null && string.Equals(Key, other.Key, StringComparison.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as IncidentDependants);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Key);

    /// <summary>For get_incident: counts and ids, never a name.</summary>
    public AgentIncidentDependants ToResult() =>
        new(Total, ResponsePlanIds.Count, AgentDependantIds.Capped(ResponsePlanIds), Attachments);

    /// <summary>Every read fails closed: a failed or refused read fails the call ("could not tell" is never "none").</summary>
    public static async Task<IncidentDependants> ReadAsync(IIncidentsService incidents, int id)
    {
        var plans = await incidents.GetIncidentResponsPlanIdsByIdAsync(id) ?? throw AgentToolErrors.NoAnswerError();
        var attachments = await incidents.GetAttachmentsAsync(id) ?? throw AgentToolErrors.NoAnswerError();
        return new IncidentDependants(AgentDependantIds.Sorted(plans), attachments.Count);
    }
}

/// <summary>T629–T631: the id lists the deletion dependants carry, in one order, and how they are keyed and capped.</summary>
internal static class AgentDependantIds
{
    public static List<int> Sorted(IEnumerable<int> ids) => ids.Distinct().OrderBy(i => i).ToList();

    public static IReadOnlyList<int> Capped(IReadOnlyList<int> ids) => ids.Take(AgentResultLimits.MaxNestedItems).ToList();

    public static string Join(IEnumerable<int> ids) => string.Join(",", ids.Select(i => i.ToString(CultureInfo.InvariantCulture)));
}
