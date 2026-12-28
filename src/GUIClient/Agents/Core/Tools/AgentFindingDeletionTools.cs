using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using GUIClient.Agents.ReadTools;
using Model.Assessments;

namespace GUIClient.Agents.EditTools;

/// <summary>
/// T635 (S80 D1–D4): <c>delete_finding</c>, on the deletion contract, over the Findings screen's delete
/// (<see cref="IVulnerabilitiesService.DeleteAsync"/>). A finding an import keeps (<see cref="KeptByImport"/>) is refused:
/// the import would register it again. The linked risks do not refuse it: they stay, are listed for the user by name (capped,
/// with the total) and get a box. "Deleted" is what NetRisk no longer holds, read back by the contract, never the status
/// alone. Awaits the security team and DPO (O4).
/// </summary>
public static class AgentFindingDeletionTools
{
    public const string DeleteToolName = "delete_finding";

    /// <summary>The linked risks the dialog names, one row each; past it one row counts the rest (the finding batches' cap).</summary>
    public const int MaxListedRisks = AgentFindingBatchTools.MaxItemsPerCall;

    // Dialog rows (AgentHighlightScreens.Findings names each in the notice; lifecycle_status lights its own control).
    public const string TitleField = "title";
    public const string LifecycleField = "lifecycle_status";
    public const string HostField = "host";
    public const string RiskLinksField = "risk_links_removed";
    public const string RiskLinksNotListedField = "risk_links_not_listed";
    public const string NotesField = "notes_removed";
    public const string HistoryField = "lifecycle_history_deleted";
    public const string FixRequestsField = "fix_requests_deleted";
    public const string TechniquesField = "technique_links_removed";

    public static IReadOnlyList<string> Fields { get; } = new[]
    {
        TitleField, HostField, RiskLinksField, RiskLinksNotListedField, NotesField, HistoryField, FixRequestsField, TechniquesField
    };

    /// <summary>Dialog lines and boxes (three <c>Localization*.resx</c>).</summary>
    public const string SideEffectsKey = "AgentDeleteFindingSideEffectsMSG";
    public const string AckPermanentKey = "AgentAckDeleteFindingPermanentMSG";
    public const string AckRiskLinksKey = "AgentAckDeleteFindingRiskLinksMSG";

    public static IReadOnlyList<string> DialogKeys { get; } = new[] { SideEffectsKey, AckPermanentKey, AckRiskLinksKey };

    public static IEnumerable<IAgentTool> Edits(AgentEditServices s)
    {
        yield return Delete(s);
    }

    private static IAgentTool Delete(AgentEditServices s) =>
        AgentDeletionContract.Tool(new AgentDeletionKind<Vulnerability, FindingDependants>
        {
            ToolName = DeleteToolName,
            Description =
                "Delete one finding (vulnerability). NetRisk deletes it physically — it cannot be restored — as the Findings " +
                "screen's delete does, and with it its links to risks, its notes, its lifecycle history, its fix requests and " +
                "their comments, its technique links, its issue-tracker links and its place in risk acceptances. The risks, " +
                "the host, the entity and the assessment run stay. Takes the finding's 'version' and its total_dependants " +
                "(expected_dependant_count) from get_finding: any other count is stale. A finding an import recorded is " +
                "refused (the import would register it again) and stays with the user. The user approves every deletion on " +
                "screen, every time, shown the linked risks, and ticks that it is permanent.",
            Permission = AgentWritePermissions.DeleteFinding,
            ItemKind = AgentItemKinds.Finding, Noun = "finding", IdArgument = "finding_id", ReadTool = "get_finding",
            // A missing finding is a 404; an empty answer is no answer, so after the deletion it never reads as "gone" (T658).
            ReadAsync = async (id, _) => await s.Findings.GetOneAsync(id) ?? throw AgentToolErrors.NoAnswerError(),
            // Its linked risks and their entities included (T362): a finding linked to a withheld risk is itself withheld.
            Links = AgentItemLinks.ForFinding, Version = AgentVersions.Finding,
            Label = v => AgentRiskReviewTools.Label(v.Title),
            // The import markers are not in the version: the contract asks again after the approval.
            RefuseItem = v => KeptByImport(v)
                ? new AgentToolException(AgentToolErrors.RefusedByRule,
                    "This finding was recorded by an import, which would register it again at its next run. Nothing was " +
                    "written. The user can delete it on the Findings screen.")
                : null,
            ExpectedCountArgument = "expected_dependant_count", CountedNoun = "dependant", CountField = "total_dependants",
            ExpectedCountDescription =
                "Required: the finding's total_dependants from get_finding — its risk links, notes, lifecycle history " +
                "entries, fix requests and technique links, every one of which goes with it.",
            ReadDependantsAsync = (_, finding, _) => FindingDependants.ReadAsync(s.Findings, s.Signals, finding),
            Count = d => d.Total,
            ItemRows = ItemRows,
            DependantRows = DependantRows,
            PermanentAcknowledgementKey = AckPermanentKey,
            DependantAcknowledgements = d => d.Risks.Count > 0 ? [AckRiskLinksKey] : [],
            SideEffectsKey = SideEffectsKey,
            // Awaited, sent once; the contract reads the finding again to tell whether it went.
            DeleteAsync = (id, _) => s.Findings.DeleteAsync(id)
        });

    private static IEnumerable<AgentFieldChange> ItemRows(Vulnerability finding)
    {
        yield return AgentDeletionContract.Going(TitleField, finding.Title);
        yield return AgentDeletionContract.Going(LifecycleField, AgentEditNames.Lifecycle(finding.LifecycleStatus));
        // The same title is common on several hosts: the host tells the user which finding this is.
        if (finding.HostId is { } hostId) yield return AgentDeletionContract.Going(HostField, HostLabel(finding.Host, hostId));
    }

    /// <summary>“Name” (#id), one clean line, for the user's dialog only (S80 D3); "#id" when the name was not read.</summary>
    internal static string HostLabel(Host? host, int id) => host is not null && Name(host) is { } name
        ? AgentEntityResponsibleTools.Quoted(name) + " (#" + Number(id) + ")"
        : "#" + Number(id);

    private static string? Name(Host host) =>
        !string.IsNullOrWhiteSpace(host.HostName) ? host.HostName : string.IsNullOrWhiteSpace(host.Ip) ? null : host.Ip;

    private static IEnumerable<AgentFieldChange> DependantRows(FindingDependants d)
    {
        yield return AgentDeletionContract.Deleted(RiskLinksField, d.Risks.Count);
        foreach (var risk in d.Risks.Take(MaxListedRisks))
            yield return AgentDeletionContract.Going(AgentRiskLinkTools.UnlinkedFieldPrefix + Number(risk.Id),
                AgentEntityResponsibleTools.Quoted(risk.Subject));
        if (d.Risks.Count > MaxListedRisks)
            yield return AgentDeletionContract.Deleted(RiskLinksNotListedField, d.Risks.Count - MaxListedRisks);
        yield return AgentDeletionContract.Deleted(NotesField, d.NoteIds.Count);
        yield return AgentDeletionContract.Deleted(HistoryField, d.HistoryIds.Count);
        yield return AgentDeletionContract.Deleted(FixRequestsField, d.FixRequestIds.Count);
        yield return AgentDeletionContract.Deleted(TechniquesField, d.TechniqueLinkIds.Count);
    }

    // ---- a finding an import keeps -------------------------------------------------------------------------------------

    /// <summary>
    /// Whether an import keeps the finding: one recorded it, or has matched it since, so the next run would find it by its
    /// key — or, once deleted, register it anew (<c>FindingIngestionService</c>: the scan that last saw it, and the
    /// deduplication key; the older importers: a source and a hash). A finding a person made carries none of these. One an
    /// assessment raised names <see cref="AssessmentRunFindings.ImportSource"/> and a hash of its own that no import looks for, so it is not
    /// an import's until one claims it. Any other source fails closed, as delete_host's rule does.
    /// </summary>
    internal static bool KeptByImport(Vulnerability finding)
    {
        if (finding.LastImportId is not null || !string.IsNullOrWhiteSpace(finding.DedupKey)) return true;
        if (string.Equals(finding.ImportSource, AssessmentRunFindings.ImportSource, StringComparison.Ordinal)) return false;
        return !string.IsNullOrWhiteSpace(finding.ImportSource) || !string.IsNullOrWhiteSpace(finding.ImportHash);
    }

    private static string Number(int id) => id.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// T635: what goes with a finding, read through the Findings screen's calls with the user's session and compared whole after
/// the approval by its ids (<see cref="Key"/>). Only the risks the user may see are here (the server filters them).
/// </summary>
public sealed class FindingDependants : IEquatable<FindingDependants>
{
    private FindingDependants(IReadOnlyList<Risk> risks, IReadOnlyList<int> noteIds, IReadOnlyList<int> historyIds,
        IReadOnlyList<int> fixRequestIds, IReadOnlyList<int> techniqueLinkIds)
    {
        (Risks, NoteIds, HistoryIds, FixRequestIds, TechniqueLinkIds) = (risks, noteIds, historyIds, fixRequestIds, techniqueLinkIds);
        Key = string.Join(";", new[] { Risks.Select(r => r.Id), NoteIds, HistoryIds, FixRequestIds, TechniqueLinkIds }
            .Select(AgentDependantIds.Join));
    }

    /// <summary>The linked risks (GET /Vulnerabilities/{id}), by id: the links go, the risks stay. Their names are the user's only.</summary>
    public IReadOnlyList<Risk> Risks { get; }

    /// <summary>
    /// The notes in its action log (GET /Vulnerabilities/{id}). The deletion removes their links only (vulnerabilities_to_actions
    /// cascades, nr_actions does not): no screen shows them again, and the dialog says the text stays in the database.
    /// </summary>
    public IReadOnlyList<int> NoteIds { get; }

    /// <summary>Its triage history (GET /Vulnerabilities/{id}/history).</summary>
    public IReadOnlyList<int> HistoryIds { get; }

    /// <summary>The fix requests sent for it (GET /Vulnerabilities/Filtered, as the Findings screen lists them).</summary>
    public IReadOnlyList<int> FixRequestIds { get; }

    /// <summary>Its links to ATT&amp;CK techniques (GET /ExploitationSignals/Vulnerabilities/{id}/Techniques).</summary>
    public IReadOnlyList<int> TechniqueLinkIds { get; }

    public string Key { get; }

    /// <summary>delete_finding's expected_dependant_count.</summary>
    public int Total => Risks.Count + NoteIds.Count + HistoryIds.Count + FixRequestIds.Count + TechniqueLinkIds.Count;

    public bool Equals(FindingDependants? other) => other is not null && string.Equals(Key, other.Key, StringComparison.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as FindingDependants);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Key);

    /// <summary>For get_finding: counts only (the linked risks' ids are its risk_ids), and whether an import keeps it.</summary>
    public AgentFindingDependants ToResult(bool keptByImport) =>
        new(Total, Risks.Count, NoteIds.Count, HistoryIds.Count, FixRequestIds.Count, TechniqueLinkIds.Count, keptByImport);

    /// <summary>
    /// Every read fails closed: a failed or refused read fails the call ("could not tell" is never "none").
    /// <paramref name="finding"/> is the detail read, which carries the risks and the notes.
    /// </summary>
    public static async Task<FindingDependants> ReadAsync(IVulnerabilitiesService findings, IExploitationSignalsService signals,
        Vulnerability finding)
    {
        var id = finding.Id;
        var history = await findings.GetStatusHistoryAsync(id) ?? throw AgentToolErrors.NoAnswerError();
        var techniques = await signals.GetVulnerabilityTechniquesAsync(id) ?? throw AgentToolErrors.NoAnswerError();
        // The one read that carries a finding's fix requests; the filter names the id, and only that row is taken.
        var listed = await findings.GetFilteredAsync(1, 1, "id==" + id.ToString(CultureInfo.InvariantCulture), includeFixRequests: true)
                     ?? throw AgentToolErrors.NoAnswerError();
        var row = listed.Item1?.FirstOrDefault(v => v.Id == id) ?? throw AgentToolErrors.NoAnswerError();

        return new FindingDependants(
            (finding.Risks ?? Array.Empty<Risk>()).GroupBy(r => r.Id).Select(g => g.First()).OrderBy(r => r.Id).ToList(),
            AgentDependantIds.Sorted((finding.Actions ?? Array.Empty<NrAction>()).Select(a => a.Id)),
            AgentDependantIds.Sorted(history.Select(h => h.Id)),
            AgentDependantIds.Sorted((row.FixRequests ?? Array.Empty<FixRequest>()).Select(f => f.Id)),
            AgentDependantIds.Sorted(techniques.Select(t => t.Id)));
    }
}
