using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DAL.Enums;
using GUIClient.Agents.ReadTools;
using GUIClient.Tools.Track9;
using Model.AiGovernance;
using Tools.AiGovernance;

namespace GUIClient.Agents.EditTools;

/// <summary>What a reading tool did, by ids and numbers (S80 D3): no name, method, evidence or reason.</summary>
/// <param name="Outcome">recorded, voided, or already_recorded (nothing written, no dialog).</param>
/// <param name="Value">What the reading holds; for the human override rate, the one NetRisk computed.</param>
/// <param name="EvaluationState">Where the model's evaluation stands now; null when it could not be read back.</param>
/// <param name="Version">The model's version now; null when it could not be read back.</param>
public sealed record AgentAiModelReadingResult(string Outcome, int ModelId, int ReadingId, AiModelMetric Metric, decimal Value,
    AiModelEvaluationState? EvaluationState, string? Version);

// T656 (S80 O5): a model's metric readings. A reading is recorded and voided, never edited, and never overridden: the human
// override rate is a reading NetRisk computes from the overrides people recorded, which no tool records, voids or reads.
public static partial class AgentAiModelTools
{
    public const string RecordToolName = "record_ai_model_reading";
    public const string VoidToolName = "void_ai_model_reading";

    public const string ReadingField = "reading";
    public const string PeriodField = "period";
    public const string SampleSizeField = "sample_size";
    public const string MethodField = "method";
    public const string EvidenceReferenceField = "evidence_reference";

    private const string MetricArgument = "metric";
    private const string ValueArgument = "value";
    private const string MeasuredAtArgument = "measured_at";
    private const string PeriodStartArgument = "period_start";
    private const string PeriodEndArgument = "period_end";

    /// <summary>What the dialog says where an ordinary reading shows its value: the server computes this one (S53 D8).</summary>
    private const string ComputedByNetRisk = "computed by NetRisk from the overrides people recorded in the period";

    // ---- record_ai_model_reading ---------------------------------------------------------------------------------------

    // GET /AiModels/{id} and /AiModels/{id}/Readings (RequireAiGovernanceRead) and POST /AiModels/{id}/Readings
    // ([PermissionAuthorize(ai_governance_manage)]).
    private static IAgentTool Record(AgentWorkspaceServices w) => new AgentEditTool(RecordToolName,
        "Record one metric reading of an AI model's current version, as the AI models section does. Accuracy, precision, recall and " +
        "calibration are fractions from 0 to 1 and drift is a statistic from 0 to 1000, each with when it was measured. The human " +
        "override rate takes no value and no measured_at: NetRisk computes it from the overrides people recorded in the period over " +
        "sample_size, the outputs they reviewed in it; recording an override is a person's own act and no tool does it. A reading " +
        "from before the current version was in use is refused, and so is one of a retired model. A reading is never edited, only " +
        "voided. The same reading of the current version is answered already_recorded, with nothing written and no dialog. The " +
        "user approves every reading on screen.",
        AgentWritePermissions.AiModelWrite,
        AgentSchema.Object(AgentSchema.Id("model_id", "The AI model."), AgentWorkspaceWrites.Version("AI model", ReadTool),
            AgentSchema.Choice<AiModelMetric>(MetricArgument, "What was measured.") with { Item3 = true },
            AgentSchema.Number(ValueArgument, 0m, AiGovernanceLimits.MaxDriftValue,
                "The value, at most six decimals: 0 to 1, or 0 to 1000 for drift. Required, except for human_override_rate, which takes none."),
            AgentWorkspaceWrites.Moment(MeasuredAtArgument,
                "When it was measured. Required, except for human_override_rate, measured at the end of its period."),
            AgentWorkspaceWrites.Moment(PeriodStartArgument, "When the period it covers starts; with period_end. Required for human_override_rate."),
            AgentWorkspaceWrites.Moment(PeriodEndArgument, "When that period ends, after it starts."),
            AgentSchema.Int(SampleSizeField, 1, AiGovernanceLimits.MaxSampleSize,
                "How many cases it covers. Required for human_override_rate: the outputs people reviewed in the period."),
            AgentWorkspaceWrites.Text(MethodField, AiGovernanceLimits.MaxMethodLength, "How it was measured." + CasesOnly),
            AgentWorkspaceWrites.Text(EvidenceReferenceField, AiGovernanceLimits.MaxEvidenceReferenceLength,
                "Where the evidence is kept, one line." + CasesOnly)),
        async (call, args, ct) =>
        {
            var id = args.Id("model_id");
            var version = args.Version();
            var request = ReadingOf(args);

            var model = await ModelAsync(call.Classification, w, id, ct);
            if (AgentVersions.AiModel(model) != version) throw AgentEditArgs.Stale(ReadTool);
            EnsureNotRetired(model);
            EnsureOfTheCurrentVersion(model, request.PeriodStart, PeriodStartArgument);
            EnsureOfTheCurrentVersion(model, request.MeasuredAt, MeasuredAtArgument);

            var item = new AgentItemRef(AgentItemKinds.AiModel, id);
            var label = AgentRiskReviewTools.Label(model.Name);
            var before = await ReadingsAsync(w, id);
            if (Same(before, model, request).FirstOrDefault() is { } same)
            {
                // Idempotence: a retry after a time-out lands here. Nothing to write and nothing to ask.
                var already = new AgentEditPlan(item, label, Array.Empty<AgentFieldChange>(), AgentKriTools.AlreadyRecorded,
                    _ => Task.FromResult<string?>(null));
                already.ReportResult(Answer(AgentKriTools.AlreadyRecorded, same, model));
                return already;
            }

            var metric = AgentSchema.ChoiceName(request.Metric!.Value);
            var changes = new List<AgentFieldChange>
            {
                new(ReadingField, null, (request.Value is { } value
                    ? $"{metric} {AgentWorkspaceWrites.Number(value)}, measured {AgentWorkspaceWrites.Moment(request.MeasuredAt!.Value)}"
                    : metric + ", " + ComputedByNetRisk) + ", of version " + AgentRiskReviewTools.Label(model.Version))
            };
            if (request.PeriodStart is { } start && request.PeriodEnd is { } end)
                changes.Add(new AgentFieldChange(PeriodField, null, Period(start, end)));
            if (request.SampleSize is { } sample) changes.Add(new AgentFieldChange(SampleSizeField, null, AgentWorkspaceWrites.Number(sample)));
            if (request.Method is not null) changes.Add(new AgentFieldChange(MethodField, null, request.Method));
            if (request.EvidenceReference is not null)
                changes.Add(new AgentFieldChange(EvidenceReferenceField, null, request.EvidenceReference));

            AgentEditPlan? plan = null;
            plan = new AgentEditPlan(item, label, changes, AgentKriTools.Recorded, async cancellation =>
            {
                var fresh = await ModelAsync(AgentEntityTools.FreshClassification(call), w, id, cancellation);
                var known = await ReadingsAsync(w, id);
                // A reading is not in the model's version: the same one recorded meanwhile would be a second.
                if (AgentVersions.AiModel(fresh) != version || Same(known, fresh, request).Any())
                    throw AgentEditArgs.ChangedSincePrepared(ReadTool);

                var ids = known.Select(r => r.Id).ToHashSet();
                var recorded = await AgentWorkspaceWrites.SendAsync(() => w.AiModels.RecordReadingAsync(id, request),
                    "NetRisk refused this reading: the model was retired.", ReadTool,
                    async () => Same(await ReadingsAsync(w, id), fresh, request).FirstOrDefault(r => !ids.Contains(r.Id)));
                await ReportAsync(plan!, w, item, AgentKriTools.Recorded, recorded, changes, " reading recorded");
                return null;
            }, version) { SideEffectsKey = RecordSideEffectsKey };
            return plan;
        }, alwaysConfirms: true, resultType: typeof(AgentAiModelReadingResult));

    /// <summary>The reading asked for, screened by the server's own rules (<c>AiGovernanceService.ValidateReading</c>).</summary>
    private static AiModelReadingRequest ReadingOf(AgentEditArgs a)
    {
        var metric = a.OptionalChoice<AiModelMetric>(MetricArgument) ?? throw AgentWorkspaceWrites.Required(MetricArgument);
        var value = a.OptionalNumber(ValueArgument, 0m, AiGovernanceLimits.MaxDriftValue, AiGovernanceLimits.MetricValueScale);
        var now = DateTime.UtcNow;
        var measuredAt = a.OptionalUtc(MeasuredAtArgument, Earliest, now);
        var start = a.OptionalUtc(PeriodStartArgument, Earliest, now);
        var end = a.OptionalUtc(PeriodEndArgument, Earliest, now);
        var sample = a.OptionalInt(SampleSizeField, 1, AiGovernanceLimits.MaxSampleSize);
        var method = Described(a, MethodField, AiGovernanceLimits.MaxMethodLength);
        var evidence = Described(a, EvidenceReferenceField, AiGovernanceLimits.MaxEvidenceReferenceLength, oneLine: true);

        if ((start is null) != (end is null)) throw AgentWorkspaceWrites.Required(start is null ? PeriodStartArgument : PeriodEndArgument);
        if (end <= start) throw AgentRiskReviewTools.Invalid(PeriodEndArgument, "must be after the period starts");

        if (metric == AiModelMetric.HumanOverrideRate)
        {
            // Never typed: a rate an agent states is not one NetRisk computed from what people recorded (S53 D8).
            if (value is not null)
                throw AgentRiskReviewTools.Invalid(ValueArgument, "is not taken for human_override_rate: NetRisk computes it");
            if (measuredAt is not null)
                throw AgentRiskReviewTools.Invalid(MeasuredAtArgument, "is not taken for human_override_rate: it is measured at the end of its period");
            if (start is null) throw AgentWorkspaceWrites.Required(PeriodStartArgument);
            if (sample is null) throw AgentWorkspaceWrites.Required(SampleSizeField);
        }
        else
        {
            if (value is not { } measured) throw AgentWorkspaceWrites.Required(ValueArgument);
            if (!AiModelEvaluator.IsInRange(metric, measured))
                throw AgentRiskReviewTools.Invalid(ValueArgument, "must be a fraction from 0 to 1 for this metric");
            if (measuredAt is null) throw AgentWorkspaceWrites.Required(MeasuredAtArgument);
        }
        return Track9AiGovernanceForms.BuildReading(metric, value, measuredAt, start, end, sample, method, evidence);
    }

    /// <summary>What the server refuses a moment for (<c>AiGovernanceService.RequireOfCurrentVersion</c>), told before the user is asked.</summary>
    private static void EnsureOfTheCurrentVersion(AiModelDto model, DateTime? at, string argument)
    {
        if (at is { } when && model.VersionSince is { } since && when < since)
            throw AgentRiskReviewTools.Invalid(argument,
                "is from before the model's current version was in use (model_version_since in " + ReadTool + "), so it is not of that version");
    }

    /// <summary>The live readings of the model's current version that say what <paramref name="request"/> asks, newest first.</summary>
    private static IEnumerable<AiModelReadingDto> Same(IEnumerable<AiModelReadingDto> readings, AiModelDto model, AiModelReadingRequest request) =>
        readings.Where(r => r.VoidedAt is null && r.Metric == request.Metric && string.Equals(r.ModelVersion, model.Version, StringComparison.Ordinal)
                            && r.PeriodStart?.Ticks == request.PeriodStart?.Ticks && r.PeriodEnd?.Ticks == request.PeriodEnd?.Ticks
                            && r.SampleSize == request.SampleSize
                            // The rate's value and moment are NetRisk's: its period and sample say which reading it is.
                            && (request.Metric == AiModelMetric.HumanOverrideRate ||
                                r.Value == request.Value && r.MeasuredAt.Ticks == request.MeasuredAt!.Value.Ticks))
            .OrderByDescending(r => r.Id);

    // ---- void_ai_model_reading -----------------------------------------------------------------------------------------

    // GET /AiModels/{id} and /AiModels/{id}/Readings (RequireAiGovernanceRead) and POST
    // /AiModels/{id}/Readings/{readingId}/Void ([PermissionAuthorize(ai_governance_manage)]).
    private static IAgentTool Void(AgentWorkspaceServices w) => new AgentEditTool(VoidToolName,
        "Void one reading of an AI model that was recorded wrongly, as the AI models section does: it stays in the history with the " +
        "reason and no longer counts, so the metric may read not evaluated again, and a voiding cannot be undone. It is not how a " +
        "person's decision against the model's output is recorded: no tool does that. A retired model's readings are kept as they " +
        "are. Reading ids come from " + ReadTool + ". The user approves every voiding on screen.",
        AgentWritePermissions.AiModelWrite,
        AgentSchema.Object(AgentSchema.Id("model_id", "The AI model."), AgentSchema.Id("reading_id", "The reading to void."),
            AgentWorkspaceWrites.Version("AI model", ReadTool),
            AgentWorkspaceWrites.Text(AgentDeletionContract.ReasonArgument, AiGovernanceLimits.MaxVoidOrRetireReasonLength,
                "Why the reading does not count.", required: true, min: AgentWorkspaceWrites.ReasonMinLength)),
        async (call, args, ct) =>
        {
            var id = args.Id("model_id");
            var readingId = args.Id("reading_id");
            var version = args.Version();
            var reason = AgentWorkspaceWrites.Reason(args, AgentDeletionContract.ReasonArgument, AiGovernanceLimits.MaxVoidOrRetireReasonLength);
            if (LooksPersonal(AgentDeletionContract.ReasonArgument, reason) is { } personal) throw personal;

            var model = await ModelAsync(call.Classification, w, id, ct);
            if (AgentVersions.AiModel(model) != version) throw AgentEditArgs.Stale(ReadTool);
            EnsureNotRetired(model);
            var reading = (await ReadingsAsync(w, id)).FirstOrDefault(r => r.Id == readingId)
                          ?? throw AgentToolErrors.NotFoundError("reading of this AI model");
            if (reading.VoidedAt is not null)
                throw new AgentToolException(AgentToolErrors.Invalid, "This reading is already voided. Nothing was written.");

            var changes = new List<AgentFieldChange> { new(ReadingField, InWords(reading), AgentKriTools.Voided) };
            if (reading is { PeriodStart: { } start, PeriodEnd: { } end }) changes.Add(new AgentFieldChange(PeriodField, Period(start, end), null));
            changes.Add(new AgentFieldChange(AgentDeletionContract.ReasonArgument, null, reason));

            var item = new AgentItemRef(AgentItemKinds.AiModel, id);
            AgentEditPlan? plan = null;
            plan = new AgentEditPlan(item, AgentRiskReviewTools.Label(model.Name), changes, AgentKriTools.Voided, async cancellation =>
            {
                var fresh = await ModelAsync(AgentEntityTools.FreshClassification(call), w, id, cancellation);
                // A reading is not in the model's version: one voided meanwhile is not what the user saw.
                if (AgentVersions.AiModel(fresh) != version ||
                    (await ReadingsAsync(w, id)).FirstOrDefault(r => r.Id == readingId) is not { VoidedAt: null } now || InWords(now) != InWords(reading))
                    throw AgentEditArgs.ChangedSincePrepared(ReadTool);

                var voided = await AgentWorkspaceWrites.SendAsync(
                    () => w.AiModels.VoidReadingAsync(id, readingId, new AiGovernanceReasonRequest { Reason = reason }),
                    "NetRisk refused to void this reading: it is already voided, or the model was retired.", ReadTool,
                    async () => (await ReadingsAsync(w, id)).FirstOrDefault(r => r.Id == readingId && r.VoidedAt is not null));
                await ReportAsync(plan!, w, item, AgentKriTools.Voided, voided, changes,
                    " reading " + AgentWorkspaceWrites.Number(readingId) + " voided");
                return null;
            }, version) { SideEffectsKey = VoidSideEffectsKey, AcknowledgementKeys = new[] { AckVoidPermanentKey } };
            return plan;
        }, alwaysConfirms: true, resultType: typeof(AgentAiModelReadingResult));

    // ---- shared ------------------------------------------------------------------------------------------------------

    /// <summary>The model's readings, voided ones included, as <c>get_ai_model</c> reads them.</summary>
    private static async Task<List<AiModelReadingDto>> ReadingsAsync(AgentWorkspaceServices w, int modelId) =>
        (await w.AiModels.GetReadingsAsync(modelId, null, includeVoided: true) ?? throw AgentToolErrors.NoAnswerError())
        .Where(r => r.ModelId == modelId).ToList();

    private static string InWords(AiModelReadingDto r) =>
        $"{AgentSchema.ChoiceName(r.Metric)} {AgentWorkspaceWrites.Number(r.Value)}, measured {AgentWorkspaceWrites.Moment(r.MeasuredAt)}, " +
        "of version " + AgentRiskReviewTools.Label(r.ModelVersion);

    private static string Period(DateTime start, DateTime end) =>
        AgentWorkspaceWrites.Moment(start) + " to " + AgentWorkspaceWrites.Moment(end);

    private static AgentAiModelReadingResult Answer(string outcome, AiModelReadingDto reading, AiModelDto? model) => new(outcome,
        reading.ModelId, reading.Id, reading.Metric, reading.Value, model?.Evaluation?.State, model is null ? null : AgentVersions.AiModel(model));

    /// <summary>The write landed: its answer names the evaluation it left, read back, since the route answers the reading alone.</summary>
    private static async Task ReportAsync(AgentEditPlan plan, AgentWorkspaceServices w, AgentItemRef item, string outcome,
        AiModelReadingDto reading, IReadOnlyList<AgentFieldChange> changes, string audited)
    {
        var after = await AgentWorkspaceWrites.TryReadAsync<AiModelDto>(async () => await w.AiModels.GetModelAsync(item.Id));
        plan.ReportResult(Answer(outcome, reading, after), new[] { (item, (IReadOnlyList<string>)changes.Select(c => c.Field).ToList()) },
            item + audited);
    }
}
