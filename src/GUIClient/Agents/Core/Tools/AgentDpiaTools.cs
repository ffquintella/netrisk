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
/// T654 (S80 D1, D4, D5, D8): the Data protection impact assessments section's drafts, under the permission its routes ask. An
/// agent drafts a report, says what it covers and retires it — NetRisk deletes none, so retiring is the deletion. Approving one
/// is a sign-off: no tool calls <c>ApproveDpiaAsync</c>, takes a status, or changes a report once it is approved. A report
/// belongs to no entity, so it is not classified (M101); each record or process it covers is.
/// </summary>
public static partial class AgentDpiaTools
{
    public const string CreateToolName = "create_dpia";
    public const string UpdateToolName = "update_dpia";
    public const string RetireToolName = "retire_dpia";
    private const string ReadTool = "get_dpia";
    private const string ListTool = "list_dpias";

    public const string TitleField = "title";
    public const string SummaryField = "summary";
    public const string DocumentReferenceField = "document_reference";
    public const string ResidualRiskField = "residual_risk";
    public const string PerformedAtField = "performed_at";
    public const string NextReviewDueField = "next_review_due_at";

    /// <summary>The retirement's rows: where the report stands, and what it stops covering.</summary>
    public const string StatusField = "status";
    public const string DataRecordsField = "data_records_covered";
    public const string ProcessesField = "processes_covered";

    public static IReadOnlyList<string> Fields { get; } = new[]
    {
        TitleField, SummaryField, DocumentReferenceField, ResidualRiskField, PerformedAtField, NextReviewDueField, StatusField,
        DataRecordsField, ProcessesField, LinkKindField, AgentDeletionContract.ReasonArgument
    };

    public static IReadOnlyList<string> FieldPrefixes { get; } = new[] { LinkedFieldPrefix, UnlinkedFieldPrefix, CoveredFieldPrefix };

    /// <summary>Dialog lines and boxes (three <c>Localization*.resx</c>).</summary>
    public const string CreateSideEffectsKey = "AgentCreateDpiaSideEffectsMSG";
    public const string UpdateSideEffectsKey = "AgentUpdateDpiaSideEffectsMSG";
    public const string LinkSideEffectsKey = "AgentLinkDpiaSideEffectsMSG";
    public const string UnlinkSideEffectsKey = "AgentUnlinkDpiaSideEffectsMSG";
    public const string RetireSideEffectsKey = "AgentRetireDpiaSideEffectsMSG";
    public const string AckUnlinkKey = "AgentAckUnlinkDpiaMSG";
    public const string AckRetirePermanentKey = "AgentAckRetireDpiaPermanentMSG";
    public const string AckRetireApprovedKey = "AgentAckRetireDpiaApprovedMSG";
    public const string AckRetireCoverageKey = "AgentAckRetireDpiaCoverageMSG";

    public static IReadOnlyList<string> DialogKeys { get; } = new[]
    {
        CreateSideEffectsKey, UpdateSideEffectsKey, LinkSideEffectsKey, UnlinkSideEffectsKey, RetireSideEffectsKey, AckUnlinkKey,
        AckRetirePermanentKey, AckRetireApprovedKey, AckRetireCoverageKey
    };

    public static IEnumerable<IAgentTool> Edits(AgentEditServices s)
    {
        if (s.Workspace is not { } w) yield break;
        yield return Create(w);
        yield return Update(w);
        yield return Link(s, w);
        yield return Unlink(w);
        yield return Retire(w);
    }

    // ---- the draft's arguments ----------------------------------------------------------------------------------------

    private static readonly DateOnly EarliestDate = new(1970, 1, 1);
    private static readonly DateOnly LatestDate = new(2100, 12, 31);

    private static (string, JsonObject, bool)[] Definition(bool creating) => new[]
    {
        AgentWorkspaceWrites.Text(TitleField, DataCatalogueLimits.MaxDpiaTitleLength, "The report's title, one line.", creating),
        AgentWorkspaceWrites.Text(SummaryField, DataCatalogueLimits.MaxDpiaSummaryLength,
            "What the report found, in at most " + AgentWorkspaceWrites.Number(AgentEditLimits.MaxLines) + " lines."),
        AgentWorkspaceWrites.Text(DocumentReferenceField, DataCatalogueLimits.MaxDpiaDocumentReferenceLength,
            "Where the document is kept, one line."),
        AgentSchema.Choice<DpiaResidualRisk>(ResidualRiskField, "The risk that remains, as the report concluded."),
        AgentSchema.Date(PerformedAtField, "When the assessment was performed, never in the future"),
        AgentSchema.Date(NextReviewDueField, "When it is to be reviewed next, after it was performed")
    };

    /// <summary>The fields an agent sent, screened by the server's own rules (<c>DataCatalogueService.Validate</c>); null for one left out.</summary>
    private sealed record Sent
    {
        public static readonly Sent Nothing = new();

        public string? Title { get; private init; }
        public string? Summary { get; private init; }
        public string? DocumentReference { get; private init; }
        public DpiaResidualRisk? ResidualRisk { get; private init; }
        public DateTime? PerformedAt { get; private init; }
        public DateTime? NextReviewDueAt { get; private init; }

        public static Sent Of(AgentEditArgs a, bool creating) => new()
        {
            Title = OneLine(a, TitleField, DataCatalogueLimits.MaxDpiaTitleLength, creating),
            Summary = a.Text(SummaryField, DataCatalogueLimits.MaxDpiaSummaryLength),
            DocumentReference = OneLine(a, DocumentReferenceField, DataCatalogueLimits.MaxDpiaDocumentReferenceLength),
            ResidualRisk = a.OptionalChoice<DpiaResidualRisk>(ResidualRiskField),
            PerformedAt = Day(a, PerformedAtField, DateOnly.FromDateTime(DateTime.UtcNow)),
            NextReviewDueAt = Day(a, NextReviewDueField, LatestDate)
        };

        /// <summary>Puts what was sent on <paramref name="request"/>; the route replaces the whole draft, so the rest goes back as read.</summary>
        public DpiaRequest On(DpiaRequest request)
        {
            request.Title = Title ?? request.Title;
            request.Summary = Summary ?? request.Summary;
            request.DocumentReference = DocumentReference ?? request.DocumentReference;
            request.ResidualRisk = ResidualRisk ?? request.ResidualRisk;
            request.PerformedAt = PerformedAt ?? request.PerformedAt;
            request.NextReviewDueAt = NextReviewDueAt ?? request.NextReviewDueAt;
            if (request.PerformedAt is { } performed && request.NextReviewDueAt is { } review && review <= performed)
                throw AgentRiskReviewTools.Invalid(NextReviewDueField, "must be after the report was performed");
            return request;
        }

        private static string? OneLine(AgentEditArgs a, string name, int max, bool required = false)
        {
            var text = a.Text(name, max, required);
            return text is not null && text.IndexOfAny(['\n', '\r']) >= 0
                ? throw AgentRiskReviewTools.Invalid(name, "must be one line")
                : text;
        }

        private static DateTime? Day(AgentEditArgs a, string name, DateOnly max) =>
            a.OptionalDate(name, EarliestDate, max) is { } day ? day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc) : null;
    }

    private static DpiaRequest RequestOf(DpiaDto d) => new()
    {
        Title = d.Title, Summary = d.Summary, DocumentReference = d.DocumentReference, ResidualRisk = d.ResidualRisk,
        PerformedAt = d.PerformedAt, NextReviewDueAt = d.NextReviewDueAt
    };

    /// <summary>The report's own fields, in the order the dialog lists them.</summary>
    private static readonly (string Field, Func<DpiaRequest, string?> Shown)[] OwnFields =
    {
        (TitleField, r => r.Title), (SummaryField, r => r.Summary), (DocumentReferenceField, r => r.DocumentReference),
        (ResidualRiskField, r => r.ResidualRisk is { } risk ? AgentSchema.ChoiceName(risk) : null),
        (PerformedAtField, r => Moment(r.PerformedAt)), (NextReviewDueField, r => Moment(r.NextReviewDueAt))
    };

    private static string? Moment(DateTime? value) => value is { } v ? AgentWorkspaceWrites.Moment(v) : null;

    /// <summary>The report's rows: every field it has when <paramref name="before"/> is null, else only what changes.</summary>
    private static List<AgentFieldChange> Rows(DpiaRequest? before, DpiaRequest after)
    {
        var rows = new List<AgentFieldChange>();
        foreach (var (field, shown) in OwnFields)
        {
            var was = before is null ? null : shown(before);
            if (shown(after) is { } becomes && !string.Equals(was, becomes, StringComparison.Ordinal))
                rows.Add(new AgentFieldChange(field, was, becomes));
        }
        return rows;
    }

    // ---- create_dpia -------------------------------------------------------------------------------------------------

    private const string ApprovalNote =
        " Approving a report is the user's own sign-off, made in the Data protection impact assessments section: no tool approves " +
        "one.";

    // GET and POST /DataCatalogue/Dpias and GET /DataCatalogue/Dpias/{id} (RequireDataCatalogueRead;
    // [PermissionAuthorize(data_catalogue_manage)]).
    private static IAgentTool Create(AgentWorkspaceServices w) => new AgentEditTool(CreateToolName,
        "Draft one impact report (DPIA), as the Data protection impact assessments section does. It starts as a draft that covers " +
        "nothing: link the data records and business processes it covers with " + LinkToolName + ", each link approved on its own. " +
        "A draft with the same title (case aside) is not made again: the outcome is already_exists, with its id and 'version'; an " +
        "approved or retired report with that title does not count, since a new draft is how one is reviewed." + ApprovalNote +
        " The user approves every new draft on screen first.",
        AgentWritePermissions.DataCatalogueWrite, AgentSchema.Object(Definition(creating: true)),
        async (call, args, ct) =>
        {
            var request = Sent.Of(args, creating: true).On(new DpiaRequest());

            // Idempotence: NetRisk lets two reports share a title, so a retry after a time-out would draft a second one.
            if (await DraftTitledAsync(w, request.Title) is { } taken)
            {
                var now = await AgentWorkspaceWrites.TryReadAsync<DpiaDto>(async () => await w.DataCatalogue.GetDpiaAsync(taken.Id));
                var existing = AgentEditPlan.NewItem(AgentItemKinds.Dpia, AgentRiskReviewTools.Label(taken.Title),
                    Array.Empty<AgentFieldChange>(), _ => throw new InvalidOperationException("Nothing to create."));
                existing.ReportResult(new AgentEditResult("already_exists", AgentItemKinds.Dpia, taken.Id,
                    now is null ? null : AgentVersions.Dpia(now), Array.Empty<string>()));
                return existing;
            }

            return AgentEditPlan.NewItem(AgentItemKinds.Dpia, AgentRiskReviewTools.Label(request.Title), Rows(null, request), async cancellation =>
            {
                if (await DraftTitledAsync(w, request.Title) is not null)
                    throw new AgentToolException(AgentToolErrors.Stale,
                        "A draft with this title was made after your change was prepared. Nothing was written; call again — it is " +
                        "reported as already_exists.");

                var created = await AgentWorkspaceWrites.SendAsync(() => w.DataCatalogue.CreateDpiaAsync(request),
                    "NetRisk refused this impact report.", ListTool,
                    async () => await DraftTitledAsync(w, request.Title) is { } landed ? await w.DataCatalogue.GetDpiaAsync(landed.Id) : null);
                return await AgentEditToolCatalog.CreatedAsync(call, created.Id, () => ReportAsync(w, created.Id), _ => AgentItemLinks.Nothing,
                    d => Task.FromResult(AgentVersions.Dpia(d)), Array.Empty<string>(), cancellation);
            }, CreateSideEffectsKey);
        }, createsItems: true);

    private static async Task<DpiaSummaryDto?> DraftTitledAsync(AgentWorkspaceServices w, string? title) =>
        (await w.DataCatalogue.GetDpiasAsync(DpiaStatus.Draft) ?? throw AgentToolErrors.NoAnswerError()).FirstOrDefault(d =>
            d.Status == DpiaStatus.Draft && string.Equals(d.Title?.Trim(), title, StringComparison.OrdinalIgnoreCase));

    // ---- update_dpia -------------------------------------------------------------------------------------------------

    /// <summary>What the server refuses a change for (<c>DataCatalogueService.RequireDraft</c>), told before the user is asked.</summary>
    private static void EnsureDraft(DpiaDto report)
    {
        if (report.Status == DpiaStatus.Retired)
            throw AgentWorkspaceWrites.RefusedByRule("This impact report is retired: it is kept as evidence and takes no change.");
        if (report.Status != DpiaStatus.Draft)
            throw AgentWorkspaceWrites.RefusedByRule("This impact report is approved, so it is frozen: a review is a new draft (" +
                CreateToolName + "), which the user approves, and the retirement of this one (" + RetireToolName + ").");
    }

    private const string DraftRefused = "NetRisk refused this change: the impact report is no draft any more.";

    // GET and PUT /DataCatalogue/Dpias/{id} (RequireDataCatalogueRead; [PermissionAuthorize(data_catalogue_manage)]).
    private static IAgentTool Update(AgentWorkspaceServices w) => new AgentEditTool(UpdateToolName,
        "Change one impact report (DPIA) that is still a draft, as the Data protection impact assessments section does. Send only " +
        "the fields to change: a field left out stays as it is, and none is cleared. An approved report is frozen and a retired one is evidence, so both " +
        "are refused. What it covers changes with " + LinkToolName + " and " + UnlinkToolName + "." + ApprovalNote +
        " The user approves every change on screen.",
        AgentWritePermissions.DataCatalogueWrite,
        AgentSchema.Object(new[]
        {
            AgentSchema.Id("dpia_id", "The impact report to change."), AgentWorkspaceWrites.Version("impact report", ReadTool)
        }.Concat(Definition(creating: false)).ToArray()),
        async (_, args, _) =>
        {
            var id = args.Id("dpia_id");
            var version = args.Version();
            var sent = Sent.Of(args, creating: false);
            if (sent == Sent.Nothing)
                throw new AgentToolException(AgentToolErrors.Invalid, "Send at least one field to change. Nothing was written.");

            var report = await ReportAsync(w, id);
            if (AgentVersions.Dpia(report) != version) throw AgentEditArgs.Stale(ReadTool);
            EnsureDraft(report);
            var changes = Rows(RequestOf(report), sent.On(RequestOf(report)));
            var fields = changes.Select(c => c.Field).ToList();

            var item = new AgentItemRef(AgentItemKinds.Dpia, id);
            AgentEditPlan? plan = null;
            plan = new AgentEditPlan(item, AgentRiskReviewTools.Label(report.Title), changes, "updated", async _ =>
            {
                var fresh = await ReportAsync(w, id);
                if (AgentVersions.Dpia(fresh) != version) throw AgentEditArgs.ChangedSincePrepared(ReadTool); // its status included

                var request = sent.On(RequestOf(fresh));
                var saved = await AgentWorkspaceWrites.SendAsync(() => w.DataCatalogue.UpdateDpiaAsync(id, request), DraftRefused, ReadTool);
                var newVersion = AgentVersions.Dpia(saved);
                plan!.ReportResult(new AgentEditResult("updated", item.Kind, id, newVersion, fields), new[] { (item, (IReadOnlyList<string>)fields) },
                    item + " fields " + string.Join(",", fields));
                return newVersion;
            }, version) { SideEffectsKey = UpdateSideEffectsKey };
            return plan;
        }, alwaysConfirms: true);

    // ---- retire_dpia -------------------------------------------------------------------------------------------------

    /// <summary>What a report covers, by name for the dialog, and whether it was approved: what stops counting when it is retired.</summary>
    private sealed class Coverage(DpiaDto report) : IEquatable<Coverage>
    {
        private readonly string _shown = string.Join("|", (report.Links ?? new()).OrderBy(l => l.EntityId)
            .Select(l => $"{l.EntityId}:{(int)l.Kind}:{l.EntityName}").Append("s" + (int)report.Status));

        public IReadOnlyList<DpiaLinkDto> Links { get; } = (report.Links ?? new()).OrderBy(l => l.EntityId).ToList();
        public bool Approved { get; } = report.Status == DpiaStatus.Approved;

        public IEnumerable<AgentFieldChange> Rows() => new[]
            {
                AgentDeletionContract.Deleted(DataRecordsField, Links.Count(l => l.Kind == DpiaLinkKind.DataRecord)),
                AgentDeletionContract.Deleted(ProcessesField, Links.Count(l => l.Kind == DpiaLinkKind.BusinessProcess))
            }
            .Concat(Links.Take(AgentResultLimits.MaxNestedItems).Select(l =>
                AgentDeletionContract.Going(CoveredFieldPrefix + AgentWorkspaceWrites.Number(l.EntityId), NameOf(l))));

        public IEnumerable<string> Acknowledgements()
        {
            if (Approved) yield return AckRetireApprovedKey;
            if (Links.Count > 0) yield return AckRetireCoverageKey;
        }

        public bool Equals(Coverage? other) => other is not null && other._shown == _shown;
        public override bool Equals(object? obj) => Equals(obj as Coverage);
        public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(_shown);
    }

    // GET /DataCatalogue/Dpias/{id} and POST /DataCatalogue/Dpias/{id}/Retire (RequireDataCatalogueRead;
    // [PermissionAuthorize(data_catalogue_manage)]).
    private static IAgentTool Retire(AgentWorkspaceServices w) => AgentDeletionContract.Tool(
        new AgentDeletionKind<DpiaDto, Coverage>
        {
            ToolName = RetireToolName, Retires = true,
            Description =
                "Retire one impact report (DPIA), a draft or an approved one, as the Data protection impact assessments section does, " +
                "with the reason. NetRisk deletes none: a retired report is kept as evidence with what it covered, takes no change and cannot be brought back, " +
                "and the data records and processes it covered count on it no more. Takes the report's 'version' and its " +
                "total_dependants (expected_dependant_count) from " + ReadTool + ". The user approves every retirement on screen, every " +
                "time.",
            Permission = AgentWritePermissions.DataCatalogueWrite,
            ItemKind = AgentItemKinds.Dpia, Noun = "impact report", IdArgument = "dpia_id", ReadTool = ReadTool,
            ReadAsync = (id, _) => ReportAsync(w, id),
            Links = _ => AgentItemLinks.Nothing, // it belongs to no entity (M101); what it covers is classified below
            Version = AgentVersions.Dpia,
            Label = d => AgentRiskReviewTools.Label(d.Title),
            RefuseItem = d => d.Status != DpiaStatus.Retired
                ? null : new AgentToolException(AgentToolErrors.Invalid, "This impact report is already retired. Nothing was written."),
            ExpectedCountArgument = "expected_dependant_count", CountedNoun = "dependant", CountField = "total_dependants",
            ExpectedCountDescription = "Required: the impact report's total_dependants from " + ReadTool +
                                       " — the data records and processes it covers, which count on it no more.",
            ReadDependantsAsync = (_, d, _) => Task.FromResult(new Coverage(d)),
            DependantLinks = c => c.Links.Select(l => AgentItemLinks.ForEntity(l.EntityId)),
            Count = c => c.Links.Count,
            ItemRows = d => [new AgentFieldChange(StatusField, AgentSchema.ChoiceName(d.Status), AgentSchema.ChoiceName(DpiaStatus.Retired))],
            DependantRows = c => c.Rows(),
            PermanentAcknowledgementKey = AckRetirePermanentKey,
            DependantAcknowledgements = c => c.Acknowledgements(),
            SideEffectsKey = RetireSideEffectsKey,
            ReasonMaxLength = DataCatalogueLimits.MaxRetireReasonLength,
            DeleteWithReasonAsync = (id, reason, _) => AgentWorkspaceWrites.SendAsync<DpiaDto>(
                () => w.DataCatalogue.RetireDpiaAsync(id, new DpiaRetireRequest { Reason = reason }),
                "NetRisk refused to retire this impact report: it is retired already.", ReadTool,
                async () => await w.DataCatalogue.GetDpiaAsync(id) is { Status: DpiaStatus.Retired } retired ? retired : null)
        });

    // ---- shared ------------------------------------------------------------------------------------------------------

    private static async Task<DpiaDto> ReportAsync(AgentWorkspaceServices w, int id) =>
        await w.DataCatalogue.GetDpiaAsync(id) ?? throw AgentToolErrors.NoAnswerError();
}
