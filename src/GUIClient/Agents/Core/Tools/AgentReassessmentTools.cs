using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Enums;
using GUIClient.Agents.ReadTools;
using Model.DecisionCycle;
using Model.Monitoring;

namespace GUIClient.Agents.EditTools;

/// <summary>What a reassessment tool did, by risk ids (S80 D3): asked to be reassessed, reopened, left closed, already reached.</summary>
/// <param name="Outcome">created, applied, already_applied or already_exists (the last two: nothing written, no dialog).</param>
public sealed record AgentReassessmentResult(string Outcome, int EventId, ReassessmentTriggerType TriggerType,
    IReadOnlyList<int> ReassessedRiskIds, IReadOnlyList<int> ReopenedRiskIds, IReadOnlyList<int> SkippedClosedRiskIds,
    IReadOnlyList<int> AlreadyTriggeredRiskIds, string? Version);

/// <summary>
/// T645 (S80 D1, D8): the Reassessment section's two writes. An event is declared and may be applied to more risks; the
/// section neither edits nor deletes one, so there is no tool that does. Always confirmed: every risk named is shown with
/// what the event does to it — asked to be reassessed, reopened from an archive that watches this trigger, or skipped.
/// </summary>
public static class AgentReassessmentTools
{
    public const string DeclareToolName = "declare_reassessment_event";
    public const string AddRisksToolName = "add_reassessment_event_risks";
    private const string ReadTool = "list_reassessment_events";

    public const string TriggerTypeField = "trigger_type";
    public const string TitleField = "title";
    public const string DescriptionField = "description";
    public const string OccurredAtField = "occurred_at";
    public const string IncidentField = "incident";

    public const string Created = "created";
    public const string Applied = "applied";
    public const string AlreadyApplied = "already_applied";
    public const string AlreadyExists = "already_exists";

    public static IReadOnlyList<string> Fields { get; } =
        new[] { TriggerTypeField, TitleField, DescriptionField, OccurredAtField, IncidentField };

    public static IReadOnlyList<string> FieldPrefixes => AgentWorkspaceWrites.ReassessmentFieldPrefixes;

    /// <summary>Dialog lines and boxes (three <c>Localization*.resx</c>).</summary>
    public const string SideEffectsKey = "AgentReassessmentEventSideEffectsMSG";
    public const string AckReopensKey = "AgentAckReassessmentReopensArchiveMSG";

    public static IReadOnlyList<string> DialogKeys { get; } = new[] { SideEffectsKey, AckReopensKey };

    public static IEnumerable<IAgentTool> Edits(AgentEditServices s)
    {
        if (s.Workspace is not { } w) yield break;
        yield return Declare(s, w);
        yield return AddRisks(s, w);
    }

    // ---- declare_reassessment_event ------------------------------------------------------------------------------------

    // GET /Monitoring/Reassessment/Events, /RiskArchive/Risks/{riskId}, /Backtesting/Incidents/{id} (RequireRiskmanagement) and
    // POST /Monitoring/Reassessment/Events (RequireSubmitRisk).
    private static IAgentTool Declare(AgentEditServices s, AgentWorkspaceServices w) => new AgentEditTool(DeclareToolName,
        "Declare one event that asks risks to be reassessed, as the Reassessment section does: its trigger type, a title, when it " +
        "happened and the 1 to 50 risks it touches. NetRisk requests a review of each open one; a closed one is reopened only when " +
        "its archive watches this trigger type, and is otherwise skipped. A significant incident or near miss may name its " +
        "incident, once. An event cannot be changed or deleted afterwards, only applied to more risks " +
        "(add_reassessment_event_risks). One with the same type, title and moment is answered already_exists. The user " +
        "approves every event on screen and sees each risk by subject.",
        AgentWritePermissions.RiskRegisterWrite,
        AgentSchema.Object(
            AgentSchema.Choice<ReassessmentTriggerType>(TriggerTypeField, "What kind of change it is.") with { Item3 = true },
            AgentWorkspaceWrites.Text(TitleField, MonitoringLimits.MaxTitleLength, "What changed, one line.", required: true),
            AgentWorkspaceWrites.Moment(OccurredAtField, "When it happened.", required: true),
            AgentWorkspaceWrites.RiskIds("risk_ids", "The risks it touches, from search_risks.", required: true),
            AgentWorkspaceWrites.Text(DescriptionField, MonitoringLimits.MaxDescriptionLength, "What happened and why it matters."),
            AgentSchema.OptionalId("incident_id", "The incident or near miss, for a significant_incident_or_near_miss only.")),
        async (call, args, ct) =>
        {
            var type = args.OptionalChoice<ReassessmentTriggerType>(TriggerTypeField) ?? throw AgentWorkspaceWrites.Required(TriggerTypeField);
            var title = args.Text(TitleField, MonitoringLimits.MaxTitleLength, required: true)!;
            if (title.IndexOfAny(['\n', '\r']) >= 0) throw AgentRiskReviewTools.Invalid(TitleField, "must be one line");
            var occurredAt = args.OptionalUtc(OccurredAtField, MonitoringLimits.Earliest, DateTime.UtcNow + MonitoringLimits.ClockSkew)
                             ?? throw AgentWorkspaceWrites.Required(OccurredAtField);
            var riskIds = args.IdList("risk_ids", AgentWorkspaceWrites.MaxRisksPerCall) ?? throw AgentWorkspaceWrites.Required("risk_ids");
            var description = args.Text(DescriptionField, MonitoringLimits.MaxDescriptionLength);
            var incidentId = args.OptionalId("incident_id");
            if (incidentId is not null && type != ReassessmentTriggerType.SignificantIncidentOrNearMiss)
                throw AgentRiskReviewTools.Invalid("incident_id", "applies only to a significant_incident_or_near_miss event");

            var risks = await AgentWorkspaceWrites.RisksAsync(call.Classification, s, riskIds, ct);
            var incident = incidentId is { } named ? await IncidentAsync(call.Classification, w, named, ct) : null;

            var before = await EventsAsync(w);
            bool Same(ReassessmentEventDto e) => e.Origin == ReassessmentEventOrigin.Declared && e.TriggerType == type &&
                e.OccurredAt.Ticks == occurredAt.Ticks && string.Equals(e.Title?.Trim(), title, StringComparison.OrdinalIgnoreCase);
            foreach (var same in before.Where(Same).OrderBy(e => e.Id))
            {
                // Idempotence (a retry after a time-out lands here); one that touches a withheld risk is not mentioned.
                if (await call.Classification.IsExcludedAsync(await LinksAsync(call.Classification, s, same), ct)) continue;
                var existing = AgentEditPlan.NewItem(AgentItemKinds.ReassessmentEvent, AgentRiskReviewTools.Label(same.Title),
                    Array.Empty<AgentFieldChange>(), _ => throw new InvalidOperationException("Nothing to create."));
                existing.ReportResult(new AgentReassessmentResult(AlreadyExists, same.Id, type, [], [], [],
                    riskIds.Where(Reached(same).Contains).ToList(), AgentVersions.ReassessmentEvent(same)));
                return existing;
            }
            if (incidentId is not null && before.Any(e => e.IncidentId == incidentId))
                throw AgentWorkspaceWrites.RefusedByRule("This incident already has a reassessment event; apply that one to more " +
                                                         "risks with add_reassessment_event_risks (" + ReadTool + ").");

            var effect = await AgentWorkspaceWrites.ReassessmentOfAsync(w.DecisionCycle, risks, type);
            if (effect.Reached.Count == 0) throw NothingToReassess();

            var changes = new List<AgentFieldChange>
            {
                new(TriggerTypeField, null, AgentSchema.ChoiceName(type)), new(TitleField, null, title),
                new(OccurredAtField, null, AgentWorkspaceWrites.Moment(occurredAt))
            };
            if (description is not null) changes.Add(new AgentFieldChange(DescriptionField, null, description));
            if (incident is not null) changes.Add(new AgentFieldChange(IncidentField, null, Named(incident)));
            var fields = changes.Select(c => c.Field).ToList();
            changes.AddRange(effect.Rows());

            var shown = AgentWorkspaceWrites.Shown(risks);
            var known = before.Select(e => e.Id).ToHashSet();
            AgentEditPlan? plan = null;
            plan = AgentEditPlan.NewItem(AgentItemKinds.ReassessmentEvent, AgentRiskReviewTools.Label(title), changes, async cancellation =>
            {
                var classification = AgentEntityTools.FreshClassification(call);
                var fresh = await AgentWorkspaceWrites.RisksUnchangedAsync(classification, s, riskIds, shown, ReadTool, cancellation);
                if ((await AgentWorkspaceWrites.ReassessmentOfAsync(w.DecisionCycle, fresh, type)).Key != effect.Key)
                    throw AgentEditArgs.ChangedSincePrepared(ReadTool);
                if (incident is not null && Named(await IncidentAsync(classification, w, incident.IncidentId, cancellation)) != Named(incident))
                    throw AgentEditArgs.ChangedSincePrepared(ReadTool);
                var now = await EventsAsync(w);
                if (now.Any(e => !known.Contains(e.Id) && (Same(e) || incidentId is not null && e.IncidentId == incidentId)))
                    throw new AgentToolException(AgentToolErrors.Stale,
                        "This event, or one of this incident, was declared after your change was prepared. Nothing was written; read " +
                        ReadTool + " again.");

                var saved = await AgentWorkspaceWrites.SendAsync(() => w.Monitoring.DeclareEventAsync(new ReassessmentEventRequest
                    {
                        Type = type, Title = title, Description = description, OccurredAt = occurredAt, IncidentId = incidentId,
                        RiskIds = riskIds.ToList()
                    }),
                    "NetRisk refused this event: its incident already has one, or every risk named is closed.", ReadTool,
                    async () => (await EventsAsync(w)).FirstOrDefault(e => !known.Contains(e.Id) && Same(e)));

                var version = await VersionAsync(w, saved.Id);
                var item = new AgentItemRef(AgentItemKinds.ReassessmentEvent, saved.Id);
                plan!.ReportResult(Answer(Created, saved, riskIds, [], effect, version), Touched(item, fields, effect),
                    item + " declared on " + AgentWorkspaceWrites.Number(effect.Reached.Count) + " risk(s)");
                return new AgentCreatedItem(saved.Id, version);
            }, SideEffectsKey, effect.Reopened.Count > 0 ? new[] { AckReopensKey } : null);
            return plan;
        }, createsItems: true, resultType: typeof(AgentReassessmentResult));

    // ---- add_reassessment_event_risks ----------------------------------------------------------------------------------

    // GET /Monitoring/Reassessment/Events, /RiskArchive/Risks/{riskId} and POST /Monitoring/Reassessment/Events/{eventId}/Risks
    // (RequireRiskmanagement; RequireSubmitRisk).
    private static IAgentTool AddRisks(AgentEditServices s, AgentWorkspaceServices w) => new AgentEditTool(AddRisksToolName,
        "Apply one declared reassessment event to 1 to 50 more risks, as the Reassessment section does, with the same effect as when " +
        "it was declared: a review is requested of each open risk, a closed one is reopened only when its archive watches the " +
        "event's trigger type. A risk the event already reached is reported, never asked twice. The event of an indicator's breach " +
        "takes no risk here: link the risk to the indicator (link_kri_risk). The user approves every change on screen.",
        AgentWritePermissions.RiskRegisterWrite,
        AgentSchema.Object(AgentSchema.Id("event_id", "The event, from " + ReadTool + "."),
            AgentWorkspaceWrites.Version("event", ReadTool),
            AgentWorkspaceWrites.RiskIds("risk_ids", "The risks to add, from search_risks.", required: true)),
        async (call, args, ct) =>
        {
            var id = args.Id("event_id");
            var version = args.Version();
            var riskIds = args.IdList("risk_ids", AgentWorkspaceWrites.MaxRisksPerCall) ?? throw AgentWorkspaceWrites.Required("risk_ids");

            var declared = (await EventsAsync(w)).FirstOrDefault(e => e.Id == id) ?? throw AgentToolErrors.NotFoundError("reassessment event");
            await call.Classification.EnsureVisibleAsync(await LinksAsync(call.Classification, s, declared), edit: true, ct);
            if (AgentVersions.ReassessmentEvent(declared) != version) throw AgentEditArgs.Stale(ReadTool);
            if (declared.Origin == ReassessmentEventOrigin.KriBreach)
                throw AgentWorkspaceWrites.RefusedByRule(
                    "This event is an indicator's breach: its risks are those the indicator governs. Link the risk with link_kri_risk instead.");

            var risks = await AgentWorkspaceWrites.RisksAsync(call.Classification, s, riskIds, ct);
            var already = riskIds.Where(Reached(declared).Contains).ToList();
            var added = risks.Where(r => !already.Contains(r.Id)).ToList();
            var item = new AgentItemRef(AgentItemKinds.ReassessmentEvent, id);
            var label = AgentRiskReviewTools.Label(declared.Title);
            if (added.Count == 0)
            {
                var done = new AgentEditPlan(item, label, Array.Empty<AgentFieldChange>(), AlreadyApplied, _ => Task.FromResult<string?>(null));
                done.ReportResult(new AgentReassessmentResult(AlreadyApplied, id, declared.TriggerType, [], [], [], already, version));
                return done;
            }

            var effect = await AgentWorkspaceWrites.ReassessmentOfAsync(w.DecisionCycle, added, declared.TriggerType);
            if (effect.Reached.Count == 0) throw NothingToReassess();
            var changes = effect.Rows().ToList();
            var fields = changes.Select(c => c.Field).ToList();
            var shown = AgentWorkspaceWrites.Shown(risks);

            AgentEditPlan? plan = null;
            plan = new AgentEditPlan(item, label, changes, Applied, async cancellation =>
            {
                var classification = AgentEntityTools.FreshClassification(call);
                var fresh = (await EventsAsync(w)).FirstOrDefault(e => e.Id == id) ?? throw AgentEditArgs.ChangedSincePrepared(ReadTool);
                if (AgentVersions.ReassessmentEvent(fresh) != version) throw AgentEditArgs.ChangedSincePrepared(ReadTool);
                await classification.EnsureVisibleAsync(await LinksAsync(classification, s, fresh), edit: true, cancellation);
                var now = await AgentWorkspaceWrites.RisksUnchangedAsync(classification, s, riskIds, shown, ReadTool, cancellation);
                var effectNow = await AgentWorkspaceWrites.ReassessmentOfAsync(w.DecisionCycle,
                    now.Where(r => !already.Contains(r.Id)).ToList(), declared.TriggerType);
                if (effectNow.Key != effect.Key) throw AgentEditArgs.ChangedSincePrepared(ReadTool);

                var saved = await AgentWorkspaceWrites.SendAsync(
                    () => w.Monitoring.AddEventRisksAsync(id, new ReassessmentRisksRequest { RiskIds = riskIds.ToList() }),
                    "NetRisk refused to apply this event to these risks.", ReadTool,
                    async () => (await EventsAsync(w)).FirstOrDefault(e => e.Id == id && effect.Reached.All(r => Reached(e).Contains(r.Id))));
                plan!.ReportResult(Answer(Applied, saved, riskIds, already, effect, await VersionAsync(w, id)), Touched(item, fields, effect),
                    item + " applied to " + AgentWorkspaceWrites.Number(effect.Reached.Count) + " risk(s)");
                return null;
            }, version)
            {
                SideEffectsKey = SideEffectsKey,
                AcknowledgementKeys = effect.Reopened.Count > 0 ? new[] { AckReopensKey } : Array.Empty<string>()
            };
            return plan;
        }, alwaysConfirms: true, resultType: typeof(AgentReassessmentResult));

    // ---- shared ----------------------------------------------------------------------------------------------------

    private static async Task<List<ReassessmentEventDto>> EventsAsync(AgentWorkspaceServices w) =>
        await w.Monitoring.GetEventsAsync(null, MonitoringLimits.MaxListLimit) ?? throw AgentToolErrors.NoAnswerError();

    private static HashSet<int> Reached(ReassessmentEventDto e) => (e.Triggers ?? new()).Select(t => t.RiskId).ToHashSet();

    private static AgentToolException NothingToReassess() => AgentWorkspaceWrites.RefusedByRule(
        "Every risk named is closed, and none has an archive that watches this trigger type, so nothing would be reassessed.");

    /// <summary>The risks an event reached, classified as list_reassessment_events does; one the register does not list withholds it.</summary>
    private static async Task<AgentItemLinks> LinksAsync(AgentClassificationScope classification, AgentEditServices s, ReassessmentEventDto e)
    {
        if (!classification.IsActive || Reached(e) is not { Count: > 0 } reached) return AgentItemLinks.Nothing;
        var register = await s.Risks.GetAllRisksAsync(includeClosed: true) ?? throw AgentToolErrors.NoAnswerError();
        return AgentWorkspaceReadTools.Union(reached.Select(id =>
            register.FirstOrDefault(r => r.Id == id) is { } risk ? AgentItemLinks.ForRisk(risk) : AgentItemLinks.Unclassifiable));
    }

    /// <summary>The incident as the workspace names it (<c>GET /Backtesting/Incidents/{id}</c>); refused when withheld (T362).</summary>
    private static async Task<BacktestIncidentDto> IncidentAsync(AgentClassificationScope classification, AgentWorkspaceServices w, int id,
        CancellationToken ct)
    {
        var incident = await w.DecisionCycle.GetIncidentBacktestAsync(id) ?? throw AgentToolErrors.NoAnswerError();
        await classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(incident.EntityId), edit: true, ct);
        return incident;
    }

    private static string Named(BacktestIncidentDto incident) =>
        AgentEntityResponsibleTools.Quoted(incident.IncidentName) + " (#" + AgentWorkspaceWrites.Number(incident.IncidentId) + ")";

    /// <summary>The version list_reassessment_events hands out, read back: the write's own answer is not yet rounded as stored.</summary>
    private static async Task<string?> VersionAsync(AgentWorkspaceServices w, int id)
    {
        var stored = await AgentWorkspaceWrites.TryReadAsync(async () => (await EventsAsync(w)).FirstOrDefault(e => e.Id == id));
        return stored is null ? null : AgentVersions.ReassessmentEvent(stored);
    }

    /// <summary>What landed: the risks the saved event reached, told apart by what the user was shown.</summary>
    private static AgentReassessmentResult Answer(string outcome, ReassessmentEventDto saved, IReadOnlyList<int> asked,
        IReadOnlyList<int> already, AgentWorkspaceWrites.Reassessment effect, string? version)
    {
        var reached = Reached(saved);
        var landed = asked.Where(id => reached.Contains(id) && !already.Contains(id)).ToList();
        var reopened = effect.Reopened.Select(r => r.Id).Concat(saved.ReopenedArchivedRiskIds ?? new()).ToHashSet();
        return new AgentReassessmentResult(outcome, saved.Id, saved.TriggerType, landed.Where(id => !reopened.Contains(id)).ToList(),
            landed.Where(reopened.Contains).ToList(), asked.Where(id => !reached.Contains(id)).ToList(), already, version);
    }

    private static IReadOnlyList<(AgentItemRef, IReadOnlyList<string>)> Touched(AgentItemRef item, IReadOnlyList<string> fields,
        AgentWorkspaceWrites.Reassessment effect) => new[] { (item, fields) }.Concat(effect.Touched()).ToList();
}
