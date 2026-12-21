using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using DAL.Entities;
using GUIClient.Agents.ReadTools;

namespace GUIClient.Agents.EditTools;

/// <summary>One pair of a risk-link batch's answer, by position and ids only (S76 D9): no title, no subject.</summary>
/// <param name="Status">linked or unlinked (written), already_linked or not_linked (nothing to write), failed, not_attempted.</param>
public sealed record AgentRiskLinkBatchItem(int Position, int FindingId, int RiskId, string Status);

/// <summary>The answer of <c>link_risks_to_findings</c> and <c>unlink_risks_from_findings</c> (T668): outcome, counts, every pair.</summary>
/// <param name="Outcome">linked or unlinked; already_linked or not_linked (nothing to write, no dialog); or *_partially.</param>
/// <param name="FailedStatus">The failed pair's error status, when one failed.</param>
/// <param name="Message">NetRisk's own sentence about a partial write; never a server's text.</param>
public sealed record AgentRiskLinkBatchResult(string Outcome, int Requested, int Written, int Unchanged, int NotAttempted,
    IReadOnlyList<AgentRiskLinkBatchItem> Items, string? FailedStatus = null, string? Message = null);

/// <summary>
/// T668 (S80): link_risk_to_finding and unlink_risk_from_finding for 1 to 50 (finding, risk) pairs under one approval —
/// one risk for many findings is the same risk id in several pairs. Same permission, same reads and the same one answer
/// for a risk this user cannot see as the single tools; one failing pair refuses the whole call before any dialog. After
/// the approval every finding and risk is read again before the first write; the writes stop at the first failure.
/// </summary>
public static partial class AgentRiskLinkTools
{
    public const string LinkFindingsToolName = "link_risks_to_findings";
    public const string UnlinkFindingsToolName = "unlink_risks_from_findings";

    /// <summary>A pair the batch unlink finds not linked: listed and skipped, so a batch that stopped midway can be resent.</summary>
    public const string NotLinked = "not_linked";

    public const string AlreadyLinkedRow = "already linked: nothing written";
    public const string NotLinkedRow = "not linked: nothing written";

    public static IReadOnlyList<string> BatchToolNames { get; } = new[] { LinkFindingsToolName, UnlinkFindingsToolName };

    public static IEnumerable<IAgentTool> BatchEdits(AgentEditServices s)
    {
        yield return FindingBatch(s, LinkFindingsToolName, link: true,
            "Link existing risks to findings (vulnerabilities) in one approval: up to " + AgentFindingBatchTools.MaxItemsPerCall +
            " (finding_id, risk_id) pairs — link_risk_to_finding for several pairs; one risk for many findings is the same " +
            "risk_id in several pairs. Each finding's other risks stay as they are. A pair already linked is listed as " +
            "already_linked and not written; when every pair is, nothing is asked.");
        yield return FindingBatch(s, UnlinkFindingsToolName, link: false,
            "Remove up to " + AgentFindingBatchTools.MaxItemsPerCall + " risk-to-finding links in one approval — " +
            "unlink_risk_from_finding for several pairs (get_finding's risk_ids). Only the links go: the findings and the " +
            "risks stay, and a link can be made again. A pair that is not linked now is listed as not_linked and not " +
            "written, unlike unlink_risk_from_finding, so a batch that stopped midway can be sent again.");
    }

    private const string BatchNote =
        " Every pair is checked before the user is asked: a malformed pair, a pair named twice, or a finding or risk that is " +
        "missing, outside this user's scope or withheld refuses the whole call with the pair's position, and nothing is " +
        "written; a risk this user cannot see gets one answer, missing or out of scope. The user approves the whole batch " +
        "on one screen, findings by title and risks by subject; the answer lists every pair by position with ids and " +
        "statuses only. The writes go in your order and stop at the first failure: earlier pairs stand (the answer says " +
        "*_partially) and later ones were not attempted.";

    private static JsonObject PairSchema() => AgentSchema.Object(
        AgentSchema.Id("finding_id", "The finding (vulnerability) id."), AgentSchema.Id("risk_id", "The risk id."));

    private static IAgentTool FindingBatch(AgentEditServices s, string name, bool link, string description) =>
        new AgentEditTool(name, description + BatchNote, AgentWritePermissions.FindingRiskLink,
            AgentFindingBatchTools.Items(PairSchema(), "(finding, risk) pairs, each pair once", "links"),
            (call, args, ct) => FindingBatchAsync(s, call, args, name, link, ct),
            alwaysConfirms: true, resultType: typeof(AgentRiskLinkBatchResult));

    /// <summary>One pair once checked: the link as read, whether approving writes it, and its dialog rows.</summary>
    private sealed record PlannedPair(int Position, int FindingId, int RiskId, bool IsLinked, bool Writes,
        IReadOnlyList<AgentFieldChange> Rows);

    private static async Task<AgentEditPlan> FindingBatchAsync(AgentEditServices s, AgentToolCall call, AgentEditArgs args,
        string name, bool link, CancellationToken ct)
    {
        const string list = "links";
        var raw = args.Objects(list, 1, AgentFindingBatchTools.MaxItemsPerCall, PairSchema());
        var pairs = raw.Select((pair, i) => AgentFindingBatchTools.AtItem(i + 1,
            () => (Position: i + 1, FindingId: pair.Id("finding_id"), RiskId: pair.Id("risk_id")), list)).ToList();
        foreach (var twice in pairs.GroupBy(p => (p.FindingId, p.RiskId)).Where(g => g.Count() > 1))
            throw new AgentToolException(AgentToolErrors.RefusedByRule,
                $"Items {string.Join(" and ", twice.Select(p => Number(p.Position)))} both name finding " +
                $"#{Number(twice.Key.FindingId)} and risk #{Number(twice.Key.RiskId)}; send each pair once. Nothing was written.");

        // Each finding once, refused when withheld (T362) before its links are compared; then the risk register once.
        var findings = new Dictionary<int, (Vulnerability Finding, string Version)>();
        foreach (var pair in pairs)
        {
            if (findings.ContainsKey(pair.FindingId)) continue;
            var finding = await AgentFindingBatchTools.AtItemAsync(pair.Position, async () =>
            {
                var read = await FreshFinding(s, pair.FindingId);
                await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForFinding(read), edit: true, ct);
                return read;
            }, ct, list);
            findings[pair.FindingId] = (finding, AgentVersions.Finding(finding));
        }
        var risks = await RisksAsync(call.Classification, s, pairs.Select(p => (p.Position, p.RiskId)), ct);

        var planned = pairs.Select(pair =>
        {
            var finding = findings[pair.FindingId].Finding;
            var risk = risks[pair.RiskId].Risk;
            var isLinked = IsLinked(finding, pair.RiskId);
            var writes = link != isLinked;
            var row = AgentFindingBatchTools.Row(pair.Position, Field(null, link, pair.RiskId));
            return new PlannedPair(pair.Position, pair.FindingId, pair.RiskId, isLinked, writes, new[]
            {
                AgentFindingBatchTools.FindingLine(pair.Position, finding),
                writes ? Change(row, link, risk)
                    : new AgentFieldChange(row, null, (link ? AlreadyLinkedRow : NotLinkedRow) + " — " + RiskLabel(risk))
            });
        }).ToList();

        var skipped = link ? AlreadyLinked : NotLinked;
        var item = AgentFindingBatchTools.BatchItem(AgentItemKinds.Finding);
        var label = Number(planned.Count);
        if (planned.All(p => !p.Writes))
        {
            // S76 D6: nothing to write and nothing to ask; the agent can already read every link.
            var unchanged = new AgentEditPlan(item, label, Array.Empty<AgentFieldChange>(), skipped,
                _ => throw new InvalidOperationException("Nothing to write."));
            unchanged.ReportResult(new AgentRiskLinkBatchResult(skipped, planned.Count, 0, planned.Count, 0,
                planned.Select(p => new AgentRiskLinkBatchItem(p.Position, p.FindingId, p.RiskId, skipped)).ToList()));
            return unchanged;
        }

        var outcome = link ? Linked : Unlinked;
        AgentEditPlan? plan = null;
        plan = new AgentEditPlan(item, label, planned.SelectMany(p => p.Rows).ToList(), outcome, async cancellation =>
        {
            // S76 D5: every finding written to and every risk as the dialog showed them, none classified meanwhile — all
            // before the first write, never between.
            var classification = AgentEntityTools.FreshClassification(call);
            var writing = planned.Where(p => p.Writes).ToList();
            foreach (var findingId in writing.Select(p => p.FindingId).Distinct())
            {
                var fresh = await FreshFinding(s, findingId);
                if (AgentVersions.Finding(fresh) != findings[findingId].Version ||
                    planned.Where(p => p.FindingId == findingId).Any(p => IsLinked(fresh, p.RiskId) != p.IsLinked))
                    throw AgentEditArgs.ChangedSincePrepared("get_finding");
                await classification.EnsureVisibleAsync(AgentItemLinks.ForFinding(fresh), edit: true, cancellation);
            }
            await RisksUnchangedAsync(classification, s,
                writing.Select(p => p.RiskId).Distinct().ToDictionary(id => id, id => risks[id].Version), cancellation);

            var run = await AgentBatchWrites.InOrderAsync(writing.Select(p => new AgentBatchStep(p.Position, async () =>
            {
                await RefusedAsNoRisk(p.RiskId, () => link
                    ? s.Findings.LinkRiskAsync(p.FindingId, p.RiskId)
                    : s.Findings.UnlinkRiskAsync(p.FindingId, p.RiskId));
                return null;
            })).ToList(), list, "findings");

            var items = planned.Select(p => new AgentRiskLinkBatchItem(p.Position, p.FindingId, p.RiskId,
                p.Writes ? run.StatusOf(p.Position, outcome) : skipped)).ToList();
            var written = planned.Where(p => run.Written.ContainsKey(p.Position)).ToList();
            var result = new AgentRiskLinkBatchResult(run.Failure is null ? outcome : outcome + AgentFindingBatchTools.PartiallySuffix,
                planned.Count, written.Count, items.Count(i => i.Status == skipped),
                items.Count(i => i.Status == AgentFindingBatchTools.NotAttempted), items, run.Failure?.Status, run.Message);
            plan!.ReportResult(result,
                written.Select(p => (new AgentItemRef(AgentItemKinds.Finding, p.FindingId),
                    (IReadOnlyList<string>)new[] { Field(null, link, p.RiskId) })).ToList(),
                $"{name}: {written.Count} of {planned.Count} link(s) written" +
                (written.Count > 0
                    ? " (" + string.Join(",", written.Select(p => $"finding {Number(p.FindingId)} risk {Number(p.RiskId)}")) + ")"
                    : "") + $", outcome {result.Outcome}");
            return null;
        })
        {
            // D10: the finding editor sends its whole risk list back on save, so a copy read before these links is stale.
            MovesVersion = true,
            SideEffectsKey = link ? LinkFindingSideEffectsKey : UnlinkFindingSideEffectsKey
        };
        return plan;
    }

    /// <summary>Each risk once, from one read of the register (closed included); missing and out of scope get one answer (D7).</summary>
    private static async Task<Dictionary<int, (Risk Risk, string Version)>> RisksAsync(AgentClassificationScope classification,
        AgentEditServices s, IEnumerable<(int Position, int RiskId)> pairs, CancellationToken ct)
    {
        var register = await s.Risks.GetAllRisksAsync(includeClosed: true) ?? throw AgentToolErrors.NoAnswerError();
        var risks = new Dictionary<int, (Risk Risk, string Version)>();
        foreach (var (position, riskId) in pairs)
        {
            if (risks.ContainsKey(riskId)) continue;
            var risk = register.FirstOrDefault(r => r.Id == riskId)
                       ?? throw AgentFindingBatchTools.AtItem(position, new AgentToolException(AgentToolErrors.NotFound, NoRisk(riskId)), "links");
            risks[riskId] = await AgentFindingBatchTools.AtItemAsync(position, async () =>
            {
                await classification.EnsureVisibleAsync(AgentItemLinks.ForRisk(risk), edit: true, ct);
                return (risk, await AgentRiskReads.VersionAsync(s.Risks, risk));
            }, ct, "links");
        }
        return risks;
    }

    /// <summary>The risks read again after the approval, the register once: renamed, moved or gone is stale; classified, withheld.</summary>
    private static async Task RisksUnchangedAsync(AgentClassificationScope classification, AgentEditServices s,
        IReadOnlyDictionary<int, string> versions, CancellationToken ct)
    {
        var register = await s.Risks.GetAllRisksAsync(includeClosed: true) ?? throw AgentToolErrors.NoAnswerError();
        foreach (var (riskId, version) in versions)
        {
            var fresh = register.FirstOrDefault(r => r.Id == riskId) ?? throw AgentEditArgs.ChangedSincePrepared("get_finding");
            if (await AgentRiskReads.VersionAsync(s.Risks, fresh) != version) throw AgentEditArgs.ChangedSincePrepared("get_finding");
            await classification.EnsureVisibleAsync(AgentItemLinks.ForRisk(fresh), edit: true, ct);
        }
    }

    /// <summary>The risk as the dialog shows it — “Subject” (#id), one clean line (D9).</summary>
    private static string RiskLabel(Risk risk) => AgentEntityResponsibleTools.Quoted(risk.Subject) + " (#" + Number(risk.Id) + ")";
}
