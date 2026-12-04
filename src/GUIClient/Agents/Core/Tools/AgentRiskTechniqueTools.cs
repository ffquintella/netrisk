using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using GUIClient.Agents.ReadTools;
using GUIClient.Tools;
using Model.Exceptions;
using Model.ExploitationSignals;
using Tools.ExploitationSignals;

namespace GUIClient.Agents.EditTools;

/// <summary>
/// M72 (T464, S62): a risk's ATT&amp;CK techniques. Reads get_risk_techniques and search_attack_techniques (untrusted-data
/// envelope); writes add_risk_techniques and unlink_risk_techniques — always confirmed, outside the write budget, ids only
/// (the name is the catalogue's), checked against <c>techniques_version</c> at prepare and at the write. The risk's own
/// <c>version</c> does not cover techniques (D3), so no write takes it; the risk is still read for existence and T362.
/// </summary>
public static class AgentRiskTechniqueTools
{
    public const string TechniquesVersionArgument = "techniques_version";
    public const string TechniqueIdsArgument = "technique_ids";

    /// <summary>Technique ids in one call.</summary>
    public const int MaxPerCall = 5;

    /// <summary>The techniques an agent may leave linked to one risk; the server's own cap is 100 (S62 D9).</summary>
    public const int MaxPerRiskForAgents = 30;

    /// <summary>The server refuses a longer catalogue query (S62 §10).</summary>
    public const int QueryMaxLength = AttackCatalogueChoices.QueryMaxLength;

    /// <summary>A catalogue entry's tactics in one answer, and the length of each (MITRE's are a few words).</summary>
    public const int MaxTactics = 20;
    public const int TacticLength = 64;

    /// <summary>
    /// One field per technique — <c>added T1059.001</c>, <c>removed T1566</c> — so a write that lands in part names exactly
    /// the links that did not (<c>written_partially</c>, <c>not_written</c>).
    /// </summary>
    public const string AddedFieldPrefix = "added ";
    public const string RemovedFieldPrefix = "removed ";

    /// <summary>The seals <see cref="AgentRiskTechnique.Seal"/> carries.</summary>
    public const string RevokedSeal = "revoked";
    public const string DeprecatedSeal = "deprecated";
    public const string OutsideCatalogueSeal = "outside_catalogue";

    public static IEnumerable<IAgentTool> Reads(AgentReadServices s)
    {
        yield return RiskTechniques(s);
        yield return SearchCatalogue(s);
    }

    public static IEnumerable<IAgentTool> Edits(AgentEditServices s)
    {
        yield return Add(s);
        yield return Unlink(s);
    }

    // ---- get_risk_techniques -----------------------------------------------------------------------------------------

    // GET /Risks and GET /ExploitationSignals/Risks/{id}/Techniques (RequireRiskmanagement), GET Attack/Status and
    // Attack/Techniques/{id} (valid user): the risk module's rule, exactly; a read, so the third line may read it.
    private static IAgentTool RiskTechniques(AgentReadServices s) => new AgentReadTool<AgentRiskTechniques>(
        "get_risk_techniques",
        "The MITRE ATT&CK techniques linked to one risk: each technique id and name, with a seal when the loaded catalogue " +
        "says it is revoked (and what replaces it), deprecated or outside the catalogue; and the risk's techniques_version, " +
        "which add_risk_techniques and unlink_risk_techniques take (the risk's 'version' does not cover its techniques).",
        AgentToolPermission.RoleOrPermission("Administrator", "riskmanagement"),
        AgentSchema.Object(AgentSchema.Id("risk_id", "The risk id.")),
        async (call, args, ct) =>
        {
            var id = args.Id("risk_id");
            // IRisksService has no single-risk read; the register list (closed included) is what get_risk reads.
            var register = await s.Risks.GetAllRisksAsync(includeClosed: true) ?? throw AgentToolErrors.NoAnswerError();
            var risk = register.FirstOrDefault(r => r.Id == id) ?? throw AgentToolErrors.NotFoundError("risk");
            await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForRisk(risk), cancellationToken: ct);

            var links = await LinksAsync(s.Signals, id);
            var status = await StatusAsync(s.Signals);
            var ordered = links.OrderBy(l => l.TechniqueId, StringComparer.Ordinal).ThenBy(l => l.Id).ToList();
            var items = new List<AgentRiskTechnique>();
            foreach (var link in ordered.Take(AgentResultLimits.MaxNestedItems))
                items.Add(await DescribeAsync(s.Signals, status, link));
            return new AgentRiskTechniques(id,
                new AgentCappedList<AgentRiskTechnique>(items, ordered.Count, ordered.Count > items.Count),
                status.Loaded, status.Loaded ? AgentReadMap.Title(status.Version) : null, AgentVersions.RiskTechniques(id, links));
        });

    /// <summary>A link as the agent reads it: the name the link holds, and the catalogue's seal when one is loaded.</summary>
    private static async Task<AgentRiskTechnique> DescribeAsync(IExploitationSignalsService signals,
        AttackCatalogueStatusDto status, AttackTechniqueDto link)
    {
        AttackCatalogueTechniqueDto? entry = null;
        // An identifier that is not one is outside any catalogue; asking for it would only be refused.
        if (status.Loaded && AttackTechniqueIds.Normalize(link.TechniqueId) is { } canonical)
            entry = await CatalogueEntryAsync(signals, canonical);
        var seal = AttackCatalogueChoices.SealFor(status.Loaded, entry, lookupFailed: false) switch
        {
            AttackTechniqueSeal.Revoked => RevokedSeal,
            AttackTechniqueSeal.Deprecated => DeprecatedSeal,
            AttackTechniqueSeal.OutsideCatalogue => OutsideCatalogueSeal,
            _ => null
        };
        return new AgentRiskTechnique(AgentReadMap.Title(link.TechniqueId) ?? "", AgentReadMap.Title(link.TechniqueName), seal,
            entry is { Revoked: true } ? AttackTechniqueIds.Normalize(entry.RevokedByTechniqueId) : null);
    }

    // ---- search_attack_techniques ------------------------------------------------------------------------------------

    // GET Attack/Status and Attack/Techniques: RequireValidUser (public MITRE data), mirrored exactly.
    private static IAgentTool SearchCatalogue(AgentReadServices s) => new AgentReadTool<AgentAttackTechniqueSearch>(
        "search_attack_techniques",
        "Search the MITRE ATT&CK catalogue NetRisk has loaded, by technique id prefix (T1059) or part of the name (at " +
        $"most {QueryMaxLength} characters), for the ids add_risk_techniques takes: id, name, tactics, whether it is a " +
        "sub-technique, revoked (with its replacement) or deprecated, and the catalogue version. Revoked techniques are " +
        "left out unless include_revoked is true. Answers catalogue_unavailable while no catalogue is loaded.",
        AgentToolPermission.SignedIn,
        AgentSchema.Object(new[]
        {
            AgentSchema.Text("query", QueryMaxLength, "A technique id prefix or part of its name; no control characters."),
            AgentSchema.Flag("include_revoked", "Include techniques MITRE revoked (default false).")
        }.Concat(AgentSchema.Paging()).ToArray()),
        async (_, args, _) =>
        {
            var query = args.Text("query", QueryMaxLength);
            // The server refuses these too (AttackStixReader.IsAcceptableName): refused here, before any request.
            if (query is not null && query.EnumerateRunes().Any(r => Rune.IsControl(r) || AgentJson.IsUnsafe(r.Value)))
                throw new AgentToolException(AgentToolErrors.Invalid,
                    "Argument 'query' contains control, invisible or look-alike characters.");
            var includeRevoked = args.Flag("include_revoked", false);
            var (page, pageSize) = args.Paging();

            var status = await StatusAsync(s.Signals);
            if (!status.Loaded) throw CatalogueUnavailable(write: false);
            var answer = await s.Signals.SearchAttackTechniquesAsync(query, includeRevoked, page, pageSize)
                         ?? throw AgentToolErrors.NoAnswerError();
            var items = (answer.Items ?? new List<AttackCatalogueTechniqueDto>()).Take(pageSize).Select(Entry).ToList();
            var total = Math.Max(answer.TotalCount, items.Count);
            return new AgentAttackTechniqueSearch(AgentReadMap.Title(status.Version),
                new AgentPage<AgentAttackTechnique>(items, total, page, pageSize, (long)page * pageSize < total));
        });

    private static AgentAttackTechnique Entry(AttackCatalogueTechniqueDto e) => new(
        AgentReadMap.Title(e.TechniqueId) ?? "", AgentReadMap.Title(e.Name) ?? "",
        (e.Tactics ?? new List<string>()).Take(MaxTactics)
            .Select(t => AgentResultLimits.Clip(t, TacticLength) ?? "").ToList(),
        e.IsSubtechnique, e.Revoked, e.Deprecated, e.Revoked ? AttackTechniqueIds.Normalize(e.RevokedByTechniqueId) : null);

    // ---- add_risk_techniques -----------------------------------------------------------------------------------------

    private static readonly (string, JsonObject, bool) TechniquesVersion =
        (TechniquesVersionArgument, new JsonObject
        {
            ["type"] = "string", ["maxLength"] = AgentEditLimits.VersionLength,
            ["description"] = "The risk's 'techniques_version' from get_risk_techniques (not the risk's 'version'). A " +
                              "stale one is refused: read again."
        }, true);

    private static (string, JsonObject, bool) TechniqueIds(string description) =>
        (TechniqueIdsArgument, new JsonObject
        {
            ["type"] = "array", ["minItems"] = 1, ["maxItems"] = MaxPerCall,
            ["items"] = new JsonObject
            {
                ["type"] = "string", ["maxLength"] = AttackTechniqueIds.MaxLength, ["pattern"] = "^T[0-9]{4}(\\.[0-9]{3})?$"
            },
            ["description"] = description
        }, true);

    private static IAgentTool Add(AgentEditServices s) => new AgentEditTool("add_risk_techniques",
        "Link 1 to 5 MITRE ATT&CK techniques to one risk, by technique id only (T1234 or T1234.567, from " +
        "search_attack_techniques): the name is the loaded catalogue's and is never sent. Refused, with nothing written " +
        "and no dialog, while no catalogue is loaded (catalogue_unavailable), for an id outside it (unknown_technique), a " +
        "revoked one (revoked_technique, naming its replacement), one already linked, or past " +
        $"{MaxPerRiskForAgents} techniques on the risk (too_many_techniques). The user approves every change on screen. " +
        "Takes the techniques_version from get_risk_techniques; the answer's version is the new techniques_version.",
        AgentWritePermissions.RiskTechniques,
        AgentSchema.Object(AgentSchema.Id("risk_id", "The risk id."), TechniquesVersion,
            TechniqueIds($"The technique ids to link, 1 to {MaxPerCall}, each once.")),
        async (call, args, ct) =>
        {
            var id = args.Id("risk_id");
            var version = args.Version(TechniquesVersionArgument);
            var requested = TechniqueIdsOf(args);

            var risk = await VisibleRiskAsync(call, s, id, ct);
            var links = await LinksAsync(s.Signals, id);
            if (AgentVersions.RiskTechniques(id, links) != version) throw AgentEditArgs.Stale("get_risk_techniques");
            // Without a catalogue the server would store the id unchecked with no name: the agent never adds one then.
            var status = await StatusAsync(s.Signals);
            if (!status.Loaded) throw CatalogueUnavailable(write: true);

            var linked = links.Select(l => AttackTechniqueIds.Normalize(l.TechniqueId) ?? l.TechniqueId)
                .ToHashSet(StringComparer.Ordinal);
            if (requested.FirstOrDefault(linked.Contains) is { } already)
                throw new AgentToolException(AgentToolErrors.Invalid,
                    $"{already} is already linked to this risk. Nothing was written.");
            if (links.Count + requested.Count > MaxPerRiskForAgents)
                throw new AgentToolException(AgentToolErrors.TooManyTechniques,
                    $"An agent links at most {MaxPerRiskForAgents} techniques to one risk; this one has " +
                    $"{links.Count.ToString(CultureInfo.InvariantCulture)}. Nothing was written; ask the user.");

            // The server's rule for a loaded catalogue (S62 §8), checked first so the user is never asked to approve what
            // it would refuse: an id outside it, or a revoked one. A deprecated one is a legitimate link.
            var changes = new List<AgentFieldChange>();
            foreach (var technique in requested)
            {
                var entry = await CatalogueEntryAsync(s.Signals, technique) ?? throw UnknownTechnique(technique);
                if (entry.Revoked) throw RevokedTechnique(technique, entry.RevokedByTechniqueId);
                changes.Add(new AgentFieldChange(AddedFieldPrefix + technique, null,
                    Label(technique, entry.Name, Clean(entry.AttackVersion) ?? Clean(status.Version),
                        entry.Deprecated ? DeprecatedSeal : null)));
            }

            AgentEditPlan? plan = null;
            plan = new AgentEditPlan(new AgentItemRef(AgentItemKinds.Risk, id), Title(risk.Subject), changes, "updated",
                async _ =>
                {
                    // Review M63 #2: the user may have taken a while; the links must be as the plan saw them.
                    await UnchangedSinceAsync(s, id, version);
                    // Ids only: with a catalogue loaded the server stores the catalogue's name, whatever a caller sends.
                    await WriteEachAsync(plan!, requested.Select(technique => (AddedFieldPrefix + technique,
                        (Func<Task>)(() => s.Signals.AddRiskTechniqueAsync(id,
                            new AttackTechniqueRequest { TechniqueId = technique, TechniqueName = null })))).ToList());
                    return await TryTechniquesVersionAsync(s, id);
                }, version) { MovesVersion = false }; // a link is not the risk's record: an open form's copy stays current
            return plan;
        }, alwaysConfirms: true);

    // ---- unlink_risk_techniques --------------------------------------------------------------------------------------

    private static IAgentTool Unlink(AgentEditServices s) => new AgentEditTool("unlink_risk_techniques",
        "Remove 1 to 5 MITRE ATT&CK technique links from one risk, by technique id; each must be linked to it now " +
        "(get_risk_techniques). Only the link goes: the technique stays in the catalogue and can be linked again. The " +
        "user approves every change on screen. Takes the techniques_version from get_risk_techniques; the answer's " +
        "version is the new techniques_version.",
        AgentWritePermissions.RiskTechniques,
        AgentSchema.Object(AgentSchema.Id("risk_id", "The risk id."), TechniquesVersion,
            TechniqueIds($"The technique ids to unlink, 1 to {MaxPerCall}, each once.")),
        async (call, args, ct) =>
        {
            var id = args.Id("risk_id");
            var version = args.Version(TechniquesVersionArgument);
            var requested = TechniqueIdsOf(args);

            var risk = await VisibleRiskAsync(call, s, id, ct);
            var links = await LinksAsync(s.Signals, id);
            if (AgentVersions.RiskTechniques(id, links) != version) throw AgentEditArgs.Stale("get_risk_techniques");
            var byTechnique = ByTechnique(links);
            if (requested.FirstOrDefault(t => !byTechnique.ContainsKey(t)) is { } missing)
                throw new AgentToolException(AgentToolErrors.Invalid,
                    $"{missing} is not linked to this risk. Nothing was written; read get_risk_techniques again.");

            var status = await StatusAsync(s.Signals);
            var changes = new List<AgentFieldChange>();
            foreach (var technique in requested)
                changes.Add(new AgentFieldChange(RemovedFieldPrefix + technique,
                    await RemovalLabelAsync(s.Signals, status, technique, byTechnique[technique].TechniqueName), null));

            AgentEditPlan? plan = null;
            plan = new AgentEditPlan(new AgentItemRef(AgentItemKinds.Risk, id), Title(risk.Subject), changes, "updated",
                async _ =>
                {
                    // The version proved the (association, technique) pairs unmoved, so each association is the one shown.
                    var fresh = ByTechnique(await UnchangedSinceAsync(s, id, version));
                    await WriteEachAsync(plan!, requested.Select(technique => (RemovedFieldPrefix + technique,
                        (Func<Task>)(() => s.Signals.DeleteRiskTechniqueAsync(id, fresh[technique].Id)))).ToList());
                    return await TryTechniquesVersionAsync(s, id);
                }, version) { MovesVersion = false };
            return plan;
        }, alwaysConfirms: true);

    /// <summary>What the dialog shows for a link that goes: the catalogue's name and version when it knows the technique.</summary>
    private static async Task<string> RemovalLabelAsync(IExploitationSignalsService signals, AttackCatalogueStatusDto status,
        string technique, string? linkedName)
    {
        if (!status.Loaded) return Label(technique, linkedName, null, null);
        try
        {
            return await CatalogueEntryAsync(signals, technique) is { } entry
                ? Label(technique, entry.Name, Clean(entry.AttackVersion) ?? Clean(status.Version),
                    entry.Revoked ? RevokedSeal : entry.Deprecated ? DeprecatedSeal : null)
                : Label(technique, linkedName, null, "outside the catalogue");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Label(technique, linkedName, null, null); // the label only; the change does not depend on it
        }
    }

    // ---- shared ------------------------------------------------------------------------------------------------------

    /// <summary>The technique ids the agent sent: 1 to 5, each a MITRE technique id (canonical, upper case), each once.</summary>
    private static List<string> TechniqueIdsOf(AgentEditArgs args)
    {
        var raw = args.Strings(TechniqueIdsArgument, 1, MaxPerCall, AttackTechniqueIds.MaxLength);
        var ids = new List<string>(raw.Count);
        for (var i = 0; i < raw.Count; i++)
        {
            // The refusal names the position, never the agent's text; a valid id is canonical and safe to name.
            var id = AttackTechniqueIds.Normalize(raw[i])
                     ?? throw Invalid(TechniqueIdsArgument,
                         $"item {i + 1} is not a MITRE ATT&CK technique id (T1234 or T1234.567)");
            if (ids.Contains(id, StringComparer.Ordinal))
                throw Invalid(TechniqueIdsArgument, $"names {id} more than once: send each technique once");
            ids.Add(id);
        }
        return ids;
    }

    /// <summary>The risk from the register (closed included), refused when withheld (T362).</summary>
    private static async Task<Risk> VisibleRiskAsync(AgentToolCall call, AgentEditServices s, int id, CancellationToken ct)
    {
        var register = await s.Risks.GetAllRisksAsync(includeClosed: true) ?? throw AgentToolErrors.NoAnswerError();
        var risk = register.FirstOrDefault(r => r.Id == id) ?? throw AgentToolErrors.NotFoundError("risk");
        await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForRisk(risk), edit: true, ct);
        return risk;
    }

    private static async Task<List<AttackTechniqueDto>> LinksAsync(IExploitationSignalsService signals, int riskId) =>
        await signals.GetRiskTechniquesAsync(riskId) ?? throw AgentToolErrors.NoAnswerError();

    private static async Task<AttackCatalogueStatusDto> StatusAsync(IExploitationSignalsService signals) =>
        await signals.GetAttackCatalogueStatusAsync() ?? throw AgentToolErrors.NoAnswerError();

    /// <summary>The catalogue's entry for <paramref name="technique"/>; null when the catalogue does not hold it (404).</summary>
    private static async Task<AttackCatalogueTechniqueDto?> CatalogueEntryAsync(IExploitationSignalsService signals,
        string technique)
    {
        try
        {
            return await signals.GetAttackTechniqueAsync(technique);
        }
        catch (Exception ex) when (ex is not OperationCanceledException &&
                                   AgentToolErrors.From(ex).Status == AgentToolErrors.NotFound)
        {
            return null;
        }
    }

    private static Dictionary<string, AttackTechniqueDto> ByTechnique(IEnumerable<AttackTechniqueDto> links) =>
        links.GroupBy(l => AttackTechniqueIds.Normalize(l.TechniqueId) ?? l.TechniqueId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.OrderBy(l => l.Id).First(), StringComparer.Ordinal);

    /// <summary>The links read again at the write, refused when the techniques_version moved since the plan was made.</summary>
    private static async Task<List<AttackTechniqueDto>> UnchangedSinceAsync(AgentEditServices s, int id, string version)
    {
        var links = await LinksAsync(s.Signals, id);
        if (AgentVersions.RiskTechniques(id, links) != version)
            throw AgentEditArgs.ChangedSincePrepared("get_risk_techniques");
        return links;
    }

    /// <summary>
    /// One call per technique, in the order sent; the server has no transaction across them. A later failure after an
    /// earlier landing names what did not land (written_partially), never "nothing was written". A first failure landed
    /// nothing: a catalogue refusal becomes a fixed refusal (never the server's sentence), anything else a clean error.
    /// </summary>
    private static async Task WriteEachAsync(AgentEditPlan plan, IReadOnlyList<(string Field, Func<Task> Write)> steps)
    {
        for (var i = 0; i < steps.Count; i++)
        {
            try
            {
                await steps[i].Write();
            }
            catch (AttackTechniqueRejectedException rejected) when (i == 0)
            {
                throw Refusal(rejected);
            }
            catch (Exception) when (i > 0)
            {
                // The REST service has logged the failure.
                plan.ReportNotWritten(steps.Skip(i).Select(step => step.Field));
                return;
            }
        }
    }

    /// <summary>The server's catalogue refusal as a fixed status and sentence, naming only validated identifiers.</summary>
    private static AgentToolException Refusal(AttackTechniqueRejectedException rejected)
    {
        var technique = AttackTechniqueIds.Normalize(rejected.TechniqueId) ?? "This technique";
        return rejected.Code switch
        {
            AttackTechniqueRejectedException.UnknownTechnique => UnknownTechnique(technique),
            AttackTechniqueRejectedException.RevokedTechnique => RevokedTechnique(technique, rejected.ReplacementTechniqueId),
            AttackTechniqueRejectedException.TooManyTechniques => new AgentToolException(AgentToolErrors.TooManyTechniques,
                $"The risk holds the most techniques NetRisk allows ({AttackTechniqueIds.MaxPerRisk}). Nothing was written."),
            _ => new AgentToolException(AgentToolErrors.Invalid,
                "The NetRisk server did not accept this technique. Nothing was written.")
        };
    }

    private static AgentToolException UnknownTechnique(string technique) => new(AgentToolErrors.UnknownTechnique,
        $"{technique} is not in the MITRE ATT&CK catalogue NetRisk has loaded. Nothing was written; find the id with " +
        "search_attack_techniques.");

    private static AgentToolException RevokedTechnique(string technique, string? replacement) =>
        new(AgentToolErrors.RevokedTechnique, AttackTechniqueIds.Normalize(replacement) is { } next
            ? $"{technique} was revoked by MITRE ATT&CK; its replacement is {next}. Nothing was written."
            : $"{technique} was revoked by MITRE ATT&CK, with no replacement named. Nothing was written.");

    private static AgentToolException CatalogueUnavailable(bool write) => new(AgentToolErrors.CatalogueUnavailable, write
        ? "No MITRE ATT&CK catalogue is loaded in NetRisk, so an agent cannot link a technique: its id could not be " +
          "checked. Nothing was written; the user can link it on the risk screen."
        : "No MITRE ATT&CK catalogue is loaded in NetRisk yet, so there is nothing to search. Nothing was returned.");

    /// <summary>The links' techniques_version after the write; null (not a failure) when the read-back itself fails.</summary>
    private static async Task<string?> TryTechniquesVersionAsync(AgentEditServices s, int id)
    {
        try
        {
            return AgentVersions.RiskTechniques(id, await LinksAsync(s.Signals, id));
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// "T1059.001 PowerShell (catalogue v17.1, deprecated)": how the dialog names a technique (spec D4). Name and version
    /// are third-party text; the dispatcher cleans every line through AgentWriteDisplay before the user sees it.
    /// </summary>
    private static string Label(string technique, string? name, string? catalogueVersion, string? note)
    {
        var text = Title(name) is { Length: > 0 } n ? technique + " " + n : technique;
        var tags = new List<string>();
        if (catalogueVersion is not null) tags.Add("catalogue v" + catalogueVersion);
        if (note is not null) tags.Add(note);
        return tags.Count == 0 ? text : text + " (" + string.Join(", ", tags) + ")";
    }

    /// <summary>A catalogue version for the label: trimmed, without a leading "v", short; null when there is none.</summary>
    private static string? Clean(string? version)
    {
        var text = version?.Trim().TrimStart('v', 'V').Trim();
        return string.IsNullOrEmpty(text) ? null : AgentResultLimits.Clip(text, 32);
    }

    private static string Title(string? value) => AgentResultLimits.Clip(value, AgentResultLimits.TitleLength) ?? "";

    private static AgentToolException Invalid(string argument, string problem) =>
        new(AgentToolErrors.Invalid, $"Argument '{argument}' {problem}. Nothing was written.");
}
