using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using DAL.Enums;
using GUIClient.Agents.ReadTools;
using GUIClient.Tools.Track9;
using Model.DataCatalogue;
using SharedServices.DataPolicy;
using Tools.DataCatalogue;

namespace GUIClient.Agents.EditTools;

/// <summary>
/// T652 (S80 D1, D4): the Data catalogue section's record, under the permission its route asks. The section saves a record and
/// deletes none, so there is no deletion. What the record says of its data is what decides whether an agent may read it and the
/// risks linked to it (T362), so the tool never says less than the record says now (<see cref="AgentEntityClassifier.Lowers"/>),
/// and a record nobody catalogued yet — withheld from every agent — is catalogued first by the user.
/// </summary>
public static class AgentDataCatalogueTools
{
    public const string SaveToolName = "save_data_catalogue_record";
    private const string ReadTool = "get_data_record";

    public const string PersonalDataField = "personal_data";
    public const string InvolvesMinorsField = "involves_minors";
    public const string LargeVolumeField = "large_volume";
    public const string StrategicResearchField = "strategic_research";
    public const string DataSubjectsField = "data_subjects";
    public const string DataCategoriesField = "data_categories";
    public const string RetentionMonthsField = "retention_period_months";
    public const string RetentionTriggerField = "retention_trigger";
    public const string RetentionBasisField = "retention_basis";
    public const string RetentionRequirementField = "retention_requirement";
    public const string RetentionReviewDueField = "retention_review_due_at";
    public const string RetentionReviewedField = "retention_reviewed_at";
    public const string TransferField = "international_transfer";
    public const string TransferMechanismField = "transfer_mechanism";
    public const string NotesField = "notes";

    private const string RetentionRequirementArgument = "retention_requirement_id";
    private const string PurposesArgument = "purposes";
    private const string LocationsArgument = "locations";
    private const string PurposeArgument = "purpose";
    private const string LegalBasisArgument = "legal_basis";
    private const string PurposeRequirementArgument = "legal_requirement_id";
    private const string BasisReferenceArgument = "basis_reference";
    private const string CountryArgument = "country";
    private const string RegionArgument = "region";

    /// <summary>One dialog row per purpose or location written: the record's own by its id, a new one by its place in the list.</summary>
    public const string PurposeFieldPrefix = "purpose #";
    public const string NewPurposeFieldPrefix = "new purpose ";
    public const string LocationFieldPrefix = "location #";
    public const string NewLocationFieldPrefix = "new location ";

    public static IReadOnlyList<string> Fields { get; } = new[]
    {
        PersonalDataField, InvolvesMinorsField, LargeVolumeField, StrategicResearchField, DataSubjectsField, DataCategoriesField,
        RetentionMonthsField, RetentionTriggerField, RetentionBasisField, RetentionRequirementField, RetentionReviewDueField,
        RetentionReviewedField, TransferField, TransferMechanismField, NotesField
    };

    public static IReadOnlyList<string> FieldPrefixes { get; } = new[]
    {
        PurposeFieldPrefix, NewPurposeFieldPrefix, LocationFieldPrefix, NewLocationFieldPrefix
    };

    /// <summary>Dialog lines and boxes (three <c>Localization*.resx</c>).</summary>
    public const string SaveSideEffectsKey = "AgentSaveDataRecordSideEffectsMSG";
    public const string AckRemovedKey = "AgentAckDataRecordRemovedMSG";
    public const string AckRaisedKey = "AgentAckDataRecordRaisedMSG";

    public static IReadOnlyList<string> DialogKeys { get; } = new[] { SaveSideEffectsKey, AckRemovedKey, AckRaisedKey };

    public static IEnumerable<IAgentTool> Edits(AgentEditServices s)
    {
        if (s.Workspace is not { } w) yield break;
        yield return Save(w);
    }

    // ---- the record's arguments --------------------------------------------------------------------------------------

    private static readonly DateOnly EarliestDate = new(1970, 1, 1);
    private static readonly DateOnly LatestDate = new(2100, 12, 31);

    /// <summary>What the server refuses in every free text of the catalogue (<see cref="PersonalValueGuard"/>, S52 D13).</summary>
    private const string KindsOnly = " Kinds of data only, never a person's own: an e-mail address or a CPF is refused.";

    private static JsonObject PurposeSchema() => AgentSchema.Object(
        AgentWorkspaceWrites.Text(PurposeArgument, DataCatalogueLimits.MaxPurposeLength, "What the data is used for, one line." + KindsOnly, true),
        AgentSchema.Choice<LgpdLegalBasis>(LegalBasisArgument, "The legal basis it is processed on (LGPD art. 7 or art. 11)."),
        AgentSchema.OptionalId(PurposeRequirementArgument, "The legal requirement it cites, from list_legal_requirements."),
        AgentWorkspaceWrites.Text(BasisReferenceArgument, DataCatalogueLimits.MaxBasisReferenceLength, "The clause or document of the basis."));

    private static JsonObject LocationSchema() => AgentSchema.Object(
        AgentWorkspaceWrites.Text(CountryArgument, 2, "The country: ISO 3166-1 alpha-2, two letters.", true),
        AgentSchema.Choice<DataLocationPurpose>(PurposeArgument, "What is done with the data there.") with { Item3 = true },
        AgentWorkspaceWrites.Text(RegionArgument, DataCatalogueLimits.MaxRegionLength, "The region or data centre, one line."));

    private static (string, JsonObject, bool) List(string name, int max, string description, JsonObject item) => (name, new JsonObject
    {
        ["type"] = "array", ["minItems"] = 1, ["maxItems"] = max, ["description"] = description, ["items"] = item
    }, false);

    private static (string, JsonObject, bool)[] Definition() => new[]
    {
        AgentSchema.Choice<PersonalDataCategory>(PersonalDataField, "Which kind of personal data it holds; never less than it says now."),
        AgentSchema.Flag(InvolvesMinorsField, "Whether it holds data of children or adolescents."),
        AgentSchema.Flag(LargeVolumeField, "Whether it holds a large volume of data."),
        AgentSchema.Flag(StrategicResearchField, "Whether it holds strategic research."),
        AgentWorkspaceWrites.Text(DataSubjectsField, DataCatalogueLimits.MaxDataSubjectsLength, "Whose data it is, by kind." + KindsOnly),
        AgentWorkspaceWrites.Text(DataCategoriesField, DataCatalogueLimits.MaxDataCategoriesLength, "Which data it holds, by kind." + KindsOnly),
        AgentSchema.Int(RetentionMonthsField, 0, DataCatalogueLimits.MaxRetentionMonths, "How long it is kept, in months."),
        AgentWorkspaceWrites.Text(RetentionTriggerField, DataCatalogueLimits.MaxRetentionTriggerLength, "From when the period counts."),
        AgentWorkspaceWrites.Text(RetentionBasisField, DataCatalogueLimits.MaxRetentionBasisLength, "Why it is kept that long."),
        AgentSchema.OptionalId(RetentionRequirementArgument, "The legal requirement the retention follows, from list_legal_requirements."),
        AgentSchema.Date(RetentionReviewDueField, "When the retention is to be reviewed next"),
        AgentSchema.Date(RetentionReviewedField, "When the retention was last reviewed, never in the future"),
        AgentSchema.Flag(TransferField, "Whether the data leaves the country. False also removes the transfer mechanism."),
        AgentSchema.Choice<InternationalTransferMechanism>(TransferMechanismField,
            "The safeguard the transfer rests on (LGPD art. 33); only with an international transfer."),
        AgentWorkspaceWrites.Text(NotesField, DataCatalogueLimits.MaxNotesLength, "Anything else about it." + KindsOnly),
        List(PurposesArgument, DataCatalogueLimits.MaxPurposes,
            "Every purpose the record is to have: this replaces the whole list, and a purpose left out is removed. One the record " +
            "already has (same text, case and accents aside) keeps what its item leaves out.", PurposeSchema()),
        List(LocationsArgument, DataCatalogueLimits.MaxLocations,
            "Every place the data is to be kept in: this replaces the whole list, and a place left out is removed. One the record " +
            "already has (same country and use) keeps the region its item leaves out.", LocationSchema())
    };

    /// <summary>Two purposes are one when the server's unique index says so (<c>DataCatalogueService.PurposeComparer</c>).</summary>
    private static readonly StringComparer SamePurpose =
        StringComparer.Create(CultureInfo.InvariantCulture, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace);

    /// <summary>The fields an agent sent, screened by the server's own rules (<c>DataCatalogueService.Validate</c>); null for one left out.</summary>
    private sealed record Sent
    {
        public static readonly Sent Nothing = new();

        public PersonalDataCategory? PersonalData { get; private init; }
        public bool? InvolvesMinors { get; private init; }
        public bool? LargeVolume { get; private init; }
        public bool? StrategicResearch { get; private init; }
        public string? DataSubjects { get; private init; }
        public string? DataCategories { get; private init; }
        public int? RetentionMonths { get; private init; }
        public string? RetentionTrigger { get; private init; }
        public string? RetentionBasis { get; private init; }
        public int? RetentionRequirementId { get; private init; }
        public DateTime? RetentionReviewDueAt { get; private init; }
        public DateTime? RetentionReviewedAt { get; private init; }
        public bool? Transfer { get; private init; }
        public InternationalTransferMechanism? TransferMechanism { get; private init; }
        public string? Notes { get; private init; }
        public IReadOnlyList<DataCataloguePurposeRequest>? Purposes { get; private init; }
        public IReadOnlyList<DataCatalogueLocationRequest>? Locations { get; private init; }

        public static Sent Of(AgentEditArgs a) => new()
        {
            PersonalData = a.OptionalChoice<PersonalDataCategory>(PersonalDataField), InvolvesMinors = a.Flag(InvolvesMinorsField),
            LargeVolume = a.Flag(LargeVolumeField), StrategicResearch = a.Flag(StrategicResearchField),
            DataSubjects = Kind(a, DataSubjectsField, DataCatalogueLimits.MaxDataSubjectsLength),
            DataCategories = Kind(a, DataCategoriesField, DataCatalogueLimits.MaxDataCategoriesLength),
            RetentionMonths = a.OptionalInt(RetentionMonthsField, 0, DataCatalogueLimits.MaxRetentionMonths),
            RetentionTrigger = Kind(a, RetentionTriggerField, DataCatalogueLimits.MaxRetentionTriggerLength),
            RetentionBasis = Kind(a, RetentionBasisField, DataCatalogueLimits.MaxRetentionBasisLength),
            RetentionRequirementId = a.OptionalId(RetentionRequirementArgument),
            RetentionReviewDueAt = Day(a, RetentionReviewDueField, LatestDate),
            RetentionReviewedAt = Day(a, RetentionReviewedField, DateOnly.FromDateTime(DateTime.UtcNow)),
            Transfer = a.Flag(TransferField), TransferMechanism = a.OptionalChoice<InternationalTransferMechanism>(TransferMechanismField),
            Notes = Kind(a, NotesField, DataCatalogueLimits.MaxNotesLength),
            Purposes = PurposesOf(a), Locations = LocationsOf(a)
        };

        /// <summary>
        /// Puts what was sent on <paramref name="request"/>. The route replaces the whole record, so everything else goes back as
        /// <paramref name="request"/> was read.
        /// </summary>
        public DataCatalogueEntryRequest On(DataCatalogueEntryRequest request)
        {
            request.PersonalData = PersonalData ?? request.PersonalData;
            request.InvolvesMinors = InvolvesMinors ?? request.InvolvesMinors;
            request.LargeVolume = LargeVolume ?? request.LargeVolume;
            request.StrategicResearch = StrategicResearch ?? request.StrategicResearch;
            request.DataSubjects = DataSubjects ?? request.DataSubjects;
            request.DataCategories = DataCategories ?? request.DataCategories;
            request.RetentionPeriodMonths = RetentionMonths ?? request.RetentionPeriodMonths;
            request.RetentionTrigger = RetentionTrigger ?? request.RetentionTrigger;
            request.RetentionBasis = RetentionBasis ?? request.RetentionBasis;
            request.RetentionRequirementId = RetentionRequirementId ?? request.RetentionRequirementId;
            request.RetentionReviewDueAt = RetentionReviewDueAt ?? request.RetentionReviewDueAt;
            request.RetentionReviewedAt = RetentionReviewedAt ?? request.RetentionReviewedAt;
            request.InternationalTransfer = Transfer ?? request.InternationalTransfer;
            request.Notes = Notes ?? request.Notes;
            if (TransferMechanism is not null && request.InternationalTransfer != true)
                throw AgentRiskReviewTools.Invalid(TransferMechanismField, "needs international_transfer to be true");
            // NetRisk keeps a mechanism only for a declared transfer: saying there is none takes it away, on a row of its own.
            request.TransferMechanism = Transfer is false ? null : TransferMechanism ?? request.TransferMechanism;

            if (Purposes is not null)
            {
                var held = request.Purposes ?? new();
                request.Purposes = Purposes.Select(sent =>
                {
                    var same = held.FirstOrDefault(p => SamePurpose.Equals(p.Purpose, sent.Purpose));
                    return new DataCataloguePurposeRequest
                    {
                        Purpose = sent.Purpose, LegalBasis = sent.LegalBasis ?? same?.LegalBasis,
                        LegalRequirementId = sent.LegalRequirementId ?? same?.LegalRequirementId,
                        BasisReference = sent.BasisReference ?? same?.BasisReference
                    };
                }).ToList();
            }
            if (Locations is not null)
            {
                var held = request.Locations ?? new();
                request.Locations = Locations.Select(sent => new DataCatalogueLocationRequest
                {
                    Country = sent.Country, Purpose = sent.Purpose,
                    Region = sent.Region ?? held.FirstOrDefault(l => SamePlace(l.Country, l.Purpose, sent))?.Region
                }).ToList();
            }
            return request;
        }

        private static List<DataCataloguePurposeRequest>? PurposesOf(AgentEditArgs a)
        {
            if (!a.Has(PurposesArgument)) return null;
            var purposes = a.Objects(PurposesArgument, 1, DataCatalogueLimits.MaxPurposes, PurposeSchema()).Select(item =>
                new DataCataloguePurposeRequest
                {
                    Purpose = OneLine(item, PurposeArgument, DataCatalogueLimits.MaxPurposeLength, required: true),
                    LegalBasis = item.OptionalChoice<LgpdLegalBasis>(LegalBasisArgument),
                    LegalRequirementId = item.OptionalId(PurposeRequirementArgument),
                    BasisReference = OneLine(item, BasisReferenceArgument, DataCatalogueLimits.MaxBasisReferenceLength)
                }).ToList();
            return purposes.Select(p => p.Purpose!).Distinct(SamePurpose).Count() == purposes.Count
                ? purposes
                : throw AgentRiskReviewTools.Invalid(PurposesArgument, "names a purpose twice (case and accents aside)");
        }

        private static List<DataCatalogueLocationRequest>? LocationsOf(AgentEditArgs a)
        {
            if (!a.Has(LocationsArgument)) return null;
            var locations = a.Objects(LocationsArgument, 1, DataCatalogueLimits.MaxLocations, LocationSchema()).Select(item =>
                new DataCatalogueLocationRequest
                {
                    Country = CountryOf(item),
                    Purpose = item.OptionalChoice<DataLocationPurpose>(PurposeArgument) ?? throw AgentWorkspaceWrites.Required(PurposeArgument),
                    Region = OneLine(item, RegionArgument, DataCatalogueLimits.MaxRegionLength)
                }).ToList();
            return locations.Select(l => (l.Country, l.Purpose)).Distinct().Count() == locations.Count
                ? locations
                : throw AgentRiskReviewTools.Invalid(LocationsArgument, "names a country twice for the same use");
        }

        /// <summary>A text of the catalogue: refused, without repeating it, when it carries a person's own data (S52 D13).</summary>
        private static string? Kind(AgentEditArgs a, string name, int max, bool required = false)
        {
            var text = a.Text(name, max, required);
            return PersonalValueGuard.LooksLikePersonalValue(text)
                ? throw AgentRiskReviewTools.Invalid(name,
                    "looks like it holds a person's own data (an e-mail address or a CPF); the catalogue describes kinds of data")
                : text;
        }

        private static string? OneLine(AgentEditArgs a, string name, int max, bool required = false)
        {
            var text = Kind(a, name, max, required);
            return text is not null && text.IndexOfAny(['\n', '\r']) >= 0
                ? throw AgentRiskReviewTools.Invalid(name, "must be one line")
                : text;
        }

        private static string CountryOf(AgentEditArgs a)
        {
            var code = a.Text(CountryArgument, 2, required: true)!;
            return code.Length == 2 && code.All(char.IsAsciiLetter)
                ? code.ToUpperInvariant()
                : throw AgentRiskReviewTools.Invalid(CountryArgument, "must be an ISO 3166-1 alpha-2 code, two letters");
        }

        private static DateTime? Day(AgentEditArgs a, string name, DateOnly max) =>
            a.OptionalDate(name, EarliestDate, max) is { } day ? day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc) : null;
    }

    private static bool SamePlace(string? country, DataLocationPurpose? purpose, DataCatalogueLocationRequest other) =>
        purpose == other.Purpose && string.Equals(country, other.Country, StringComparison.OrdinalIgnoreCase);

    // ---- how the record reads in the dialog --------------------------------------------------------------------------

    /// <summary>The record's own fields, in the order the dialog lists them; what it cites and its two lists are named apart.</summary>
    private static readonly (string Field, Func<DataCatalogueEntryRequest, string?> Shown)[] OwnFields =
    {
        (PersonalDataField, r => Choice(r.PersonalData)), (InvolvesMinorsField, r => YesNo(r.InvolvesMinors)),
        (LargeVolumeField, r => YesNo(r.LargeVolume)), (StrategicResearchField, r => YesNo(r.StrategicResearch)),
        (DataSubjectsField, r => r.DataSubjects), (DataCategoriesField, r => r.DataCategories),
        (RetentionMonthsField, r => r.RetentionPeriodMonths is { } months ? AgentWorkspaceWrites.Number(months) : null),
        (RetentionTriggerField, r => r.RetentionTrigger), (RetentionBasisField, r => r.RetentionBasis),
        (RetentionReviewDueField, r => Moment(r.RetentionReviewDueAt)), (RetentionReviewedField, r => Moment(r.RetentionReviewedAt)),
        (TransferField, r => YesNo(r.InternationalTransfer)), (TransferMechanismField, r => Choice(r.TransferMechanism)),
        (NotesField, r => r.Notes)
    };

    private static string? YesNo(bool? value) => value is { } v ? v ? "yes" : "no" : null;
    private static string? Moment(DateTime? value) => value is { } v ? AgentWorkspaceWrites.Moment(v) : null;
    private static string? Choice<TEnum>(TEnum? value) where TEnum : struct, Enum => value is { } v ? AgentSchema.ChoiceName(v) : null;

    /// <summary>Only what changes: each field, the requirement the retention follows, and one row per purpose and location.</summary>
    private static List<AgentFieldChange> Rows(DataRecordDto record, DataCatalogueEntryRequest was, DataCatalogueEntryRequest becomes,
        IReadOnlyDictionary<int, string> cited)
    {
        var rows = new List<AgentFieldChange>();
        void Add(string field, string? before, string? after)
        {
            if (!string.Equals(before, after, StringComparison.Ordinal)) rows.Add(new AgentFieldChange(field, before, after));
        }

        foreach (var (field, shown) in OwnFields) Add(field, shown(was), shown(becomes));
        Add(RetentionRequirementField, Cited(was.RetentionRequirementId), Cited(becomes.RetentionRequirementId));

        var held = (record.Purposes ?? new()).OrderBy(p => p.Id).ToList();
        foreach (var purpose in held)
            Add(PurposeFieldPrefix + AgentWorkspaceWrites.Number(purpose.Id),
                Shown(was.Purposes!.First(p => SamePurpose.Equals(p.Purpose, purpose.Purpose))),
                becomes.Purposes!.FirstOrDefault(p => SamePurpose.Equals(p.Purpose, purpose.Purpose)) is { } kept ? Shown(kept) : null);
        var newPurposes = becomes.Purposes!.Where(p => held.All(h => !SamePurpose.Equals(h.Purpose, p.Purpose))).ToList();
        for (var i = 0; i < newPurposes.Count; i++)
            Add(NewPurposeFieldPrefix + AgentWorkspaceWrites.Number(i + 1), null, Shown(newPurposes[i]));

        var places = (record.Locations ?? new()).OrderBy(l => l.Id).ToList();
        foreach (var place in places)
            Add(LocationFieldPrefix + AgentWorkspaceWrites.Number(place.Id),
                Place(was.Locations!.First(l => SamePlace(place.Country, place.Purpose, l))),
                becomes.Locations!.FirstOrDefault(l => SamePlace(place.Country, place.Purpose, l)) is { } kept ? Place(kept) : null);
        var newPlaces = becomes.Locations!.Where(l => places.All(h => !SamePlace(h.Country, h.Purpose, l))).ToList();
        for (var i = 0; i < newPlaces.Count; i++)
            Add(NewLocationFieldPrefix + AgentWorkspaceWrites.Number(i + 1), null, Place(newPlaces[i]));
        return rows;

        string? Cited(int? id) => id is { } known ? cited.GetValueOrDefault(known) ?? "#" + AgentWorkspaceWrites.Number(known) : null;
        string Shown(DataCataloguePurposeRequest p) => Joined(p.Purpose, Choice(p.LegalBasis), Cited(p.LegalRequirementId), p.BasisReference);
        string Place(DataCatalogueLocationRequest l) => Joined(l.Country, Choice(l.Purpose), l.Region);
    }

    /// <summary>The parts of one row, one clean line, so a text cannot forge another row of the dialog.</summary>
    private static string Joined(params string?[] parts) =>
        string.Join("; ", parts.Select(AgentWriteDisplay.Line).Where(p => !string.IsNullOrWhiteSpace(p)));

    /// <summary>
    /// How the dialog names each requirement the record cites, by id: those it cites already as the record gives them, a new
    /// one as the register holds it, which must exist.
    /// </summary>
    private static async Task<IReadOnlyDictionary<int, string>> CitedAsync(AgentWorkspaceServices w, DataRecordDto record,
        DataCatalogueEntryRequest becomes)
    {
        var named = (record.Purposes ?? new()).Select(p => p.LegalRequirement).Append(record.RetentionRequirement)
            .Where(r => r is not null).GroupBy(r => r!.Id).ToDictionary(g => g.Key, g => Named(g.Key, g.First()!.Code));
        var added = becomes.Purposes!.Select(p => p.LegalRequirementId).Append(becomes.RetentionRequirementId)
            .Where(id => id is not null).Select(id => id!.Value).Distinct().Where(id => !named.ContainsKey(id)).ToList();
        if (added.Count == 0) return named;

        var register = await w.DataCatalogue.GetRequirementsAsync() ?? throw AgentToolErrors.NoAnswerError();
        foreach (var id in added)
            named[id] = register.FirstOrDefault(r => r.Id == id) is { } requirement
                ? Named(id, requirement.Code)
                : throw new AgentToolException(AgentToolErrors.NotFound,
                    $"NetRisk has no legal requirement #{AgentWorkspaceWrites.Number(id)}. Nothing was written; see list_legal_requirements.");
        return named;

        static string Named(int id, string? code) => AgentRiskReviewTools.Named(id, AgentWriteDisplay.Line(code))!;
    }

    // ---- save_data_catalogue_record ------------------------------------------------------------------------------------

    private const string LeftToTheUser = " stays with the user, in the Data catalogue section.";

    // GET /DataCatalogue/Records/{entityId} and, for a requirement newly cited, GET /DataCatalogue/Requirements
    // (RequireDataCatalogueRead, which data_catalogue_manage grants); PUT /DataCatalogue/Records/{entityId}
    // ([PermissionAuthorize(data_catalogue_manage)]).
    private static IAgentTool Save(AgentWorkspaceServices w) => new AgentEditTool(SaveToolName,
        "Change one data-catalogue record, by its entity id, as the Data catalogue section saves it. Send only the fields to " +
        "change: a field left out stays as it is, and none is cleared; purposes and locations, when sent, replace the whole list. " +
        "The record may be said to hold more sensitive data than it says now, never less: removing a data class (personal, " +
        "sensitive, minors, large volume, strategic research) is refused, and so is a record not catalogued yet — both stay with " +
        "the user in the section, which deletes no record. The user approves every change on screen and ticks what goes.",
        AgentWritePermissions.DataCatalogueWrite,
        AgentSchema.Object(new[]
        {
            AgentSchema.Id("entity_id", "The id of the entity whose record to change."), AgentWorkspaceWrites.Version("record", ReadTool)
        }.Concat(Definition()).ToArray()),
        async (call, args, ct) =>
        {
            var entityId = args.Id("entity_id");
            var version = args.Version();
            var sent = Sent.Of(args);
            if (sent == Sent.Nothing)
                throw new AgentToolException(AgentToolErrors.Invalid, "Send at least one field to change. Nothing was written.");

            var record = await RecordAsync(call.Classification, w, entityId, ct);
            if (AgentVersions.DataCatalogueRecord(record) != version) throw AgentEditArgs.Stale(ReadTool);
            // Withheld from every agent while a policy is active (S52 D4), which is always; refused here whatever the policy.
            if (!record.Catalogued)
                throw AgentWorkspaceWrites.RefusedByRule(
                    "This data record is not catalogued yet, and saying for the first time what data it holds" + LeftToTheUser);

            var was = Track9DataCatalogueForms.BuildRequest(record);
            var becomes = sent.On(Track9DataCatalogueForms.BuildRequest(record));
            var (before, after) = (Classes(entityId, was), Classes(entityId, becomes));
            if (AgentEntityClassifier.Lowers(before, after))
                throw AgentWorkspaceWrites.RefusedByRule(
                    "This change would say the record holds less sensitive data than it says now, which decides what agents may " +
                    "read and which risks carry the sensitive-data flag. It" + LeftToTheUser);
            var cited = await CitedAsync(w, record, becomes);
            var changes = Rows(record, was, becomes, cited);
            var fields = changes.Select(c => c.Field).ToList();

            var acknowledgements = new List<string>();
            if (changes.Any(c => c.After is null)) acknowledgements.Add(AckRemovedKey);
            if (AgentEntityClassifier.Lowers(after, before)) acknowledgements.Add(AckRaisedKey); // it says more than it did

            var item = new AgentItemRef(AgentItemKinds.DataCatalogueRecord, entityId);
            var shown = JsonSerializer.Serialize(was);
            AgentEditPlan? plan = null;
            plan = new AgentEditPlan(item, AgentRiskReviewTools.Label(record.Name), changes, "updated", async cancellation =>
            {
                var fresh = await RecordAsync(AgentEntityTools.FreshClassification(call), w, entityId, cancellation);
                // The version covers which purposes and locations there are, not what each says: the record sent whole does. The
                // same record, so what it may not lower was checked above.
                if (AgentVersions.DataCatalogueRecord(fresh) != version ||
                    JsonSerializer.Serialize(Track9DataCatalogueForms.BuildRequest(fresh)) != shown)
                    throw AgentEditArgs.ChangedSincePrepared(ReadTool);
                var now = await CitedAsync(w, fresh, becomes);
                if (now.Count != cited.Count || now.Any(r => cited.GetValueOrDefault(r.Key) != r.Value))
                    throw AgentEditArgs.ChangedSincePrepared(ReadTool);

                var saved = await AgentWorkspaceWrites.SendAsync(() => w.DataCatalogue.SaveRecordAsync(entityId, becomes),
                    "NetRisk refused this record: its entity is no data record any more.", ReadTool);
                var newVersion = AgentVersions.DataCatalogueRecord(saved);
                plan!.ReportResult(new AgentEditResult("updated", item.Kind, entityId, newVersion, fields),
                    new[] { (item, (IReadOnlyList<string>)fields) }, item + " fields " + string.Join(",", fields));
                return newVersion;
            }, version)
            {
                SideEffectsKey = SaveSideEffectsKey, AcknowledgementKeys = acknowledgements
            };
            return plan;
        }, alwaysConfirms: true);

    /// <summary>What the record says of its data, in the shape the classifier reads.</summary>
    private static DataRecordSummaryDto Classes(int entityId, DataCatalogueEntryRequest request) => new()
    {
        EntityId = entityId, Catalogued = true, PersonalData = request.PersonalData, InvolvesMinors = request.InvolvesMinors,
        LargeVolume = request.LargeVolume, StrategicResearch = request.StrategicResearch
    };

    /// <summary>The record, its entity classified before it is read, as get_data_record reads it (T362).</summary>
    private static async Task<DataRecordDto> RecordAsync(AgentClassificationScope classification, AgentWorkspaceServices w, int entityId,
        CancellationToken ct)
    {
        await classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(entityId), edit: true, ct);
        return await w.DataCatalogue.GetRecordAsync(entityId) ?? throw AgentToolErrors.NoAnswerError();
    }
}
