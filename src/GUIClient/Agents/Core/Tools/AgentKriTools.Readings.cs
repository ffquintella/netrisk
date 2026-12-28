using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using GUIClient.Agents.ReadTools;
using Model.Monitoring;
using Tools.Monitoring;

namespace GUIClient.Agents.EditTools;

/// <summary>What a reading tool did, by ids and the indicator's state after it (S80 D3): no name, note or reason.</summary>
/// <param name="Outcome">recorded, voided, or already_recorded (nothing written, no dialog).</param>
public sealed record AgentKriReadingResult(string Outcome, int KriId, int? ReadingId, KriState State, decimal? LatestValue,
    bool LastReadingBreached, int? OpenBreachEventId, string Version);

// T644 (S80): an indicator's readings and the risks it governs. Whoever may submit risks writes them, as in the section.
public static partial class AgentKriTools
{
    public const string RecordToolName = "record_kri_reading";
    public const string VoidToolName = "void_kri_reading";
    public const string LinkToolName = "link_kri_risk";
    public const string UnlinkToolName = "unlink_kri_risk";

    public const string Recorded = "recorded";
    public const string AlreadyRecorded = "already_recorded";
    public const string Voided = "voided";

    // ---- record_kri_reading ------------------------------------------------------------------------------------------

    // GET /Monitoring/Kris/{id} and POST /Monitoring/Kris/{id}/Readings (RequireRiskmanagement; RequireSubmitRisk).
    private static IAgentTool Record(AgentEditServices s, AgentWorkspaceServices w) => new AgentEditTool(RecordToolName,
        "Record one reading of a key risk indicator, as the Indicators (KRI) section does: the value, when it was observed and " +
        "an optional note. A reading is never edited, only voided. One beyond the tolerance opens a breach: every open risk the " +
        "indicator governs is asked to be reassessed, and an archive that watches indicators is reopened. While the latest " +
        "reading is beyond the tolerance, a newer one within it is refused: that ends a gate's refusal and stays with the user. " +
        "The same value observed at the same moment is answered already_recorded. The user approves every reading on screen.",
        AgentWritePermissions.RiskRegisterWrite,
        AgentSchema.Object(AgentSchema.Id("kri_id", "The indicator."), AgentWorkspaceWrites.Version("indicator", ReadTool),
            AgentSchema.Number("value", -MonitoringLimits.MaxValue, MonitoringLimits.MaxValue,
                "The value, in the indicator's unit. At most four decimals.", required: true),
            AgentWorkspaceWrites.Moment("observed_at", "When the value was observed, not when it is recorded.", required: true),
            AgentWorkspaceWrites.Text(NoteField, MonitoringLimits.MaxNoteLength, "Where the value comes from or what explains it.")),
        async (call, args, ct) =>
        {
            var id = args.Id("kri_id");
            var version = args.Version();
            var value = Value(args, "value") ?? throw AgentWorkspaceWrites.Required("value");
            var observedAt = args.OptionalUtc("observed_at", MonitoringLimits.Earliest, DateTime.UtcNow + MonitoringLimits.ClockSkew)
                             ?? throw AgentWorkspaceWrites.Required("observed_at");
            var note = args.Text(NoteField, MonitoringLimits.MaxNoteLength);

            var kri = await KriAsync(call.Classification, w, id, ct);
            if (AgentVersions.Kri(kri) != version) throw AgentEditArgs.Stale(ReadTool);
            EnsureNotRetired(kri);

            var item = new AgentItemRef(AgentItemKinds.Kri, id);
            var label = AgentRiskReviewTools.Label(kri.Name);
            KriReadingDto? Found(KriDetailDto k, IReadOnlySet<int>? known) => (k.Readings ?? new())
                .Where(r => r.VoidedAt is null && r.Value == value && r.ObservedAt.Ticks == observedAt.Ticks && known?.Contains(r.Id) != true)
                .OrderByDescending(r => r.Id).FirstOrDefault();
            if (Found(kri, null) is { } same)
            {
                // Idempotence: a retry after a time-out lands here. Nothing to write and nothing to ask.
                var plan0 = new AgentEditPlan(item, label, Array.Empty<AgentFieldChange>(), AlreadyRecorded,
                    _ => Task.FromResult<string?>(null));
                plan0.ReportResult(Answer(AlreadyRecorded, kri, same.Id));
                return plan0;
            }

            var reading = new KriObservation(int.MaxValue, value, observedAt);
            KriStatusDto After(KriDetailDto k) => Projected(k, Observations(k).Append(reading));
            if (Gates(kri) && !After(kri).LastReadingBreached) throw EndsABreach("A newer reading within tolerance");
            IReadOnlyList<int> Reached(KriDetailDto k) =>
                !Gates(k) && After(k).LastReadingBreached ? LinkedIds(k) : Array.Empty<int>();
            var state = await StateAsync(call.Classification, s, w, kri, Reached, ct);

            var changes = new List<AgentFieldChange>
            {
                new(ReadingField, null, WithUnit(value, kri.Unit) + ", observed " + AgentWorkspaceWrites.Moment(observedAt)),
                new(BeyondToleranceField, null, Beyond(kri, value))
            };
            if (note is not null) changes.Add(new AgentFieldChange(NoteField, null, note));
            var fields = changes.Select(c => c.Field).ToList();
            changes.AddRange(state.Reassessed.Rows());
            var opens = !Gates(kri) && After(kri).LastReadingBreached;

            var known = (kri.Readings ?? new()).Select(r => r.Id).ToHashSet();
            AgentEditPlan? plan = null;
            plan = new AgentEditPlan(item, label, changes, Recorded, async cancellation =>
            {
                await EnsureUnchangedAsync(call, s, w, state, Reached, cancellation);
                var after = await AgentWorkspaceWrites.SendAsync(() => w.Monitoring.RecordReadingAsync(id,
                        new KriReadingRequest { Value = value, ObservedAt = observedAt, Note = note }),
                    "NetRisk refused this reading: the indicator is retired.", ReadTool,
                    // The server saves a reading and only then evaluates the indicator: a failure may hide one that landed.
                    async () => await w.Monitoring.GetKriAsync(id) is { } now && Found(now, known) is not null ? now : null);
                plan!.ReportResult(Answer(Recorded, after, Found(after, known)?.Id), Touched(item, fields, state.Reassessed),
                    item + " reading recorded");
                return null;
            }, version)
            {
                SideEffectsKey = RecordSideEffectsKey, AcknowledgementKeys = opens ? new[] { AckBreachKey } : Array.Empty<string>()
            };
            return plan;
        }, alwaysConfirms: true, resultType: typeof(AgentKriReadingResult));

    // ---- void_kri_reading --------------------------------------------------------------------------------------------

    // GET /Monitoring/Kris/{id} and POST /Monitoring/Kris/{id}/Readings/{readingId}/Void (RequireSubmitRisk).
    private static IAgentTool Void(AgentEditServices s, AgentWorkspaceServices w) => new AgentEditTool(VoidToolName,
        "Void one reading of a key risk indicator that was recorded wrongly, as the Indicators (KRI) section does: it stays in " +
        "the history with the reason and no longer counts, and a voiding cannot be undone. Voiding the reading that holds the " +
        "indicator beyond its tolerance is refused: that ends a gate's refusal and stays with the user. Reading ids come from " +
        ReadTool + ". The user approves every voiding on screen.",
        AgentWritePermissions.RiskRegisterWrite,
        AgentSchema.Object(AgentSchema.Id("kri_id", "The indicator."), AgentSchema.Id("reading_id", "The reading to void."),
            AgentWorkspaceWrites.Version("indicator", ReadTool),
            AgentWorkspaceWrites.Text(ReasonField, MonitoringLimits.MaxVoidReasonLength, "Why the reading does not count.",
                required: true, min: AgentWorkspaceWrites.ReasonMinLength)),
        async (call, args, ct) =>
        {
            var id = args.Id("kri_id");
            var readingId = args.Id("reading_id");
            var version = args.Version();
            var reason = AgentWorkspaceWrites.Reason(args, ReasonField, MonitoringLimits.MaxVoidReasonLength);

            var kri = await KriAsync(call.Classification, w, id, ct);
            if (AgentVersions.Kri(kri) != version) throw AgentEditArgs.Stale(ReadTool);
            var reading = (kri.Readings ?? new()).FirstOrDefault(r => r.Id == readingId)
                          ?? throw AgentToolErrors.NotFoundError("reading of this indicator");
            if (reading.VoidedAt is not null)
                throw new AgentToolException(AgentToolErrors.Invalid, "This reading is already voided. Nothing was written.");

            KriStatusDto After(KriDetailDto k) => Projected(k, Observations(k).Where(r => r.Id != readingId));
            if (Gates(kri) && !After(kri).LastReadingBreached) throw EndsABreach("Voiding this reading");
            IReadOnlyList<int> Reached(KriDetailDto k) =>
                !Gates(k) && After(k).LastReadingBreached ? LinkedIds(k) : Array.Empty<int>();
            var state = await StateAsync(call.Classification, s, w, kri, Reached, ct);

            var changes = new List<AgentFieldChange>
            {
                new(ReadingField, WithUnit(reading.Value, kri.Unit) + ", observed " + AgentWorkspaceWrites.Moment(reading.ObservedAt),
                    "voided"),
                new(ReasonField, null, reason)
            };
            var fields = changes.Select(c => c.Field).ToList();
            changes.AddRange(state.Reassessed.Rows());
            var acknowledgements = new List<string> { AckVoidPermanentKey };
            if (!Gates(kri) && After(kri).LastReadingBreached) acknowledgements.Add(AckBreachKey);

            var item = new AgentItemRef(AgentItemKinds.Kri, id);
            AgentEditPlan? plan = null;
            plan = new AgentEditPlan(item, AgentRiskReviewTools.Label(kri.Name), changes, Voided, async cancellation =>
            {
                await EnsureUnchangedAsync(call, s, w, state, Reached, cancellation);
                var after = await AgentWorkspaceWrites.SendAsync(() => w.Monitoring.VoidReadingAsync(id, readingId,
                        new KriReadingVoidRequest { Reason = reason }),
                    "NetRisk refused to void this reading: it is already voided.", ReadTool,
                    async () => await w.Monitoring.GetKriAsync(id) is { } now
                                && now.Readings?.Any(r => r.Id == readingId && r.VoidedAt is not null) == true ? now : null);
                plan!.ReportResult(Answer(Voided, after, readingId), Touched(item, fields, state.Reassessed),
                    item + " reading " + AgentWorkspaceWrites.Number(readingId) + " voided");
                return null;
            }, version) { SideEffectsKey = VoidSideEffectsKey, AcknowledgementKeys = acknowledgements };
            return plan;
        }, alwaysConfirms: true, resultType: typeof(AgentKriReadingResult));

    // ---- link_kri_risk, unlink_kri_risk --------------------------------------------------------------------------------

    private const string LinkNote =
        " A risk this user cannot see — missing or outside the user's scope — gets one answer. The user approves every " +
        "change on screen and sees the risk by subject; the answer carries ids only.";

    // PUT /Monitoring/Kris/{id}/Risks/{riskId} (RequireSubmitRisk).
    private static IAgentTool Link(AgentEditServices s, AgentWorkspaceServices w) => LinkTool(s, w, LinkToolName, link: true,
        "Link one existing risk to a key risk indicator, as the Indicators (KRI) section does: the indicator then governs the " +
        "risk, and while its latest reading is beyond the tolerance the risk cannot be accepted. An indicator of an entity " +
        "governs only that entity's risks; a retired one takes none. A risk already linked is answered already_linked, with " +
        "nothing written and no dialog. The indicator's risks are listed by " + ReadTool + ".");

    // DELETE /Monitoring/Kris/{id}/Risks/{riskId} (RequireSubmitRisk).
    private static IAgentTool Unlink(AgentEditServices s, AgentWorkspaceServices w) => LinkTool(s, w, UnlinkToolName, link: false,
        "Remove one risk's link from a key risk indicator; the link must exist now (" + ReadTool + "). The indicator then no " +
        "longer gates the risk; both stay as they are, and the link can be made again. While the indicator's latest reading is " +
        "beyond its tolerance it is refused: that ends a gate's refusal and stays with the user.");

    private static IAgentTool LinkTool(AgentEditServices s, AgentWorkspaceServices w, string name, bool link, string description) =>
        new AgentEditTool(name, description + LinkNote, AgentWritePermissions.RiskRegisterWrite,
            AgentSchema.Object(AgentSchema.Id("kri_id", "The indicator."), AgentSchema.Id("risk_id", "The risk id.")),
            (call, args, ct) => LinkAsync(s, w, call, args, link, ct), alwaysConfirms: true, resultType: typeof(AgentRiskLinkResult));

    private static async Task<AgentEditPlan> LinkAsync(AgentEditServices s, AgentWorkspaceServices w, AgentToolCall call,
        AgentEditArgs args, bool link, CancellationToken ct)
    {
        var id = args.Id("kri_id");
        var riskId = args.Id("risk_id");
        var kri = await KriAsync(call.Classification, w, id, ct);
        var risk = (await AgentWorkspaceWrites.RisksAsync(call.Classification, s, new[] { riskId }, ct)).Single();
        var isLinked = LinkedIds(kri).Contains(riskId);

        var item = new AgentItemRef(AgentItemKinds.Kri, id);
        var label = AgentRiskReviewTools.Label(kri.Name);
        AgentRiskLinkResult Result(string outcome) => new(outcome, AgentItemKinds.Kri, id, null, riskId);
        if (link && isLinked)
        {
            var already = new AgentEditPlan(item, label, Array.Empty<AgentFieldChange>(), AgentRiskLinkTools.AlreadyLinked,
                _ => Task.FromResult<string?>(null));
            already.ReportResult(Result(AgentRiskLinkTools.AlreadyLinked));
            return already;
        }
        if (!link && !isLinked)
            throw new AgentToolException(AgentToolErrors.Invalid,
                $"Risk #{AgentWorkspaceWrites.Number(riskId)} is not linked to this indicator. Nothing was written; read {ReadTool} again.");
        if (link)
        {
            EnsureNotRetired(kri);
            if (kri.EntityId is { } entity && entity != risk.EntityId)
                throw AgentWorkspaceWrites.RefusedByRule("The indicator belongs to another entity than the risk.");
        }
        else if (Gates(kri)) throw EndsABreach("Unlinking the risk");

        // A breach in progress reaches a newly governed risk at once (MonitoringService.LinkRiskAsync).
        IReadOnlyList<int> Reached(KriDetailDto k) => link && Gates(k) ? new[] { riskId } : Array.Empty<int>();
        var state = await StateAsync(call.Classification, s, w, kri, Reached, ct);
        var shown = AgentWorkspaceWrites.Shown(new[] { risk });

        var field = (link ? AgentRiskLinkTools.LinkedFieldPrefix : AgentRiskLinkTools.UnlinkedFieldPrefix) + AgentWorkspaceWrites.Number(riskId);
        var named = AgentWorkspaceWrites.Named(risk);
        var changes = new List<AgentFieldChange> { link ? new(field, null, named) : new(field, named, null) };
        changes.AddRange(state.Reassessed.Rows());
        var outcome = link ? AgentRiskLinkTools.Linked : AgentRiskLinkTools.Unlinked;
        var refused = link
            ? "NetRisk refused this link: the indicator is retired, or belongs to another entity than the risk."
            : "NetRisk refused to remove this link.";

        AgentEditPlan? plan = null;
        plan = new AgentEditPlan(item, label, changes, outcome, async cancellation =>
        {
            await EnsureUnchangedAsync(call, s, w, state, Reached, cancellation);
            await AgentWorkspaceWrites.RisksUnchangedAsync(AgentEntityTools.FreshClassification(call), s, new[] { riskId }, shown,
                ReadTool, cancellation);
            if (link) await AgentWorkspaceWrites.SendAsync(() => w.Monitoring.LinkRiskAsync(id, riskId), refused, ReadTool);
            else await AgentWorkspaceWrites.SendAsync(() => w.Monitoring.UnlinkRiskAsync(id, riskId), refused, ReadTool);
            plan!.ReportResult(Result(outcome), Touched(item, new[] { field }, state.Reassessed), item + ": " + field);
            return null;
        })
        {
            SideEffectsKey = link ? LinkSideEffectsKey : UnlinkSideEffectsKey,
            AcknowledgementKeys = !link ? new[] { AckUnlinkKey } : Gates(kri) ? new[] { AckBreachKey } : Array.Empty<string>()
        };
        return plan;
    }

    // ---- shared ----------------------------------------------------------------------------------------------------

    /// <summary>The indicator, read now; refused when its entity is withheld (T362).</summary>
    private static async Task<KriDetailDto> KriAsync(AgentClassificationScope classification, AgentWorkspaceServices w, int id,
        CancellationToken ct)
    {
        var kri = await w.Monitoring.GetKriAsync(id) ?? throw AgentToolErrors.NoAnswerError();
        await classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(kri.EntityId), edit: true, ct);
        return kri;
    }

    private static void EnsureNotRetired(KriDto kri)
    {
        if (kri.RetiredAt is not null)
            throw AgentWorkspaceWrites.RefusedByRule("This indicator is retired, which cannot be undone; it takes no change.");
    }

    /// <summary>
    /// The indicator refuses the acceptance of the risks it governs (<c>RiskAcceptancesService.EnsureIndicatorsWithinTolerance</c>):
    /// its latest reading, however old, is beyond the tolerance. Asked whatever risks this user sees linked: others may be.
    /// </summary>
    private static bool Gates(KriDto kri) => kri.RetiredAt is null && kri.Status?.LastReadingBreached == true;

    private static AgentToolException EndsABreach(string what) => AgentWorkspaceWrites.RefusedByRule(
        "The indicator's latest reading is beyond its tolerance, which refuses the acceptance of the risks it governs. " + what +
        " would end that, so it stays with the user, in the Indicators (KRI) section. The user was not asked.");

    private static IReadOnlyList<int> LinkedIds(KriDetailDto kri) =>
        (kri.Risks ?? new()).Select(r => r.RiskId).Distinct().OrderBy(id => id).ToList();

    private static IEnumerable<KriObservation> Observations(KriDetailDto kri) => (kri.Readings ?? new()).Select(r =>
        new KriObservation(r.Id, r.Value, r.ObservedAt, r.VoidedAt is not null, r.CreatedAt));

    /// <summary>Where the indicator would stand with these readings, by the rule the server applies (<see cref="KriEvaluator"/>).</summary>
    private static KriStatusDto Projected(KriDetailDto kri, IEnumerable<KriObservation> readings) => Evaluated(
        new KriThresholds(kri.Direction, kri.ToleranceThreshold, kri.WarningThreshold, kri.MaxReadingAgeDays, kri.RetiredAt is not null),
        readings);

    /// <summary>Where it would stand under a changed definition.</summary>
    private static KriStatusDto Projected(KriDetailDto kri, KriRequest definition) => Evaluated(
        new KriThresholds(definition.Direction!.Value, definition.ToleranceThreshold!.Value, definition.WarningThreshold,
            definition.MaxReadingAgeDays!.Value), Observations(kri));

    // A reading the server accepted as clock skew counts too: the question is what the last one says, not since when.
    private static KriStatusDto Evaluated(KriThresholds thresholds, IEnumerable<KriObservation> readings) =>
        KriEvaluator.Evaluate(thresholds, readings, DateTime.UtcNow + MonitoringLimits.ClockSkew);

    private static string Beyond(KriDetailDto kri, decimal value) =>
        KriEvaluator.Breaches(kri.Direction, kri.ToleranceThreshold, value)
            ? "yes: the tolerance is " + WithUnit(kri.ToleranceThreshold, kri.Unit)
            : "no";

    private static string WithUnit(decimal value, string? unit) =>
        (AgentWorkspaceWrites.Number(value) + " " + AgentWriteDisplay.Line(unit)).TrimEnd();

    private static AgentKriReadingResult Answer(string outcome, KriDetailDto kri, int? readingId)
    {
        var status = kri.Status ?? new KriStatusDto();
        return new AgentKriReadingResult(outcome, kri.Id, readingId, status.State, status.LatestValue, status.LastReadingBreached,
            kri.OpenBreachEventId, AgentVersions.Kri(kri));
    }

    private static IReadOnlyList<(AgentItemRef, IReadOnlyList<string>)> Touched(AgentItemRef item, IReadOnlyList<string> fields,
        AgentWorkspaceWrites.Reassessment reassessed) => new[] { (item, fields) }.Concat(reassessed.Touched()).ToList();

    /// <summary>What the dialog rests on: the indicator, its readings, breach and risks, and what the write sets off.</summary>
    private sealed record KriShown(KriDetailDto Kri, AgentWorkspaceWrites.Reassessment Reassessed)
    {
        public string Key => string.Join("|", AgentVersions.Kri(Kri), Kri.Status?.LastReadingBreached, Kri.Status?.LatestReadingId,
            Kri.OpenBreachEventId, string.Join(",", (Kri.Readings ?? new()).OrderBy(r => r.Id).Select(r => r.Id + ":" + (r.VoidedAt is not null))),
            string.Join(",", LinkedIds(Kri)), Reassessed.Key);
    }

    /// <param name="reached">The risks a breach the write opens would reach; each is classified, and a withheld one refuses the write.</param>
    private static async Task<KriShown> StateAsync(AgentClassificationScope classification, AgentEditServices s, AgentWorkspaceServices w,
        KriDetailDto kri, Func<KriDetailDto, IReadOnlyList<int>> reached, CancellationToken ct)
    {
        var ids = reached(kri);
        if (ids.Count == 0) return new KriShown(kri, AgentWorkspaceWrites.Reassessment.None);
        var risks = await AgentWorkspaceWrites.RisksAsync(classification, s, ids, ct);
        var effect = await AgentWorkspaceWrites.ReassessmentOfAsync(w.DecisionCycle, risks, ReassessmentTriggerType.NewDataOrKriBreach);
        // A closed risk no archive watches is left alone by a breach: nothing to show.
        return new KriShown(kri, effect with { Skipped = Array.Empty<Risk>() });
    }

    /// <summary>Everything read again after the approval, under a classification view of its own; any difference is stale.</summary>
    private static async Task EnsureUnchangedAsync(AgentToolCall call, AgentEditServices s, AgentWorkspaceServices w, KriShown shown,
        Func<KriDetailDto, IReadOnlyList<int>> reached, CancellationToken ct)
    {
        var classification = AgentEntityTools.FreshClassification(call);
        KriShown now;
        try
        {
            now = await StateAsync(classification, s, w, await KriAsync(classification, w, shown.Kri.Id, ct), reached, ct);
        }
        catch (AgentToolException ex) when (ex.Status == AgentToolErrors.NotFound)
        {
            throw AgentEditArgs.ChangedSincePrepared(ReadTool);
        }
        if (now.Key != shown.Key) throw AgentEditArgs.ChangedSincePrepared(ReadTool);
    }
}
