using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using GUIClient.Agents.ReadTools;
using GUIClient.Tools.Track9;
using Model.AiGovernance;
using Tools.DataCatalogue;
using Tools.Risks;

namespace GUIClient.Agents.EditTools;

/// <summary>
/// T655 (S80 D1, D2, D4, D8): the AI models section's inventory, under the permission its routes ask. NetRisk deletes no model,
/// so retiring one is the deletion, and one still linked to a risk asks the user a box for it. A person's decision
/// contrary to a model's output — an override — is that person's own record: no tool of this class calls
/// <c>RecordOverrideAsync</c> or <c>VoidOverrideAsync</c>, nor reads one (S80 O5).
/// </summary>
public static partial class AgentAiModelTools
{
    public const string CreateToolName = "create_ai_model";
    public const string UpdateToolName = "update_ai_model";
    public const string RetireToolName = "retire_ai_model";
    public const string SetDataToolName = "set_ai_model_data";
    private const string ReadTool = "get_ai_model";
    private const string ListTool = "list_ai_models";

    public const string NameField = "name";
    public const string PurposeField = "purpose";
    public const string KindField = "kind";
    public const string SourceField = "source";
    public const string ThirdPartyField = "third_party";

    // "version" is the token every write checks: the model's own version is named as get_ai_model names it.
    public const string ModelVersionField = "model_version";
    public const string ModelVersionSinceField = "model_version_since";
    public const string StatusField = "status";
    public const string RiskTierField = "risk_tier";
    public const string HumanOversightField = "human_oversight";
    public const string OwnerField = "owner";
    public const string EntityField = "entity";
    public const string MaxEvaluationAgeField = "max_evaluation_age_days";
    public const string NotesField = "notes";

    /// <summary>The first declaration of what data the model uses, which may be none.</summary>
    public const string DataDeclaredField = "data_declared";

    /// <summary>One row per data record whose uses change: "data record #80".</summary>
    public const string DataRecordFieldPrefix = "data record #";

    /// <summary>The retirement's counts: the risks it must not have, and the data uses kept as evidence.</summary>
    public const string LinkedRisksField = "linked_risks";
    public const string DataUsesField = "data_uses";

    private const string ThirdPartyArgument = "third_party_id";
    private const string DataArgument = "data";
    private const string DataEntityArgument = "entity_id";
    private const string DataUsageArgument = "usage";

    public static IReadOnlyList<string> Fields { get; } = new[]
    {
        NameField, PurposeField, KindField, SourceField, ThirdPartyField, ModelVersionField, ModelVersionSinceField, StatusField,
        RiskTierField, HumanOversightField, OwnerField, EntityField, MaxEvaluationAgeField, NotesField, DataDeclaredField,
        LinkedRisksField, DataUsesField, ReadingField, PeriodField, SampleSizeField, MethodField, EvidenceReferenceField, LinkNoteField,
        AgentDeletionContract.ReasonArgument
    };

    public static IReadOnlyList<string> FieldPrefixes { get; } = new[]
    {
        DataRecordFieldPrefix, AgentRiskLinkTools.LinkedFieldPrefix, AgentRiskLinkTools.UnlinkedFieldPrefix
    };

    /// <summary>Dialog lines and boxes (three <c>Localization*.resx</c>).</summary>
    public const string CreateSideEffectsKey = "AgentCreateAiModelSideEffectsMSG";
    public const string UpdateSideEffectsKey = "AgentUpdateAiModelSideEffectsMSG";
    public const string SetDataSideEffectsKey = "AgentSetAiModelDataSideEffectsMSG";
    public const string RetireSideEffectsKey = "AgentRetireAiModelSideEffectsMSG";
    public const string RecordSideEffectsKey = "AgentRecordAiModelReadingSideEffectsMSG";
    public const string VoidSideEffectsKey = "AgentVoidAiModelReadingSideEffectsMSG";
    public const string LinkSideEffectsKey = "AgentLinkAiModelRiskSideEffectsMSG";
    public const string UnlinkSideEffectsKey = "AgentUnlinkAiModelRiskSideEffectsMSG";
    public const string AckRelaxedKey = "AgentAckAiModelRelaxedMSG";
    public const string AckEvaluationRestartsKey = "AgentAckAiModelEvaluationRestartsMSG";
    public const string AckDataRemovedKey = "AgentAckAiModelDataRemovedMSG";
    public const string AckRetirePermanentKey = "AgentAckRetireAiModelPermanentMSG";
    public const string AckRetireInUseKey = "AgentAckRetireAiModelInUseMSG";
    public const string AckRetireRisksKey = "AgentAckRetireAiModelRisksMSG";
    public const string AckVoidPermanentKey = "AgentAckVoidAiModelReadingPermanentMSG";
    public const string AckUnlinkKey = "AgentAckUnlinkAiModelRiskMSG";

    public static IReadOnlyList<string> DialogKeys { get; } = new[]
    {
        CreateSideEffectsKey, UpdateSideEffectsKey, SetDataSideEffectsKey, RetireSideEffectsKey, RecordSideEffectsKey, VoidSideEffectsKey,
        LinkSideEffectsKey, UnlinkSideEffectsKey, AckRelaxedKey, AckEvaluationRestartsKey, AckDataRemovedKey, AckRetirePermanentKey,
        AckRetireInUseKey, AckRetireRisksKey, AckVoidPermanentKey, AckUnlinkKey
    };

    public static IEnumerable<IAgentTool> Edits(AgentEditServices s)
    {
        if (s.Workspace is not { } w) yield break;
        yield return Create(s, w);
        yield return Update(s, w);
        yield return SetData(s, w);
        yield return Retire(s, w);
        yield return Record(w);
        yield return Void(w);
        yield return Link(s, w);
        yield return Unlink(s, w);
    }

    // ---- the record's arguments --------------------------------------------------------------------------------------

    /// <summary>The server refuses a text that carries a person's own data (S52 D13): said in every free text's description.</summary>
    private const string CasesOnly = " It describes the model and kinds of cases, never a person: no e-mail address, no CPF.";

    /// <summary>Earlier than any model: what the server's datetime column takes.</summary>
    private static readonly DateTime Earliest = new(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static (string, JsonObject, bool)[] Definition(bool creating) => new[]
    {
        AgentWorkspaceWrites.Text(NameField, AiGovernanceLimits.MaxNameLength,
            "The model's name, one line; no other model may have it, retired ones included." + CasesOnly, creating),
        AgentWorkspaceWrites.Text(PurposeField, AiGovernanceLimits.MaxPurposeLength, "What it is used for." + CasesOnly, creating),
        AgentSchema.Choice<AiModelKind>(KindField, "What kind of model it is.") with { Item3 = creating },
        AgentSchema.Choice<AiModelSource>(SourceField, "Where it comes from.") with { Item3 = creating },
        AgentSchema.OptionalId(ThirdPartyArgument, "The vendor, from list_third_parties; only for a model of source vendor."),
        AgentWorkspaceWrites.Text(ModelVersionField, AiGovernanceLimits.MaxVersionLength,
            "The version in use, one line" + (creating ? "." : ": a new one starts its evaluation again."), creating),
        AgentWorkspaceWrites.Moment(ModelVersionSinceField, "Since when that version is in use" + (creating
            ? "; left out, its earlier readings all count."
            : "; left out with a new version, since this change is made. A new version starts after the one it replaces.")),
        StatusChoice(creating),
        AgentSchema.Choice<AiModelRiskTier>(RiskTierField,
            "The risk tier the organization declares for it, which decides the metrics it must report. Undeclared is held to high."),
        AgentSchema.Choice<AiHumanOversight>(HumanOversightField, "How people oversee its outputs."),
        AgentSchema.OptionalId("owner_id", "The person who answers for the model, from list_risk_assignees; never of the third line."),
        AgentSchema.OptionalId("entity_id", "The entity the model belongs to" + (creating
            ? ". Left out: the whole organization's." : ".")),
        AgentSchema.Int(MaxEvaluationAgeField, 1, AiGovernanceLimits.MaxEvaluationAgeDays, "How many days a reading stays current.")
            with { Item3 = creating },
        AgentWorkspaceWrites.Text(NotesField, AiGovernanceLimits.MaxNotesLength, "Anything else about it." + CasesOnly)
    };

    /// <summary>The statuses the record's routes take: retired is <see cref="RetireToolName"/>'s alone, with a reason.</summary>
    private static (string, JsonObject, bool) StatusChoice(bool creating) => (StatusField, new JsonObject
    {
        ["type"] = "string",
        ["enum"] = new JsonArray(new[] { AiModelStatus.Proposed, AiModelStatus.Pilot, AiModelStatus.Production }
            .Select(status => (JsonNode)AgentSchema.ChoiceName(status)).ToArray()),
        ["description"] = "Where it stands; pilot and production are in use" + (creating ? " (default proposed)." : ".") +
                          " A model is retired with " + RetireToolName + "."
    }, false);

    /// <summary>The fields an agent sent, screened by the server's own rules (<c>AiGovernanceService.Validate</c>); null for one left out.</summary>
    private sealed record Sent
    {
        public static readonly Sent Nothing = new();

        public string? Name { get; private init; }
        public string? Purpose { get; private init; }
        public AiModelKind? Kind { get; private init; }
        public AiModelSource? Source { get; private init; }
        public int? ThirdPartyId { get; private init; }
        public string? ModelVersion { get; private init; }
        public DateTime? ModelVersionSince { get; private init; }
        public AiModelStatus? Status { get; private init; }
        public AiModelRiskTier? RiskTier { get; private init; }
        public AiHumanOversight? HumanOversight { get; private init; }
        public int? OwnerId { get; private init; }
        public int? EntityId { get; private init; }
        public int? MaxEvaluationAgeDays { get; private init; }
        public string? Notes { get; private init; }

        public static Sent Of(AgentEditArgs a, bool creating) => new()
        {
            Name = Described(a, NameField, AiGovernanceLimits.MaxNameLength, creating, oneLine: true),
            Purpose = Described(a, PurposeField, AiGovernanceLimits.MaxPurposeLength, creating),
            Kind = a.OptionalChoice<AiModelKind>(KindField) ?? (creating ? throw AgentWorkspaceWrites.Required(KindField) : null),
            Source = a.OptionalChoice<AiModelSource>(SourceField) ?? (creating ? throw AgentWorkspaceWrites.Required(SourceField) : null),
            ThirdPartyId = a.OptionalId(ThirdPartyArgument),
            ModelVersion = Described(a, ModelVersionField, AiGovernanceLimits.MaxVersionLength, creating, oneLine: true),
            ModelVersionSince = a.OptionalUtc(ModelVersionSinceField, Earliest, DateTime.UtcNow), Status = StatusOf(a),
            RiskTier = a.OptionalChoice<AiModelRiskTier>(RiskTierField),
            HumanOversight = a.OptionalChoice<AiHumanOversight>(HumanOversightField), OwnerId = a.OptionalId("owner_id"),
            EntityId = a.OptionalId("entity_id"),
            MaxEvaluationAgeDays = a.OptionalInt(MaxEvaluationAgeField, 1, AiGovernanceLimits.MaxEvaluationAgeDays)
                                   ?? (creating ? throw AgentWorkspaceWrites.Required(MaxEvaluationAgeField) : null),
            Notes = Described(a, NotesField, AiGovernanceLimits.MaxNotesLength)
        };

        /// <summary>
        /// Puts what was sent on <paramref name="request"/>. The route replaces the whole record, so everything else goes back as
        /// <paramref name="request"/> was read — except the start of a version that is replaced, which is the old one's (S53 D3).
        /// </summary>
        public AiModelRequest On(AiModelRequest request)
        {
            var replaced = request.Version is not null && ModelVersion is not null &&
                           !string.Equals(ModelVersion, request.Version, StringComparison.Ordinal);
            if (replaced && ModelVersionSince is { } since && request.VersionSince is { } current && since <= current)
                throw AgentRiskReviewTools.Invalid(ModelVersionSinceField,
                    "must be after the version it replaces came into use (model_version_since in " + ReadTool + ")");

            request.Name = Name ?? request.Name;
            request.Purpose = Purpose ?? request.Purpose;
            request.Kind = Kind ?? request.Kind;
            request.Source = Source ?? request.Source;
            request.ThirdPartyId = ThirdPartyId ?? request.ThirdPartyId;
            request.Version = ModelVersion ?? request.Version;
            request.VersionSince = ModelVersionSince ?? (replaced ? null : request.VersionSince);
            request.Status = Status ?? request.Status;
            request.RiskTier = RiskTier ?? request.RiskTier;
            request.HumanOversight = HumanOversight ?? request.HumanOversight;
            request.OwnerId = OwnerId ?? request.OwnerId;
            request.EntityId = EntityId ?? request.EntityId;
            request.MaxEvaluationAgeDays = MaxEvaluationAgeDays ?? request.MaxEvaluationAgeDays;
            request.Notes = Notes ?? request.Notes;
            if (request.ThirdPartyId is not null && request.Source != AiModelSource.Vendor)
                throw ThirdPartyId is not null
                    ? AgentRiskReviewTools.Invalid(ThirdPartyArgument, "is only for a model of source vendor")
                    : AgentRiskReviewTools.Invalid(SourceField, "must stay vendor while the model names its vendor, which no tool takes away");
            return request;
        }

        private static AiModelStatus? StatusOf(AgentEditArgs a) => a.OptionalChoice<AiModelStatus>(StatusField) is not { } status ? null
            : status != AiModelStatus.Retired ? status
            : throw AgentRiskReviewTools.Invalid(StatusField, "must be proposed, pilot or production; retire a model with " + RetireToolName);
    }

    /// <summary>A text of the inventory: refused, without repeating it, when it carries a person's own data (S52 D13, S53).</summary>
    private static string? Described(AgentEditArgs a, string name, int max, bool required = false, bool oneLine = false)
    {
        var text = a.Text(name, max, required);
        if (LooksPersonal(name, text) is { } personal) throw personal;
        return oneLine && text is not null && text.IndexOfAny(['\n', '\r']) >= 0
            ? throw AgentRiskReviewTools.Invalid(name, "must be one line")
            : text;
    }

    private static AgentToolException? LooksPersonal(string name, string? text) => !PersonalValueGuard.LooksLikePersonalValue(text) ? null
        : AgentRiskReviewTools.Invalid(name,
            "looks like it holds a person's own data (an e-mail address or a CPF); the inventory describes models and kinds of cases");

    // ---- how the record reads in the dialog --------------------------------------------------------------------------

    /// <summary>The record's own fields, in the order the dialog lists them; the vendor, the start, the owner and the entity are named apart.</summary>
    private static readonly (string Field, Func<AiModelRequest, string?> Shown)[] OwnFields =
    {
        (NameField, r => r.Name), (PurposeField, r => r.Purpose), (KindField, r => Choice(r.Kind)), (SourceField, r => Choice(r.Source)),
        (ModelVersionField, r => r.Version), (StatusField, r => Choice(r.Status)), (RiskTierField, r => Choice(r.RiskTier)),
        (HumanOversightField, r => Choice(r.HumanOversight)),
        (MaxEvaluationAgeField, r => r.MaxEvaluationAgeDays is { } days ? AgentWorkspaceWrites.Number(days) : null), (NotesField, r => r.Notes)
    };

    private static string? Choice<TEnum>(TEnum? value) where TEnum : struct, Enum => value is { } v ? AgentSchema.ChoiceName(v) : null;
    private static string? Moment(DateTime? value) => value is { } v ? AgentWorkspaceWrites.Moment(v) : null;

    /// <summary>
    /// The record's rows: every field it has when <paramref name="before"/> is null, else only what changes. A vendor, an owner
    /// or an entity the call sets is read now and named; one that is withheld refuses the whole call (T362), and so does a vendor
    /// this user may not read — <c>ai_governance_manage</c> alone does not open that register.
    /// </summary>
    private static async Task<List<AgentFieldChange>> RowsAsync(AgentClassificationScope classification, AgentEditServices s,
        AgentWorkspaceServices w, AiModelDto? before, AiModelRequest after, CancellationToken ct)
    {
        var was = before is null ? null : Track9AiGovernanceForms.BuildRequest(before);
        var rows = new List<AgentFieldChange>();
        foreach (var (field, shown) in OwnFields)
        {
            var old = was is null ? null : shown(was);
            if (shown(after) is { } becomes && !string.Equals(old, becomes, StringComparison.Ordinal))
                rows.Add(new AgentFieldChange(field, old, becomes));
        }

        // A new version with no start declared starts when NetRisk saves it: the user sees the old start go.
        var since = Moment(after.VersionSince) ?? (was is null || was.Version == after.Version ? null : "when this change is made");
        if (since is not null && !string.Equals(Moment(was?.VersionSince), since, StringComparison.Ordinal))
            rows.Add(new AgentFieldChange(ModelVersionSinceField, Moment(was?.VersionSince), since));

        if (after.ThirdPartyId is { } vendor && vendor != was?.ThirdPartyId)
        {
            var party = await w.ThirdParties.GetThirdPartyAsync(vendor) ?? throw AgentToolErrors.NoAnswerError();
            await classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(party.EntityId), edit: true, ct);
            rows.Add(new AgentFieldChange(ThirdPartyField,
                AgentRiskReviewTools.Named(was?.ThirdPartyId, AgentWriteDisplay.Line(before?.ThirdPartyName)),
                AgentRiskReviewTools.Named(vendor, AgentWriteDisplay.Line(party.Name))));
        }
        if (after.OwnerId is { } owner && owner != was?.OwnerId)
        {
            var people = await AgentRiskReads.AssigneesAsync(s.Users);
            var person = people.FirstOrDefault(p => p.Id == owner)
                         ?? throw AgentToolErrors.NotFoundError("person on list_risk_assignees");
            rows.Add(new AgentFieldChange(OwnerField,
                AgentRiskReviewTools.Named(was?.OwnerId, people.FirstOrDefault(p => p.Id == was?.OwnerId)?.Name),
                AgentRiskReviewTools.Named(person.Id, person.Name)));
        }
        if (after.EntityId is { } entity && entity != was?.EntityId)
        {
            var target = await s.Entities.GetByIdFromServerAsync(entity) ?? throw AgentToolErrors.NotFoundError("entity");
            await classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(entity), edit: true, ct);
            rows.Add(new AgentFieldChange(EntityField, was?.EntityId is { } old
                    ? AgentRiskEntityTools.EntityLabel(await s.Entities.GetByIdFromServerAsync(old), old) : null,
                AgentRiskEntityTools.EntityLabel(target, entity)));
        }
        return rows;
    }

    // ---- create_ai_model ---------------------------------------------------------------------------------------------

    private const string NameTaken = "Another AI model already has this name.";

    /// <summary>What the server's rules refuse a record for (409, 422); its own sentence may name a model this user may not see.</summary>
    private const string RecordRefused = "NetRisk refused this AI model: another one already has this name, one you may not see " +
                                         "included, its owner is of the third line, which answers for no model, or it was retired.";

    // GET and POST /AiModels and GET /AiModels/{id} (RequireAiGovernanceRead, which the permission opens;
    // [PermissionAuthorize(ai_governance_manage)]) and, for a vendor, GET /ThirdParties/{id} (RequireThirdPartyRead, which
    // ai_governance_manage alone does not grant).
    private static IAgentTool Create(AgentEditServices s, AgentWorkspaceServices w) => new AgentEditTool(CreateToolName,
        "Register one AI model, as the AI models section does. It starts not evaluated, linked to no risk and with its data not " +
        "declared: declare the data with " + SetDataToolName + ", record its readings with " + RecordToolName + " and link risks " +
        "with " + LinkToolName + ", each approved on its own. A name a model you can see already has (case aside, retired ones " +
        "included) is not registered again: the outcome is already_exists, with its id and 'version'. The user approves every new " +
        "model on screen first.",
        AgentWritePermissions.AiModelWrite, AgentSchema.Object(Definition(creating: true)),
        async (call, args, ct) =>
        {
            var request = Sent.Of(args, creating: true).On(new AiModelRequest { Status = AiModelStatus.Proposed });
            var changes = await RowsAsync(call.Classification, s, w, null, request, ct);

            // Idempotence: a name is one model's in the whole organization (a retry after a time-out lands here); a withheld one
            // with it is refused without being named (T362).
            var taken = (await InventoryAsync(w)).FirstOrDefault(m => IsNamed(m, request.Name));
            if (taken is not null)
            {
                if (await call.Classification.IsExcludedAsync(AgentItemLinks.ForEntity(taken.EntityId), ct))
                    throw AgentWorkspaceWrites.RefusedByRule(NameTaken);
                var now = await AgentWorkspaceWrites.TryReadAsync<AiModelDto>(async () => await w.AiModels.GetModelAsync(taken.Id));
                var existing = AgentEditPlan.NewItem(AgentItemKinds.AiModel, AgentRiskReviewTools.Label(taken.Name),
                    Array.Empty<AgentFieldChange>(), _ => throw new InvalidOperationException("Nothing to create."));
                existing.ReportResult(new AgentEditResult("already_exists", AgentItemKinds.AiModel, taken.Id,
                    now is null ? null : AgentVersions.AiModel(now), Array.Empty<string>()));
                return existing;
            }

            return AgentEditPlan.NewItem(AgentItemKinds.AiModel, AgentRiskReviewTools.Label(request.Name), changes, async cancellation =>
            {
                if (!(await RowsAsync(AgentEntityTools.FreshClassification(call), s, w, null, request, cancellation)).SequenceEqual(changes))
                    throw AgentEditArgs.ChangedSincePrepared(ListTool); // its vendor, owner or entity was renamed
                if ((await InventoryAsync(w)).Any(m => IsNamed(m, request.Name)))
                    throw new AgentToolException(AgentToolErrors.Stale,
                        "An AI model with this name was registered after your change was prepared. Nothing was written; call again — " +
                        "if you can see it, it is reported as already_exists.");

                var created = await AgentWorkspaceWrites.SendAsync(() => w.AiModels.CreateModelAsync(request), RecordRefused, ListTool,
                    async () => (await InventoryAsync(w)).FirstOrDefault(m => IsNamed(m, request.Name)) is { } landed
                        ? await w.AiModels.GetModelAsync(landed.Id) : null);
                // Read back: a user of one entity has the model filed under it, where the policy may withhold it (T362).
                return await AgentEditToolCatalog.CreatedAsync(call, created.Id,
                    async () => await w.AiModels.GetModelAsync(created.Id) ?? throw AgentToolErrors.NoAnswerError(),
                    m => AgentItemLinks.ForEntity(m.EntityId), m => Task.FromResult(AgentVersions.AiModel(m)), Array.Empty<string>(),
                    cancellation);
            }, CreateSideEffectsKey);
        }, createsItems: true);

    private static async Task<List<AiModelSummaryDto>> InventoryAsync(AgentWorkspaceServices w) =>
        await w.AiModels.GetModelsAsync(includeRetired: true) ?? throw AgentToolErrors.NoAnswerError();

    /// <summary>The server's rule for one name (<c>AiGovernanceService.RequireUniqueNameAsync</c>): the same, case aside.</summary>
    private static bool IsNamed(AiModelSummaryDto model, string? name) =>
        string.Equals(model.Name?.Trim(), name, StringComparison.OrdinalIgnoreCase);

    // ---- update_ai_model ---------------------------------------------------------------------------------------------

    // GET and PUT /AiModels/{id} and, for a new name, GET /AiModels (RequireAiGovernanceRead;
    // [PermissionAuthorize(ai_governance_manage)]); for a new vendor, GET /ThirdParties/{id} (RequireThirdPartyRead).
    private static IAgentTool Update(AgentEditServices s, AgentWorkspaceServices w) => new AgentEditTool(UpdateToolName,
        "Change one AI model's record, as the AI models section does. Send only the fields to change: a field left out stays as it " +
        "is, and none is cleared. A new model_version starts the evaluation again: readings of the version before no longer count. " +
        "The user ticks that, and ticks a change that asks less of the model (a lower risk tier, no human review, readings that " +
        "stay current longer, or a status that is not in use). Its data changes with " + SetDataToolName + ", its risks with " +
        LinkToolName + " and " + UnlinkToolName + "; a retired model takes no change. The user approves every change on screen.",
        AgentWritePermissions.AiModelWrite,
        AgentSchema.Object(new[]
        {
            AgentSchema.Id("model_id", "The AI model to change."), AgentWorkspaceWrites.Version("AI model", ReadTool)
        }.Concat(Definition(creating: false)).ToArray()),
        async (call, args, ct) =>
        {
            var id = args.Id("model_id");
            var version = args.Version();
            var sent = Sent.Of(args, creating: false);
            if (sent == Sent.Nothing)
                throw new AgentToolException(AgentToolErrors.Invalid, "Send at least one field to change. Nothing was written.");

            var model = await ModelAsync(call.Classification, w, id, ct);
            if (AgentVersions.AiModel(model) != version) throw AgentEditArgs.Stale(ReadTool);
            EnsureNotRetired(model);

            var becomes = sent.On(Track9AiGovernanceForms.BuildRequest(model));
            var changes = await RowsAsync(call.Classification, s, w, model, becomes, ct);
            if (!string.Equals(model.Name, becomes.Name, StringComparison.OrdinalIgnoreCase) &&
                (await InventoryAsync(w)).Any(m => m.Id != id && IsNamed(m, becomes.Name)))
                throw AgentWorkspaceWrites.RefusedByRule(NameTaken);
            var fields = changes.Select(c => c.Field).ToList();

            var acknowledgements = new List<string>();
            if (fields.Contains(ModelVersionField) || fields.Contains(ModelVersionSinceField)) acknowledgements.Add(AckEvaluationRestartsKey);
            if (Relaxes(model, becomes)) acknowledgements.Add(AckRelaxedKey);

            var item = new AgentItemRef(AgentItemKinds.AiModel, id);
            AgentEditPlan? plan = null;
            plan = new AgentEditPlan(item, AgentRiskReviewTools.Label(model.Name), changes, "updated", async cancellation =>
            {
                var classification = AgentEntityTools.FreshClassification(call);
                var fresh = await ModelAsync(classification, w, id, cancellation);
                if (AgentVersions.AiModel(fresh) != version) throw AgentEditArgs.ChangedSincePrepared(ReadTool); // its status included
                // The route takes the whole record: what the agent left out is sent as it is now, not as it was before the dialog.
                var request = sent.On(Track9AiGovernanceForms.BuildRequest(fresh));
                if (!(await RowsAsync(classification, s, w, fresh, request, cancellation)).SequenceEqual(changes))
                    throw AgentEditArgs.ChangedSincePrepared(ReadTool);

                var saved = await AgentWorkspaceWrites.SendAsync(() => w.AiModels.UpdateModelAsync(id, request), RecordRefused, ReadTool);
                var newVersion = AgentVersions.AiModel(saved);
                plan!.ReportResult(new AgentEditResult("updated", item.Kind, id, newVersion, fields), new[] { (item, (IReadOnlyList<string>)fields) },
                    item + " fields " + string.Join(",", fields));
                return newVersion;
            }, version)
            {
                SideEffectsKey = UpdateSideEffectsKey, AcknowledgementKeys = acknowledgements
            };
            return plan;
        }, alwaysConfirms: true);

    /// <summary>
    /// Whether the change asks less of the model than NetRisk asks now (<c>AiModelEvaluator.RequiredMetrics</c>): undeclared is
    /// held to the high tier and read as reviewed, so declaring less than that asks less too.
    /// </summary>
    private static bool Relaxes(AiModelDto was, AiModelRequest now)
    {
        return Tier(now.RiskTier) < Tier(was.RiskTier) || Review(now.HumanOversight) < Review(was.HumanOversight) ||
               now.MaxEvaluationAgeDays > was.MaxEvaluationAgeDays || InUse(was.Status) && !InUse(now.Status!.Value);

        static AiModelRiskTier Tier(AiModelRiskTier? tier) => tier ?? AiModelRiskTier.High;
        static int Review(AiHumanOversight? oversight) => oversight switch
        {
            AiHumanOversight.NoReview => 0, AiHumanOversight.EveryOutput => 2, _ => 1
        };
    }

    /// <summary>In use, as the register's findings and the methodology panel count it (<c>AiModelStatus</c>).</summary>
    private static bool InUse(AiModelStatus status) => status is AiModelStatus.Pilot or AiModelStatus.Production;

    // ---- set_ai_model_data -------------------------------------------------------------------------------------------

    private static JsonObject DataSchema() => AgentSchema.Object(
        AgentSchema.Id(DataEntityArgument, "The data record: an entity of definition organizationData, from list_data_records."),
        AgentSchema.Choice<AiModelDataUsage>(DataUsageArgument, "How the model uses it.") with { Item3 = true });

    // GET /AiModels/{id} (RequireAiGovernanceRead), GET /Entities/{id} for a record newly named (valid user) and PUT
    // /AiModels/{id}/Data ([PermissionAuthorize(ai_governance_manage)]).
    private static IAgentTool SetData(AgentEditServices s, AgentWorkspaceServices w) => new AgentEditTool(SetDataToolName,
        "Declare the data one AI model uses, as the AI models section does: the list sent replaces the whole declaration, a use left " +
        "out is removed, and an empty list declares that the model uses no catalogued data. The records themselves stay as they " +
        "are. A model that uses a record withheld from agents is refused whole: a list that cannot name it would remove it. A " +
        "retired model takes no change. The user approves every change on screen, sees each record by name and ticks what goes.",
        AgentWritePermissions.AiModelWrite,
        AgentSchema.Object(AgentSchema.Id("model_id", "The AI model."), AgentWorkspaceWrites.Version("AI model", ReadTool),
            (DataArgument, new JsonObject
            {
                ["type"] = "array", ["minItems"] = 0, ["maxItems"] = AiGovernanceLimits.MaxDataLinks,
                ["description"] = "Every use the model makes of a data record: this replaces the whole list.", ["items"] = DataSchema()
            }, true)),
        async (call, args, ct) =>
        {
            var id = args.Id("model_id");
            var version = args.Version();
            var wanted = args.Objects(DataArgument, 0, AiGovernanceLimits.MaxDataLinks, DataSchema()).Select(item => (
                EntityId: item.Id(DataEntityArgument),
                Usage: item.OptionalChoice<AiModelDataUsage>(DataUsageArgument) ?? throw AgentWorkspaceWrites.Required(DataUsageArgument))).ToList();
            if (wanted.Distinct().Count() != wanted.Count)
                throw AgentRiskReviewTools.Invalid(DataArgument, "names a data record twice for the same usage");

            var model = await ModelAsync(call.Classification, w, id, ct);
            if (AgentVersions.AiModel(model) != version) throw AgentEditArgs.Stale(ReadTool);
            EnsureNotRetired(model);
            var changes = await DataRowsAsync(call.Classification, s, model, wanted, ct);
            var fields = changes.Select(c => c.Field).ToList();
            var removes = (model.Data ?? new()).Any(d => !wanted.Contains((d.EntityId, d.Usage)));

            var item = new AgentItemRef(AgentItemKinds.AiModel, id);
            AgentEditPlan? plan = null;
            plan = new AgentEditPlan(item, AgentRiskReviewTools.Label(model.Name), changes, "updated", async cancellation =>
            {
                var classification = AgentEntityTools.FreshClassification(call);
                var fresh = await ModelAsync(classification, w, id, cancellation);
                // The version covers which uses there are, not the records' names.
                if (AgentVersions.AiModel(fresh) != version ||
                    !(await DataRowsAsync(classification, s, fresh, wanted, cancellation)).SequenceEqual(changes))
                    throw AgentEditArgs.ChangedSincePrepared(ReadTool);

                var request = new AiModelDataRequest
                {
                    Data = wanted.Select(use => new AiModelDataLinkRequest { EntityId = use.EntityId, Usage = use.Usage }).ToList()
                };
                var saved = await AgentWorkspaceWrites.SendAsync(() => w.AiModels.SetDataAsync(id, request),
                    "NetRisk refused this declaration: the model was retired, or an entity named is no data record.", ReadTool);
                var newVersion = AgentVersions.AiModel(saved);
                plan!.ReportResult(new AgentEditResult("updated", item.Kind, id, newVersion, fields), new[] { (item, (IReadOnlyList<string>)fields) },
                    item + " fields " + string.Join(",", fields));
                return newVersion;
            }, version)
            {
                SideEffectsKey = SetDataSideEffectsKey, AcknowledgementKeys = removes ? new[] { AckDataRemovedKey } : Array.Empty<string>()
            };
            return plan;
        }, alwaysConfirms: true);

    /// <summary>
    /// One row per data record whose uses change, by name, and one when the data had never been declared. Every record the model
    /// uses now is classified too: a withheld one refuses the call, since the list would remove what the agent was not shown (T362).
    /// </summary>
    private static async Task<List<AgentFieldChange>> DataRowsAsync(AgentClassificationScope classification, AgentEditServices s,
        AiModelDto model, IReadOnlyList<(int EntityId, AiModelDataUsage Usage)> wanted, CancellationToken ct)
    {
        var held = model.Data ?? new();
        var labels = new Dictionary<int, string>();
        foreach (var link in held.DistinctBy(d => d.EntityId))
        {
            await classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(link.EntityId), edit: true, ct);
            var number = "#" + AgentWorkspaceWrites.Number(link.EntityId);
            labels[link.EntityId] = AgentWriteDisplay.Line(link.Name) is { Length: > 0 } name
                ? AgentRiskReviewTools.Label(name) + " (" + number + ")" : number;
        }
        foreach (var entityId in wanted.Select(use => use.EntityId).Distinct().Where(entity => !labels.ContainsKey(entity)))
        {
            var entity = await s.Entities.GetByIdFromServerAsync(entityId) ?? throw AgentToolErrors.NotFoundError("entity");
            await classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(entityId), edit: true, ct);
            if (entity.DefinitionName != RiskChainSchema.DataDefinition)
                throw AgentWorkspaceWrites.RefusedByRule($"Entity #{AgentWorkspaceWrites.Number(entityId)} is no data record (organizationData).");
            labels[entityId] = AgentRiskEntityTools.EntityLabel(entity, entityId);
        }

        var rows = new List<AgentFieldChange>();
        if (model.DataDeclaredAt is null)
            rows.Add(new AgentFieldChange(DataDeclaredField, null, wanted.Count == 0 ? "yes: no catalogued data" : "yes"));
        foreach (var (entityId, label) in labels.OrderBy(l => l.Key))
        {
            var before = Uses(label, held.Where(d => d.EntityId == entityId).Select(d => d.Usage));
            var after = Uses(label, wanted.Where(use => use.EntityId == entityId).Select(use => use.Usage));
            if (!string.Equals(before, after, StringComparison.Ordinal))
                rows.Add(new AgentFieldChange(DataRecordFieldPrefix + AgentWorkspaceWrites.Number(entityId), before, after));
        }
        return rows;

        static string? Uses(string label, IEnumerable<AiModelDataUsage> usages) =>
            string.Join(", ", usages.Order().Select(AgentSchema.ChoiceName)) is { Length: > 0 } named ? label + ": " + named : null;
    }

    // ---- retire_ai_model ---------------------------------------------------------------------------------------------

    /// <summary>The risk ids the dialog names; the count is always whole.</summary>
    private const int MaxIdsNamed = 50;

    /// <summary>
    /// What hangs on a model: the risks linked to it, by id where this user sees them, how many data uses it declares, and
    /// whether it is in use. Linked risks and being in use ask a box each.
    /// </summary>
    private sealed record Holdings(IReadOnlyList<int> RiskIds, int HiddenRisks, int DataUses, bool InUse, IReadOnlyList<AgentItemLinks> Links)
    {
        public int Count => RiskIds.Count + HiddenRisks;

        /// <summary>
        /// The linked risks, by id and number. The server keeps the links of a retired model and derives no AI flag from them
        /// (<c>RiskFlagsService</c>, flag 11), so the row never says that they are removed.
        /// </summary>
        public AgentFieldChange RisksRow()
        {
            if (Count == 0) return AgentDeletionContract.Deleted(LinkedRisksField, 0);
            var named = RiskIds.Take(MaxIdsNamed).Select(id => "#" + AgentWorkspaceWrites.Number(id)).ToList();
            if (RiskIds.Count > MaxIdsNamed) named.Add(AgentWorkspaceWrites.Number(RiskIds.Count - MaxIdsNamed) + " more");
            if (HiddenRisks > 0) named.Add(AgentWorkspaceWrites.Number(HiddenRisks) + " you may not see");
            var count = AgentWorkspaceWrites.Number(Count);
            return new AgentFieldChange(LinkedRisksField, $"{count} ({string.Join(", ", named)})", count + ", kept as evidence but no longer counted");
        }

        public IEnumerable<string> Acknowledgements()
        {
            if (InUse) yield return AckRetireInUseKey;
            if (Count > 0) yield return AckRetireRisksKey;
        }

        // What two reads are compared by: every risk, those past the ids the dialog names included. The links are only how the
        // risks were classified, checked apart by the contract.
        public bool Equals(Holdings? other) => other is not null && RiskIds.SequenceEqual(other.RiskIds) &&
            (HiddenRisks, DataUses, InUse) == (other.HiddenRisks, other.DataUses, other.InUse);

        public override int GetHashCode() => HashCode.Combine(RiskIds.Count, HiddenRisks, DataUses, InUse);
    }

    // GET /AiModels/{id} (RequireAiGovernanceRead), GET /Risks to classify a linked risk (RequireRiskmanagement; refused, the risk
    // is withheld) and POST /AiModels/{id}/Retire ([PermissionAuthorize(ai_governance_manage)]).
    private static IAgentTool Retire(AgentEditServices s, AgentWorkspaceServices w) => AgentDeletionContract.Tool(
        new AgentDeletionKind<AiModelDto, Holdings>
        {
            ToolName = RetireToolName, Retires = true,
            Description =
                "Retire one AI model, as the AI models section does, with the reason. NetRisk deletes none: a retired model is kept as " +
                "evidence with its data, readings, links to risks and history, takes no change and cannot be brought back. The risks " +
                "linked to it stay linked, but the model no longer counts for them and NetRisk derives their AI flag (11) from it no " +
                "more: the user sees them by id and ticks that. Takes the model's 'version' and its total_dependants " +
                "(expected_dependant_count) from " + ReadTool + ". The user approves every retirement on screen, every time.",
            Permission = AgentWritePermissions.AiModelWrite,
            ItemKind = AgentItemKinds.AiModel, Noun = "AI model", IdArgument = "model_id", ReadTool = ReadTool,
            ReadAsync = async (id, _) => await w.AiModels.GetModelAsync(id) ?? throw AgentToolErrors.NoAnswerError(),
            Links = m => AgentItemLinks.ForEntity(m.EntityId), Version = AgentVersions.AiModel,
            Label = m => AgentRiskReviewTools.Label(m.Name),
            RefuseReason = reason => LooksPersonal(AgentDeletionContract.ReasonArgument, reason),
            RefuseItem = m => m.Status != AiModelStatus.Retired
                ? null : new AgentToolException(AgentToolErrors.Invalid, "This AI model is already retired. Nothing was written."),
            ExpectedCountArgument = "expected_dependant_count", CountedNoun = "dependant", CountField = "total_dependants",
            ExpectedCountDescription = "Required: the model's total_dependants from " + ReadTool +
                                       " — the risks linked to it, those this user may not see included, which it no longer counts for once retired.",
            ReadDependantsAsync = async (_, m, _) => await HoldingsAsync(s, m),
            DependantLinks = h => h.Links,
            Count = h => h.Count,
            ItemRows = m => [new AgentFieldChange(StatusField, AgentSchema.ChoiceName(m.Status), AgentSchema.ChoiceName(AiModelStatus.Retired))],
            DependantRows = h =>
            [
                h.RisksRow(),
                new AgentFieldChange(DataUsesField, AgentWorkspaceWrites.Number(h.DataUses), AgentWorkspaceWrites.Number(h.DataUses) + ", kept")
            ],
            PermanentAcknowledgementKey = AckRetirePermanentKey,
            DependantAcknowledgements = h => h.Acknowledgements(),
            SideEffectsKey = RetireSideEffectsKey,
            ReasonMaxLength = AiGovernanceLimits.MaxVoidOrRetireReasonLength,
            DeleteWithReasonAsync = (id, reason, _) => AgentWorkspaceWrites.SendAsync<AiModelDto>(
                () => w.AiModels.RetireModelAsync(id, new AiGovernanceReasonRequest { Reason = reason }),
                "NetRisk refused to retire this AI model: it is retired already.", ReadTool,
                async () => await w.AiModels.GetModelAsync(id) is { Status: AiModelStatus.Retired } retired ? retired : null)
        });

    /// <summary>
    /// What hangs on the model now. A linked risk is classified through the register, as <c>get_ai_model</c> does; one the register
    /// does not list, or a register this user may not read, cannot be classified and is withheld while a policy is active (S52 D4).
    /// </summary>
    private static async Task<Holdings> HoldingsAsync(AgentEditServices s, AiModelDto model)
    {
        var ids = (model.Risks ?? new()).Select(r => r.RiskId).Distinct().Order().ToList();
        var register = ids.Count == 0 ? new Dictionary<int, Risk>() : await RegisterOrNothingAsync(s);
        return new Holdings(ids, model.HiddenRiskCount, (model.Data ?? new()).Count, InUse(model.Status), ids.Select(id =>
            register.TryGetValue(id, out var risk) ? AgentItemLinks.ForRisk(risk) : AgentItemLinks.Unclassifiable).ToList());
    }

    private static async Task<Dictionary<int, Risk>> RegisterOrNothingAsync(AgentEditServices s)
    {
        try
        {
            var register = await s.Risks.GetAllRisksAsync(includeClosed: true) ?? throw AgentToolErrors.NoAnswerError();
            return register.GroupBy(r => r.Id).ToDictionary(g => g.Key, g => g.First());
        }
        catch (Exception ex) when (AgentToolErrors.From(ex).Status == AgentToolErrors.Refused)
        {
            return new Dictionary<int, Risk>();
        }
    }

    // ---- shared ------------------------------------------------------------------------------------------------------

    /// <summary>The model, read now; refused when its entity is withheld (T362).</summary>
    private static async Task<AiModelDto> ModelAsync(AgentClassificationScope classification, AgentWorkspaceServices w, int id,
        CancellationToken ct)
    {
        var model = await w.AiModels.GetModelAsync(id) ?? throw AgentToolErrors.NoAnswerError();
        await classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(model.EntityId), edit: true, ct);
        return model;
    }

    /// <summary>What the server refuses a change for (<c>AiGovernanceService.RefuseRetired</c>), told before the user is asked.</summary>
    private static void EnsureNotRetired(AiModelDto model)
    {
        if (model.Status == AiModelStatus.Retired)
            throw AgentWorkspaceWrites.RefusedByRule("This AI model is retired: it is kept as evidence and takes no change.");
    }
}
