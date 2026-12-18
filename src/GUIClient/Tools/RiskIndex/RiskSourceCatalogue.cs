using System;
using System.Collections.Generic;
using System.Linq;
using Model.RiskIndex;

namespace GUIClient.Tools.RiskIndex;

/// <summary>Availability of a source in the installed version (S39 §3.2; S40 §6.5): [H] usable, [C] with a known defect, [N] not built.</summary>
public enum RiskSourceAvailability
{
    Available = 1,
    Caveat = 2,
    NotAvailable = 3
}

/// <summary>A row of the source catalogue: what it feeds, its availability and the task or defect that qualifies it.</summary>
public sealed record RiskSourceInfo(string Id, string Feeds, RiskSourceAvailability Availability, string? Qualifier,
    bool HasFreshnessWindow);

/// <summary>One line of the Sources and freshness tab: the active profile's and the draft's settings side by side.</summary>
public sealed record RiskSourceLine(RiskSourceInfo Source, bool EnabledActive, bool EnabledDraft, int? WindowActive,
    int? WindowDraft, string? SupersededByActive = null, string? SupersededByDraft = null);

/// <summary>A choice of the "superseded by" column (T624): a replacement source, or none (<see cref="Target"/> null).</summary>
public sealed record RiskSupersessionChoice(string? Target, string Label);

/// <summary>
/// The S39 §3.2 catalogue as this version ships it, and the draft edits of the Sources and freshness tab (S40 §6.5): an [N]
/// source cannot be switched on ("Requer ‹tarefa›"), a window is edited only for a source that has one, and every edit is a
/// change of the one draft session the Draft tab also edits.
/// </summary>
public static class RiskSourceCatalogue
{
    public static readonly IReadOnlyList<RiskSourceInfo> All =
    [
        new(RiskIndexSources.RegResidual, "REG.R", RiskSourceAvailability.Available, null, false),
        new(RiskIndexSources.RegImpact, "REG · w_r", RiskSourceAvailability.Available, null, false),
        new(RiskIndexSources.RegRank, "REG · m_rank", RiskSourceAvailability.Available, null, false),
        new(RiskIndexSources.V1Device, "EXP.D", RiskSourceAvailability.Available, null, true),
        new(RiskIndexSources.V1Cve, "EXP.V", RiskSourceAvailability.Available, null, true),
        new(RiskIndexSources.V1InternetFacing, "EXP.X", RiskSourceAvailability.Available, null, true),
        new(RiskIndexSources.V1Accounts, "EXP.I", RiskSourceAvailability.Available, null, true),
        new(RiskIndexSources.V1Cloud, "EXP.N", RiskSourceAvailability.Available, null, true),
        new(RiskIndexSources.V1LocalApps, "EXP.N", RiskSourceAvailability.Available, null, true),
        new(RiskIndexSources.V1SecurityConfiguration, "CTL.C", RiskSourceAvailability.Available, null, true),
        new(RiskIndexSources.SscTotal, "EXP.X", RiskSourceAvailability.Available, null, true),
        new(RiskIndexSources.TenableNessus, "EXP.V", RiskSourceAvailability.Available, null, true),
        new(RiskIndexSources.TenableVm, "EXP.V", RiskSourceAvailability.Available, null, true),
        new(RiskIndexSources.TenableAes, "EXP.D", RiskSourceAvailability.Available, null, true),
        new(RiskIndexSources.TenableAcr, "crit", RiskSourceAvailability.Available, null, true),
        new(RiskIndexSources.Importers, "EXP.V", RiskSourceAvailability.Available, null, true),
        new(RiskIndexSources.Incidents, "AME.I", RiskSourceAvailability.Available, null, false),
        // M40 (T153) records near misses, and the collector reads them into AME.Q (M59).
        new(RiskIndexSources.NearMisses, "AME.Q", RiskSourceAvailability.Available, null, false),
        new(RiskIndexSources.IncidentResponsePlans, "CTL.P", RiskSourceAvailability.Available, null, false),
        new(RiskIndexSources.Assessments, "CTL.A", RiskSourceAvailability.Caveat, "D-16", true),
        new(RiskIndexSources.CmdbCriticality, "crit", RiskSourceAvailability.Caveat, "D-10", true),
        new(RiskIndexSources.CmdbEnvironment, "crit · env", RiskSourceAvailability.Available, null, true),
        // M58, T291: the Jira Assets import writes hosts.internet_facing, which m_net reads under CMDB-INET, and
        // host_application_links, which the full mode's drill-down and criticality inheritance read under CMDB-REL (T284).
        new(RiskIndexSources.CmdbInternetFacing, "m_net", RiskSourceAvailability.Available, null, true),
        new(RiskIndexSources.CmdbRelations, "closure", RiskSourceAvailability.Available, null, true),
        new(RiskIndexSources.EntityCriticality, "crit", RiskSourceAvailability.Available, null, false),
        new(RiskIndexSources.EntityClassification, "crit · Δ", RiskSourceAvailability.Available, null, false),
        new(RiskIndexSources.EntityInternetFacing, "m_net", RiskSourceAvailability.Available, null, false),
        // M48 through M59 (T288): the third-party register feeds TER, in full mode only.
        new(RiskIndexSources.ThirdPartyRegister, "TER", RiskSourceAvailability.Available, null, false)
    ];

    public static RiskSourceInfo? Find(string id) => All.FirstOrDefault(s => s.Id == id);

    /// <summary>The tab's lines: the catalogue read against the active profile (may be absent) and the draft.</summary>
    public static IReadOnlyList<RiskSourceLine> Lines(RiskIndexParameters? active, RiskIndexParameters draft) =>
        All.Select(s => new RiskSourceLine(s,
            active?.EnabledSources.Contains(s.Id) ?? false,
            draft.EnabledSources.Contains(s.Id),
            active is not null && active.FreshnessDays.TryGetValue(s.Id, out var a) ? a : null,
            draft.FreshnessDays.TryGetValue(s.Id, out var d) ? d : null,
            active is not null && active.SupersededSources.TryGetValue(s.Id, out var sa) ? sa : null,
            draft.SupersededSources.TryGetValue(s.Id, out var sd) ? sd : null)).ToList();

    /// <summary>Whether the tab offers a replacement for the source: only the exposure sources the collector supersedes (T624).</summary>
    public static bool CanBeSuperseded(string sourceId) => RiskIndexSources.Supersedable.Contains(sourceId);

    /// <summary>The replacements a source may name, "none" first; empty for a source that cannot be superseded.</summary>
    public static IReadOnlyList<RiskSupersessionChoice> SupersessionChoices(string sourceId, string noneLabel) =>
        !CanBeSuperseded(sourceId)
            ? []
            : RiskIndexSources.Supersedable.Where(s => s != sourceId).Select(s => new RiskSupersessionChoice(s, s))
                .Prepend(new RiskSupersessionChoice(null, noneLabel)).ToList();

    /// <summary>The draft with the source's replacement set, or cleared when <paramref name="replacement"/> is null.</summary>
    public static RiskIndexParameters WithSupersededBy(RiskIndexParameters draft, string sourceId, string? replacement)
    {
        var map = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (source, by) in draft.SupersededSources.Where(kv => kv.Key != sourceId)) map[source] = by;
        if (replacement is not null) map[sourceId] = replacement;
        return draft with { SupersededSources = new Dictionary<string, string>(map, StringComparer.Ordinal) };
    }

    /// <summary>
    /// Whether the user may switch the source; a [N] source that is already on may still be switched off, since leaving a
    /// source enabled that the version cannot read must never be the only way out.
    /// </summary>
    public static Gate Toggle(RiskSourceInfo source, bool enabledNow, bool canEdit) =>
        !canEdit ? Gate.Closed(RiskIndexAdminAccess.RequiresConfigure)
        : source.Availability == RiskSourceAvailability.NotAvailable && !enabledNow ? Gate.Closed("RiskSourceRequiresTask")
        : Gate.Open;

    public static RiskIndexParameters WithEnabled(RiskIndexParameters draft, string sourceId, bool enabled)
    {
        var list = draft.EnabledSources.Where(s => s != sourceId).ToList();
        if (enabled) list.Add(sourceId);
        // Kept in catalogue order, so the same set never reads as a change just because it was toggled in another order.
        var order = All.Select(s => s.Id).ToList();
        list = list.OrderBy(s => order.IndexOf(s) is var i && i < 0 ? int.MaxValue : i).ThenBy(s => s, StringComparer.Ordinal).ToList();
        return draft with { EnabledSources = list };
    }

    public static RiskIndexParameters WithWindow(RiskIndexParameters draft, string sourceId, int days)
    {
        var windows = new Dictionary<string, int>(draft.FreshnessDays, StringComparer.Ordinal) { [sourceId] = days };
        return draft with { FreshnessDays = windows };
    }
}
