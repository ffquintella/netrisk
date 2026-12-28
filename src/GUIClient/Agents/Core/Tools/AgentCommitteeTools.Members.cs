using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GUIClient.Agents.ReadTools;
using Model.DecisionCycle;

namespace GUIClient.Agents.EditTools;

/// <summary>What a member tool did, by ids only (S80 D3): no name.</summary>
/// <param name="Outcome">added, removed, or already_member (nothing written, no dialog).</param>
/// <param name="MemberCount">The committee's members now; null, as <paramref name="Version"/>, when it could not be read back.</param>
public sealed record AgentCommitteeMemberResult(string Outcome, int CommitteeId, int UserId, int? MemberCount, string? Version);

// T648 (S80): who sits on a committee. A member may vote on what the committee has open now, so the dialog names it.
public static partial class AgentCommitteeTools
{
    public const string AddMemberToolName = "add_committee_member";
    public const string RemoveMemberToolName = "remove_committee_member";

    public const string Added = "added";
    public const string Removed = "removed";
    public const string AlreadyMember = "already_member";

    private const string MemberNote =
        " The user approves every change on screen and sees the person by name; the answer carries ids only. No tool casts a vote.";

    // GET /RiskCommittees/{id} (RequireRiskmanagement), GET /Users/Listings (valid user) and PUT
    // /RiskCommittees/{id}/Members/{userId} (RequireAdminOnly).
    private static IAgentTool AddMember(AgentEditServices s, AgentWorkspaceServices w) => MemberTool(s, w, AddMemberToolName, add: true,
        "Add one person to a risk committee, as the Committees section does; for an administrator only. A member may vote on the " +
        "committee's decisions, those open now included, which the dialog names. NetRisk refuses a disabled account and the third " +
        "line. A retired committee takes no member. Someone who already sits on it is answered already_member, with nothing " +
        "written and no dialog. People come from list_risk_assignees.");

    // GET /RiskCommittees/{id} (RequireRiskmanagement) and DELETE /RiskCommittees/{id}/Members/{userId} (RequireAdminOnly).
    private static IAgentTool RemoveMember(AgentEditServices s, AgentWorkspaceServices w) => MemberTool(s, w, RemoveMemberToolName, add: false,
        "Remove one person from a risk committee, as the Committees section does; for an administrator only. The person must sit " +
        "on it now (" + ReadTool + "). They can no longer vote in it; the votes they cast stay, and they can be added again. A " +
        "retired committee is refused: its members are history.");

    private static IAgentTool MemberTool(AgentEditServices s, AgentWorkspaceServices w, string name, bool add, string description) =>
        new AgentEditTool(name, description + MemberNote, AgentWritePermissions.CommitteeDefinition,
            AgentSchema.Object(AgentSchema.Id("committee_id", "The committee."), AgentSchema.Id("user_id", "The person's user id."),
                AgentWorkspaceWrites.Version("committee", ReadTool)),
            (call, args, ct) => MemberAsync(s, w, call, args, add, ct), alwaysConfirms: true,
            resultType: typeof(AgentCommitteeMemberResult));

    private static async Task<AgentEditPlan> MemberAsync(AgentEditServices s, AgentWorkspaceServices w, AgentToolCall call,
        AgentEditArgs args, bool add, CancellationToken ct)
    {
        var id = args.Id("committee_id");
        var userId = args.Id("user_id");
        var version = args.Version();
        var committee = await CommitteeAsync(call.Classification, w, id, ct);
        if (AgentVersions.Committee(committee) != version) throw AgentEditArgs.Stale(ReadTool);
        EnsureNotRetired(committee);

        var item = new AgentItemRef(AgentItemKinds.RiskCommittee, id);
        var label = AgentRiskReviewTools.Label(committee.Name);
        var members = MembersOf(committee);
        var seat = members.FirstOrDefault(m => m.UserId == userId);
        if (add && seat is not null)
        {
            // Idempotence: a retry after a time-out, once the committee is read again, lands here.
            var already = new AgentEditPlan(item, label, Array.Empty<AgentFieldChange>(), AlreadyMember, _ => Task.FromResult<string?>(null));
            already.ReportResult(new AgentCommitteeMemberResult(AlreadyMember, id, userId, members.Count, version));
            return already;
        }
        if (!add && seat is null)
            throw new AgentToolException(AgentToolErrors.Invalid,
                $"User #{AgentWorkspaceWrites.Number(userId)} is not a member of this committee. Nothing was written; read {ReadTool} again.");
        var person = Person(userId, add
            ? ((await AgentRiskReads.AssigneesAsync(s.Users)).FirstOrDefault(p => p.Id == userId)
               ?? throw AgentToolErrors.NotFoundError("person on list_risk_assignees")).Name
            : seat!.Name);

        var open = await VisibleDecisionsAsync(call.Classification, s, w, id, ct);
        var field = (add ? AddedMemberFieldPrefix : RemovedMemberFieldPrefix) + AgentWorkspaceWrites.Number(userId);
        var changes = new List<AgentFieldChange>
        {
            add ? new(field, null, person) : new(field, person, null),
            new(VotingMembersField, AgentWorkspaceWrites.Number(members.Count),
                AgentWorkspaceWrites.Number(members.Count + (add ? 1 : -1)))
        };
        changes.AddRange(open.Rows());

        var acknowledgements = new List<string>();
        if (!add) acknowledgements.Add(AckRemoveMemberKey);
        if (open.Items.Count > 0) acknowledgements.Add(AckOpenDecisionsKey);

        AgentEditPlan? plan = null;
        plan = new AgentEditPlan(item, label, changes, add ? Added : Removed, async cancellation =>
        {
            // Everything the dialog rested on, read again under a classification view of its own: the committee with its
            // members (its version), and the decisions open before it, which are not in its version.
            var classification = AgentEntityTools.FreshClassification(call);
            if (AgentVersions.Committee(await CommitteeAsync(classification, w, id, cancellation)) != version ||
                (await VisibleDecisionsAsync(classification, s, w, id, cancellation)).Key != open.Key)
                throw AgentEditArgs.ChangedSincePrepared(ReadTool);

            RiskCommitteeDto? after;
            if (add)
                after = await AgentWorkspaceWrites.SendAsync(() => w.DecisionCycle.AddCommitteeMemberAsync(id, userId),
                    "NetRisk refused this member: the committee is retired, or the person is of the third line, which never sits on one.",
                    ReadTool, async () => await w.DecisionCycle.GetCommitteeAsync(id) is { } now && MembersOf(now).Any(m => m.UserId == userId)
                        ? now : null);
            else
            {
                await AgentWorkspaceWrites.SendAsync(() => w.DecisionCycle.RemoveCommitteeMemberAsync(id, userId),
                    "NetRisk refused to remove this member.", ReadTool);
                // The route answers nothing: the version the next write takes is read back.
                after = await AgentWorkspaceWrites.TryReadAsync<RiskCommitteeDto>(async () => await w.DecisionCycle.GetCommitteeAsync(id));
            }
            plan!.ReportResult(new AgentCommitteeMemberResult(add ? Added : Removed, id, userId, after is null ? null : MembersOf(after).Count,
                    after is null ? null : AgentVersions.Committee(after)),
                // What changed on the committee: the decisions the dialog named are as they were.
                new[] { (item, (IReadOnlyList<string>)new[] { field, VotingMembersField }) },
                item + ": " + field);
            return null;
        }, version)
        {
            SideEffectsKey = add ? AddMemberSideEffectsKey : RemoveMemberSideEffectsKey, AcknowledgementKeys = acknowledgements
        };
        return plan;
    }

    /// <summary>The committee's open decisions, refused when one is about a risk the policy withholds or cannot classify (T362).</summary>
    private static async Task<OpenDecisions> VisibleDecisionsAsync(AgentClassificationScope classification, AgentEditServices s,
        AgentWorkspaceServices w, int committeeId, CancellationToken ct)
    {
        var open = await OpenDecisionsAsync(s, w, committeeId);
        foreach (var links in open.Links) await classification.EnsureVisibleAsync(links, edit: true, ct);
        return open;
    }
}
