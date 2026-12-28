using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using DAL.Enums;
using GUIClient.Agents.ReadTools;
using GUIClient.Tools.Track9;
using Model.ThirdParties;
using Tools.Security;

namespace GUIClient.Agents.EditTools;

/// <summary>
/// T649, T650 (S80 D1, D2, D4): the Third parties section's record and links, under the permission its routes ask. NetRisk
/// deletes no third party in use, so a deletion is refused before the user is asked while it has links, assessments or bills of
/// materials, naming each by id. Its assessments and bills of materials have no tool (T651, S80 O5), and its tax id is neither
/// read out nor written: it may identify a person.
/// </summary>
public static partial class AgentThirdPartyTools
{
    public const string CreateToolName = "create_third_party";
    public const string UpdateToolName = "update_third_party";
    public const string DeleteToolName = "delete_third_party";
    private const string ReadTool = "get_third_party";
    private const string ListTool = "list_third_parties";

    public const string NameField = "name";
    public const string LegalNameField = "legal_name";
    public const string CountryField = "country";
    public const string DescriptionField = "description";
    public const string WebsiteField = "website";
    public const string EntityField = "entity";
    public const string OwnerField = "owner";
    public const string StatusField = "status";
    public const string TerminatedAtField = "terminated_at";
    public const string CloudField = "is_cloud_provider";
    public const string IdentityField = "is_identity_provider";
    public const string PersonalDataField = "processes_personal_data";
    public const string ContractReferenceField = "contract_reference";
    public const string ContractStartField = "contract_start";
    public const string ContractEndField = "contract_end";
    public const string SlaField = "sla_availability_percent";
    public const string RtoField = "contracted_rto_minutes";
    public const string RpoField = "contracted_rpo_minutes";
    public const string FixDaysField = "vulnerability_fix_days";
    public const string RightToAuditField = "right_to_audit";
    public const string AuditClauseField = "audit_clause_reference";
    public const string ExitPlanField = "exit_plan";
    public const string ExitPlanReviewedField = "exit_plan_reviewed_at";
    public const string ExitPlanTestedField = "exit_plan_tested_at";
    public const string PortabilityField = "data_portability";

    /// <summary>The deletion's counts: what goes with the record, and what must be gone before it.</summary>
    public const string LinksField = "links";
    public const string AssessmentsField = "assessments";
    public const string BillsOfMaterialsField = "bills_of_materials";
    public const string SubprocessorsField = "subprocessors";
    public const string DataLocationsField = "data_locations";

    /// <summary>The deletion's rows naming a declaration that goes: "declared subprocessor #5".</summary>
    public const string SubprocessorFieldPrefix = "declared subprocessor #";
    public const string DataLocationFieldPrefix = "declared data location #";

    public static IReadOnlyList<string> Fields { get; } = new[]
    {
        NameField, LegalNameField, CountryField, DescriptionField, WebsiteField, EntityField, OwnerField, StatusField, TerminatedAtField,
        CloudField, IdentityField, PersonalDataField, ContractReferenceField, ContractStartField, ContractEndField, SlaField, RtoField,
        RpoField, FixDaysField, RightToAuditField, AuditClauseField, ExitPlanField, ExitPlanReviewedField, ExitPlanTestedField,
        PortabilityField, LinksField, AssessmentsField, BillsOfMaterialsField, SubprocessorsField, DataLocationsField, LinkKindField,
        LinkDescriptionField
    };

    public static IReadOnlyList<string> FieldPrefixes { get; } = new[]
    {
        SubprocessorFieldPrefix, DataLocationFieldPrefix, LinkedFieldPrefix, UnlinkedFieldPrefix
    };

    /// <summary>Dialog lines and boxes (three <c>Localization*.resx</c>).</summary>
    public const string CreateSideEffectsKey = "AgentCreateThirdPartySideEffectsMSG";
    public const string UpdateSideEffectsKey = "AgentUpdateThirdPartySideEffectsMSG";
    public const string DeleteSideEffectsKey = "AgentDeleteThirdPartySideEffectsMSG";
    public const string LinkSideEffectsKey = "AgentLinkThirdPartySideEffectsMSG";
    public const string UnlinkSideEffectsKey = "AgentUnlinkThirdPartySideEffectsMSG";
    public const string AckNoLongerSuppliesKey = "AgentAckThirdPartyNoLongerSuppliesMSG";
    public const string AckResumedKey = "AgentAckThirdPartyResumedMSG";
    public const string AckDeletePermanentKey = "AgentAckDeleteThirdPartyPermanentMSG";
    public const string AckDeleteDeclarationsKey = "AgentAckDeleteThirdPartyDeclarationsMSG";
    public const string AckUnlinkKey = "AgentAckUnlinkThirdPartyMSG";

    public static IReadOnlyList<string> DialogKeys { get; } = new[]
    {
        CreateSideEffectsKey, UpdateSideEffectsKey, DeleteSideEffectsKey, LinkSideEffectsKey, UnlinkSideEffectsKey,
        AckNoLongerSuppliesKey, AckResumedKey, AckDeletePermanentKey, AckDeleteDeclarationsKey, AckUnlinkKey
    };

    public static IEnumerable<IAgentTool> Edits(AgentEditServices s)
    {
        if (s.Workspace is not { } w) yield break;
        yield return Create(s, w);
        yield return Update(s, w);
        yield return Delete(w);
        yield return Link(s, w);
        yield return Unlink(w);
    }

    // ---- the record's arguments --------------------------------------------------------------------------------------

    private static readonly DateOnly EarliestDate = new(1970, 1, 1);
    private static readonly DateOnly LatestDate = new(2100, 12, 31);

    private static (string, JsonObject, bool)[] Definition(bool creating) => new[]
    {
        AgentWorkspaceWrites.Text(NameField, ThirdPartyLimits.MaxNameLength,
            "The third party's name, one line; no other third party may have it, terminated ones included.", creating),
        AgentWorkspaceWrites.Text(LegalNameField, ThirdPartyLimits.MaxLegalNameLength, "Its registered company name, one line."),
        AgentWorkspaceWrites.Text(CountryField, 2, "Its country: ISO 3166-1 alpha-2, two letters."),
        AgentWorkspaceWrites.Text(DescriptionField, ThirdPartyLimits.MaxDescriptionLength, "What it supplies."),
        AgentWorkspaceWrites.Text(WebsiteField, ThirdPartyLimits.MaxWebsiteLength,
            "Its website: an absolute http or https URL, with no user name or password in it."),
        AgentSchema.Choice<ThirdPartyStatus>(StatusField, "Where the relationship stands" + (creating ? " (default prospective)." : ".")),
        AgentSchema.OptionalId("entity_id", "The entity whose supplier it is" +
                                            (creating ? ". Left out: the whole organization's." : ".")),
        AgentSchema.OptionalId("owner_id", "The person who answers for the relationship, from list_risk_assignees."),
        AgentSchema.Flag(CloudField, "Whether it is a cloud provider."),
        AgentSchema.Flag(IdentityField, "Whether it provides the identities people sign in with."),
        AgentSchema.Flag(PersonalDataField, "Whether it processes personal data."),
        AgentWorkspaceWrites.Text(ContractReferenceField, ThirdPartyLimits.MaxContractReferenceLength, "The contract's number or name, one line."),
        AgentSchema.Date(ContractStartField, "When the contract starts"),
        AgentSchema.Date(ContractEndField, "When the contract ends, not before it starts"),
        AgentSchema.Number(SlaField, 0.001m, 100m, "The availability it contracted, in percent. At most three decimals."),
        AgentSchema.Int(RtoField, 0, ThirdPartyLimits.MaxDurationMinutes, "The recovery time it contracted, in minutes."),
        AgentSchema.Int(RpoField, 0, ThirdPartyLimits.MaxDurationMinutes, "The recovery point it contracted, in minutes."),
        AgentSchema.Int(FixDaysField, 0, ThirdPartyLimits.MaxVulnerabilityFixDays, "The days it contracted to fix a vulnerability in."),
        AgentSchema.Flag(RightToAuditField, "Whether the contract gives a right to audit it."),
        AgentWorkspaceWrites.Text(AuditClauseField, ThirdPartyLimits.MaxAuditClauseReferenceLength, "The contract's audit clause, one line."),
        AgentWorkspaceWrites.Text(ExitPlanField, ThirdPartyLimits.MaxExitPlanLength, "How the organization leaves it."),
        AgentSchema.Date(ExitPlanReviewedField, "When the exit plan was last reviewed, never in the future"),
        AgentSchema.Date(ExitPlanTestedField, "When the exit plan was last exercised, never in the future"),
        AgentWorkspaceWrites.Text(PortabilityField, ThirdPartyLimits.MaxDataPortabilityLength, "How the data is taken out of it.")
    };

    /// <summary>The fields an agent sent, screened by the server's own rules (<c>ThirdPartiesService.Validate</c>); null for one left out.</summary>
    private sealed record Sent
    {
        public static readonly Sent Nothing = new();

        public string? Name { get; private init; }
        public string? LegalName { get; private init; }
        public string? Country { get; private init; }
        public string? Description { get; private init; }
        public string? Website { get; private init; }
        public ThirdPartyStatus? Status { get; private init; }
        public int? EntityId { get; private init; }
        public int? OwnerId { get; private init; }
        public bool? IsCloudProvider { get; private init; }
        public bool? IsIdentityProvider { get; private init; }
        public bool? ProcessesPersonalData { get; private init; }
        public string? ContractReference { get; private init; }
        public DateTime? ContractStart { get; private init; }
        public DateTime? ContractEnd { get; private init; }
        public decimal? SlaAvailabilityPercent { get; private init; }
        public int? RtoMinutes { get; private init; }
        public int? RpoMinutes { get; private init; }
        public int? FixDays { get; private init; }
        public bool? RightToAudit { get; private init; }
        public string? AuditClause { get; private init; }
        public string? ExitPlan { get; private init; }
        public DateTime? ExitPlanReviewedAt { get; private init; }
        public DateTime? ExitPlanTestedAt { get; private init; }
        public string? DataPortability { get; private init; }

        public static Sent Of(AgentEditArgs a, bool creating)
        {
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            return new Sent
            {
                Name = OneLine(a, NameField, ThirdPartyLimits.MaxNameLength, creating),
                LegalName = OneLine(a, LegalNameField, ThirdPartyLimits.MaxLegalNameLength),
                Country = CountryOf(a), Description = a.Text(DescriptionField, ThirdPartyLimits.MaxDescriptionLength),
                Website = WebsiteOf(a), Status = a.OptionalChoice<ThirdPartyStatus>(StatusField),
                EntityId = a.OptionalId("entity_id"), OwnerId = a.OptionalId("owner_id"), IsCloudProvider = a.Flag(CloudField),
                IsIdentityProvider = a.Flag(IdentityField), ProcessesPersonalData = a.Flag(PersonalDataField),
                ContractReference = OneLine(a, ContractReferenceField, ThirdPartyLimits.MaxContractReferenceLength),
                ContractStart = Day(a, ContractStartField, LatestDate), ContractEnd = Day(a, ContractEndField, LatestDate),
                SlaAvailabilityPercent = a.OptionalNumber(SlaField, 0.001m, 100m, 3),
                RtoMinutes = a.OptionalInt(RtoField, 0, ThirdPartyLimits.MaxDurationMinutes),
                RpoMinutes = a.OptionalInt(RpoField, 0, ThirdPartyLimits.MaxDurationMinutes),
                FixDays = a.OptionalInt(FixDaysField, 0, ThirdPartyLimits.MaxVulnerabilityFixDays),
                RightToAudit = a.Flag(RightToAuditField),
                AuditClause = OneLine(a, AuditClauseField, ThirdPartyLimits.MaxAuditClauseReferenceLength),
                ExitPlan = a.Text(ExitPlanField, ThirdPartyLimits.MaxExitPlanLength),
                ExitPlanReviewedAt = Day(a, ExitPlanReviewedField, today), ExitPlanTestedAt = Day(a, ExitPlanTestedField, today),
                DataPortability = a.Text(PortabilityField, ThirdPartyLimits.MaxDataPortabilityLength)
            };
        }

        /// <summary>
        /// Puts what was sent on <paramref name="request"/>. The route replaces the whole record, so everything else — the tax
        /// id, which no tool shows, included — goes back as <paramref name="request"/> was read.
        /// </summary>
        public ThirdPartyRequest On(ThirdPartyRequest request)
        {
            request.Name = Name ?? request.Name;
            request.LegalName = LegalName ?? request.LegalName;
            request.Country = Country ?? request.Country;
            request.Description = Description ?? request.Description;
            request.Website = Website ?? request.Website;
            request.Status = Status ?? request.Status;
            request.EntityId = EntityId ?? request.EntityId;
            request.OwnerId = OwnerId ?? request.OwnerId;
            request.IsCloudProvider = IsCloudProvider ?? request.IsCloudProvider;
            request.IsIdentityProvider = IsIdentityProvider ?? request.IsIdentityProvider;
            request.ProcessesPersonalData = ProcessesPersonalData ?? request.ProcessesPersonalData;
            request.ContractReference = ContractReference ?? request.ContractReference;
            request.ContractStart = ContractStart ?? request.ContractStart;
            request.ContractEnd = ContractEnd ?? request.ContractEnd;
            request.SlaAvailabilityPercent = SlaAvailabilityPercent ?? request.SlaAvailabilityPercent;
            request.ContractedRtoMinutes = RtoMinutes ?? request.ContractedRtoMinutes;
            request.ContractedRpoMinutes = RpoMinutes ?? request.ContractedRpoMinutes;
            request.VulnerabilityFixDays = FixDays ?? request.VulnerabilityFixDays;
            request.RightToAudit = RightToAudit ?? request.RightToAudit;
            request.AuditClauseReference = AuditClause ?? request.AuditClauseReference;
            request.ExitPlan = ExitPlan ?? request.ExitPlan;
            request.ExitPlanReviewedAt = ExitPlanReviewedAt ?? request.ExitPlanReviewedAt;
            request.ExitPlanTestedAt = ExitPlanTestedAt ?? request.ExitPlanTestedAt;
            request.DataPortability = DataPortability ?? request.DataPortability;
            if (request.ContractStart is { } start && request.ContractEnd is { } end && end < start)
                throw AgentRiskReviewTools.Invalid(ContractEndField, "must not be before the contract starts");
            return request;
        }

        private static string? OneLine(AgentEditArgs a, string name, int max, bool required = false)
        {
            var text = a.Text(name, max, required);
            return text is not null && text.IndexOfAny(['\n', '\r']) >= 0
                ? throw AgentRiskReviewTools.Invalid(name, "must be one line")
                : text;
        }

        private static string? CountryOf(AgentEditArgs a)
        {
            if (a.Text(CountryField, 2) is not { } code) return null;
            return code.Length == 2 && code.All(char.IsAsciiLetter)
                ? code.ToUpperInvariant()
                : throw AgentRiskReviewTools.Invalid(CountryField, "must be an ISO 3166-1 alpha-2 code, two letters");
        }

        /// <summary>A link the register's readers open: what the client may open, and never one that carries a credential.</summary>
        private static string? WebsiteOf(AgentEditArgs a)
        {
            if (a.Text(WebsiteField, ThirdPartyLimits.MaxWebsiteLength) is not { } url) return null;
            return ExternalUrlPolicy.TryParseOpenable(url, out var parsed) && parsed!.UserInfo.Length == 0
                ? url
                : throw AgentRiskReviewTools.Invalid(WebsiteField,
                    "must be an absolute http or https URL, with no user name or password in it");
        }

        private static DateTime? Day(AgentEditArgs a, string name, DateOnly max) =>
            a.OptionalDate(name, EarliestDate, max) is { } day ? day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc) : null;
    }

    // ---- how the record reads in the dialog --------------------------------------------------------------------------

    /// <summary>The record's own fields, in the order the dialog lists them; the entity and the owner are named apart.</summary>
    private static readonly (string Field, Func<ThirdPartyRequest, string?> Shown)[] OwnFields =
    {
        (NameField, r => r.Name), (LegalNameField, r => r.LegalName), (CountryField, r => r.Country), (DescriptionField, r => r.Description),
        (WebsiteField, r => r.Website), (StatusField, r => r.Status is { } status ? AgentSchema.ChoiceName(status) : null),
        (CloudField, r => YesNo(r.IsCloudProvider)), (IdentityField, r => YesNo(r.IsIdentityProvider)),
        (PersonalDataField, r => YesNo(r.ProcessesPersonalData)), (ContractReferenceField, r => r.ContractReference),
        (ContractStartField, r => Moment(r.ContractStart)), (ContractEndField, r => Moment(r.ContractEnd)),
        (SlaField, r => r.SlaAvailabilityPercent is { } sla ? AgentWorkspaceWrites.Number(sla) : null),
        (RtoField, r => Number(r.ContractedRtoMinutes)), (RpoField, r => Number(r.ContractedRpoMinutes)),
        (FixDaysField, r => Number(r.VulnerabilityFixDays)), (RightToAuditField, r => YesNo(r.RightToAudit)),
        (AuditClauseField, r => r.AuditClauseReference), (ExitPlanField, r => r.ExitPlan),
        (ExitPlanReviewedField, r => Moment(r.ExitPlanReviewedAt)), (ExitPlanTestedField, r => Moment(r.ExitPlanTestedAt)),
        (PortabilityField, r => r.DataPortability)
    };

    private static string? YesNo(bool? value) => value is { } v ? v ? "yes" : "no" : null;
    private static string? Number(int? value) => value is { } v ? AgentWorkspaceWrites.Number(v) : null;
    private static string? Moment(DateTime? value) => value is { } v ? AgentWorkspaceWrites.Moment(v) : null;

    /// <summary>The record's rows: every field it has when <paramref name="before"/> is null, else only what changes.</summary>
    private static async Task<List<AgentFieldChange>> RowsAsync(AgentToolCall call, AgentEditServices s, ThirdPartyRequest? before,
        ThirdPartyRequest after, CancellationToken ct)
    {
        var rows = new List<AgentFieldChange>();
        foreach (var (field, shown) in OwnFields)
        {
            var was = before is null ? null : shown(before);
            if (shown(after) is { } becomes && !string.Equals(was, becomes, StringComparison.Ordinal))
                rows.Add(new AgentFieldChange(field, was, becomes));
        }
        if (after.OwnerId is { } owner && owner != before?.OwnerId)
        {
            var people = await AgentRiskReads.AssigneesAsync(s.Users);
            var person = people.FirstOrDefault(p => p.Id == owner)
                         ?? throw AgentToolErrors.NotFoundError("person on list_risk_assignees");
            rows.Add(new AgentFieldChange(OwnerField,
                AgentRiskReviewTools.Named(before?.OwnerId, people.FirstOrDefault(p => p.Id == before?.OwnerId)?.Name),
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

    // ---- create_third_party ------------------------------------------------------------------------------------------

    private const string NameTaken = "Another third party already has this name.";

    /// <summary>What the server's rules refuse a record for (409, 422); its own sentence may name a third party this user may not see.</summary>
    private const string RecordRefused = "NetRisk refused this third party: another one already has this name, one you may not see " +
                                         "included, or its owner is of the third line, which answers for no supplier.";

    // GET and POST /ThirdParties and GET /ThirdParties/{id} (RequireThirdPartyRead; [PermissionAuthorize(third_party_manage)]).
    private static IAgentTool Create(AgentEditServices s, AgentWorkspaceServices w) => new AgentEditTool(CreateToolName,
        "Register one third party, as the Third parties section does. It starts with no link, declared sub-processor, data " +
        "location, assessment or bill of materials: link it to what it supplies with link_third_party, each link approved on its " +
        "own; the rest is recorded in the section. A name a third party you can see already has (case aside, terminated ones " +
        "included) is not registered again: the outcome is already_exists, with its id and 'version'. Its tax id is never taken. " +
        "The user approves every new third party on screen first.",
        AgentWritePermissions.ThirdPartyWrite, AgentSchema.Object(Definition(creating: true)),
        async (call, args, ct) =>
        {
            var request = Sent.Of(args, creating: true).On(new ThirdPartyRequest { Status = ThirdPartyStatus.Prospective });
            var changes = await RowsAsync(call, s, null, request, ct);

            // Idempotence: a name is one third party's in the whole organization, so a visible one with it is the one asked for
            // (a retry after a time-out lands here); a withheld one with it is refused without being named (T362).
            var taken = (await RegisterAsync(w)).FirstOrDefault(t => IsNamed(t, request.Name));
            if (taken is not null)
            {
                if (await call.Classification.IsExcludedAsync(AgentItemLinks.ForEntity(taken.EntityId), ct))
                    throw AgentWorkspaceWrites.RefusedByRule(NameTaken);
                var now = await AgentWorkspaceWrites.TryReadAsync<ThirdPartyDto>(async () => await w.ThirdParties.GetThirdPartyAsync(taken.Id));
                var existing = AgentEditPlan.NewItem(AgentItemKinds.ThirdParty, AgentRiskReviewTools.Label(taken.Name),
                    Array.Empty<AgentFieldChange>(), _ => throw new InvalidOperationException("Nothing to create."));
                existing.ReportResult(new AgentEditResult("already_exists", AgentItemKinds.ThirdParty, taken.Id,
                    now is null ? null : AgentVersions.ThirdParty(now), Array.Empty<string>()));
                return existing;
            }

            return AgentEditPlan.NewItem(AgentItemKinds.ThirdParty, AgentRiskReviewTools.Label(request.Name), changes, async cancellation =>
            {
                if (request.EntityId is { } entity)
                    await AgentEntityTools.FreshClassification(call)
                        .EnsureVisibleAsync(AgentItemLinks.ForEntity(entity), edit: true, cancellation);
                if ((await RegisterAsync(w)).Any(t => IsNamed(t, request.Name)))
                    throw new AgentToolException(AgentToolErrors.Stale,
                        "A third party with this name was registered after your change was prepared. Nothing was written; call " +
                        "again — if you can see it, it is reported as already_exists.");

                var created = await AgentWorkspaceWrites.SendAsync(() => w.ThirdParties.CreateAsync(request), RecordRefused, ListTool,
                    async () => (await RegisterAsync(w)).FirstOrDefault(t => IsNamed(t, request.Name)) is { } landed
                        ? await w.ThirdParties.GetThirdPartyAsync(landed.Id) : null);
                // Read back: a user of one entity has the third party filed under it, where the policy may withhold it (T362).
                return await AgentEditToolCatalog.CreatedAsync(call, created.Id,
                    async () => await w.ThirdParties.GetThirdPartyAsync(created.Id) ?? throw AgentToolErrors.NoAnswerError(),
                    t => AgentItemLinks.ForEntity(t.EntityId), t => Task.FromResult(AgentVersions.ThirdParty(t)), Array.Empty<string>(),
                    cancellation);
            }, CreateSideEffectsKey);
        }, createsItems: true);

    private static async Task<List<ThirdPartySummaryDto>> RegisterAsync(AgentWorkspaceServices w) =>
        await w.ThirdParties.GetThirdPartiesAsync(includeTerminated: true) ?? throw AgentToolErrors.NoAnswerError();

    /// <summary>The server's rule for one supplier (<c>ThirdPartiesService.RequireUniqueNameAsync</c>): the same name, case aside.</summary>
    private static bool IsNamed(ThirdPartySummaryDto party, string? name) =>
        string.Equals(party.Name?.Trim(), name, StringComparison.OrdinalIgnoreCase);

    // ---- update_third_party ------------------------------------------------------------------------------------------

    // GET and PUT /ThirdParties/{id} and, for a new name, GET /ThirdParties (RequireThirdPartyRead;
    // [PermissionAuthorize(third_party_manage)]).
    private static IAgentTool Update(AgentEditServices s, AgentWorkspaceServices w) => new AgentEditTool(UpdateToolName,
        "Change one third party's record, as the Third parties section does. Send only the fields to change: a field left out " +
        "stays as it is, and none is cleared. Status 'terminated' ends the relationship and keeps the record as evidence: what to " +
        "do with one that has assessments or bills of materials, which cannot be deleted. Moving it out of active or exiting, or " +
        "back from terminated, asks the user to tick that. Its links change with link_third_party and unlink_third_party; its " +
        "sub-processors, data locations, assessments and bills of materials change only in the section, and its tax id is never " +
        "taken nor returned. The user approves every change on screen.",
        AgentWritePermissions.ThirdPartyWrite,
        AgentSchema.Object(new[]
        {
            AgentSchema.Id("third_party_id", "The third party to change."), AgentWorkspaceWrites.Version("third party", ReadTool)
        }.Concat(Definition(creating: false)).ToArray()),
        async (call, args, ct) =>
        {
            var id = args.Id("third_party_id");
            var version = args.Version();
            var sent = Sent.Of(args, creating: false);
            if (sent == Sent.Nothing)
                throw new AgentToolException(AgentToolErrors.Invalid, "Send at least one field to change. Nothing was written.");

            var party = await PartyAsync(call.Classification, w, id, ct);
            if (AgentVersions.ThirdParty(party) != version) throw AgentEditArgs.Stale(ReadTool);

            var was = Track9ThirdPartyForms.BuildRequest(party);
            var becomes = sent.On(Track9ThirdPartyForms.BuildRequest(party));
            var changes = await RowsAsync(call, s, was, becomes, ct);
            if (!string.Equals(was.Name, becomes.Name, StringComparison.OrdinalIgnoreCase) &&
                (await RegisterAsync(w)).Any(t => t.Id != id && IsNamed(t, becomes.Name)))
                throw AgentWorkspaceWrites.RefusedByRule(NameTaken);

            var resumed = party.Status == ThirdPartyStatus.Terminated && becomes.Status != ThirdPartyStatus.Terminated;
            // The server erases the date a resumed relationship ended (ThirdPartiesService.Apply): the user sees it go.
            if (resumed && party.TerminatedAt is { } ended)
                changes.Add(new AgentFieldChange(TerminatedAtField, AgentWorkspaceWrites.Moment(ended), null));
            var fields = changes.Select(c => c.Field).ToList();

            var acknowledgements = new List<string>();
            if (Supplies(party.Status) && !Supplies(becomes.Status!.Value)) acknowledgements.Add(AckNoLongerSuppliesKey);
            if (resumed) acknowledgements.Add(AckResumedKey);

            var item = new AgentItemRef(AgentItemKinds.ThirdParty, id);
            AgentEditPlan? plan = null;
            plan = new AgentEditPlan(item, AgentRiskReviewTools.Label(party.Name), changes, "updated", async cancellation =>
            {
                var classification = AgentEntityTools.FreshClassification(call);
                var fresh = await PartyAsync(classification, w, id, cancellation);
                if (AgentVersions.ThirdParty(fresh) != version) throw AgentEditArgs.ChangedSincePrepared(ReadTool);
                if (becomes.EntityId is { } entity && entity != party.EntityId)
                    await classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(entity), edit: true, cancellation);

                // The route takes the whole record: what the agent left out is sent as it is now, not as it was before the dialog.
                var request = sent.On(Track9ThirdPartyForms.BuildRequest(fresh));
                var saved = await AgentWorkspaceWrites.SendAsync(() => w.ThirdParties.UpdateAsync(id, request), RecordRefused, ReadTool);
                var newVersion = AgentVersions.ThirdParty(saved);
                plan!.ReportResult(new AgentEditResult("updated", item.Kind, id, newVersion, fields), new[] { (item, (IReadOnlyList<string>)fields) },
                    item + " fields " + string.Join(",", fields));
                return newVersion;
            }, version)
            {
                SideEffectsKey = UpdateSideEffectsKey, AcknowledgementKeys = acknowledgements
            };
            return plan;
        }, alwaysConfirms: true);

    /// <summary>Whether it counts as a supplier now: in the concentration and the Risk Index (<c>ConcentrationSupplier.Supplies</c>).</summary>
    private static bool Supplies(ThirdPartyStatus status) => status is ThirdPartyStatus.Active or ThirdPartyStatus.Exiting;

    // ---- delete_third_party ------------------------------------------------------------------------------------------

    /// <summary>The ids of one kind a refusal names; the count is always whole.</summary>
    private const int MaxIdsNamed = 50;

    /// <summary>
    /// What hangs on a third party: what NetRisk refuses its deletion for (its links, assessments and bills of materials), and
    /// what goes with it (the sub-processors and data locations it declared).
    /// </summary>
    private sealed class Holdings(ThirdPartyDto party, IReadOnlyDictionary<int, int?> entityOf) : IEquatable<Holdings>
    {
        public IReadOnlyList<int> LinkedEntities { get; } = (party.Links ?? new()).Select(l => l.EntityId).Order().ToList();
        public IReadOnlyList<int> Assessments { get; } = (party.Assessments ?? new()).Select(a => a.Id).Order().ToList();
        public IReadOnlyList<int> Sboms { get; } = (party.Sboms ?? new()).Select(b => b.Id).Order().ToList();

        public IReadOnlyList<ThirdPartySubprocessorDto> Subprocessors { get; } =
            (party.Subprocessors ?? new()).OrderBy(p => p.Id).ToList();

        public IReadOnlyList<ThirdPartyDataLocationDto> DataLocations { get; } =
            (party.DataLocations ?? new()).OrderBy(l => l.Id).ToList();

        public int Count => LinkedEntities.Count + Assessments.Count + Sboms.Count + Subprocessors.Count + DataLocations.Count;

        public bool InUse => LinkedEntities.Count + Assessments.Count + Sboms.Count > 0;

        /// <summary>The entities linked, and each registered sub-processor by its entity; one the register does not list cannot be classified.</summary>
        public IEnumerable<AgentItemLinks> Links => LinkedEntities.Select(id => AgentItemLinks.ForEntity(id)).Concat(Subprocessors
            .Where(p => p.SubprocessorThirdPartyId is not null).Select(p =>
                entityOf.TryGetValue(p.SubprocessorThirdPartyId!.Value, out var entity)
                    ? AgentItemLinks.ForEntity(entity) : AgentItemLinks.Unclassifiable));

        public IEnumerable<AgentFieldChange> Rows() => new[]
            {
                AgentDeletionContract.Deleted(LinksField, LinkedEntities.Count),
                AgentDeletionContract.Deleted(AssessmentsField, Assessments.Count),
                AgentDeletionContract.Deleted(BillsOfMaterialsField, Sboms.Count),
                AgentDeletionContract.Deleted(SubprocessorsField, Subprocessors.Count),
                AgentDeletionContract.Deleted(DataLocationsField, DataLocations.Count)
            }
            .Concat(Subprocessors.Take(AgentResultLimits.MaxNestedItems).Select(p => AgentDeletionContract.Going(
                SubprocessorFieldPrefix + AgentWorkspaceWrites.Number(p.Id), Joined(p.Name, p.Service, p.Country))))
            .Concat(DataLocations.Take(AgentResultLimits.MaxNestedItems).Select(l => AgentDeletionContract.Going(
                DataLocationFieldPrefix + AgentWorkspaceWrites.Number(l.Id), Joined(l.Country, l.Region, AgentSchema.ChoiceName(l.Purpose)))));

        /// <summary>Every use by id, for the agent: what must be gone before NetRisk deletes the record.</summary>
        public string Uses() => string.Join("; ", new[]
        {
            Named("linked to entities", LinkedEntities), Named("assessments", Assessments), Named("bills of materials", Sboms)
        }.Where(use => use is not null));

        private static string? Named(string what, IReadOnlyList<int> ids) => ids.Count == 0 ? null
            : what + " " + string.Join(", ", ids.Take(MaxIdsNamed).Select(id => "#" + AgentWorkspaceWrites.Number(id))) +
              (ids.Count > MaxIdsNamed ? $" and {AgentWorkspaceWrites.Number(ids.Count - MaxIdsNamed)} more" : "");

        private static string Joined(params string?[] parts) => string.Join(", ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));

        private readonly string _shown = string.Join("|",
            (party.Links ?? new()).Select(l => "l" + l.EntityId).Order(StringComparer.Ordinal)
            .Concat((party.Assessments ?? new()).Select(a => "a" + a.Id).Order(StringComparer.Ordinal))
            .Concat((party.Sboms ?? new()).Select(b => "b" + b.Id).Order(StringComparer.Ordinal))
            .Concat((party.Subprocessors ?? new()).OrderBy(p => p.Id)
                .Select(p => $"p{p.Id}:{p.SubprocessorThirdPartyId}:{p.Name}:{p.Service}:{p.Country}"))
            .Concat((party.DataLocations ?? new()).OrderBy(l => l.Id).Select(l => $"d{l.Id}:{l.Country}:{l.Region}:{(int)l.Purpose}")));

        public bool Equals(Holdings? other) => other is not null && other._shown == _shown;
        public override bool Equals(object? obj) => Equals(obj as Holdings);
        public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(_shown);
    }

    // GET /ThirdParties/{id}, GET /ThirdParties to classify a registered sub-processor, and DELETE /ThirdParties/{id}
    // (RequireThirdPartyRead; [PermissionAuthorize(third_party_manage)]).
    private static IAgentTool Delete(AgentWorkspaceServices w) => AgentDeletionContract.Tool(
        new AgentDeletionKind<ThirdPartyDto, Holdings>
        {
            ToolName = DeleteToolName,
            Description =
                "Delete one third party that is not in use, as the Third parties section does: permanently, with the sub-processors " +
                "and data locations it declared. NetRisk deletes no third party that has links, assessments or bills of materials, so " +
                "one is refused with each of them listed by id, before the user is asked: remove its links with unlink_third_party; " +
                "for one with assessments or bills of materials, which no tool removes, end the relationship with " + UpdateToolName +
                " (status 'terminated'), which keeps the record as evidence. Takes the third party's 'version' and its " +
                "total_dependants (expected_dependant_count) from " + ReadTool + ". The user approves every deletion on screen, " +
                "every time.",
            Permission = AgentWritePermissions.ThirdPartyWrite,
            ItemKind = AgentItemKinds.ThirdParty, Noun = "third party", IdArgument = "third_party_id", ReadTool = ReadTool,
            ReadAsync = async (id, _) => await w.ThirdParties.GetThirdPartyAsync(id) ?? throw AgentToolErrors.NoAnswerError(),
            Links = t => AgentItemLinks.ForEntity(t.EntityId), Version = AgentVersions.ThirdParty,
            Label = t => AgentRiskReviewTools.Label(t.Name),
            ExpectedCountArgument = "expected_dependant_count", CountedNoun = "dependant", CountField = "total_dependants",
            ExpectedCountDescription = "Required: the third party's total_dependants from " + ReadTool + " — its links, assessments, " +
                                       "bills of materials, declared sub-processors and data locations.",
            ReadDependantsAsync = async (_, t, _) => new Holdings(t, await SubprocessorEntitiesAsync(w, t)),
            DependantLinks = h => h.Links,
            Count = h => h.Count,
            RefuseDependants = h => !h.InUse ? null : AgentWorkspaceWrites.RefusedByRule(
                "This third party is in use, and NetRisk deletes none that is: " + h.Uses() + ". Remove its links with " +
                UnlinkToolName + ", each approved by the user. No tool removes an assessment or a bill of materials: for one that has " +
                "them, end the relationship with " + UpdateToolName + " (status 'terminated'), which keeps the record as evidence. " +
                "The user was not asked."),
            ItemRows = t =>
            {
                var record = Track9ThirdPartyForms.BuildRequest(t);
                return OwnFields.Where(f => f.Field is not NameField)
                    .Select(f => AgentDeletionContract.Going(f.Field, f.Shown(record))).Where(row => row.Before is not null);
            },
            DependantRows = h => h.Rows(),
            PermanentAcknowledgementKey = AckDeletePermanentKey,
            DependantAcknowledgements = h => h.Count > 0 ? [AckDeleteDeclarationsKey] : [],
            SideEffectsKey = DeleteSideEffectsKey,
            DeleteAsync = (id, _) => AgentWorkspaceWrites.SendAsync(() => w.ThirdParties.DeleteAsync(id),
                "NetRisk refused to delete this third party: a record not listed here uses it. Another third party names it as its " +
                "sub-processor, a legal requirement as its counterparty, or an AI model as its vendor.", ReadTool)
        });

    /// <summary>The entity of each registered third party, read only when one is named as a sub-processor.</summary>
    private static async Task<IReadOnlyDictionary<int, int?>> SubprocessorEntitiesAsync(AgentWorkspaceServices w, ThirdPartyDto party) =>
        (party.Subprocessors ?? new()).All(p => p.SubprocessorThirdPartyId is null)
            ? new Dictionary<int, int?>()
            : (await RegisterAsync(w)).GroupBy(t => t.Id).ToDictionary(g => g.Key, g => g.First().EntityId);

    // ---- shared ------------------------------------------------------------------------------------------------------

    /// <summary>The third party, read now; refused when its entity is withheld (T362).</summary>
    private static async Task<ThirdPartyDto> PartyAsync(AgentClassificationScope classification, AgentWorkspaceServices w, int id,
        CancellationToken ct)
    {
        var party = await w.ThirdParties.GetThirdPartyAsync(id) ?? throw AgentToolErrors.NoAnswerError();
        await classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(party.EntityId), edit: true, ct);
        return party;
    }
}
