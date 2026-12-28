using System;
using System.Collections.Generic;
using System.Linq;
using DAL.Enums;
using Model.DecisionCycle;
using Model.Monitoring;

namespace GUIClient.Agents.ReadTools;

// M101 (T641, S80): the risk-level registers — correlations, indicators, reassessment, archive, backtesting, committees.
// Every route here is RequireRiskmanagement. A record that names risks is withheld with any of them; one that names an
// entity, with it (T362).
public static partial class AgentWorkspaceReadTools
{
    private static IEnumerable<IAgentTool> RiskRegisters(AgentReadServices s, AgentWorkspaceServices w)
    {
        yield return Correlations(s, w);
        yield return Kris(w);
        yield return Kri(s, w);
        yield return ReassessmentEvents(s, w);
        yield return ReassessmentTriggers(s, w);
        yield return Archives(s, w);
        yield return Backtests(w);
        yield return Backtest(s, w);
        yield return Committees(w);
        yield return Committee(s, w);
    }

    /// <summary>A compared risk's dismissal reasons beyond this many are left out (each is clipped text).</summary>
    private const int MaxDismissalReasons = 5;

    private static (string, System.Text.Json.Nodes.JsonObject, bool) RiskFilter(string what) =>
        AgentSchema.OptionalId("risk_id", "Only the " + what + " of this risk.");

    // ---- list_risk_correlations ----------------------------------------------------------------------------------------------

    // GET /TailRisk/Correlations (ReadPolicy = RequireRiskmanagement).
    private static IAgentTool Correlations(AgentReadServices s, AgentWorkspaceServices w) =>
        new AgentReadTool<AgentPage<AgentRiskCorrelation>>("list_risk_correlations",
            "The Correlations section: the correlations declared between pairs of risks — the two risk ids, the coefficient, " +
            "the rationale, when and by whom (user id) it last changed — and each one's version, which the correlation " +
            "write tools take. Optionally only those of one risk. For a user who may delete correlations, also " +
            "total_dependants (its links to the two risks), which delete_risk_correlation takes as expected_dependant_count.",
            RiskRead,
            AgentSchema.Object(With(new[] { RiskFilter("correlations") }, AgentSchema.Paging())),
            async (call, args, ct) =>
            {
                var riskId = args.OptionalId("risk_id");
                var (page, pageSize) = args.Paging();
                var risks = await RiskLinksAsync(s, call);
                if (riskId is { } asked) await call.Classification.EnsureVisibleAsync(risks(asked), cancellationToken: ct);
                var all = await w.TailRisk.GetCorrelationsAsync(riskId) ?? throw AgentToolErrors.NoAnswerError();
                var visible = await call.Classification.KeepAsync(all, c => Union(new[] { risks(c.RiskAId), risks(c.RiskBId) }), ct);
                int? dependants = EditTools.AgentWritePermissions.RiskRegisterWrite.IsHeldBy(call.User)
                    ? EditTools.AgentRiskCorrelationTools.RisksInAPair : null;
                return AgentPage<AgentRiskCorrelation>.Of(visible.OrderBy(c => c.Id), page, pageSize, c =>
                    new AgentRiskCorrelation(c.Id, c.RiskAId, c.RiskBId, c.Coefficient, AgentReadMap.Text(c.Rationale),
                        c.CreatedAt, c.UpdatedAt, c.UpdatedById, AgentVersions.RiskCorrelation(c), dependants));
            });

    // ---- list_kris, get_kri --------------------------------------------------------------------------------------------------

    // GET /Monitoring/Kris (ReadPolicy = RequireRiskmanagement).
    private static IAgentTool Kris(AgentWorkspaceServices w) => new AgentReadTool<AgentPage<AgentKriSummary>>("list_kris",
        "The Indicators (KRI) section: each key risk indicator's name, category, source, unit, direction, tolerance and " +
        "warning thresholds, maximum reading age, owner and entity ids, state, latest value and when, the open breach event " +
        "and how many risks it is linked to, with its version. Retired ones only with include_retired.",
        RiskRead,
        AgentSchema.Object(With(new[] { AgentSchema.Flag("include_retired", "Include retired indicators (default false).") },
            AgentSchema.Paging())),
        async (call, args, ct) =>
        {
            var includeRetired = args.Flag("include_retired", false);
            var (page, pageSize) = args.Paging();
            var all = await w.Monitoring.GetKrisAsync(includeRetired) ?? throw AgentToolErrors.NoAnswerError();
            var visible = await call.Classification.KeepAsync(all, k => AgentItemLinks.ForEntity(k.EntityId), ct);
            return AgentPage<AgentKriSummary>.Of(visible, page, pageSize, k =>
            {
                var status = k.Status ?? new KriStatusDto();
                return new AgentKriSummary(k.Id, AgentReadMap.Title(k.Name), k.Category, AgentReadMap.Title(k.Source),
                    AgentReadMap.Title(k.Unit), k.Direction, k.ToleranceThreshold, k.WarningThreshold, k.MaxReadingAgeDays,
                    k.OwnerId, k.EntityId, k.RetiredAt, status.State, status.LatestValue, status.LatestObservedAt,
                    k.OpenBreachEventId, k.LinkedRisks, AgentVersions.Kri(k));
            });
        });

    // GET /Monitoring/Kris/{id} (ReadPolicy = RequireRiskmanagement); its linked risks are classified through GET /Risks.
    private static IAgentTool Kri(AgentReadServices s, AgentWorkspaceServices w) => new AgentReadTool<AgentKriDetail>("get_kri",
        "One key risk indicator: its definition (description, thresholds, tolerance rationale), status and explanation, its " +
        $"readings, newest first (up to {AgentResultLimits.MaxNestedItems}; value, when observed, note, who recorded it, " +
        "whether voided and why, whether beyond tolerance), the risks it is linked to by id, and its version. For a user who " +
        "may retire indicators, also total_dependants (the risks it is linked to), which retire_kri takes as " +
        "expected_dependant_count.",
        RiskRead,
        AgentSchema.Object(AgentSchema.Id("kri_id", "The indicator id.")),
        async (call, args, ct) =>
        {
            var id = args.Id("kri_id");
            var kri = await w.Monitoring.GetKriAsync(id) ?? throw AgentToolErrors.NoAnswerError();
            await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(kri.EntityId), cancellationToken: ct);
            var risks = await RiskLinksAsync(s, call);
            var linked = await call.Classification.KeepAsync(kri.Risks ?? new(), r => risks(r.RiskId), ct);
            var status = kri.Status ?? new KriStatusDto();
            return new AgentKriDetail(kri.Id, AgentReadMap.Title(kri.Name), AgentReadMap.Text(kri.Description), kri.Category,
                AgentReadMap.Title(kri.Source), AgentReadMap.Title(kri.Unit), kri.Direction, kri.ToleranceThreshold,
                kri.WarningThreshold, AgentReadMap.Text(kri.ToleranceRationale), kri.MaxReadingAgeDays, kri.OwnerId,
                kri.EntityId, kri.RetiredAt, kri.CreatedAt, kri.UpdatedAt, kri.UpdatedById,
                new AgentKriStatus(status.State, status.LatestReadingId, status.LatestValue, status.LatestObservedAt,
                    status.AgeDays, status.LastReadingBreached, status.EvaluatedAt, AgentReadMap.Text(status.Explanation)),
                kri.OpenBreachEventId,
                AgentCappedList<AgentKriReading>.Of((kri.Readings ?? new()).OrderByDescending(r => r.ObservedAt)
                        .ThenByDescending(r => r.Id),
                    r => new AgentKriReading(r.Id, r.Value, r.ObservedAt, AgentReadMap.Title(r.Note), r.RecordedById,
                        r.CreatedAt, r.VoidedAt, r.VoidedById, AgentReadMap.Title(r.VoidReason), r.BeyondTolerance)),
                kri.ReadingsTruncated,
                AgentCappedList<AgentKriRisk>.Of(linked, r => new AgentKriRisk(r.RiskId, AgentReadMap.Title(r.Status),
                    r.LinkedAt, r.LinkedById)),
                AgentVersions.Kri(kri), EditTools.AgentWritePermissions.KriDefinition.IsHeldBy(call.User) ? linked.Count : null);
        });

    // ---- list_reassessment_events, list_reassessment_triggers ----------------------------------------------------------------

    // GET /Monitoring/Reassessment/Events (ReadPolicy = RequireRiskmanagement); while a policy is active, GET /Risks and GET
    // /Monitoring/Kris classify the risks an event triggered and the indicator that raised it.
    private static IAgentTool ReassessmentEvents(AgentReadServices s, AgentWorkspaceServices w) =>
        new AgentReadTool<AgentPage<AgentReassessmentEvent>>("list_reassessment_events",
            $"The Reassessment section's {MonitoringLimits.MaxListLimit} latest events, newest first: what happened (trigger type, origin, title, description, when), " +
            "the incident, indicator and reading that raised it by id, who declared it (user id), the triggers it raised " +
            "(trigger id, risk id, state; list_reassessment_triggers has the rest) and its version. Optionally of one " +
            "trigger type.",
            RiskRead,
            AgentSchema.Object(With(new[]
            {
                AgentSchema.Choice<ReassessmentTriggerType>("trigger_type", "Only events of this trigger type.")
            }, AgentSchema.Paging())),
            async (call, args, ct) =>
            {
                var type = args.OptionalChoice<ReassessmentTriggerType>("trigger_type");
                var (page, pageSize) = args.Paging();
                var events = await w.Monitoring.GetEventsAsync(type, MonitoringLimits.MaxListLimit)
                             ?? throw AgentToolErrors.NoAnswerError();
                var risks = await RiskLinksAsync(s, call);
                var kris = new Dictionary<int, int?>();
                if (call.Classification.IsActive && events.Any(e => e.KriId is not null))
                    kris = (await w.Monitoring.GetKrisAsync(includeRetired: true) ?? throw AgentToolErrors.NoAnswerError())
                        .GroupBy(k => k.Id).ToDictionary(g => g.Key, g => g.First().EntityId);
                AgentItemLinks Kri(int? id) => id is not { } kriId ? AgentItemLinks.Nothing
                    : kris.TryGetValue(kriId, out var entity) ? AgentItemLinks.ForEntity(entity) : AgentItemLinks.Unclassifiable;
                var visible = await call.Classification.KeepAsync(events,
                    e => Union((e.Triggers ?? new()).Select(t => risks(t.RiskId)).Append(Kri(e.KriId))), ct);
                return AgentPage<AgentReassessmentEvent>.Of(
                    visible.OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.Id), page, pageSize, e =>
                        new AgentReassessmentEvent(e.Id, e.TriggerType, e.Origin, AgentReadMap.Title(e.Title),
                            AgentReadMap.Text(e.Description), e.OccurredAt, e.IncidentId, e.KriId, e.KriReadingId,
                            e.KriBreachEndedAt, e.DeclaredById, e.CreatedAt,
                            AgentCappedList<AgentReassessmentEventTrigger>.Of((e.Triggers ?? new()).OrderBy(t => t.Id),
                                t => new AgentReassessmentEventTrigger(t.Id, t.RiskId, t.State), AgentResultLimits.NestedPageSize),
                            AgentVersions.ReassessmentEvent(e)));
            });

    // GET /Monitoring/Reassessment/Triggers (ReadPolicy = RequireRiskmanagement).
    private static IAgentTool ReassessmentTriggers(AgentReadServices s, AgentWorkspaceServices w) =>
        new AgentReadTool<AgentPage<AgentReassessmentTrigger>>("list_reassessment_triggers",
            "The Reassessment section's triggers, newest first: which risk an event asks to be reassessed (trigger, event and " +
            "risk ids, trigger type, origin), when it was raised, its state and the review that answered it. Optionally only " +
            "one risk's, or only those still pending.",
            RiskRead,
            AgentSchema.Object(With(new[]
            {
                RiskFilter("triggers"), AgentSchema.Flag("pending_only", "Only triggers no review has answered yet (default false).")
            }, AgentSchema.Paging())),
            async (call, args, ct) =>
            {
                var riskId = args.OptionalId("risk_id");
                var pendingOnly = args.Flag("pending_only", false);
                var (page, pageSize) = args.Paging();
                var risks = await RiskLinksAsync(s, call);
                if (riskId is { } asked) await call.Classification.EnsureVisibleAsync(risks(asked), cancellationToken: ct);
                var all = await w.Monitoring.GetTriggersAsync(riskId, pendingOnly) ?? throw AgentToolErrors.NoAnswerError();
                var visible = await call.Classification.KeepAsync(all, t => risks(t.RiskId), ct);
                return AgentPage<AgentReassessmentTrigger>.Of(
                    visible.OrderByDescending(t => t.RaisedAt).ThenByDescending(t => t.Id), page, pageSize, t =>
                        new AgentReassessmentTrigger(t.Id, t.EventId, t.TriggerType, t.Origin, t.RiskId, t.RaisedAt, t.State,
                            t.AnsweredByReviewId, t.AnsweredAt));
            });

    // ---- list_risk_archives --------------------------------------------------------------------------------------------------

    // GET /RiskArchive/Risks and /RiskArchive/Risks/{riskId} (ReadPolicy = RequireRiskmanagement). Reviews are a sign-off
    // (S80 D9): counted, never listed.
    private static IAgentTool Archives(AgentReadServices s, AgentWorkspaceServices w) =>
        new AgentReadTool<AgentPage<AgentRiskArchive>>("list_risk_archives",
            "The Archive section: archive entries — the risk id, status and state, justification, the status before, when " +
            "and by whom (user id) it was archived, the next review due and whether overdue, how many reviews and the last, " +
            "the reopening (when, why, origin, by whom, the event), the conditions that reopen it — and each one's version. " +
            "By default the live entries; due_only for those due a review, include_ended for ended ones too; risk_id for " +
            $"every entry of one risk (the other filters then do not apply). At most {ArchivePageSize} a page.",
            RiskRead,
            AgentSchema.Object(With(new[]
            {
                RiskFilter("archive entries"),
                AgentSchema.Flag("due_only", "Only entries due a review (default false)."),
                AgentSchema.Flag("include_ended", "Include entries that ended (default false).")
            }, AgentSchema.PagingUpTo(ArchivePageSize))),
            async (call, args, ct) =>
            {
                var riskId = args.OptionalId("risk_id");
                var dueOnly = args.Flag("due_only", false);
                var includeEnded = args.Flag("include_ended", false);
                var (page, pageSize) = args.Paging(ArchivePageSize);
                var risks = await RiskLinksAsync(s, call);
                List<RiskArchiveDto> all;
                if (riskId is { } asked)
                {
                    await call.Classification.EnsureVisibleAsync(risks(asked), cancellationToken: ct);
                    all = await w.DecisionCycle.GetRiskArchivesAsync(asked) ?? throw AgentToolErrors.NoAnswerError();
                }
                else all = await w.DecisionCycle.GetArchivesAsync(dueOnly, includeEnded) ?? throw AgentToolErrors.NoAnswerError();
                var visible = await call.Classification.KeepAsync(all, a => risks(a.RiskId), ct);
                return AgentPage<AgentRiskArchive>.Of(visible.OrderByDescending(a => a.ArchivedAt).ThenByDescending(a => a.Id),
                    page, pageSize, a => new AgentRiskArchive(a.Id, a.RiskId, a.Status, a.State,
                        AgentReadMap.Text(a.Justification), AgentReadMap.Title(a.PreviousStatus), a.ArchivedAt, a.ArchivedById,
                        a.NextReviewDueAt, a.ReviewOverdue, a.LastReviewedAt, (a.Reviews ?? new()).Count, a.ReopenedAt,
                        a.ReopenOrigin, a.ReopenedById, AgentReadMap.Text(a.ReopenReason), a.ReopenEventId,
                        AgentCappedList<AgentArchiveCondition>.Of(a.Conditions,
                            c => new AgentArchiveCondition(c.TriggerType, AgentReadMap.Title(c.Description)),
                            AgentResultLimits.NestedPageSize),
                        AgentVersions.RiskArchive(a)));
            });

    // ---- list_incident_backtests, get_incident_backtest ----------------------------------------------------------------------

    // GET /Backtesting (ReadPolicy = RequireRiskmanagement). A backtest is classified by the entity its incident is filed
    // under, the one the report carries.
    private static IAgentTool Backtests(AgentWorkspaceServices w) =>
        new AgentReadTool<AgentBacktestReport>("list_incident_backtests",
            "The Backtesting section: over a period (from and to; the section's default when absent) and optionally one " +
            "entity, the counts (incidents, near misses, assessed, not foreseen, registered after, foreseen and treated or " +
            "dismissed), the rates, and a page of the incidents — incident id, kind, entity id, when it occurred, the " +
            "outcome, when and by whom (user id) it was assessed, how many risks it is compared with and how many are hidden.",
            RiskRead,
            AgentSchema.Object(With(new[]
            {
                AgentSchema.Date("from", "The period's first day"), AgentSchema.Date("to", "The period's last day"),
                AgentSchema.OptionalId("entity_id", "Only incidents filed under this entity.")
            }, AgentSchema.Paging())),
            async (call, args, ct) =>
            {
                var from = args.OptionalDate("from");
                var to = args.OptionalDate("to");
                if (from is { } first && to is { } last && last < first) throw Invalid("Argument 'to' is before 'from'.");
                var entityId = args.OptionalId("entity_id");
                var (page, pageSize) = args.Paging();
                if (entityId is { } asked)
                    await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(asked), cancellationToken: ct);
                var report = await w.DecisionCycle.GetBacktestingReportAsync(Utc(from), Utc(to), entityId)
                             ?? throw AgentToolErrors.NoAnswerError();
                var visible = await call.Classification.KeepAsync(report.Items ?? new(),
                    b => AgentItemLinks.ForEntity(b.EntityId), ct);
                return new AgentBacktestReport(report.From, report.To, report.EntityId, report.Incidents, report.NearMisses,
                    report.Assessed, report.NotAssessed, report.NotForeseen, report.RegisteredAfterOccurrence,
                    report.ForeseenTreated, report.ForeseenDismissed, report.UnforeseenRate, report.FalseNegativeRate,
                    report.AssessedShare, report.Truncated,
                    AgentPage<AgentIncidentBacktestSummary>.Of(visible, page, pageSize, b => new AgentIncidentBacktestSummary(
                        b.IncidentId, b.Kind, b.EntityId, b.OccurredAt, b.Outcome, b.AssessedAt, b.AssessedById,
                        (b.Risks ?? new()).Count, b.HiddenRiskCount)));
            });

    // GET /Backtesting/Incidents/{incidentId} (ReadPolicy = RequireRiskmanagement); its risks are classified through GET /Risks.
    private static IAgentTool Backtest(AgentReadServices s, AgentWorkspaceServices w) =>
        new AgentReadTool<AgentIncidentBacktest>("get_incident_backtest",
            "One incident's backtest: the incident id, kind, entity id and when it occurred, the outcome and the assessor's " +
            "note, when and by whom (user id) it was assessed, the risks it is compared with by id (when registered, whether " +
            "before the incident, whether dismissed then and why), how many are hidden, and its version, which " +
            "assess_incident_backtest takes.",
            RiskRead,
            AgentSchema.Object(AgentSchema.Id("incident_id", "The incident id.")),
            async (call, args, ct) =>
            {
                var id = args.Id("incident_id");
                var backtest = await w.DecisionCycle.GetIncidentBacktestAsync(id) ?? throw AgentToolErrors.NoAnswerError();
                await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(backtest.EntityId), cancellationToken: ct);
                var risks = await RiskLinksAsync(s, call);
                var compared = await call.Classification.KeepAsync(backtest.Risks ?? new(), r => risks(r.RiskId), ct);
                return new AgentIncidentBacktest(backtest.IncidentId, backtest.Kind, backtest.EntityId, backtest.OccurredAt,
                    backtest.Outcome, backtest.AssessedAt, backtest.AssessedById, AgentReadMap.Text(backtest.Note),
                    AgentCappedList<AgentBacktestRisk>.Of(compared, r => new AgentBacktestRisk(r.RiskId, r.RegisteredAt,
                        r.RegisteredBeforeOccurrence, r.DismissedAtOccurrence, Clipped(r.DismissalReasons, MaxDismissalReasons)),
                        RowsWithText),
                    backtest.HiddenRiskCount, AgentVersions.IncidentBacktest(backtest));
            });

    // ---- list_committees, get_committee --------------------------------------------------------------------------------------

    // GET /RiskCommittees (ReadPolicy = RequireRiskmanagement).
    private static IAgentTool Committees(AgentWorkspaceServices w) =>
        new AgentReadTool<AgentPage<AgentCommitteeSummary>>("list_committees",
            "The Committees section: each risk committee's name, entity id, required approvals, when retired, how many " +
            "members and when it last changed, with its version. Retired ones only with include_retired.",
            RiskRead,
            AgentSchema.Object(With(new[] { AgentSchema.Flag("include_retired", "Include retired committees (default false).") },
                AgentSchema.Paging())),
            async (call, args, ct) =>
            {
                var includeRetired = args.Flag("include_retired", false);
                var (page, pageSize) = args.Paging();
                var all = await w.DecisionCycle.GetCommitteesAsync(includeRetired) ?? throw AgentToolErrors.NoAnswerError();
                var visible = await call.Classification.KeepAsync(all, c => AgentItemLinks.ForEntity(c.EntityId), ct);
                return AgentPage<AgentCommitteeSummary>.Of(visible, page, pageSize, c => new AgentCommitteeSummary(c.Id,
                    AgentReadMap.Title(c.Name), c.EntityId, c.RequiredApprovals, c.RetiredAt, (c.Members ?? new()).Count,
                    c.CreatedAt, c.UpdatedAt, AgentVersions.Committee(c)));
            });

    // GET /RiskCommittees/{id} and /RiskCommittees/Decisions?committeeId= (ReadPolicy = RequireRiskmanagement). A vote is an
    // approval (S80 D5): a decision carries its tallies, never who voted how.
    private static IAgentTool Committee(AgentReadServices s, AgentWorkspaceServices w) =>
        new AgentReadTool<AgentCommittee>("get_committee",
            "One risk committee: name, mandate, entity id, required approvals, members by user id (when and by whom added), " +
            "its version, and a page of its decisions, newest first — risk id, kind, status, the acceptance it renews or " +
            "made, name, justification, compensating controls, expiry, minutes reference, who opened it and when, when " +
            "closed, why withdrawn, and the tallies (approvals, rejections, abstentions, eligible voters). Never the votes. For " +
            "a user who may retire committees, also total_dependants (its members), which retire_committee takes as " +
            "expected_dependant_count.",
            RiskRead,
            AgentSchema.Object(AgentSchema.Id("committee_id", "The committee id."),
                AgentReadToolCatalog.NestedPage("decision_page", "decisions"), AgentReadToolCatalog.ItemsPerPage),
            async (call, args, ct) =>
            {
                var id = args.Id("committee_id");
                var decisionPage = AgentReadToolCatalog.NestedPageOf(args, "decision_page");
                var perPage = AgentReadToolCatalog.ItemsPerPageOf(args);
                var committee = await w.DecisionCycle.GetCommitteeAsync(id) ?? throw AgentToolErrors.NoAnswerError();
                await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(committee.EntityId), cancellationToken: ct);
                var decisions = await w.DecisionCycle.GetCommitteeDecisionsAsync(committeeId: id)
                                ?? throw AgentToolErrors.NoAnswerError();
                var risks = await RiskLinksAsync(s, call);
                var visible = await call.Classification.KeepAsync(decisions.Where(d => d.CommitteeId == id),
                    d => risks(d.RiskId), ct);
                return new AgentCommittee(committee.Id, AgentReadMap.Title(committee.Name), AgentReadMap.Text(committee.Mandate),
                    committee.EntityId, committee.RequiredApprovals, committee.RetiredAt, committee.CreatedAt,
                    committee.UpdatedAt, committee.UpdatedById,
                    AgentCappedList<AgentCommitteeMember>.Of((committee.Members ?? new()).OrderBy(m => m.UserId),
                        m => new AgentCommitteeMember(m.UserId, m.AddedAt, m.AddedById)),
                    AgentPage<AgentCommitteeDecision>.Of(visible.OrderByDescending(d => d.OpenedAt).ThenByDescending(d => d.Id),
                        decisionPage, perPage, d => new AgentCommitteeDecision(d.Id, d.RiskId, d.Kind, d.RenewsAcceptanceId,
                            d.Status, d.RequiredApprovals, AgentReadMap.Title(d.Name), AgentReadMap.Text(d.BusinessJustification),
                            AgentReadMap.Text(d.CompensatingControls), d.ExpiresAt, AgentReadMap.Title(d.MinutesReference),
                            d.OpenedById, d.OpenedAt, d.ClosedAt, AgentReadMap.Text(d.WithdrawalReason), d.AcceptanceId,
                            d.Approvals, d.Rejections, d.Abstentions, d.EligibleVoters)),
                    AgentVersions.Committee(committee),
                    EditTools.AgentWritePermissions.CommitteeDefinition.IsHeldBy(call.User) ? (committee.Members ?? new()).Count : null);
            });
}
