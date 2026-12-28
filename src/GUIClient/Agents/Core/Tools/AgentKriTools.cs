using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using DAL.Enums;
using GUIClient.Agents.ReadTools;
using Model.DTO;
using Model.Monitoring;
using Tools.Monitoring;

namespace GUIClient.Agents.EditTools;

/// <summary>
/// T643, T644 (S80 D1, D4, D8): the Indicators (KRI) section's writes. The definition is an administrator's, and the section
/// has no delete: retiring is it. A write that would end a breach — the refusal Gate B by indicator rests on (S49 §4.8) — is
/// refused before the user is asked and left to the section (S66, S67; why is in S80, "M102").
/// </summary>
public static partial class AgentKriTools
{
    public const string CreateToolName = "create_kri";
    public const string UpdateToolName = "update_kri";
    public const string RetireToolName = "retire_kri";
    private const string ReadTool = "get_kri";

    public const string NameField = "name";
    public const string DescriptionField = "description";
    public const string CategoryField = "category";
    public const string SourceField = "source";
    public const string UnitField = "unit";
    public const string DirectionField = "direction";
    public const string ToleranceField = "tolerance_threshold";
    public const string WarningField = "warning_threshold";
    public const string RationaleField = "tolerance_rationale";
    public const string MaxAgeField = "max_reading_age_days";
    public const string OwnerField = "owner";
    public const string EntityField = "entity";
    public const string LatestValueField = "latest_value";
    public const string RisksNoLongerGatedField = "risks_no_longer_gated";
    public const string ReadingField = "reading";
    public const string NoteField = "note";
    public const string ReasonField = "reason";
    public const string BeyondToleranceField = "beyond_tolerance";

    /// <summary>The row naming a risk a retired indicator governed: "risk #5".</summary>
    public const string RiskFieldPrefix = "risk #";

    public static IReadOnlyList<string> Fields { get; } = new[]
    {
        NameField, DescriptionField, CategoryField, SourceField, UnitField, DirectionField, ToleranceField, WarningField,
        RationaleField, MaxAgeField, OwnerField, EntityField, LatestValueField, RisksNoLongerGatedField, ReadingField, NoteField,
        ReasonField, BeyondToleranceField
    };

    public static IReadOnlyList<string> FieldPrefixes { get; } = AgentWorkspaceWrites.ReassessmentFieldPrefixes
        .Concat(new[] { RiskFieldPrefix, AgentRiskLinkTools.LinkedFieldPrefix, AgentRiskLinkTools.UnlinkedFieldPrefix }).ToList();

    /// <summary>Dialog lines and boxes (three <c>Localization*.resx</c>).</summary>
    public const string CreateSideEffectsKey = "AgentCreateKriSideEffectsMSG";
    public const string UpdateSideEffectsKey = "AgentUpdateKriSideEffectsMSG";
    public const string RetireSideEffectsKey = "AgentRetireKriSideEffectsMSG";
    public const string RecordSideEffectsKey = "AgentRecordKriReadingSideEffectsMSG";
    public const string VoidSideEffectsKey = "AgentVoidKriReadingSideEffectsMSG";
    public const string LinkSideEffectsKey = "AgentLinkKriRiskSideEffectsMSG";
    public const string UnlinkSideEffectsKey = "AgentUnlinkKriRiskSideEffectsMSG";
    public const string AckRelaxedKey = "AgentAckKriRelaxedMSG";
    public const string AckBreachKey = "AgentAckKriBreachMSG";
    public const string AckVoidPermanentKey = "AgentAckVoidKriReadingPermanentMSG";
    public const string AckUnlinkKey = "AgentAckUnlinkKriRiskMSG";
    public const string AckRetirePermanentKey = "AgentAckRetireKriPermanentMSG";
    public const string AckRetireRisksKey = "AgentAckRetireKriRisksMSG";

    public static IReadOnlyList<string> DialogKeys { get; } = new[]
    {
        CreateSideEffectsKey, UpdateSideEffectsKey, RetireSideEffectsKey, RecordSideEffectsKey, VoidSideEffectsKey,
        LinkSideEffectsKey, UnlinkSideEffectsKey, AckRelaxedKey, AckBreachKey, AckVoidPermanentKey, AckUnlinkKey,
        AckRetirePermanentKey, AckRetireRisksKey
    };

    public static IEnumerable<IAgentTool> Edits(AgentEditServices s)
    {
        if (s.Workspace is not { } w) yield break;
        yield return Create(s, w);
        yield return Update(s, w);
        yield return Retire(s, w);
        yield return Record(s, w);
        yield return Void(s, w);
        yield return Link(s, w);
        yield return Unlink(s, w);
    }

    // ---- the definition's arguments ----------------------------------------------------------------------------------

    private static (string, JsonObject, bool)[] Definition(bool creating) => new[]
    {
        AgentWorkspaceWrites.Text(NameField, MonitoringLimits.MaxNameLength, "The indicator's name, one line.", creating),
        AgentSchema.Choice<KriCategory>(CategoryField, "What it measures.") with { Item3 = creating },
        AgentWorkspaceWrites.Text(SourceField, MonitoringLimits.MaxSourceLength,
            "Where its readings come from: the system, the report or the role.", creating),
        AgentWorkspaceWrites.Text(UnitField, MonitoringLimits.MaxUnitLength, "The unit of its values (%, hours, records).", creating),
        AgentSchema.Choice<KriDirection>(DirectionField, "Which way is worse.") with { Item3 = creating },
        AgentSchema.Number(ToleranceField, -MonitoringLimits.MaxValue, MonitoringLimits.MaxValue,
            "The tolerance: a value strictly beyond it, on the worse side, is a breach. At most four decimals.", creating),
        AgentWorkspaceWrites.Text(RationaleField, MonitoringLimits.MaxRationaleLength,
            "What set the tolerance: the minutes or the approval it comes from.", creating),
        AgentSchema.Number(WarningField, -MonitoringLimits.MaxValue, MonitoringLimits.MaxValue,
            "A warning that comes before the tolerance, on its good side. At most four decimals."),
        AgentSchema.Int(MaxAgeField, MonitoringLimits.MinReadingAgeDays, MonitoringLimits.MaxReadingAgeDays,
            "How many days a reading stays current" + (creating ? $" (default {MonitoringLimits.DefaultMaxReadingAgeDays})." : ".")),
        AgentWorkspaceWrites.Text(DescriptionField, MonitoringLimits.MaxDescriptionLength, "What the indicator is."),
        AgentSchema.OptionalId("owner_id", "The person responsible for it, from list_risk_assignees."),
        AgentSchema.OptionalId("entity_id", "The entity it belongs to; it then governs only that entity's risks" +
                                            (creating ? ". Left out: the whole organization." : "."))
    };

    /// <summary>The fields an agent sent, screened; null for one left out.</summary>
    private sealed record Sent(string? Name, KriCategory? Category, string? Source, string? Unit, KriDirection? Direction,
        decimal? Tolerance, string? Rationale, decimal? Warning, int? MaxAge, string? Description, int? OwnerId, int? EntityId)
    {
        public static readonly Sent Nothing = new(null, null, null, null, null, null, null, null, null, null, null, null);

        public static Sent Of(AgentEditArgs a, bool creating) => new(
            OneLine(a, NameField, MonitoringLimits.MaxNameLength, creating),
            Given(a.OptionalChoice<KriCategory>(CategoryField), CategoryField, creating),
            OneLine(a, SourceField, MonitoringLimits.MaxSourceLength, creating),
            OneLine(a, UnitField, MonitoringLimits.MaxUnitLength, creating),
            Given(a.OptionalChoice<KriDirection>(DirectionField), DirectionField, creating),
            Given(Value(a, ToleranceField), ToleranceField, creating),
            a.Text(RationaleField, MonitoringLimits.MaxRationaleLength, required: creating), Value(a, WarningField),
            a.OptionalInt(MaxAgeField, MonitoringLimits.MinReadingAgeDays, MonitoringLimits.MaxReadingAgeDays),
            a.Text(DescriptionField, MonitoringLimits.MaxDescriptionLength), a.OptionalId("owner_id"), a.OptionalId("entity_id"));

        private static T? Given<T>(T? value, string argument, bool required) where T : struct =>
            value is null && required ? throw AgentWorkspaceWrites.Required(argument) : value;
    }

    private static decimal? Value(AgentEditArgs args, string name) =>
        args.OptionalNumber(name, -MonitoringLimits.MaxValue, MonitoringLimits.MaxValue, 4); // decimal(18,4)

    private static string? OneLine(AgentEditArgs args, string name, int max, bool required)
    {
        var text = args.Text(name, max, required);
        return text is not null && text.IndexOfAny(['\n', '\r']) >= 0
            ? throw AgentRiskReviewTools.Invalid(name, "must be one line")
            : text;
    }

    /// <summary>The server's rule (<c>MonitoringService.ValidateDefinition</c>), so the user is not asked for what it would refuse.</summary>
    private static void EnsureTheWarningComesFirst(KriRequest kri)
    {
        if (kri.WarningThreshold is not { } warning) return;
        var higherIsWorse = kri.Direction == KriDirection.HigherIsWorse;
        if (higherIsWorse ? warning < kri.ToleranceThreshold : warning > kri.ToleranceThreshold) return;
        throw AgentRiskReviewTools.Invalid(WarningField, "must come before the tolerance: " +
            (higherIsWorse ? "below it, since higher is worse" : "above it, since lower is worse"));
    }

    /// <summary>The definition's rows: every field when <paramref name="before"/> is null, else only what changes.</summary>
    private static async Task<List<AgentFieldChange>> DefinitionRowsAsync(AgentToolCall call, AgentEditServices s, KriDto? before,
        KriRequest after, CancellationToken ct)
    {
        var rows = new List<AgentFieldChange>();
        void Row(string field, string? was, string? becomes)
        {
            if (becomes is not null && !string.Equals(was, becomes, StringComparison.Ordinal))
                rows.Add(new AgentFieldChange(field, was, becomes));
        }

        Row(NameField, before?.Name, after.Name);
        Row(DescriptionField, before?.Description, after.Description);
        Row(CategoryField, before is null ? null : AgentSchema.ChoiceName(before.Category), AgentSchema.ChoiceName(after.Category!.Value));
        Row(SourceField, before?.Source, after.Source);
        Row(UnitField, before?.Unit, after.Unit);
        Row(DirectionField, before is null ? null : AgentSchema.ChoiceName(before.Direction),
            AgentSchema.ChoiceName(after.Direction!.Value));
        Row(ToleranceField, Shown(before?.ToleranceThreshold), Shown(after.ToleranceThreshold));
        Row(WarningField, Shown(before?.WarningThreshold), Shown(after.WarningThreshold));
        Row(RationaleField, before?.ToleranceRationale, after.ToleranceRationale);
        Row(MaxAgeField, Shown(before?.MaxReadingAgeDays), Shown(after.MaxReadingAgeDays));

        if (after.OwnerId is { } owner && owner != before?.OwnerId)
        {
            var people = await AgentRiskReads.AssigneesAsync(s.Users);
            var person = people.FirstOrDefault(p => p.Id == owner)
                         ?? throw AgentToolErrors.NotFoundError("person on list_risk_assignees");
            rows.Add(new AgentFieldChange(OwnerField, Person(people, before?.OwnerId),
                AgentRiskReviewTools.Named(person.Id, person.Name)));
        }
        if (after.EntityId is { } entity && entity != before?.EntityId)
        {
            var target = await s.Entities.GetByIdFromServerAsync(entity) ?? throw AgentToolErrors.NotFoundError("entity");
            await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(entity), edit: true, ct); // T362
            rows.Add(new AgentFieldChange(EntityField, before?.EntityId is { } old
                    ? AgentRiskEntityTools.EntityLabel(await s.Entities.GetByIdFromServerAsync(old), old) : null,
                AgentRiskEntityTools.EntityLabel(target, entity)));
        }
        return rows;
    }

    private static string? Person(IEnumerable<UserListing> people, int? id) =>
        AgentRiskReviewTools.Named(id, people.FirstOrDefault(p => p.Id == id)?.Name);

    private static string? Shown(decimal? value) => value is { } v ? AgentWorkspaceWrites.Number(v) : null;

    private static string? Shown(int? value) => value is { } v ? AgentWorkspaceWrites.Number(v) : null;

    // ---- create_kri ------------------------------------------------------------------------------------------------

    // GET and POST /Monitoring/Kris (RequireRiskmanagement; RequireAdminOnly).
    private static IAgentTool Create(AgentEditServices s, AgentWorkspaceServices w) => new AgentEditTool(CreateToolName,
        "Create one key risk indicator, as the Indicators (KRI) section does; for an administrator only. It starts with no " +
        "reading and governs no risk: record its readings with record_kri_reading and link risks with link_kri_risk, each " +
        "approved on its own. An active indicator you can see with the same name and entity is not created again: the outcome " +
        "is already_exists, with its id and 'version'. The user approves every new indicator on screen first.",
        AgentWritePermissions.KriDefinition, AgentSchema.Object(Definition(creating: true)),
        async (call, args, ct) =>
        {
            var sent = Sent.Of(args, creating: true);
            var request = new KriRequest
            {
                Name = sent.Name, Description = sent.Description, Category = sent.Category, Source = sent.Source, Unit = sent.Unit,
                Direction = sent.Direction, ToleranceThreshold = sent.Tolerance, WarningThreshold = sent.Warning,
                ToleranceRationale = sent.Rationale, MaxReadingAgeDays = sent.MaxAge ?? MonitoringLimits.DefaultMaxReadingAgeDays,
                OwnerId = sent.OwnerId, EntityId = sent.EntityId
            };
            EnsureTheWarningComesFirst(request);
            var changes = await DefinitionRowsAsync(call, s, null, request, ct);

            // Idempotence: the same indicator, visible (a retry after a time-out lands here). Names are not unique in NetRisk,
            // so one the policy withholds neither blocks the creation nor is mentioned.
            var before = await w.Monitoring.GetKrisAsync() ?? throw AgentToolErrors.NoAnswerError();
            foreach (var same in before.Where(k => Same(k, request)).OrderBy(k => k.Id))
            {
                if (await call.Classification.IsExcludedAsync(AgentItemLinks.ForEntity(same.EntityId), ct)) continue;
                var existing = AgentEditPlan.NewItem(AgentItemKinds.Kri, AgentRiskReviewTools.Label(same.Name),
                    Array.Empty<AgentFieldChange>(), _ => throw new InvalidOperationException("Nothing to create."));
                existing.ReportResult(new AgentEditResult("already_exists", AgentItemKinds.Kri, same.Id, AgentVersions.Kri(same),
                    Array.Empty<string>()));
                return existing;
            }

            return AgentEditPlan.NewItem(AgentItemKinds.Kri, AgentRiskReviewTools.Label(request.Name), changes, async cancellation =>
            {
                if (request.EntityId is { } entity)
                    await AgentEntityTools.FreshClassification(call)
                        .EnsureVisibleAsync(AgentItemLinks.ForEntity(entity), edit: true, cancellation);
                var known = before.Select(k => k.Id).ToHashSet();
                var now = await w.Monitoring.GetKrisAsync() ?? throw AgentToolErrors.NoAnswerError();
                if (now.Any(k => !known.Contains(k.Id) && Same(k, request)))
                    throw new AgentToolException(AgentToolErrors.Stale,
                        "An indicator with this name and entity was created after your change was prepared. Nothing was written; " +
                        "call again — it is reported as already_exists.");

                var created = await AgentWorkspaceWrites.SendAsync(() => w.Monitoring.CreateKriAsync(request),
                    "NetRisk refused this indicator.", "list_kris", async () =>
                        (await w.Monitoring.GetKrisAsync())?.Where(k => !known.Contains(k.Id) && Same(k, request))
                        .OrderByDescending(k => k.Id).FirstOrDefault());
                // The version get_kri hands out, read back: the creation's own answer is not yet rounded as stored, and a user of
                // one entity has the indicator filed under it (Kri is IEntityScoped), where the policy may withhold it (T362).
                return await AgentEditToolCatalog.CreatedAsync(call, created.Id,
                    async () => await w.Monitoring.GetKriAsync(created.Id) ?? throw AgentToolErrors.NoAnswerError(),
                    k => AgentItemLinks.ForEntity(k.EntityId), k => Task.FromResult(AgentVersions.Kri(k)), Array.Empty<string>(),
                    cancellation);
            }, CreateSideEffectsKey);
        }, createsItems: true);

    private static bool Same(KriDto kri, KriRequest request) => kri.RetiredAt is null && kri.EntityId == request.EntityId &&
        string.Equals(kri.Name?.Trim(), request.Name, StringComparison.OrdinalIgnoreCase);

    // ---- update_kri ------------------------------------------------------------------------------------------------

    // GET and PUT /Monitoring/Kris/{id} (RequireRiskmanagement; RequireAdminOnly).
    private static IAgentTool Update(AgentEditServices s, AgentWorkspaceServices w) => new AgentEditTool(UpdateToolName,
        "Change one key risk indicator's definition, as the Indicators (KRI) section does; for an administrator only. Send only " +
        "the fields to change: a field left out stays as it is, and none is cleared. Loosening it (tolerance, direction, " +
        "reading age) asks the user to tick that; one whose latest reading is beyond its tolerance cannot be changed so that " +
        "it no longer is — that ends a gate's refusal and stays with the user. A retired indicator is refused. The user " +
        "approves every change on screen.",
        AgentWritePermissions.KriDefinition,
        AgentSchema.Object(new[]
        {
            AgentSchema.Id("kri_id", "The indicator to change."), AgentWorkspaceWrites.Version("indicator", ReadTool)
        }.Concat(Definition(creating: false)).ToArray()),
        async (call, args, ct) =>
        {
            var id = args.Id("kri_id");
            var version = args.Version();
            var sent = Sent.Of(args, creating: false);
            if (sent == Sent.Nothing)
                throw new AgentToolException(AgentToolErrors.Invalid, "Send at least one field to change. Nothing was written.");

            var kri = await KriAsync(call.Classification, w, id, ct);
            if (AgentVersions.Kri(kri) != version) throw AgentEditArgs.Stale(ReadTool);
            EnsureNotRetired(kri);

            // The route takes the whole definition: what the agent left out is sent as it is now.
            var request = new KriRequest
            {
                Name = sent.Name ?? kri.Name, Description = sent.Description ?? kri.Description, Category = sent.Category ?? kri.Category,
                Source = sent.Source ?? kri.Source, Unit = sent.Unit ?? kri.Unit, Direction = sent.Direction ?? kri.Direction,
                ToleranceThreshold = sent.Tolerance ?? kri.ToleranceThreshold, WarningThreshold = sent.Warning ?? kri.WarningThreshold,
                ToleranceRationale = sent.Rationale ?? kri.ToleranceRationale, MaxReadingAgeDays = sent.MaxAge ?? kri.MaxReadingAgeDays,
                OwnerId = sent.OwnerId ?? kri.OwnerId, EntityId = sent.EntityId ?? kri.EntityId
            };
            EnsureTheWarningComesFirst(request);
            var changes = await DefinitionRowsAsync(call, s, kri, request, ct);
            await EnsureItsRisksAreOfTheEntityAsync(call, s, kri, request.EntityId, ct);

            if (Gates(kri) && !Projected(kri, request).LastReadingBreached)
                throw EndsABreach("Changing it so that its latest reading is within tolerance");
            IReadOnlyList<int> Reached(KriDetailDto k) =>
                !Gates(k) && Projected(k, request).LastReadingBreached ? LinkedIds(k) : Array.Empty<int>();
            var state = await StateAsync(call.Classification, s, w, kri, Reached, ct);
            var fields = changes.Select(c => c.Field).ToList();
            // Nothing to write is nothing to ask: the rows of what a change sets off go with a change.
            if (changes.Count > 0) changes.AddRange(state.Reassessed.Rows());

            var acknowledgements = new List<string>();
            if (Relaxes(kri, request)) acknowledgements.Add(AckRelaxedKey);
            if (state.Reassessed.Reached.Count > 0) acknowledgements.Add(AckBreachKey);

            var item = new AgentItemRef(AgentItemKinds.Kri, id);
            AgentEditPlan? plan = null;
            plan = new AgentEditPlan(item, AgentRiskReviewTools.Label(kri.Name), changes, "updated", async cancellation =>
            {
                await EnsureUnchangedAsync(call, s, w, state, Reached, cancellation);
                if (request.EntityId is { } entity && entity != kri.EntityId)
                    await AgentEntityTools.FreshClassification(call)
                        .EnsureVisibleAsync(AgentItemLinks.ForEntity(entity), edit: true, cancellation);
                var saved = await AgentWorkspaceWrites.SendAsync(() => w.Monitoring.UpdateKriAsync(id, request),
                    "NetRisk refused this change: the indicator is retired, or it governs a risk of another entity.", ReadTool);
                var newVersion = AgentVersions.Kri(saved);
                plan!.ReportResult(new AgentEditResult("updated", item.Kind, id, newVersion, fields),
                    Touched(item, fields, state.Reassessed), item + " fields " + string.Join(",", fields));
                return newVersion;
            }, version) { SideEffectsKey = UpdateSideEffectsKey, AcknowledgementKeys = acknowledgements };
            return plan;
        }, alwaysConfirms: true);

    /// <summary>The server's reading of a relaxed indicator (<c>MonitoringService.Relaxes</c>): the user ticks that it is one.</summary>
    private static bool Relaxes(KriDto was, KriRequest now) => now.Direction != was.Direction ||
        (was.Direction == KriDirection.HigherIsWorse
            ? now.ToleranceThreshold > was.ToleranceThreshold
            : now.ToleranceThreshold < was.ToleranceThreshold) ||
        now.MaxReadingAgeDays > was.MaxReadingAgeDays;

    /// <summary>An indicator of an entity governs only that entity's risks (S49 D6): refused here for the risks this user sees.</summary>
    private static async Task EnsureItsRisksAreOfTheEntityAsync(AgentToolCall call, AgentEditServices s, KriDetailDto kri, int? entityId,
        CancellationToken ct)
    {
        if (entityId is not { } entity || entity == kri.EntityId) return;
        var risks = await AgentWorkspaceWrites.RisksAsync(call.Classification, s, LinkedIds(kri), ct);
        if (risks.Any(r => r.EntityId != entity))
            throw AgentWorkspaceWrites.RefusedByRule("The indicator governs a risk of another entity than the new one.");
    }

    // ---- retire_kri ------------------------------------------------------------------------------------------------

    /// <summary>The risks a retired indicator stops governing, compared by id and by what the dialog says of them.</summary>
    private sealed class GovernedRisks(IReadOnlyList<Risk> risks) : IEquatable<GovernedRisks>
    {
        private readonly string _shown = AgentWorkspaceWrites.Shown(risks);

        public IReadOnlyList<Risk> Risks { get; } = risks;

        public bool Equals(GovernedRisks? other) => other is not null && other._shown == _shown;
        public override bool Equals(object? obj) => Equals(obj as GovernedRisks);
        public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(_shown);
    }

    // GET /Monitoring/Kris/{id} and POST /Monitoring/Kris/{id}/Retire (RequireRiskmanagement; RequireAdminOnly).
    private static IAgentTool Retire(AgentEditServices s, AgentWorkspaceServices w) => AgentDeletionContract.Tool(
        new AgentDeletionKind<KriDetailDto, GovernedRisks>
        {
            ToolName = RetireToolName, Retires = true,
            Description =
                "Retire one key risk indicator, as the Indicators (KRI) section does; for an administrator only. NetRisk deletes " +
                "no indicator: a retired one keeps its readings and history but is evaluated no more, takes no new reading and " +
                "gates no risk, and it cannot be brought back. One whose latest reading is beyond its tolerance is refused: that " +
                "ends a gate's refusal and stays with the user. Takes the indicator's 'version' and its total_dependants " +
                "(expected_dependant_count) from " + ReadTool + ". The user approves every retirement on screen, every time.",
            Permission = AgentWritePermissions.KriDefinition,
            ItemKind = AgentItemKinds.Kri, Noun = "indicator", IdArgument = "kri_id", ReadTool = ReadTool,
            ReadAsync = async (id, _) => await w.Monitoring.GetKriAsync(id) ?? throw AgentToolErrors.NoAnswerError(),
            Links = k => AgentItemLinks.ForEntity(k.EntityId), Version = AgentVersions.Kri,
            Label = k => AgentRiskReviewTools.Label(k.Name),
            RefuseItem = k => k.RetiredAt is not null
                ? new AgentToolException(AgentToolErrors.Invalid, "This indicator is already retired. Nothing was written.")
                : Gates(k) ? EndsABreach("Retiring it") : null,
            ExpectedCountArgument = "expected_dependant_count", CountedNoun = "dependant", CountField = "total_dependants",
            ExpectedCountDescription = "Required: the indicator's total_dependants from " + ReadTool +
                                       " — the risks it is linked to, which it no longer gates once retired.",
            ReadDependantsAsync = async (_, k, _) => new GovernedRisks(await GovernedAsync(s, k)),
            DependantLinks = d => d.Risks.Select(AgentItemLinks.ForRisk),
            Count = d => d.Risks.Count,
            ItemRows = k =>
            [
                AgentDeletionContract.Going(ToleranceField, WithUnit(k.ToleranceThreshold, k.Unit)),
                AgentDeletionContract.Going(LatestValueField, k.Status?.LatestValue is { } latest ? WithUnit(latest, k.Unit) : null)
            ],
            DependantRows = d => new[] { AgentDeletionContract.Deleted(RisksNoLongerGatedField, d.Risks.Count) }
                .Concat(d.Risks.Take(AgentResultLimits.MaxNestedItems).Select(r =>
                    AgentDeletionContract.Going(RiskFieldPrefix + AgentWorkspaceWrites.Number(r.Id), AgentWorkspaceWrites.Named(r)))),
            PermanentAcknowledgementKey = AckRetirePermanentKey,
            DependantAcknowledgements = d => d.Risks.Count > 0 ? [AckRetireRisksKey] : [],
            SideEffectsKey = RetireSideEffectsKey,
            DeleteAsync = (id, _) => AgentWorkspaceWrites.SendAsync<KriDto>(() => w.Monitoring.RetireKriAsync(id),
                "NetRisk refused to retire this indicator.", ReadTool,
                async () => await w.Monitoring.GetKriAsync(id) is { RetiredAt: not null } retired ? retired : null)
        });

    /// <summary>The linked risks from the register; the contract classifies them before it counts them (T362).</summary>
    private static async Task<IReadOnlyList<Risk>> GovernedAsync(AgentEditServices s, KriDetailDto kri)
    {
        var ids = LinkedIds(kri);
        if (ids.Count == 0) return Array.Empty<Risk>();
        var register = await s.Risks.GetAllRisksAsync(includeClosed: true) ?? throw AgentToolErrors.NoAnswerError();
        return register.Where(r => ids.Contains(r.Id)).OrderBy(r => r.Id).ToList();
    }
}
