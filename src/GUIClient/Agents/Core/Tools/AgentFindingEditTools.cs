using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using DAL.Enums;
using GUIClient.Agents.ReadTools;
using GUIClient.Tools.Filtering;
using Model;
using Model.Exceptions;

namespace GUIClient.Agents.EditTools;

/// <summary>
/// T636 (S80 O2): <c>create_finding</c> and <c>update_finding_fields</c>, the Findings screen's Add and Edit. A new finding
/// names no import, so <c>delete_finding</c> can take it back. An update writes the fields the screen's dialog edits, except
/// the ones that have a tool of their own (status, team, risks); on a finding an import keeps
/// (<see cref="AgentFindingDeletionTools.KeptByImport"/>) it leaves alone what the import finds it by or writes again
/// (<see cref="ImportOwnedFields"/>).
/// </summary>
public static class AgentFindingEditTools
{
    public const string CreateToolName = "create_finding";
    public const string UpdateToolName = "update_finding_fields";
    private const string ReadTool = "get_finding";

    /// <summary><c>vulnerabilities.Title</c> is <c>varchar(255)</c> (NRDbContext).</summary>
    public const int TitleLength = 255;

    private const int MaxScore = 10;

    /// <summary>The score EditVulnerabilitiesDialogViewModel opens a new finding with.</summary>
    private const decimal DefaultScore = 5;

    /// <summary>The one kind of entity the Findings screen files a finding under.</summary>
    private const string ApplicationDefinition = "application";

    /// <summary>A title is rarely shared on one host; the exact comparison is made here, over at most this many rows.</summary>
    private const int DuplicatePageSize = AgentResultLimits.MaxPageSize;

    public const string TitleField = AgentFindingDeletionTools.TitleField;
    public const string DescriptionField = "description";
    public const string SolutionField = "solution";
    public const string CommentsField = "comments";
    public const string SeverityField = "severity";
    public const string ScoreField = "score";
    public const string TechnologyField = "technology";
    public const string SourceTypeField = "source_type";
    public const string HostField = AgentFindingDeletionTools.HostField;
    public const string EntityField = "entity";
    public const string TeamField = "fix_team";
    public const string AnalystField = "analyst";
    public const string StatusField = "status";

    /// <summary>The dialog rows (AgentHighlightScreens.Findings names each in the notice; fix_team lights its own control).</summary>
    public static IReadOnlyList<string> Fields { get; } = new[]
    {
        TitleField, DescriptionField, SolutionField, CommentsField, SeverityField, ScoreField, TechnologyField, SourceTypeField,
        HostField, EntityField, AnalystField, StatusField
    };

    /// <summary>
    /// What an import owns on a finding it keeps: the severity and score every run writes again, and the title, host and
    /// entity a run finds it by, so changing one would be undone or would register a second finding (<c>update_host</c>'s
    /// rule, S78 D6). The description, solution, comments, technology and source type are written once and then left alone.
    /// </summary>
    public static IReadOnlyList<string> ImportOwnedFields { get; } =
        new[] { TitleField, SeverityField, ScoreField, HostField, EntityField };

    /// <summary>Dialog lines (three <c>Localization*.resx</c>).</summary>
    public const string CreateSideEffectsKey = "AgentCreateFindingSideEffectsMSG";
    public const string UpdateSideEffectsKey = "AgentUpdateFindingSideEffectsMSG";
    public const string UpdateSeveritySideEffectsKey = "AgentUpdateFindingSeveritySideEffectsMSG";

    public static IReadOnlyList<string> DialogKeys { get; } =
        new[] { CreateSideEffectsKey, UpdateSideEffectsKey, UpdateSeveritySideEffectsKey };

    /// <summary>The screen's severities (<c>GET /Impacts</c>) in order: a finding stores the position, "0" to "4".</summary>
    public static IReadOnlyList<string> Severities { get; } = new[] { "insignificant", "low", "medium", "high", "critical" };

    public static IEnumerable<IAgentTool> Edits(AgentEditServices s)
    {
        yield return Create(s);
        yield return Update(s);
    }

    // ---- the arguments -------------------------------------------------------------------------------------------------

    private static (string, JsonObject, bool)[] Definition(bool creating) => new[]
    {
        AgentWorkspaceWrites.Text(TitleField, TitleLength, "What was found, one line.", creating),
        AgentWorkspaceWrites.Text(DescriptionField, AgentEditLimits.TextLength, "The description.", creating),
        (SeverityField, new JsonObject
        {
            ["type"] = "string", ["enum"] = new JsonArray(Severities.Select(n => (JsonNode?)JsonValue.Create(n)).ToArray()),
            ["description"] = "The severity; get_finding shows it by number, 0 (insignificant) to 4 (critical)."
        }, creating),
        AgentWorkspaceWrites.Text(TechnologyField, TitleLength,
            "The technology affected, by its name on NetRisk's list (for example 'Not Specified').", creating),
        AgentSchema.Number(ScoreField, 0, MaxScore, "The score, with at most one decimal place" +
            (creating ? $" (default {AgentWorkspaceWrites.Number(DefaultScore)})." : ".")),
        AgentWorkspaceWrites.Text(SolutionField, AgentEditLimits.TextLength, "How to fix it."),
        AgentWorkspaceWrites.Text(CommentsField, AgentEditLimits.TextLength, "Comments."),
        AgentSchema.Choice<VulnerabilitySourceType>(SourceTypeField, "Whether it is in a server or in an application" +
                                                                     (creating ? " (default unknown)." : ".")),
        AgentSchema.OptionalId("host_id", "The host it was found on (search_hosts)."),
        AgentSchema.OptionalId("entity_id", "The application it belongs to: an entity of definition 'application' the user can see.")
    };

    /// <summary>The fields an agent sent, screened; null for one left out.</summary>
    private sealed record Sent(string? Title, string? Description, string? Severity, string? Technology, decimal? Score,
        string? Solution, string? Comments, VulnerabilitySourceType? SourceType, int? HostId, int? EntityId)
    {
        public static readonly Sent Nothing = new(null, null, null, null, null, null, null, null, null, null);

        public static Sent Of(AgentEditArgs a, bool creating) => new(
            OneLine(a, TitleField, creating), a.Text(DescriptionField, AgentEditLimits.TextLength, creating),
            a.Choice(SeverityField, Severities) ?? (creating ? throw AgentWorkspaceWrites.Required(SeverityField) : null),
            OneLine(a, TechnologyField, creating), a.OptionalNumber(ScoreField, 0, MaxScore, 1),
            a.Text(SolutionField, AgentEditLimits.TextLength), a.Text(CommentsField, AgentEditLimits.TextLength),
            a.OptionalChoice<VulnerabilitySourceType>(SourceTypeField), a.OptionalId("host_id"), a.OptionalId("entity_id"));

        private static string? OneLine(AgentEditArgs args, string name, bool required)
        {
            var text = args.Text(name, TitleLength, required);
            return text is not null && text.IndexOfAny(['\n', '\r', '\t']) >= 0
                ? throw AgentRiskReviewTools.Invalid(name, "must be one line")
                : text;
        }
    }

    // ---- create_finding ------------------------------------------------------------------------------------------------

    private static IAgentTool Create(AgentEditServices s) => new AgentEditTool(CreateToolName,
        "Register one finding (vulnerability) by hand, as the Findings screen's Add does: its title, description, severity, " +
        "technology and fix team, and optionally a score, a solution, comments, a source type, the host it was found on and the " +
        "application it belongs to. It starts as New with the signed-in user as its analyst, and names no import, so " +
        "delete_finding can remove it. No risk is linked: link one with link_risk_to_finding, approved on its own. Search first " +
        "with search_findings: a finding you can see with the same title (case aside), the same host and the same application — " +
        "any application, when entity_id is left out — is not created again, whatever its status: the outcome is already_exists, " +
        "with its id and 'version'. The user approves every new finding on screen first.",
        AgentWritePermissions.CreateFinding,
        AgentSchema.Object(Definition(creating: true)
            .Append(AgentSchema.Id("fix_team_id", "The team that should fix it: a team id NetRisk lists.")).ToArray()),
        async (call, args, ct) =>
        {
            var userId = call.User?.UserId ?? throw new AgentToolException("unavailable", "Nobody is signed in to NetRisk.");
            var sent = Sent.Of(args, creating: true);
            var teamId = args.Id("fix_team_id");

            // T362: the host and the application first, so nothing is said of a duplicate under a withheld one.
            var targets = await Targets.ReadAsync(s, call.Classification, sent, ct);
            var identity = new Identity(sent.Title!, sent.HostId, sent.EntityId);
            foreach (var same in await SameAsync(s, identity))
            {
                // Titles are not unique in NetRisk, so one the policy withholds neither blocks the creation nor is mentioned.
                if (await call.Classification.IsExcludedAsync(AgentItemLinks.ForFinding(same), ct)) continue;
                var existing = AgentEditPlan.NewItem(AgentItemKinds.Finding, AgentRiskReviewTools.Label(same.Title),
                    Array.Empty<AgentFieldChange>(), _ => throw new InvalidOperationException("Nothing to create."));
                existing.ReportResult(new AgentEditResult("already_exists", AgentItemKinds.Finding, same.Id,
                    await AgentEditToolCatalog.TryVersion(async () =>
                        AgentVersions.Finding(await AgentFindingBatchTools.FreshFinding(s, same.Id))), Array.Empty<string>()));
                return existing;
            }
            var team = await TeamAsync(s, teamId);

            // As the screen sends it: the detection dates and count are the database's to stamp, and no import is named.
            var finding = new Vulnerability
            {
                Status = (ushort)IntStatus.New, LifecycleStatus = FindingStatus.Active, Score = (double)DefaultScore,
                AnalystId = userId, FixTeamId = teamId
            };
            var edits = EditsOf(sent, targets);
            foreach (var edit in edits) edit.Set(finding);

            var changes = edits.Select(e => new AgentFieldChange(e.Field, null, e.After)).ToList();
            if (sent.Score is null) changes.Add(new AgentFieldChange(ScoreField, null, AgentWorkspaceWrites.Number(DefaultScore)));
            changes.Add(new AgentFieldChange(TeamField, null, team));
            changes.Add(new AgentFieldChange(AnalystField, null,
                AgentRiskReviewTools.Named(userId, call.User?.UserName ?? call.User?.UserAccount)));
            changes.Add(new AgentFieldChange(StatusField, null, IntStatus.New.ToString()));

            return AgentEditPlan.NewItem(AgentItemKinds.Finding, AgentRiskReviewTools.Label(sent.Title), changes, async cancellation =>
            {
                // What the user saw is what is written: the team, technology, host and application as shown and still visible,
                // and no such finding registered while the dialog was open (S75 D10).
                var classification = AgentEntityTools.FreshClassification(call);
                await targets.EnsureUnchangedAsync(s, classification, sent, cancellation);
                if (await TeamAsync(s, teamId) != team) throw AgentEditArgs.ChangedSincePrepared("search_findings");
                var now = await SameAsync(s, identity);
                foreach (var same in now)
                    if (!await classification.IsExcludedAsync(AgentItemLinks.ForFinding(same), cancellation))
                        throw new AgentToolException(AgentToolErrors.Stale,
                            "A finding with this title, host and application appeared after your change was prepared. Nothing was " +
                            "written; call again — it is reported as already_exists.");
                var known = now.Select(v => v.Id).ToHashSet();

                var created = await AgentWorkspaceWrites.SendAsync(() => AcceptedAsync(() => s.Findings.CreateFindingAsync(finding)),
                    "NetRisk refused this finding.", "search_findings",
                    async () => (await SameAsync(s, identity)).LastOrDefault(v => !known.Contains(v.Id)));
                // The server may file it under the user's only entity, where the policy may withhold it (T362): read back.
                return await AgentEditToolCatalog.CreatedAsync(call, created.Id,
                    () => AgentFindingBatchTools.FreshFinding(s, created.Id), AgentItemLinks.ForFinding,
                    v => Task.FromResult(AgentVersions.Finding(v)), Array.Empty<string>(), cancellation);
            }, CreateSideEffectsKey);
        }, createsItems: true);

    // ---- update_finding_fields -----------------------------------------------------------------------------------------

    private static IAgentTool Update(AgentEditServices s) => new AgentEditTool(UpdateToolName,
        "Change one finding's title, description, severity, score, technology, solution, comments, source type, host (host_id) " +
        "or application (entity_id), as the Findings screen's Edit does. Send only the fields to change: a field left out stays " +
        "as it is, and none is cleared. A finding an import keeps (dependants.kept_by_import, or an import_source) keeps the " +
        "title, host and application the import finds it by and the severity and score every import writes again " +
        "(refused_by_rule); its other fields can change. The status, the fix team, the notes and the linked risks have tools of " +
        "their own; the analyst and the scanner's data stay with the user. The tool does not set the detection dates, but the " +
        "server refreshes the finding's last-detection date on every save, as it does for the screen's Edit. Takes the " +
        "finding's 'version' from get_finding. The user approves every change on screen.",
        AgentWritePermissions.UpdateFindingFields,
        AgentSchema.Object(new[]
        {
            AgentSchema.Id("finding_id", "The finding (vulnerability) id."), AgentWorkspaceWrites.Version("finding", ReadTool)
        }.Concat(Definition(creating: false)).ToArray()),
        async (call, args, ct) =>
        {
            var id = args.Id("finding_id");
            var version = args.Version();
            var sent = Sent.Of(args, creating: false);
            if (sent == Sent.Nothing)
                throw new AgentToolException(AgentToolErrors.Invalid, "Send at least one field to change. Nothing was written.");

            var finding = await AgentFindingBatchTools.FreshFinding(s, id);
            await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForFinding(finding), edit: true, ct);
            if (AgentVersions.Finding(finding) != version) throw AgentEditArgs.Stale(ReadTool);

            // Only what differs is checked, shown and written; the rest stays exactly as stored.
            sent = sent with
            {
                HostId = sent.HostId == finding.HostId ? null : sent.HostId,
                EntityId = sent.EntityId == finding.EntityId ? null : sent.EntityId
            };
            var targets = await Targets.ReadAsync(s, call.Classification, sent, ct);
            var edits = EditsOf(sent, targets).Where(e => !e.Holds(finding)).ToList();
            EnsureNotTheImports(finding, edits);

            var changes = new List<AgentFieldChange>(edits.Count);
            foreach (var edit in edits) changes.Add(new AgentFieldChange(edit.Field, await ShownAsync(s, finding, edit.Field), edit.After));

            return new AgentEditPlan(new AgentItemRef(AgentItemKinds.Finding, id), AgentRiskReviewTools.Label(finding.Title), changes,
                "updated", async cancellation =>
                {
                    // The PUT carries the whole row: built from a copy read now, only if nothing changed since. The import
                    // markers are not in the version, so an import that claimed the finding meanwhile is asked about again.
                    var fresh = await AgentFindingBatchTools.FreshFinding(s, id);
                    if (AgentVersions.Finding(fresh) != version) throw AgentEditArgs.ChangedSincePrepared(ReadTool);
                    var classification = AgentEntityTools.FreshClassification(call);
                    await classification.EnsureVisibleAsync(AgentItemLinks.ForFinding(fresh), edit: true, cancellation);
                    EnsureNotTheImports(fresh, edits);
                    await targets.EnsureUnchangedAsync(s, classification, sent, cancellation);

                    foreach (var edit in edits) edit.Set(fresh);
                    await AgentWorkspaceWrites.SendAsync(() => AcceptedAsync(async () =>
                        {
                            await s.Findings.UpdateFindingAsync(fresh);
                            return fresh;
                        }), "NetRisk refused this change.", ReadTool,
                        // No answer, or a server error after which it may have been saved: written only if every field is there.
                        async () => await AgentFindingBatchTools.FreshFinding(s, id) is var now && edits.All(e => e.Holds(now)) ? now : null);
                    return await AgentEditToolCatalog.TryVersion(async () =>
                        AgentVersions.Finding(await AgentFindingBatchTools.FreshFinding(s, id)));
                }, version)
            {
                // Every save moves the last detection (the column's ON UPDATE CURRENT_TIMESTAMP); a severity change adds its own line.
                SideEffectsKey = edits.Any(e => e.Field == SeverityField) ? UpdateSeveritySideEffectsKey : UpdateSideEffectsKey
            };
        }, alwaysConfirms: true);

    private static void EnsureNotTheImports(Vulnerability finding, IReadOnlyList<Edit> edits)
    {
        if (!AgentFindingDeletionTools.KeptByImport(finding)) return;
        var owned = edits.Select(e => e.Field).Where(ImportOwnedFields.Contains).ToList();
        if (owned.Count == 0) return;
        throw AgentWorkspaceWrites.RefusedByRule(
            $"This finding is kept by an import, which owns its {string.Join(", ", owned)}: the next import would write it again, or " +
            "no longer find this finding and register a second one. Its description, solution, comments, technology and source type " +
            "can change; the user can change the rest on the Findings screen.");
    }

    /// <summary>A 400 names the field; the server's own sentence stays in the log.</summary>
    private static async Task<Vulnerability> AcceptedAsync(Func<Task<Vulnerability>> write)
    {
        try
        {
            return await write();
        }
        catch (InvalidParameterException ex)
        {
            throw new AgentToolException(AgentToolErrors.Invalid,
                (string.Equals(ex.ParameterName, nameof(Vulnerability.SourceType), StringComparison.OrdinalIgnoreCase)
                    ? $"NetRisk's server did not accept argument '{SourceTypeField}'."
                    : "NetRisk's server did not accept one of the values.") + " Nothing was written.");
        }
    }

    // ---- what a field writes and how it reads --------------------------------------------------------------------------

    /// <summary>One field of a write: its dialog row, the value it sets, and whether a finding holds that value.</summary>
    private sealed record Edit(string Field, string After, Action<Vulnerability> Set, Func<Vulnerability, bool> Holds);

    private static List<Edit> EditsOf(Sent sent, Targets targets)
    {
        var edits = new List<Edit>();
        void Text(string field, string? value, Func<Vulnerability, string?> get, Action<Vulnerability, string> set)
        {
            if (value is not null)
                edits.Add(new Edit(field, value, v => set(v, value), v => string.Equals(get(v), value, StringComparison.Ordinal)));
        }

        Text(TitleField, sent.Title, v => v.Title, (v, value) => v.Title = value);
        Text(DescriptionField, sent.Description, v => v.Description, (v, value) => v.Description = value);
        if (sent.Severity is { } severity)
        {
            var stored = Severities.ToList().IndexOf(severity).ToString(CultureInfo.InvariantCulture);
            edits.Add(new Edit(SeverityField, severity, v => v.Severity = stored, v => v.Severity == stored));
        }
        if (sent.Score is { } score)
            edits.Add(new Edit(ScoreField, AgentWorkspaceWrites.Number(score), v => v.Score = (double)score,
                v => v.Score is { } held && Math.Abs(held - (double)score) < 0.0001));
        Text(TechnologyField, targets.Technology, v => v.Technology, (v, value) => v.Technology = value);
        Text(SolutionField, sent.Solution, v => v.Solution, (v, value) => v.Solution = value);
        Text(CommentsField, sent.Comments, v => v.Comments, (v, value) => v.Comments = value);
        if (sent.SourceType is { } source)
            edits.Add(new Edit(SourceTypeField, AgentSchema.ChoiceName(source), v => v.SourceType = source, v => v.SourceType == source));
        if (sent.HostId is { } host)
            edits.Add(new Edit(HostField, targets.Host!, v => (v.HostId, v.Host) = (host, null), v => v.HostId == host));
        if (sent.EntityId is { } entity)
            edits.Add(new Edit(EntityField, targets.Entity!, v => (v.EntityId, v.Entity) = (entity, null), v => v.EntityId == entity));
        return edits;
    }

    /// <summary>What the finding holds in a field now, as the dialog's "before".</summary>
    private static async Task<string?> ShownAsync(AgentEditServices s, Vulnerability finding, string field) => field switch
    {
        TitleField => finding.Title,
        DescriptionField => finding.Description,
        SeverityField => SeverityLabel(finding.Severity),
        ScoreField => finding.Score?.ToString("0.##", CultureInfo.InvariantCulture),
        TechnologyField => finding.Technology,
        SolutionField => finding.Solution,
        CommentsField => finding.Comments,
        SourceTypeField => AgentSchema.ChoiceName(finding.SourceType),
        HostField => finding.HostId is { } host ? AgentFindingDeletionTools.HostLabel(finding.Host, host) : null,
        EntityField => finding.EntityId is { } entity
            ? AgentRiskEntityTools.EntityLabel(await s.Entities.GetByIdFromServerAsync(entity), entity)
            : null,
        _ => throw new ArgumentOutOfRangeException(nameof(field), field, null)
    };

    /// <summary>A stored severity by the screen's name; one outside the list (an old import's text) as it is.</summary>
    private static string? SeverityLabel(string? stored) =>
        int.TryParse(stored, NumberStyles.None, CultureInfo.InvariantCulture, out var level) && level < Severities.Count
            ? Severities[level]
            : stored;

    // ---- what a write names --------------------------------------------------------------------------------------------

    /// <summary>The technology, host and application a call names, read with the user's session and as the dialog shows them.</summary>
    private sealed record Targets(string? Technology, string? Host, string? Entity)
    {
        public static async Task<Targets> ReadAsync(AgentEditServices s, AgentClassificationScope classification, Sent sent,
            CancellationToken ct)
        {
            string? host = null, entity = null;
            if (sent.HostId is { } hostId)
            {
                var read = await AgentEditToolCatalog.FreshHost(s, hostId);
                await classification.EnsureVisibleAsync(AgentItemLinks.ForHost(read), edit: true, ct);
                host = AgentFindingDeletionTools.HostLabel(read, hostId);
            }
            if (sent.EntityId is { } entityId)
            {
                var read = await s.Entities.GetByIdFromServerAsync(entityId) ?? throw AgentToolErrors.NotFoundError("entity");
                await classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(entityId), edit: true, ct);
                if (!string.Equals(read.DefinitionName, ApplicationDefinition, StringComparison.Ordinal))
                    throw AgentRiskReviewTools.Invalid("entity_id", "must be an application: the Findings screen files a finding under no other entity");
                entity = AgentRiskEntityTools.EntityLabel(read, entityId);
            }
            return new Targets(sent.Technology is { } name ? await TechnologyAsync(s, name) : null, host, entity);
        }

        /// <summary>After the approval: the same three, still visible and still what the user was shown.</summary>
        public async Task EnsureUnchangedAsync(AgentEditServices s, AgentClassificationScope classification, Sent sent,
            CancellationToken ct)
        {
            if (await ReadAsync(s, classification, sent, ct) != this)
                throw new AgentToolException(AgentToolErrors.Stale,
                    "The technology, host or application named changed after your change was prepared. Nothing was written; call again.");
        }

        /// <summary>The list's own spelling of a technology: the screen picks from the list, so no other name is stored.</summary>
        private static async Task<string> TechnologyAsync(AgentEditServices s, string name)
        {
            var technologies = s.Technologies ?? throw new AgentToolException("unavailable", "NetRisk's technology list is not available.");
            var listed = await technologies.GetAllAsync() ?? throw AgentToolErrors.NoAnswerError();
            return (listed.FirstOrDefault(t => t.Name == name)
                    ?? listed.FirstOrDefault(t => string.Equals(t.Name?.Trim(), name, StringComparison.OrdinalIgnoreCase)))?.Name
                   ?? throw AgentRiskReviewTools.Invalid(TechnologyField, "must be a technology on NetRisk's list, for example 'Not Specified'");
        }
    }

    private static async Task<string> TeamAsync(AgentEditServices s, int teamId)
    {
        var teams = await s.Teams.GetAllAsync() ?? throw AgentToolErrors.NoAnswerError();
        return AgentEditToolCatalog.TeamLabel(teams.FirstOrDefault(t => t.Value == teamId) ?? throw AgentToolErrors.NotFoundError("team"),
            teamId);
    }

    // ---- the same finding ----------------------------------------------------------------------------------------------

    /// <summary>
    /// What makes two findings the same one: the title, case and surrounding spaces aside, on the same host and in the same
    /// application. A call that names no application matches any: the server may have filed the first one under the user's.
    /// </summary>
    private sealed record Identity(string Title, int? HostId, int? EntityId)
    {
        public bool Is(Vulnerability v) => string.Equals(v.Title?.Trim(), Title, StringComparison.OrdinalIgnoreCase)
                                           && v.HostId == HostId && (EntityId is null || v.EntityId == EntityId);

        public string Filter => TitleField + "==*" + SieveFilterSyntax.EscapeValue(Title) + ",host==" + Id(HostId)
                                + (EntityId is null ? "" : ",application==" + Id(EntityId));

        private static string Id(int? id) => id?.ToString(CultureInfo.InvariantCulture) ?? "null";
    }

    /// <summary>The findings that are the same one, by id; searched in the user's scope, then compared here, never trusted.</summary>
    private static async Task<List<Vulnerability>> SameAsync(AgentEditServices s, Identity identity)
    {
        var answer = await s.Findings.GetFilteredAsync(DuplicatePageSize, 1, identity.Filter) ?? throw AgentToolErrors.NoAnswerError();
        return (answer.Item1 ?? throw AgentToolErrors.NoAnswerError()).Where(identity.Is).OrderBy(v => v.Id).ToList();
    }
}
