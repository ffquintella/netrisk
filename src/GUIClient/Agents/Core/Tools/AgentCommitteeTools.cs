using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using GUIClient.Agents.ReadTools;
using Model.DecisionCycle;

namespace GUIClient.Agents.EditTools;

/// <summary>
/// T647, T648 (S80 D1, D4, D5, D8): the Committees section's writes, an administrator's as its routes ask. The section has no
/// delete: retiring is it. A committee accepts risks by vote, and a vote is an approval, so no tool here casts one, and none
/// opens or withdraws a decision (S80 O5): a retirement that would withdraw one is refused before the user is asked.
/// </summary>
public static partial class AgentCommitteeTools
{
    public const string CreateToolName = "create_committee";
    public const string UpdateToolName = "update_committee";
    public const string RetireToolName = "retire_committee";
    private const string ReadTool = "get_committee";

    public const string NameField = "name";
    public const string MandateField = "mandate";
    public const string EntityField = "entity";
    public const string RequiredApprovalsField = "required_approvals";
    public const string VotingMembersField = "voting_members";

    /// <summary>The rows naming a member a retired committee had, one who joins or leaves, and a decision open now: "member #5".</summary>
    public const string MemberFieldPrefix = "member #";
    public const string AddedMemberFieldPrefix = "added member #";
    public const string RemovedMemberFieldPrefix = "removed member #";
    public const string OpenDecisionFieldPrefix = "open decision #";

    public static IReadOnlyList<string> Fields { get; } = new[]
    {
        NameField, MandateField, EntityField, RequiredApprovalsField, VotingMembersField
    };

    public static IReadOnlyList<string> FieldPrefixes { get; } = new[]
    {
        MemberFieldPrefix, AddedMemberFieldPrefix, RemovedMemberFieldPrefix, OpenDecisionFieldPrefix
    };

    /// <summary>Dialog lines and boxes (three <c>Localization*.resx</c>).</summary>
    public const string CreateSideEffectsKey = "AgentCreateCommitteeSideEffectsMSG";
    public const string UpdateSideEffectsKey = "AgentUpdateCommitteeSideEffectsMSG";
    public const string RetireSideEffectsKey = "AgentRetireCommitteeSideEffectsMSG";
    public const string AddMemberSideEffectsKey = "AgentAddCommitteeMemberSideEffectsMSG";
    public const string RemoveMemberSideEffectsKey = "AgentRemoveCommitteeMemberSideEffectsMSG";
    public const string AckFewerApprovalsKey = "AgentAckCommitteeFewerApprovalsMSG";
    public const string AckRetirePermanentKey = "AgentAckRetireCommitteePermanentMSG";
    public const string AckRetireMembersKey = "AgentAckRetireCommitteeMembersMSG";
    public const string AckRemoveMemberKey = "AgentAckRemoveCommitteeMemberMSG";
    public const string AckOpenDecisionsKey = "AgentAckCommitteeOpenDecisionsMSG";

    public static IReadOnlyList<string> DialogKeys { get; } = new[]
    {
        CreateSideEffectsKey, UpdateSideEffectsKey, RetireSideEffectsKey, AddMemberSideEffectsKey, RemoveMemberSideEffectsKey,
        AckFewerApprovalsKey, AckRetirePermanentKey, AckRetireMembersKey, AckRemoveMemberKey, AckOpenDecisionsKey
    };

    public static IEnumerable<IAgentTool> Edits(AgentEditServices s)
    {
        if (s.Workspace is not { } w) yield break;
        yield return Create(s, w);
        yield return Update(s, w);
        yield return Retire(s, w);
        yield return AddMember(s, w);
        yield return RemoveMember(s, w);
    }

    // ---- the definition's arguments ----------------------------------------------------------------------------------

    private static (string, JsonObject, bool)[] Definition(bool creating) => new[]
    {
        AgentWorkspaceWrites.Text(NameField, DecisionCycleLimits.MaxCommitteeNameLength, "The committee's name, one line.", creating),
        AgentSchema.Int(RequiredApprovalsField, DecisionCycleLimits.MinRequiredApprovals, DecisionCycleLimits.MaxRequiredApprovals,
            "How many members must approve a risk for the committee to accept it.") with { Item3 = creating },
        AgentWorkspaceWrites.Text(MandateField, DecisionCycleLimits.MaxMandateLength, "The act that constituted it and what it may decide."),
        AgentSchema.OptionalId("entity_id", "The entity it belongs to; it then decides only that entity's risks" +
                                            (creating ? ". Left out: the whole organization's, which may decide any risk." : "."))
    };

    /// <summary>The fields an agent sent, screened; null for one left out.</summary>
    private sealed record Sent(string? Name, string? Mandate, int? RequiredApprovals, int? EntityId)
    {
        public static readonly Sent Nothing = new(null, null, null, null);

        public static Sent Of(AgentEditArgs a, bool creating)
        {
            var name = a.Text(NameField, DecisionCycleLimits.MaxCommitteeNameLength, required: creating);
            if (name is not null && name.IndexOfAny(['\n', '\r']) >= 0) throw AgentRiskReviewTools.Invalid(NameField, "must be one line");
            var approvals = a.OptionalInt(RequiredApprovalsField, DecisionCycleLimits.MinRequiredApprovals,
                DecisionCycleLimits.MaxRequiredApprovals);
            if (approvals is null && creating) throw AgentWorkspaceWrites.Required(RequiredApprovalsField);
            return new Sent(name, a.Text(MandateField, DecisionCycleLimits.MaxMandateLength), approvals, a.OptionalId("entity_id"));
        }
    }

    /// <summary>The definition's rows: every field when <paramref name="before"/> is null, else only what changes.</summary>
    private static async Task<List<AgentFieldChange>> DefinitionRowsAsync(AgentToolCall call, AgentEditServices s,
        RiskCommitteeDto? before, RiskCommitteeRequest after, CancellationToken ct)
    {
        var rows = new List<AgentFieldChange>();
        void Row(string field, string? was, string? becomes)
        {
            if (becomes is not null && !string.Equals(was, becomes, StringComparison.Ordinal))
                rows.Add(new AgentFieldChange(field, was, becomes));
        }

        Row(NameField, before?.Name, after.Name);
        Row(MandateField, before?.Mandate, after.Mandate);
        Row(RequiredApprovalsField, before is null ? null : AgentWorkspaceWrites.Number(before.RequiredApprovals),
            AgentWorkspaceWrites.Number(after.RequiredApprovals!.Value));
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

    // ---- create_committee ------------------------------------------------------------------------------------------

    // GET and POST /RiskCommittees (RequireRiskmanagement; RequireAdminOnly).
    private static IAgentTool Create(AgentEditServices s, AgentWorkspaceServices w) => new AgentEditTool(CreateToolName,
        "Create one risk committee, as the Committees section does; for an administrator only. It starts with no member and " +
        "decides nothing until it has them: add each with add_committee_member, approved on its own. A committee you can see, " +
        "not retired, with the same name and entity is not created again: the outcome is already_exists, with its id and " +
        "'version'. The user approves every new committee on screen first.",
        AgentWritePermissions.CommitteeDefinition, AgentSchema.Object(Definition(creating: true)),
        async (call, args, ct) =>
        {
            var sent = Sent.Of(args, creating: true);
            var request = new RiskCommitteeRequest
            {
                Name = sent.Name, Mandate = sent.Mandate, RequiredApprovals = sent.RequiredApprovals, EntityId = sent.EntityId
            };
            var changes = await DefinitionRowsAsync(call, s, null, request, ct);

            // Idempotence: the same committee, visible (a retry after a time-out lands here). Names are not unique in NetRisk,
            // so one the policy withholds neither blocks the creation nor is mentioned.
            var before = await w.DecisionCycle.GetCommitteesAsync() ?? throw AgentToolErrors.NoAnswerError();
            foreach (var same in before.Where(c => Same(c, request)).OrderBy(c => c.Id))
            {
                if (await call.Classification.IsExcludedAsync(AgentItemLinks.ForEntity(same.EntityId), ct)) continue;
                var existing = AgentEditPlan.NewItem(AgentItemKinds.RiskCommittee, AgentRiskReviewTools.Label(same.Name),
                    Array.Empty<AgentFieldChange>(), _ => throw new InvalidOperationException("Nothing to create."));
                existing.ReportResult(new AgentEditResult("already_exists", AgentItemKinds.RiskCommittee, same.Id,
                    AgentVersions.Committee(same), Array.Empty<string>()));
                return existing;
            }

            return AgentEditPlan.NewItem(AgentItemKinds.RiskCommittee, AgentRiskReviewTools.Label(request.Name), changes, async cancellation =>
            {
                if (request.EntityId is { } entity)
                    await AgentEntityTools.FreshClassification(call)
                        .EnsureVisibleAsync(AgentItemLinks.ForEntity(entity), edit: true, cancellation);
                var known = before.Select(c => c.Id).ToHashSet();
                var now = await w.DecisionCycle.GetCommitteesAsync() ?? throw AgentToolErrors.NoAnswerError();
                if (now.Any(c => !known.Contains(c.Id) && Same(c, request)))
                    throw new AgentToolException(AgentToolErrors.Stale,
                        "A committee with this name and entity was created after your change was prepared. Nothing was written; " +
                        "call again — it is reported as already_exists.");

                var created = await AgentWorkspaceWrites.SendAsync(() => w.DecisionCycle.CreateCommitteeAsync(request),
                    "NetRisk refused this committee.", "list_committees", async () =>
                        (await w.DecisionCycle.GetCommitteesAsync())?.Where(c => !known.Contains(c.Id) && Same(c, request))
                        .OrderByDescending(c => c.Id).FirstOrDefault());
                // Read back: a user of one entity has the committee filed under it (RiskCommittee is IEntityScoped), where the
                // policy may withhold it (T362).
                return await AgentEditToolCatalog.CreatedAsync(call, created.Id,
                    async () => await w.DecisionCycle.GetCommitteeAsync(created.Id) ?? throw AgentToolErrors.NoAnswerError(),
                    c => AgentItemLinks.ForEntity(c.EntityId), c => Task.FromResult(AgentVersions.Committee(c)), Array.Empty<string>(),
                    cancellation);
            }, CreateSideEffectsKey);
        }, createsItems: true);

    private static bool Same(RiskCommitteeDto committee, RiskCommitteeRequest request) => committee.RetiredAt is null &&
        committee.EntityId == request.EntityId &&
        string.Equals(committee.Name?.Trim(), request.Name, StringComparison.OrdinalIgnoreCase);

    // ---- update_committee ------------------------------------------------------------------------------------------

    // GET and PUT /RiskCommittees/{id} (RequireRiskmanagement; RequireAdminOnly).
    private static IAgentTool Update(AgentEditServices s, AgentWorkspaceServices w) => new AgentEditTool(UpdateToolName,
        "Change one risk committee's name, mandate, required approvals or entity, as the Committees section does; for an " +
        "administrator only. Send only the fields to change: a field left out stays as it is, and none is cleared, so a " +
        "committee of one entity never becomes the whole organization's this way. Asking for fewer approvals asks the user to " +
        "tick that; a decision already open keeps the number it was opened with. Members change with add_committee_member and " +
        "remove_committee_member. A retired committee is refused. The user approves every change on screen.",
        AgentWritePermissions.CommitteeDefinition,
        AgentSchema.Object(new[]
        {
            AgentSchema.Id("committee_id", "The committee to change."), AgentWorkspaceWrites.Version("committee", ReadTool)
        }.Concat(Definition(creating: false)).ToArray()),
        async (call, args, ct) =>
        {
            var id = args.Id("committee_id");
            var version = args.Version();
            var sent = Sent.Of(args, creating: false);
            if (sent == Sent.Nothing)
                throw new AgentToolException(AgentToolErrors.Invalid, "Send at least one field to change. Nothing was written.");

            var committee = await CommitteeAsync(call.Classification, w, id, ct);
            if (AgentVersions.Committee(committee) != version) throw AgentEditArgs.Stale(ReadTool);
            EnsureNotRetired(committee);

            // The route takes the whole definition: what the agent left out is sent as it is now.
            var request = new RiskCommitteeRequest
            {
                Name = sent.Name ?? committee.Name, Mandate = sent.Mandate ?? committee.Mandate,
                RequiredApprovals = sent.RequiredApprovals ?? committee.RequiredApprovals, EntityId = sent.EntityId ?? committee.EntityId
            };
            var changes = await DefinitionRowsAsync(call, s, committee, request, ct);
            var fields = changes.Select(c => c.Field).ToList();

            var item = new AgentItemRef(AgentItemKinds.RiskCommittee, id);
            AgentEditPlan? plan = null;
            plan = new AgentEditPlan(item, AgentRiskReviewTools.Label(committee.Name), changes, "updated", async cancellation =>
            {
                var classification = AgentEntityTools.FreshClassification(call);
                if (AgentVersions.Committee(await CommitteeAsync(classification, w, id, cancellation)) != version)
                    throw AgentEditArgs.ChangedSincePrepared(ReadTool);
                if (request.EntityId is { } entity && entity != committee.EntityId)
                    await classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(entity), edit: true, cancellation);
                var saved = await AgentWorkspaceWrites.SendAsync(() => w.DecisionCycle.UpdateCommitteeAsync(id, request),
                    "NetRisk refused this change: the committee is retired.", ReadTool);
                var newVersion = AgentVersions.Committee(saved);
                plan!.ReportResult(new AgentEditResult("updated", item.Kind, id, newVersion, fields), new[] { (item, (IReadOnlyList<string>)fields) },
                    item + " fields " + string.Join(",", fields));
                return newVersion;
            }, version)
            {
                SideEffectsKey = UpdateSideEffectsKey,
                AcknowledgementKeys = request.RequiredApprovals < committee.RequiredApprovals
                    ? new[] { AckFewerApprovalsKey } : Array.Empty<string>()
            };
            return plan;
        }, alwaysConfirms: true);

    // ---- retire_committee ------------------------------------------------------------------------------------------

    /// <summary>What a retirement ends: the committee's members, and its open decisions with the risks they are about.</summary>
    private sealed class Seated(IReadOnlyList<RiskCommitteeMemberDto> members, OpenDecisions open) : IEquatable<Seated>
    {
        private readonly string _shown = string.Join("|", members.Select(m => m.UserId + ":" + m.Name)) + "|" + open.Key;

        public IReadOnlyList<RiskCommitteeMemberDto> Members { get; } = members;
        public OpenDecisions Open { get; } = open;

        public bool Equals(Seated? other) => other is not null && other._shown == _shown;
        public override bool Equals(object? obj) => Equals(obj as Seated);
        public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(_shown);
    }

    // GET /RiskCommittees/{id}, GET /RiskCommittees/Decisions and POST /RiskCommittees/{id}/Retire (RequireRiskmanagement;
    // RequireAdminOnly).
    private static IAgentTool Retire(AgentEditServices s, AgentWorkspaceServices w) => AgentDeletionContract.Tool(
        new AgentDeletionKind<RiskCommitteeDto, Seated>
        {
            ToolName = RetireToolName, Retires = true,
            Description =
                "Retire one risk committee, as the Committees section does; for an administrator only. NetRisk deletes no " +
                "committee: a retired one keeps its members, decisions, votes and minutes as history but decides nothing more, " +
                "takes no change, and cannot be brought back. One with a decision still open is refused: NetRisk would withdraw " +
                "that decision, which stays with the user. Takes the committee's 'version' and its total_dependants " +
                "(expected_dependant_count) from " + ReadTool + ". The user approves every retirement on screen, every time.",
            Permission = AgentWritePermissions.CommitteeDefinition,
            ItemKind = AgentItemKinds.RiskCommittee, Noun = "committee", IdArgument = "committee_id", ReadTool = ReadTool,
            ReadAsync = async (id, _) => await w.DecisionCycle.GetCommitteeAsync(id) ?? throw AgentToolErrors.NoAnswerError(),
            Links = c => AgentItemLinks.ForEntity(c.EntityId), Version = AgentVersions.Committee,
            Label = c => AgentRiskReviewTools.Label(c.Name),
            RefuseItem = c => c.RetiredAt is null
                ? null : new AgentToolException(AgentToolErrors.Invalid, "This committee is already retired. Nothing was written."),
            ExpectedCountArgument = "expected_dependant_count", CountedNoun = "dependant", CountField = "total_dependants",
            ExpectedCountDescription = "Required: the committee's total_dependants from " + ReadTool +
                                       " — its members, who no longer vote in it once retired.",
            ReadDependantsAsync = async (id, c, _) => new Seated(MembersOf(c), await OpenDecisionsAsync(s, w, id)),
            // An open decision is about a risk: one the policy withholds, or the register does not list, refuses as withheld.
            DependantLinks = d => d.Open.Links,
            Count = d => d.Members.Count,
            RefuseDependants = d => d.Open.Items.Count == 0 ? null : AgentWorkspaceWrites.RefusedByRule(
                "This committee has a decision open (" + string.Join(", ", d.Open.Items.Select(o => "#" + AgentWorkspaceWrites.Number(o.DecisionId))) +
                "). Retiring it would withdraw what it is deciding, and withdrawing a committee's decision stays with the user, in " +
                "the Committees section. The user was not asked."),
            ItemRows = c =>
            [
                AgentDeletionContract.Going(MandateField, c.Mandate),
                AgentDeletionContract.Going(RequiredApprovalsField, AgentWorkspaceWrites.Number(c.RequiredApprovals))
            ],
            DependantRows = d => new[] { AgentDeletionContract.Deleted(VotingMembersField, d.Members.Count) }
                .Concat(d.Members.Take(AgentResultLimits.MaxNestedItems).Select(m =>
                    AgentDeletionContract.Going(MemberFieldPrefix + AgentWorkspaceWrites.Number(m.UserId), Person(m.UserId, m.Name)))),
            PermanentAcknowledgementKey = AckRetirePermanentKey,
            DependantAcknowledgements = d => d.Members.Count > 0 ? [AckRetireMembersKey] : [],
            SideEffectsKey = RetireSideEffectsKey,
            DeleteAsync = (id, _) => AgentWorkspaceWrites.SendAsync<RiskCommitteeDto>(() => w.DecisionCycle.RetireCommitteeAsync(id),
                "NetRisk refused to retire this committee.", ReadTool,
                async () => await w.DecisionCycle.GetCommitteeAsync(id) is { RetiredAt: not null } retired ? retired : null)
        });

    // ---- shared ----------------------------------------------------------------------------------------------------

    /// <summary>The committee, read now; refused when its entity is withheld (T362).</summary>
    private static async Task<RiskCommitteeDto> CommitteeAsync(AgentClassificationScope classification, AgentWorkspaceServices w, int id,
        CancellationToken ct)
    {
        var committee = await w.DecisionCycle.GetCommitteeAsync(id) ?? throw AgentToolErrors.NoAnswerError();
        await classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(committee.EntityId), edit: true, ct);
        return committee;
    }

    private static void EnsureNotRetired(RiskCommitteeDto committee)
    {
        if (committee.RetiredAt is not null)
            throw AgentWorkspaceWrites.RefusedByRule("This committee is retired, which cannot be undone; it takes no change.");
    }

    private static IReadOnlyList<RiskCommitteeMemberDto> MembersOf(RiskCommitteeDto committee) =>
        (committee.Members ?? new()).OrderBy(m => m.UserId).ToList();

    /// <summary>A person in the user's dialog, one clean line (S80 D3); the id when NetRisk gives no name.</summary>
    private static string Person(int id, string? name) => AgentWriteDisplay.Line(name) is { Length: > 0 } line
        ? AgentRiskReviewTools.Label(line)
        : "#" + AgentWorkspaceWrites.Number(id);

    /// <summary>The decisions a committee has open, each with the risk it is about; no vote is read out of them (S80 D5).</summary>
    private sealed record OpenDecisions(IReadOnlyList<(int DecisionId, Risk? Risk)> Items)
    {
        /// <summary>What two reads are compared by: the same decisions, about risks the dialog names the same way.</summary>
        public string Key => string.Join("|", Items.Select(o => AgentWorkspaceWrites.Number(o.DecisionId) + ":" +
            (o.Risk is { } risk ? AgentWorkspaceWrites.Shown(new[] { risk }) : "?")));

        public IEnumerable<AgentItemLinks> Links => Items.Select(o =>
            o.Risk is { } risk ? AgentItemLinks.ForRisk(risk) : AgentItemLinks.Unclassifiable);

        public IEnumerable<AgentFieldChange> Rows() => Items.Select(o => new AgentFieldChange(
            OpenDecisionFieldPrefix + AgentWorkspaceWrites.Number(o.DecisionId), null,
            o.Risk is { } risk ? AgentWorkspaceWrites.Named(risk) : "a risk NetRisk does not list to you"));
    }

    // GET /RiskCommittees/Decisions?committeeId=&openOnly=true and GET /Risks (RequireRiskmanagement).
    private static async Task<OpenDecisions> OpenDecisionsAsync(AgentEditServices s, AgentWorkspaceServices w, int committeeId)
    {
        var open = (await w.DecisionCycle.GetCommitteeDecisionsAsync(committeeId, null, openOnly: true) ?? throw AgentToolErrors.NoAnswerError())
            .Where(d => d.CommitteeId == committeeId && d.Status == RiskCommitteeDecisionStatus.Open).OrderBy(d => d.Id).ToList();
        if (open.Count == 0) return new OpenDecisions([]);
        var register = await s.Risks.GetAllRisksAsync(includeClosed: true) ?? throw AgentToolErrors.NoAnswerError();
        return new OpenDecisions(open.Select(d => (d.Id, register.FirstOrDefault(r => r.Id == d.RiskId))).ToList());
    }
}
