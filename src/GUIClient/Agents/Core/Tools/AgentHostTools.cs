using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using GUIClient.Agents.ReadTools;
using GUIClient.Tools.Hosts;
using Model;
using Tools.Network;

namespace GUIClient.Agents.EditTools;

/// <summary>
/// M91 (T597–T599, S78, docs/features/agent-host-lifecycle-tools.md): <c>create_host</c>, <c>update_host</c> and
/// <c>delete_host</c>, through the Hosts screen's own ClientServices calls with the user's session, so the API decides the
/// permissions and the entity scope. The screen's checks are mirrored first, so the user is never asked to approve what
/// the screen would refuse. Every write waits for the user (S78 D2); ids go to the agent, names to the user only.
/// </summary>
public static class AgentHostTools
{
    public const string CreateToolName = "create_host";
    public const string UpdateToolName = "update_host";
    public const string DeleteToolName = "delete_host";

    /// <summary>The source the Hosts screen writes on a host a person enters; what create_host writes too (S78 D4).</summary>
    public const string ManualSource = "manual";

    /// <summary>The <c>hosts</c> columns the agent sets are <c>varchar(255)</c> (NRDbContext).</summary>
    public const int FieldLength = 255;

    // Dialog rows (AgentHighlightScreens.Hosts names each in the notice).
    public const string HostNameField = "host_name";
    public const string IpField = "ip";
    public const string FqdnField = "fqdn";
    public const string StatusField = "status";
    public const string TeamField = "team";
    public const string EntityField = "entity";
    public const string OsField = "os";
    public const string CommentField = "comment";
    public const string FindingsDeletedField = "findings_deleted";
    public const string ServicesDeletedField = "services_deleted";

    /// <summary>Dialog lines (three <c>Localization*.resx</c>): what NetRisk does by itself when each change lands.</summary>
    public const string CreateSideEffectsKey = "AgentCreateHostSideEffectsMSG";
    public const string UpdateEntitySideEffectsKey = "AgentUpdateHostEntitySideEffectsMSG";
    public const string DeleteSideEffectsKey = "AgentDeleteHostSideEffectsMSG";

    /// <summary>Boxes the user ticks before a deletion's Approve arms (M72 D4).</summary>
    public const string AckDeletePermanentKey = "AgentAckDeleteHostPermanentMSG";
    public const string AckDeleteFindingsKey = "AgentAckDeleteHostFindingsMSG";

    public static IReadOnlyList<string> DialogKeys { get; } = new[]
    {
        CreateSideEffectsKey, UpdateEntitySideEffectsKey, DeleteSideEffectsKey, AckDeletePermanentKey, AckDeleteFindingsKey
    };

    /// <summary>
    /// The statuses the Hosts screen's dialog offers (EditHostDialogViewModel), by the name the agent sends. Retired is set
    /// by the imports and the list's facets only, so no tool sets it (S78 D5).
    /// </summary>
    public static IReadOnlyList<(string Name, IntStatus Status)> Statuses { get; } = new[]
    {
        ("active", IntStatus.Active), ("under_review", IntStatus.UnderReview), ("new", IntStatus.New),
        ("awaiting_fix", IntStatus.AwaitingFix), ("awaiting_fix_verification", IntStatus.AwaitingFixVerification),
        ("needs_fix", IntStatus.NeedsFix), ("ok", IntStatus.Ok)
    };

    private static readonly string[] StatusNames = Statuses.Select(s => s.Name).ToArray();

    /// <summary>The most hosts one duplicate search reads per field: a name, an address or an FQDN is rarely shared.</summary>
    private const int DuplicatePageSize = AgentResultLimits.MaxPageSize;

    public static IEnumerable<IAgentTool> Edits(AgentEditServices s)
    {
        yield return Create(s);
        yield return Update(s);
        yield return Delete(s);
    }

    private static (string, JsonObject, bool) Text(string name, int max, string description, bool required = false) =>
        (name, new JsonObject
        {
            ["type"] = "string", ["maxLength"] = max,
            ["description"] = description + " " + AgentEditToolCatalog.StoredAsUserText
        }, required);

    private static (string, JsonObject, bool) StatusArgument(string description) =>
        (StatusField, new JsonObject
        {
            ["type"] = "string", ["enum"] = new JsonArray(StatusNames.Select(n => (JsonNode?)JsonValue.Create(n)).ToArray()),
            ["description"] = description
        }, false);

    private static readonly (string, JsonObject, bool) VersionArgument =
        (AgentEditArgs.VersionArgument, new JsonObject
        {
            ["type"] = "string", ["maxLength"] = AgentEditLimits.VersionLength,
            ["description"] = "The host's 'version' from get_host. A stale version is refused: read again."
        }, true);

    // ---- create_host (T597) ----------------------------------------------------------------------------------------

    private static IAgentTool Create(AgentEditServices s) => new AgentEditTool(CreateToolName,
        "Register one host (a computer, server or device) as the Hosts screen does: a host name and an IPv4 address, " +
        "and optionally an FQDN, an operating-system text, a comment, a status (default active), a team (team_id) and " +
        "the entity it serves (entity_id, from search_entities). NetRisk records it as entered by hand (source manual). " +
        "Search first with search_hosts (ip, fqdn, query): a visible host with the same name, IP address and FQDN is " +
        "answered already_exists with its id and nothing is created; one that shares only some of them is refused, " +
        "naming its id, so the agent can update it instead. Criticality, environment, owner, internet exposure, MAC " +
        "address and scanner properties stay with the user and the imports; a person's record is never the entity. " +
        "The user approves every new host on screen first.",
        AgentWritePermissions.CreateHost,
        AgentSchema.Object(
            Text("host_name", FieldLength, "The host name, one line.", required: true),
            Text(IpField, FieldLength, "The IPv4 address, e.g. 203.0.113.10 (the Hosts screen accepts IPv4 only).", required: true),
            Text(FqdnField, FieldLength, "The fully qualified domain name, e.g. app-01.example.com."),
            Text(OsField, FieldLength, "The operating-system text, e.g. Linux."),
            Text(CommentField, AgentEditLimits.NoteLength, "A comment."),
            StatusArgument("The host's status, from the Hosts screen's list; default active."),
            AgentSchema.OptionalId("team_id", "The responsible team: a team id NetRisk lists."),
            AgentSchema.OptionalId("entity_id", "The entity the host serves: an entity id the user can see (search_entities).")),
        async (call, args, ct) =>
        {
            var name = SingleLine(args, "host_name", required: true)!;
            var ip = Ip(args, required: true)!;
            var fqdn = Fqdn(args);
            var os = SingleLine(args, OsField);
            var comment = args.Text(CommentField, AgentEditLimits.NoteLength);
            var status = StatusOf(args.Choice(StatusField, StatusNames) ?? "active");
            var teamId = args.OptionalId("team_id");
            var entityId = args.OptionalId("entity_id");

            var identity = new HostIdentity(name, ip, fqdn);
            var match = await FindSameAsync(call.Classification, s, identity, exceptId: null, ct);
            if (match is { Same: true, Host: var existing })
            {
                // create_entity's answer (T506): the host is there already; no dialog, nothing spent.
                var answered = AgentEditPlan.NewItem(AgentItemKinds.Host, HostLabel(existing), Array.Empty<AgentFieldChange>(),
                    _ => throw new InvalidOperationException("Nothing to create."));
                answered.ReportResult(new AgentEditResult("already_exists", AgentItemKinds.Host, existing.Id,
                    AgentVersions.Host(existing), Array.Empty<string>()));
                return answered;
            }
            if (match is { Host: var clash }) throw Clash(clash, match.Fields);

            var team = teamId is { } t ? await TeamAsync(s, t) : null;
            var entity = entityId is { } e ? await EntityAsync(call.Classification, s, e, ct) : (ShownEntity?)null;

            var changes = new List<AgentFieldChange> { new(HostNameField, null, name), new(IpField, null, ip) };
            if (fqdn is not null) changes.Add(new AgentFieldChange(FqdnField, null, fqdn));
            if (os is not null) changes.Add(new AgentFieldChange(OsField, null, os));
            if (comment is not null) changes.Add(new AgentFieldChange(CommentField, null, comment));
            changes.Add(new AgentFieldChange(StatusField, null, StatusLabel((short)status)));
            if (team is not null) changes.Add(new AgentFieldChange(TeamField, null, TeamLabel(team)));
            if (entity is { } shownEntity) changes.Add(new AgentFieldChange(EntityField, null, shownEntity.Label));

            return AgentEditPlan.NewItem(AgentItemKinds.Host, Label(name), changes, async cancellation =>
            {
                // What the user saw is what is written: no host took the name or an address meanwhile, the team is still
                // listed, the entity unchanged and still visible under a fresh classification view (S75 D10).
                var classification = AgentEntityTools.FreshClassification(call);
                if (await FindSameAsync(classification, s, identity, exceptId: null, cancellation) is not null)
                    throw AppearedMeanwhile();
                if (teamId is { } tid) await TeamAsync(s, tid);
                if (entity is { } shown) await EnsureEntityUnchangedAsync(classification, s, shown, cancellation);

                var now = DateTime.Now; // as EditHostDialogViewModel.ExecuteSave
                var created = await s.Hosts.Create(new Host
                {
                    HostName = name, Ip = ip, Fqdn = fqdn, Os = os, Comment = comment, Status = (short)status,
                    TeamId = teamId, EntityId = entityId, Source = ManualSource, RegistrationDate = now,
                    LastVerificationDate = now
                }) ?? throw AgentToolErrors.NoAnswerError();
                // The server may file it under the user's only entity (HostsService.FileUnderSoleClaim): read back fresh, and
                // a host the policy withholds is reported without its id.
                return await AgentEditToolCatalog.CreatedAsync(call, created.Id, () => AgentEditToolCatalog.FreshHost(s, created.Id),
                    AgentItemLinks.ForHost, h => Task.FromResult(AgentVersions.Host(h)), Array.Empty<string>(), cancellation);
            }, CreateSideEffectsKey);
        }, createsItems: true);

    // ---- update_host (T598) ----------------------------------------------------------------------------------------

    private static IAgentTool Update(AgentEditServices s) => new AgentEditTool(UpdateToolName,
        "Change one host's name, IPv4 address, FQDN, status, team (team_id) or entity (entity_id), as the Hosts screen " +
        "does; give only the fields to change. The comment and the operating-system text: update_host_fields. Nothing is " +
        "cleared: an FQDN, a team or an entity is replaced, never removed. A host recorded by an import keeps the name and " +
        "addresses the import finds it by (refused_by_rule); its status, team and entity can change. A name or address " +
        "another host has is refused, naming that host's id. Criticality, environment, owner, internet exposure, MAC " +
        "address, source, dates and scanner properties stay with the user and the imports. Takes the host's 'version' " +
        "from get_host. The user approves every change on screen.",
        AgentWritePermissions.UpdateHost,
        AgentSchema.Object(AgentSchema.Id("host_id", "The host id."), VersionArgument,
            Text("host_name", FieldLength, "The new host name, one line."),
            Text(IpField, FieldLength, "The new IPv4 address."),
            Text(FqdnField, FieldLength, "The new fully qualified domain name."),
            StatusArgument("The new status, from the Hosts screen's list."),
            AgentSchema.OptionalId("team_id", "The new responsible team: a team id NetRisk lists."),
            AgentSchema.OptionalId("entity_id", "The new entity the host serves: an entity id the user can see (search_entities).")),
        async (call, args, ct) =>
        {
            var id = args.Id("host_id");
            var version = args.Version();
            var name = SingleLine(args, "host_name");
            var ip = Ip(args, required: false);
            var fqdn = Fqdn(args);
            var statusName = args.Choice(StatusField, StatusNames);
            var teamId = args.OptionalId("team_id");
            var entityId = args.OptionalId("entity_id");
            if (name is null && ip is null && fqdn is null && statusName is null && teamId is null && entityId is null)
                throw new AgentToolException(AgentToolErrors.Invalid, "No field to change was given. Nothing was written.");

            var host = await AgentEditToolCatalog.FreshHost(s, id);
            await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForHost(host), edit: true, ct);
            if (AgentVersions.Host(host) != version) throw AgentEditArgs.Stale("get_host");

            var newName = name is not null && !string.Equals(host.HostName ?? "", name, StringComparison.Ordinal) ? name : null;
            var newIp = ip is not null && !string.Equals(host.Ip ?? "", ip, StringComparison.Ordinal) ? ip : null;
            var newFqdn = fqdn is not null && !string.Equals(host.Fqdn ?? "", fqdn, StringComparison.Ordinal) ? fqdn : null;
            if ((newName ?? newIp ?? newFqdn) is not null && ImportOwned(host))
                throw new AgentToolException(AgentToolErrors.RefusedByRule,
                    "This host was recorded by an import, which finds it again by its name and addresses: changing them " +
                    "would make the next import register a second host. Nothing was written. Its status, team and entity can " +
                    "change; the user can rename it on the Hosts screen.");
            // A name or address another visible host already has: the imports would then match either one. A withheld
            // one is withheld, never named.
            var probe = new HostIdentity(newName, newIp, newFqdn);
            if (!probe.IsEmpty && await FindSameAsync(call.Classification, s, probe, exceptId: id, ct) is { } other)
                throw Clash(other.Host, other.Fields);

            var status = statusName is null ? (short?)null : (short)StatusOf(statusName);
            var team = teamId is { } t && t != host.TeamId ? await TeamAsync(s, t) : null;
            var entity = entityId is { } e && e != host.EntityId
                ? await EntityAsync(call.Classification, s, e, ct)
                : (ShownEntity?)null;

            var changes = new List<AgentFieldChange>();
            if (newName is not null) changes.Add(new AgentFieldChange(HostNameField, Shown(host.HostName), newName));
            if (newIp is not null) changes.Add(new AgentFieldChange(IpField, Shown(host.Ip), newIp));
            if (newFqdn is not null) changes.Add(new AgentFieldChange(FqdnField, Shown(host.Fqdn), newFqdn));
            if (status is { } st && st != host.Status)
                changes.Add(new AgentFieldChange(StatusField, StatusLabel(host.Status), StatusLabel(st)));
            if (team is not null)
                changes.Add(new AgentFieldChange(TeamField, await CurrentTeamLabelAsync(s, host.TeamId), TeamLabel(team)));
            if (entity is { } shownEntity)
                changes.Add(new AgentFieldChange(EntityField, await CurrentEntityLabelAsync(s, host.EntityId), shownEntity.Label));

            return new AgentEditPlan(new AgentItemRef(AgentItemKinds.Host, id), HostLabel(host), changes, "updated",
                async cancellation =>
                {
                    // The PUT carries the whole host: built from a copy read now, only if nothing changed since.
                    var fresh = await AgentEditToolCatalog.FreshHost(s, id);
                    if (AgentVersions.Host(fresh) != version) throw AgentEditArgs.ChangedSincePrepared("get_host");
                    var classification = AgentEntityTools.FreshClassification(call);
                    await classification.EnsureVisibleAsync(AgentItemLinks.ForHost(fresh), edit: true, cancellation);
                    if (!probe.IsEmpty && await FindSameAsync(classification, s, probe, exceptId: id, cancellation) is not null)
                        throw AppearedMeanwhile();
                    if (team is { } shownTeam) await TeamAsync(s, shownTeam.Id);
                    if (entity is { } shown) await EnsureEntityUnchangedAsync(classification, s, shown, cancellation);

                    foreach (var change in changes)
                    {
                        switch (change.Field)
                        {
                            case HostNameField: fresh.HostName = newName; break;
                            case IpField: fresh.Ip = newIp; break;
                            case FqdnField: fresh.Fqdn = newFqdn; break;
                            case StatusField: fresh.Status = status!.Value; break;
                            case TeamField: fresh.TeamId = team!.Value.Id; break;
                            case EntityField: fresh.EntityId = entity!.Value.Id; break;
                        }
                    }
                    // Source and dates stay as they are: an edit is not a new registration (S78 D4).
                    await s.Hosts.UpdateHostAsync(fresh);
                    return await AgentEditToolCatalog.TryVersion(async () =>
                        AgentVersions.Host(await AgentEditToolCatalog.FreshHost(s, id)));
                }, version)
            {
                SideEffectsKey = entity is not null ? UpdateEntitySideEffectsKey : null
            };
        }, alwaysConfirms: true);

    // ---- delete_host (T599) ----------------------------------------------------------------------------------------

    private static IAgentTool Delete(AgentEditServices s) => new AgentEditTool(DeleteToolName,
        "Delete one host. NetRisk deletes it physically — it cannot be restored — with its network services and its " +
        "findings, as the Hosts screen's delete does; assessment runs of the host stay, without a host. Takes the host's " +
        "'version' and its total_findings (expected_finding_count) from get_host: any other count is stale. A host with " +
        "open findings, or one recorded by an import (which would register it again), is refused and stays with the " +
        "user. The user approves every deletion on screen, every time, and ticks that it is permanent.",
        AgentWritePermissions.DeleteHost,
        AgentSchema.Object(AgentSchema.Id("host_id", "The host to delete."), VersionArgument,
            AgentSchema.Int("expected_finding_count", 0, int.MaxValue,
                "Required: the host's total_findings from get_host, every one of which is deleted with it.") with { Item3 = true }),
        async (call, args, ct) =>
        {
            var id = args.Id("host_id");
            var version = args.Version();
            var expected = args.OptionalInt("expected_finding_count", 0, int.MaxValue)
                           ?? throw new AgentToolException(AgentToolErrors.Invalid,
                               "Argument 'expected_finding_count' is required: pass get_host's total_findings. Nothing was written.");

            var host = await AgentEditToolCatalog.FreshHost(s, id);
            await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForHost(host), edit: true, ct);
            if (AgentVersions.Host(host) != version) throw AgentEditArgs.Stale("get_host");
            if (ImportOwned(host))
                throw new AgentToolException(AgentToolErrors.RefusedByRule,
                    "This host was recorded by an import, which would register it again at its next run. Nothing was " +
                    "written. The user can delete it on the Hosts screen.");

            var summary = await s.Hosts.GetVulnerabilitySummaryAsync(id) ?? throw AgentToolErrors.NoAnswerError();
            if (summary.Total != expected)
                throw new AgentToolException(AgentToolErrors.Stale,
                    "The host's finding count is not expected_finding_count. Nothing was written. Read it again with " +
                    "get_host (total_findings) and retry only if the deletion still applies.");
            if (summary.Open.Total > 0)
                throw new AgentToolException(AgentToolErrors.RefusedByRule,
                    $"This host has {summary.Open.Total.ToString(CultureInfo.InvariantCulture)} open finding(s), which " +
                    "NetRisk would delete with it. Nothing was written. Open findings stay with the user: they close them, " +
                    "or delete the host on the Hosts screen.");
            var services = await s.Hosts.GetAllHostServiceAsync(id) ?? throw AgentToolErrors.NoAnswerError();
            var serviceCount = services.Count;

            var changes = new List<AgentFieldChange>
            {
                new(HostNameField, Shown(host.HostName), null), new(IpField, Shown(host.Ip), null)
            };
            if (!string.IsNullOrEmpty(host.Fqdn)) changes.Add(new AgentFieldChange(FqdnField, Shown(host.Fqdn), null));
            changes.Add(new AgentFieldChange(FindingsDeletedField, Count(summary.Total), Count(0)));
            changes.Add(new AgentFieldChange(ServicesDeletedField, Count(serviceCount), Count(0)));

            var acknowledgements = new List<string> { AckDeletePermanentKey };
            if (summary.Total > 0) acknowledgements.Add(AckDeleteFindingsKey);
            return new AgentEditPlan(new AgentItemRef(AgentItemKinds.Host, id), HostLabel(host), changes, "deleted",
                async cancellation =>
                {
                    // Only what the user saw: the same host, unchanged and still visible, with the same findings (none open)
                    // and services, read now.
                    var fresh = await AgentEditToolCatalog.FreshHost(s, id);
                    if (AgentVersions.Host(fresh) != version) throw AgentEditArgs.ChangedSincePrepared("get_host");
                    var classification = AgentEntityTools.FreshClassification(call);
                    await classification.EnsureVisibleAsync(AgentItemLinks.ForHost(fresh), edit: true, cancellation);
                    var now = await s.Hosts.GetVulnerabilitySummaryAsync(id) ?? throw AgentToolErrors.NoAnswerError();
                    var nowServices = await s.Hosts.GetAllHostServiceAsync(id) ?? throw AgentToolErrors.NoAnswerError();
                    if (now.Total != summary.Total || now.Open.Total > 0 || nowServices.Count != serviceCount)
                        throw AgentEditArgs.ChangedSincePrepared("get_host");

                    // Awaited, sent once: IHostsService.Delete is async void and would hide a refusal.
                    await s.Hosts.DeleteHostAsync(id);
                    return null;
                }, version)
            {
                Deletes = true, SideEffectsKey = DeleteSideEffectsKey, AcknowledgementKeys = acknowledgements
            };
        }, alwaysConfirms: true);

    // ---- checks -----------------------------------------------------------------------------------------------------

    /// <summary>
    /// A host an import keeps (S78 D6): one an integration linked (<c>ExternalProvider</c>), or one whose source names an
    /// importer rather than the screen. An import matches its hosts by name and addresses, and registers again one it no
    /// longer finds. A blank source is a person's host from before sources were recorded.
    /// </summary>
    internal static bool ImportOwned(Host host) =>
        !string.IsNullOrWhiteSpace(host.ExternalProvider)
        || (!string.IsNullOrWhiteSpace(host.Source)
            && !string.Equals(host.Source.Trim(), ManualSource, StringComparison.OrdinalIgnoreCase));

    private static string? Ip(AgentEditArgs args, bool required)
    {
        var ip = SingleLine(args, IpField, required);
        if (ip is not null && !IpAddressTool.IsValid(ip))
            throw new AgentToolException(AgentToolErrors.Invalid,
                "Argument 'ip' must be an IPv4 address such as 203.0.113.10, as the Hosts screen accepts. Nothing was written.");
        return ip;
    }

    private static string? Fqdn(AgentEditArgs args)
    {
        var fqdn = SingleLine(args, FqdnField);
        if (fqdn is not null && !FqdnTool.IsValid(fqdn))
            throw new AgentToolException(AgentToolErrors.Invalid,
                "Argument 'fqdn' must be a fully qualified domain name such as app-01.example.com. Nothing was written.");
        return fqdn;
    }

    /// <summary>A one-line text: a name, an address or an OS text has no line break or tab.</summary>
    private static string? SingleLine(AgentEditArgs args, string name, bool required = false)
    {
        var text = args.Text(name, FieldLength, required);
        if (text is not null && text.Any(c => c is '\n' or '\r' or '\t'))
            throw new AgentToolException(AgentToolErrors.Invalid, $"Argument '{name}' must be one line. Nothing was written.");
        return text;
    }

    private static IntStatus StatusOf(string name) => Statuses.Single(s => s.Name == name).Status;

    /// <summary>The status as the dialog shows it: the agent's name for it, or NetRisk's for one no tool sets.</summary>
    internal static string StatusLabel(short status)
    {
        foreach (var (name, value) in Statuses)
            if ((short)value == status) return name;
        return Enum.IsDefined(typeof(IntStatus), (int)status)
            ? ((IntStatus)status).ToString()
            : "#" + status.ToString(CultureInfo.InvariantCulture);
    }

    private static async Task<(int Id, string Name)?> TeamAsync(AgentEditServices s, int teamId)
    {
        var teams = await s.Teams.GetAllAsync() ?? throw AgentToolErrors.NoAnswerError();
        var team = teams.FirstOrDefault(t => t.Value == teamId) ?? throw AgentToolErrors.NotFoundError("team");
        return (team.Value, team.Name);
    }

    private static string TeamLabel((int Id, string Name)? team) =>
        team is not { } t ? ""
        : Label(AgentWriteDisplay.Line(t.Name)) is { Length: > 0 } name
            ? name + " (#" + t.Id.ToString(CultureInfo.InvariantCulture) + ")"
            : "#" + t.Id.ToString(CultureInfo.InvariantCulture);

    private static async Task<string?> CurrentTeamLabelAsync(AgentEditServices s, int? teamId)
    {
        if (teamId is not { } id) return null;
        var teams = await s.Teams.GetAllAsync();
        return teams?.FirstOrDefault(t => t.Value == id) is { } team
            ? TeamLabel((team.Value, team.Name))
            : "#" + id.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>An entity shown in the dialog: its id, its version when shown, and its name for the user only.</summary>
    private readonly record struct ShownEntity(int Id, string Version, string Label);

    private static async Task<ShownEntity> EntityAsync(AgentClassificationScope classification, AgentEditServices s, int entityId,
        CancellationToken ct)
    {
        // Always from the API with this session (T572: the one entity named, never the whole map).
        var entity = await s.Entities.GetByIdFromServerAsync(entityId) ?? throw AgentToolErrors.NotFoundError("entity");
        // T362: a host filed under a withheld entity would be withheld; such an entity is never named.
        await classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(entityId), edit: true, ct);
        if (AgentEditToolCatalog.ProtectedDefinitions.Contains(entity.DefinitionName))
            throw new AgentToolException(AgentToolErrors.Refused,
                "A person's record is personal data: no host is filed under one. Nothing was written.");
        return new ShownEntity(entityId, AgentVersions.Entity(entity), AgentRiskEntityTools.EntityLabel(entity, entityId));
    }

    private static async Task EnsureEntityUnchangedAsync(AgentClassificationScope classification, AgentEditServices s,
        ShownEntity shown, CancellationToken ct)
    {
        var now = await s.Entities.GetByIdFromServerAsync(shown.Id);
        if (now is null || AgentVersions.Entity(now) != shown.Version) throw AgentEditArgs.ChangedSincePrepared("get_entity");
        await AgentEntityTools.EnsureStillVisibleAsync(classification, new[] { shown.Id }, ct);
    }

    private static async Task<string?> CurrentEntityLabelAsync(AgentEditServices s, int? entityId) =>
        entityId is { } id ? AgentRiskEntityTools.EntityLabel(await s.Entities.GetByIdFromServerAsync(id), id) : null;

    // ---- the same host ----------------------------------------------------------------------------------------------

    /// <summary>The fields a host is found by: what the imports match on, and what the screen's list is searched by.</summary>
    private sealed record HostIdentity(string? Name, string? Ip, string? Fqdn)
    {
        public bool IsEmpty => Name is null && Ip is null && Fqdn is null;

        public int Count => (Name is null ? 0 : 1) + (Ip is null ? 0 : 1) + (Fqdn is null ? 0 : 1);

        /// <summary>The fields <paramref name="host"/> shares with this identity: names and FQDNs ignoring case.</summary>
        public List<string> Shared(Host host)
        {
            var shared = new List<string>(3);
            if (Name is not null && string.Equals(host.HostName?.Trim(), Name, StringComparison.OrdinalIgnoreCase)) shared.Add(HostNameField);
            if (Ip is not null && string.Equals(host.Ip?.Trim(), Ip, StringComparison.Ordinal)) shared.Add(IpField);
            if (Fqdn is not null && string.Equals(host.Fqdn?.Trim(), Fqdn, StringComparison.OrdinalIgnoreCase)) shared.Add(FqdnField);
            return shared;
        }
    }

    private sealed record SameHost(Host Host, IReadOnlyList<string> Fields, bool Same);

    /// <summary>
    /// The visible host sharing a name, an IP address or an FQDN with <paramref name="identity"/> — one sharing all of them
    /// first — or null. Searched on the server within the user's scope, then compared here, never trusted. A withheld match
    /// is refused as withheld, without its id (T362).
    /// </summary>
    private static async Task<SameHost?> FindSameAsync(AgentClassificationScope classification, AgentEditServices s,
        HostIdentity identity, int? exceptId, CancellationToken ct)
    {
        var clauses = new List<string>(3);
        if (identity.Name is not null) clauses.Add("hostName==*" + HostsFilterComposer.Escape(identity.Name));
        if (identity.Ip is not null) clauses.Add("ip==" + HostsFilterComposer.Escape(identity.Ip));
        if (identity.Fqdn is not null) clauses.Add("fqdn==*" + HostsFilterComposer.Escape(identity.Fqdn));

        var candidates = new Dictionary<int, Host>();
        foreach (var clause in clauses)
        {
            var (items, _) = await s.Hosts.GetFilteredAsync(DuplicatePageSize, 1, clause, IHostsService.DefaultSort);
            foreach (var host in items ?? throw AgentToolErrors.NoAnswerError())
                if (host.Id != exceptId) candidates.TryAdd(host.Id, host);
        }

        SameHost? first = null;
        foreach (var host in candidates.Values.OrderBy(h => h.Id))
        {
            var shared = identity.Shared(host);
            if (shared.Count == 0) continue;
            await classification.EnsureVisibleAsync(AgentItemLinks.ForHost(host), edit: true, ct);
            var candidate = new SameHost(host, shared, shared.Count == identity.Count);
            if (candidate.Same) return candidate;
            first ??= candidate;
        }
        return first;
    }

    private static AgentToolException Clash(Host host, IReadOnlyList<string> fields) =>
        new(AgentToolErrors.Invalid,
            $"Host #{host.Id.ToString(CultureInfo.InvariantCulture)} already has the same {string.Join(", ", fields)}. " +
            "Nothing was written. Read it with get_host; to change that host use update_host.");

    private static AgentToolException AppearedMeanwhile() =>
        new(AgentToolErrors.Stale,
            "A host with the same name, IP address or FQDN appeared after your change was prepared (for example while it " +
            "waited for the user's approval). Nothing was written. Search again with search_hosts.");

    // ---- display ----------------------------------------------------------------------------------------------------

    private static string HostLabel(Host host) => Label(AgentWriteDisplay.Line(host.HostName ?? host.Ip));

    /// <summary>A stored name or address, one clean line for the dialog: it cannot forge a row (AgentWriteDisplay).</summary>
    private static string? Shown(string? value) => string.IsNullOrEmpty(value) ? null : AgentWriteDisplay.Line(value);

    private static string Count(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Label(string? value) => AgentResultLimits.Clip(value, AgentResultLimits.TitleLength) ?? "";
}
