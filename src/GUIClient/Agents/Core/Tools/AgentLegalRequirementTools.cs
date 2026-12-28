using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using DAL.Enums;
using GUIClient.Agents.ReadTools;
using Model.DataCatalogue;

namespace GUIClient.Agents.EditTools;

/// <summary>
/// T653 (S80 D1, D2, D4): the Legal requirements section — the laws, regulations, contracts and internal norms the register
/// cites — under the permission its routes ask. A requirement belongs to no entity, so it is not classified (M101); the third
/// party a call names as its counterparty is. NetRisk deletes no requirement in use, so a deletion is refused before the user
/// is asked while a risk, a purpose or a retention rule cites it.
/// </summary>
public static class AgentLegalRequirementTools
{
    public const string CreateToolName = "create_legal_requirement";
    public const string UpdateToolName = "update_legal_requirement";
    public const string DeleteToolName = "delete_legal_requirement";
    private const string ReadTool = "list_legal_requirements";

    public const string CodeField = "code";
    public const string TitleField = "title";
    public const string KindField = "kind";
    public const string DescriptionField = "description";
    public const string ReferenceField = "reference";
    public const string ThirdPartyField = "third_party";

    /// <summary>The deletion's counts: what must be gone before the record.</summary>
    public const string RiskLinksField = "risks_citing_it";
    public const string PurposesField = "purposes_citing_it";
    public const string RetentionRulesField = "retention_rules_citing_it";

    private const string ThirdPartyArgument = "third_party_id";

    public static IReadOnlyList<string> Fields { get; } = new[]
    {
        CodeField, TitleField, KindField, DescriptionField, ReferenceField, ThirdPartyField, RiskLinksField, PurposesField,
        RetentionRulesField
    };

    /// <summary>Dialog lines and boxes (three <c>Localization*.resx</c>).</summary>
    public const string CreateSideEffectsKey = "AgentCreateLegalRequirementSideEffectsMSG";
    public const string UpdateSideEffectsKey = "AgentUpdateLegalRequirementSideEffectsMSG";
    public const string DeleteSideEffectsKey = "AgentDeleteLegalRequirementSideEffectsMSG";
    public const string AckCitedKey = "AgentAckLegalRequirementCitedMSG";
    public const string AckDeletePermanentKey = "AgentAckDeleteLegalRequirementPermanentMSG";

    public static IReadOnlyList<string> DialogKeys { get; } = new[]
    {
        CreateSideEffectsKey, UpdateSideEffectsKey, DeleteSideEffectsKey, AckCitedKey, AckDeletePermanentKey
    };

    public static IEnumerable<IAgentTool> Edits(AgentEditServices s)
    {
        if (s.Workspace is not { } w) yield break;
        yield return Create(w);
        yield return Update(w);
        yield return Delete(w);
    }

    // ---- the requirement's arguments -----------------------------------------------------------------------------------

    private static (string, JsonObject, bool)[] Definition(bool creating) => new[]
    {
        AgentWorkspaceWrites.Text(CodeField, DataCatalogueLimits.MaxRequirementCodeLength,
            "The code it is cited by, one line; no other requirement may have it.", creating),
        AgentWorkspaceWrites.Text(TitleField, DataCatalogueLimits.MaxRequirementTitleLength, "Its title, one line.", creating),
        AgentSchema.Choice<LegalRequirementKind>(KindField, "What it is.") with { Item3 = creating },
        AgentWorkspaceWrites.Text(DescriptionField, DataCatalogueLimits.MaxRequirementDescriptionLength, "What it requires."),
        AgentWorkspaceWrites.Text(ReferenceField, DataCatalogueLimits.MaxRequirementReferenceLength,
            "Where it is written: an article, a clause or a document, one line."),
        AgentSchema.OptionalId(ThirdPartyArgument, "The counterparty of a contract, from list_third_parties; only for kind contract.")
    };

    /// <summary>The fields an agent sent, screened by the server's own rules (<c>DataCatalogueService.Validate</c>); null for one left out.</summary>
    private sealed record Sent
    {
        public static readonly Sent Nothing = new();

        public string? Code { get; private init; }
        public string? Title { get; private init; }
        public LegalRequirementKind? Kind { get; private init; }
        public string? Description { get; private init; }
        public string? Reference { get; private init; }
        public int? ThirdPartyId { get; private init; }

        public static Sent Of(AgentEditArgs a, bool creating) => new()
        {
            Code = OneLine(a, CodeField, DataCatalogueLimits.MaxRequirementCodeLength, creating),
            Title = OneLine(a, TitleField, DataCatalogueLimits.MaxRequirementTitleLength, creating),
            Kind = a.OptionalChoice<LegalRequirementKind>(KindField) ?? (creating ? throw AgentWorkspaceWrites.Required(KindField) : null),
            Description = a.Text(DescriptionField, DataCatalogueLimits.MaxRequirementDescriptionLength),
            Reference = OneLine(a, ReferenceField, DataCatalogueLimits.MaxRequirementReferenceLength),
            ThirdPartyId = a.OptionalId(ThirdPartyArgument)
        };

        /// <summary>
        /// Puts what was sent on <paramref name="request"/>; the route replaces the whole requirement, so everything else goes
        /// back as <paramref name="request"/> was read. Only a contract has a counterparty, and no tool clears one.
        /// </summary>
        public LegalRequirementRequest On(LegalRequirementRequest request)
        {
            request.Code = Code ?? request.Code;
            request.Title = Title ?? request.Title;
            request.Kind = Kind ?? request.Kind;
            request.Description = Description ?? request.Description;
            request.Reference = Reference ?? request.Reference;
            request.ThirdPartyId = ThirdPartyId ?? request.ThirdPartyId;
            if (request.ThirdPartyId is not null && request.Kind != LegalRequirementKind.Contract)
                throw ThirdPartyId is not null
                    ? AgentRiskReviewTools.Invalid(ThirdPartyArgument, "is only for kind contract: nothing else has a counterparty")
                    : AgentRiskReviewTools.Invalid(KindField,
                        "must stay contract while the requirement names a third party, which no tool takes away");
            return request;
        }

        private static string? OneLine(AgentEditArgs a, string name, int max, bool required = false)
        {
            var text = a.Text(name, max, required);
            return text is not null && text.IndexOfAny(['\n', '\r']) >= 0
                ? throw AgentRiskReviewTools.Invalid(name, "must be one line")
                : text;
        }
    }

    private static LegalRequirementRequest RequestOf(LegalRequirementDto r) => new()
    {
        Code = r.Code, Title = r.Title, Kind = r.Kind, Description = r.Description, Reference = r.Reference, ThirdPartyId = r.ThirdPartyId
    };

    // ---- how the requirement reads in the dialog -----------------------------------------------------------------------

    /// <summary>The requirement's own fields, in the order the dialog lists them; the counterparty is named apart.</summary>
    private static readonly (string Field, Func<LegalRequirementRequest, string?> Shown)[] OwnFields =
    {
        (CodeField, r => r.Code), (TitleField, r => r.Title), (KindField, r => r.Kind is { } kind ? AgentSchema.ChoiceName(kind) : null),
        (DescriptionField, r => r.Description), (ReferenceField, r => r.Reference)
    };

    /// <summary>The requirement's rows: every field it has when <paramref name="before"/> is null, else only what changes.</summary>
    /// <param name="counterparty">How the dialog names a counterparty the call sets (<see cref="CounterpartyAsync"/>); null for none.</param>
    private static List<AgentFieldChange> Rows(LegalRequirementDto? before, LegalRequirementRequest after, string? counterparty)
    {
        var was = before is null ? null : RequestOf(before);
        var rows = new List<AgentFieldChange>();
        foreach (var (field, shown) in OwnFields)
        {
            var old = was is null ? null : shown(was);
            if (shown(after) is { } becomes && !string.Equals(old, becomes, StringComparison.Ordinal))
                rows.Add(new AgentFieldChange(field, old, becomes));
        }
        if (counterparty is not null)
            rows.Add(new AgentFieldChange(ThirdPartyField, CounterpartyOf(before), counterparty));
        return rows;
    }

    private static string? CounterpartyOf(LegalRequirementDto? requirement) => requirement is null
        ? null
        : AgentRiskReviewTools.Named(requirement.ThirdPartyId, AgentWriteDisplay.Line(requirement.ThirdPartyName));

    /// <summary>
    /// The third party a call names as the counterparty, read now as the dialog names it; one of a withheld entity is refused
    /// (T362), and so is one this user may not read: <c>data_catalogue_manage</c> alone does not open that register.
    /// </summary>
    private static async Task<string?> CounterpartyAsync(AgentClassificationScope classification, AgentWorkspaceServices w,
        LegalRequirementRequest request, int? before, CancellationToken ct)
    {
        if (request.ThirdPartyId is not { } id || id == before) return null;
        var party = await w.ThirdParties.GetThirdPartyAsync(id) ?? throw AgentToolErrors.NoAnswerError();
        await classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(party.EntityId), edit: true, ct);
        return AgentRiskReviewTools.Named(id, AgentWriteDisplay.Line(party.Name));
    }

    // ---- create_legal_requirement --------------------------------------------------------------------------------------

    private const string CodeTaken = "Another legal requirement already has this code.";

    // GET and POST /DataCatalogue/Requirements (RequireDataCatalogueRead; [PermissionAuthorize(data_catalogue_manage)]) and, for a
    // counterparty, GET /ThirdParties/{id} (RequireThirdPartyRead, which data_catalogue_manage alone does not grant).
    private static IAgentTool Create(AgentWorkspaceServices w) => new AgentEditTool(CreateToolName,
        "Register one legal requirement — a law, a regulation, a contract or an internal norm — as the Legal requirements section " +
        "does. It starts cited by nothing: a data record cites it with " + AgentDataCatalogueTools.SaveToolName + ", a risk in " +
        "the section. A code already in the register (case aside) is not registered again: the outcome is already_exists, with " +
        "its id and 'version'. The user approves every new requirement on screen first.",
        AgentWritePermissions.DataCatalogueWrite, AgentSchema.Object(Definition(creating: true)),
        async (call, args, ct) =>
        {
            var request = Sent.Of(args, creating: true).On(new LegalRequirementRequest());
            var counterparty = await CounterpartyAsync(call.Classification, w, request, null, ct);

            // Idempotence: a code is one requirement's in the whole register (a retry after a time-out lands here).
            if ((await RegisterAsync(w)).FirstOrDefault(r => IsCoded(r, request.Code)) is { } taken)
            {
                var existing = AgentEditPlan.NewItem(AgentItemKinds.LegalRequirement, AgentRiskReviewTools.Label(taken.Code),
                    Array.Empty<AgentFieldChange>(), _ => throw new InvalidOperationException("Nothing to create."));
                existing.ReportResult(new AgentEditResult("already_exists", AgentItemKinds.LegalRequirement, taken.Id,
                    AgentVersions.LegalRequirement(taken), Array.Empty<string>()));
                return existing;
            }

            return AgentEditPlan.NewItem(AgentItemKinds.LegalRequirement, AgentRiskReviewTools.Label(request.Code),
                Rows(null, request, counterparty), async cancellation =>
                {
                    if (await CounterpartyAsync(AgentEntityTools.FreshClassification(call), w, request, null, cancellation) != counterparty)
                        throw AgentEditArgs.ChangedSincePrepared("get_third_party");
                    if ((await RegisterAsync(w)).Any(r => IsCoded(r, request.Code)))
                        throw new AgentToolException(AgentToolErrors.Stale,
                            "A legal requirement with this code was registered after your change was prepared. Nothing was written; " +
                            "call again — it is reported as already_exists.");

                    var created = await AgentWorkspaceWrites.SendAsync(() => w.DataCatalogue.CreateRequirementAsync(request), CodeTaken, ReadTool,
                        async () => (await RegisterAsync(w)).FirstOrDefault(r => IsCoded(r, request.Code)));
                    return await AgentEditToolCatalog.CreatedAsync(call, created.Id, () => RequirementAsync(w, created.Id),
                        _ => AgentItemLinks.Nothing, r => Task.FromResult(AgentVersions.LegalRequirement(r)), Array.Empty<string>(),
                        cancellation);
                }, CreateSideEffectsKey);
        }, createsItems: true);

    // ---- update_legal_requirement --------------------------------------------------------------------------------------

    /// <summary>Its counterparty is not sent to this user, so saving the whole requirement would erase it unseen.</summary>
    private static AgentToolException? RefuseHidden(LegalRequirementDto requirement) => !requirement.ThirdPartyHidden ? null
        : AgentWorkspaceWrites.RefusedByRule("This requirement names a third party this user may not see, so its record stays with " +
                                             "whoever may see it.");

    // GET /DataCatalogue/Requirements and PUT /DataCatalogue/Requirements/{id} (RequireDataCatalogueRead;
    // [PermissionAuthorize(data_catalogue_manage)]) and, for a new counterparty, GET /ThirdParties/{id} (RequireThirdPartyRead).
    private static IAgentTool Update(AgentWorkspaceServices w) => new AgentEditTool(UpdateToolName,
        "Change one legal requirement, as the Legal requirements section does. Send only the fields to change: a field left out " +
        "stays as it is, and none is cleared, so a contract that names a third party stays one. What cites the requirement keeps " +
        "citing it: when something does, the user must tick that the change applies there too. The user approves every change on screen.",
        AgentWritePermissions.DataCatalogueWrite,
        AgentSchema.Object(new[]
        {
            AgentSchema.Id("requirement_id", "The legal requirement to change."), AgentWorkspaceWrites.Version("requirement", ReadTool)
        }.Concat(Definition(creating: false)).ToArray()),
        async (call, args, ct) =>
        {
            var id = args.Id("requirement_id");
            var version = args.Version();
            var sent = Sent.Of(args, creating: false);
            if (sent == Sent.Nothing)
                throw new AgentToolException(AgentToolErrors.Invalid, "Send at least one field to change. Nothing was written.");

            var register = await RegisterAsync(w);
            var requirement = register.FirstOrDefault(r => r.Id == id) ?? throw AgentToolErrors.NotFoundError("legal requirement");
            if (AgentVersions.LegalRequirement(requirement) != version) throw AgentEditArgs.Stale(ReadTool);
            if (RefuseHidden(requirement) is { } hidden) throw hidden;

            var becomes = sent.On(RequestOf(requirement));
            var counterparty = await CounterpartyAsync(call.Classification, w, becomes, requirement.ThirdPartyId, ct);
            var changes = Rows(requirement, becomes, counterparty);
            if (register.Any(r => r.Id != id && IsCoded(r, becomes.Code))) throw AgentWorkspaceWrites.RefusedByRule(CodeTaken);

            var item = new AgentItemRef(AgentItemKinds.LegalRequirement, id);
            var fields = changes.Select(c => c.Field).ToList();
            var cited = Citations.Of(requirement).Total > 0;
            AgentEditPlan? plan = null;
            plan = new AgentEditPlan(item, AgentRiskReviewTools.Label(requirement.Code), changes, "updated", async cancellation =>
            {
                var fresh = await RequirementAsync(w, id);
                // The version does not cover what cites it: one cited only since the dialog opened asked the user no box.
                if (AgentVersions.LegalRequirement(fresh) != version || RefuseHidden(fresh) is not null ||
                    !cited && Citations.Of(fresh).Total > 0)
                    throw AgentEditArgs.ChangedSincePrepared(ReadTool);
                var request = sent.On(RequestOf(fresh));
                if (await CounterpartyAsync(AgentEntityTools.FreshClassification(call), w, request, fresh.ThirdPartyId, cancellation) != counterparty)
                    throw AgentEditArgs.ChangedSincePrepared("get_third_party");

                var saved = await AgentWorkspaceWrites.SendAsync(() => w.DataCatalogue.UpdateRequirementAsync(id, request), CodeTaken, ReadTool);
                var newVersion = AgentVersions.LegalRequirement(saved);
                plan!.ReportResult(new AgentEditResult("updated", item.Kind, id, newVersion, fields), new[] { (item, (IReadOnlyList<string>)fields) },
                    item + " fields " + string.Join(",", fields));
                return newVersion;
            }, version)
            {
                SideEffectsKey = UpdateSideEffectsKey, AcknowledgementKeys = cited ? new[] { AckCitedKey } : Array.Empty<string>()
            };
            return plan;
        }, alwaysConfirms: true);

    // ---- delete_legal_requirement --------------------------------------------------------------------------------------

    /// <summary>What cites a requirement, by count: no route lists which (the risks only as far as this user sees them).</summary>
    private sealed record Citations(int Risks, int Purposes, int RetentionRules)
    {
        public static Citations Of(LegalRequirementDto r) => new(r.RiskLinkCount, r.PurposeCount, r.RetentionCount);

        public int Total => Risks + Purposes + RetentionRules;

        public string InWords() => $"{AgentWorkspaceWrites.Number(Risks)} risk(s), {AgentWorkspaceWrites.Number(Purposes)} purpose(s) and " +
                                   $"{AgentWorkspaceWrites.Number(RetentionRules)} retention rule(s) of data records";
    }

    // GET /DataCatalogue/Requirements and DELETE /DataCatalogue/Requirements/{id} (RequireDataCatalogueRead;
    // [PermissionAuthorize(data_catalogue_manage)]).
    private static IAgentTool Delete(AgentWorkspaceServices w) => AgentDeletionContract.Tool(
        new AgentDeletionKind<LegalRequirementDto, Citations>
        {
            ToolName = DeleteToolName,
            Description =
                "Delete one legal requirement that nothing cites, as the Legal requirements section does: permanently. NetRisk deletes " +
                "none a risk, a purpose or a retention rule cites, so one in use is refused with how many of each cite it, before the " +
                "user is asked: make the data records cite another with " + AgentDataCatalogueTools.SaveToolName + "; a risk's " +
                "citation is removed in the section. Takes the requirement's 'version' and its total_dependants " +
                "(expected_dependant_count) from " + ReadTool + ". The user approves every deletion on screen, every time.",
            Permission = AgentWritePermissions.DataCatalogueWrite,
            ItemKind = AgentItemKinds.LegalRequirement, Noun = "legal requirement", IdArgument = "requirement_id", ReadTool = ReadTool,
            ReadAsync = (id, _) => RequirementAsync(w, id),
            Links = _ => AgentItemLinks.Nothing, // it belongs to no entity (M101)
            Version = AgentVersions.LegalRequirement,
            Label = r => AgentRiskReviewTools.Label(r.Code),
            RefuseItem = RefuseHidden,
            ExpectedCountArgument = "expected_dependant_count", CountedNoun = "dependant", CountField = "total_dependants",
            ExpectedCountDescription = "Required: the requirement's total_dependants from " + ReadTool +
                                       " — the risks, purposes and retention rules citing it.",
            ReadDependantsAsync = (_, r, _) => Task.FromResult(Citations.Of(r)),
            Count = c => c.Total,
            RefuseDependants = c => c.Total == 0 ? null : AgentWorkspaceWrites.RefusedByRule(
                "This legal requirement is in use, and NetRisk deletes none that is: " + c.InWords() + " cite it. The user was not asked."),
            ItemRows = r => OwnFields.Where(f => f.Field is not CodeField)
                .Select(f => AgentDeletionContract.Going(f.Field, f.Shown(RequestOf(r))))
                .Append(AgentDeletionContract.Going(ThirdPartyField, CounterpartyOf(r))).Where(row => row.Before is not null),
            DependantRows = c =>
            [
                AgentDeletionContract.Deleted(RiskLinksField, c.Risks), AgentDeletionContract.Deleted(PurposesField, c.Purposes),
                AgentDeletionContract.Deleted(RetentionRulesField, c.RetentionRules)
            ],
            PermanentAcknowledgementKey = AckDeletePermanentKey,
            SideEffectsKey = DeleteSideEffectsKey,
            // The server counts every citation, one by a risk this user may not see included.
            DeleteAsync = (id, _) => AgentWorkspaceWrites.SendAsync(() => w.DataCatalogue.DeleteRequirementAsync(id),
                "NetRisk refused to delete this legal requirement: something not counted here cites it, such as a risk you may not see.",
                ReadTool)
        });

    // ---- shared ------------------------------------------------------------------------------------------------------

    private static async Task<List<LegalRequirementDto>> RegisterAsync(AgentWorkspaceServices w) =>
        await w.DataCatalogue.GetRequirementsAsync() ?? throw AgentToolErrors.NoAnswerError();

    /// <summary>One requirement, from the register: no route reads one alone.</summary>
    private static async Task<LegalRequirementDto> RequirementAsync(AgentWorkspaceServices w, int id) =>
        (await RegisterAsync(w)).FirstOrDefault(r => r.Id == id) ?? throw AgentToolErrors.NotFoundError("legal requirement");

    /// <summary>The server's rule for one code (<c>DataCatalogueService.RequireUniqueCodeAsync</c>): the same, case aside.</summary>
    private static bool IsCoded(LegalRequirementDto requirement, string? code) =>
        string.Equals(requirement.Code?.Trim(), code, StringComparison.OrdinalIgnoreCase);
}
