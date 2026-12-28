using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using GUIClient.Agents.ReadTools;
using Model.Authentication;

namespace GUIClient.Agents.EditTools;

/// <summary>
/// T661: where an item reached through its parent is: the parent's id, its own, and the ids of
/// <see cref="AgentDeletionKind{TItem,TDependants}.PathArguments"/>, by argument.
/// </summary>
public sealed record AgentDeletionPath(int? ParentId, int Id, IReadOnlyDictionary<string, int> Others)
{
    /// <summary>The id given for one of the kind's <see cref="AgentDeletionKind{TItem,TDependants}.PathArguments"/>.</summary>
    public int this[string argument] => Others[argument];

    /// <summary>The parent's id, for a kind that declares one.</summary>
    public int Parent => ParentId ?? throw new InvalidOperationException("This item has no parent.");
}

/// <summary>
/// M108 (S80 D1): what the count of a record nothing hangs off counts — the records of its kind on the same parent, itself
/// included — with their ids, compared whole after the approval. Nothing but the record goes; the count shows the agent read
/// the list the record is in, and the dialog says how many are left.
/// </summary>
public sealed record AgentSiblings(int Total, string Ids)
{
    public static AgentSiblings Of(IEnumerable<int> ids)
    {
        var sorted = ids.OrderBy(i => i).ToList();
        return new AgentSiblings(sorted.Count, AgentDependantIds.Join(sorted));
    }
}

/// <summary>
/// T625 (S80 D1, D3; extracted from S78's <c>delete_host</c>): what one kind of item supplies to the deletion contract —
/// how to read it and what goes with it, the rules that leave it to the user, the dialog rows and the one call that
/// deletes it. <see cref="AgentDeletionContract"/> does the rest, the same way for every delete tool.
/// </summary>
/// <typeparam name="TItem">The item, as its read tool reads it.</typeparam>
/// <typeparam name="TDependants">What goes with the item, as a value (a record) compared whole after the approval.</typeparam>
public sealed class AgentDeletionKind<TItem, TDependants> where TDependants : IEquatable<TDependants>
{
    // ---- the tool ---------------------------------------------------------------------------------------------------

    public required string ToolName { get; init; }
    public required string Description { get; init; }

    /// <summary>The permission the screen's delete route needs (S80 D4), never the agent's own.</summary>
    public required AgentToolPermission Permission { get; init; }

    /// <summary>
    /// M102 (T643, S80 D8): the screen has no hard delete of this kind and its deletion is the retirement: the same contract,
    /// reported as <see cref="AgentDeletionContract.RetiredOutcome"/> and audited as an edit, since no row is deleted.
    /// </summary>
    public bool Retires { get; init; }

    // ---- the item ---------------------------------------------------------------------------------------------------

    /// <summary>The kind presence, the activity panel and the write dialog show (<see cref="AgentItemKinds"/>).</summary>
    public required string ItemKind { get; init; }

    /// <summary>The item as the schema and the refusals name it, in the singular: "host".</summary>
    public required string Noun { get; init; }

    /// <summary>The id argument: "host_id".</summary>
    public required string IdArgument { get; init; }

    /// <summary>The read tool the agent takes the 'version' and the count from, and is sent back to: "get_host".</summary>
    public required string ReadTool { get; init; }

    /// <summary>
    /// The item, read now from the API with the user's session; a missing one is <c>not_found</c>. Exactly one of this and
    /// <see cref="ReadInParentAsync"/> (T631): this one for an item its own id reaches.
    /// </summary>
    public Func<int, CancellationToken, Task<TItem>>? ReadAsync { get; init; }

    // ---- an item reached through its parent (T631) -------------------------------------------------------------------

    /// <summary>
    /// T631: the argument naming the parent the item's routes go through ("plan_id" for a response plan's task); null when
    /// the item's own id reaches it. A kind with a parent reads and deletes through <see cref="ReadInParentAsync"/> and
    /// <see cref="DeleteInParentAsync"/>, and its dialog, activity entry and audit name the parent (<see cref="ItemKind"/>
    /// is the parent's kind), as the item's other tools do.
    /// </summary>
    public string? ParentIdArgument { get; init; }

    /// <summary>The parent in the singular, for the schema: "response plan".</summary>
    public string? ParentNoun { get; init; }

    /// <summary>
    /// T658: with a parent, the item's own kind ("response_plan_task"): the audit and the answer name the item that went, not
    /// only the parent it is shown as (<see cref="AgentEditPlan.Child"/>).
    /// </summary>
    public string? ChildKind { get; init; }

    /// <summary>With a parent: the item read through it (parent id, item id); an item of another parent is <c>not_found</c>.</summary>
    public Func<int, int, CancellationToken, Task<TItem>>? ReadInParentAsync { get; init; }

    /// <summary>With a parent: the screen's delete through it (parent id, item id), awaited and sent once.</summary>
    public Func<int, int, CancellationToken, Task>? DeleteInParentAsync { get; init; }

    /// <summary>
    /// T661: with a parent, the further ids the item's routes go through ("question_id" for a run's evidence file), each a
    /// required argument with its schema description. A kind that declares any reads and deletes through
    /// <see cref="ReadAtPathAsync"/> and <see cref="DeleteAtPathAsync"/> in place of the two above.
    /// </summary>
    public IReadOnlyList<(string Argument, string Description)> PathArguments { get; init; } = [];

    /// <summary>With <see cref="PathArguments"/>: the item read through all of them; one that is elsewhere is <c>not_found</c>.</summary>
    public Func<AgentDeletionPath, CancellationToken, Task<TItem>>? ReadAtPathAsync { get; init; }

    /// <summary>With <see cref="PathArguments"/>: the screen's delete through all of them, awaited and sent once.</summary>
    public Func<AgentDeletionPath, CancellationToken, Task>? DeleteAtPathAsync { get; init; }

    /// <summary>
    /// M108 (T362): what the parent carries, checked before the item is looked for in it, so a withheld parent never tells
    /// which records it holds (<c>withheld</c> for every id, never <c>not_found</c> for some); null when the parent carries none.
    /// </summary>
    public Func<AgentDeletionPath, CancellationToken, Task<AgentItemLinks>>? ReadParentLinksAsync { get; init; }

    /// <summary>What the item names that carries a classification (T362): a withheld item is never deleted, nor named.</summary>
    public required Func<TItem, AgentItemLinks> Links { get; init; }

    public required Func<TItem, string> Version { get; init; }

    /// <summary>The item's title for the dialog only (D3): never in an answer to the agent.</summary>
    public required Func<TItem, string> Label { get; init; }

    /// <summary>A rule on the item itself that leaves its deletion to the user (a host an import keeps); null when none.</summary>
    public Func<TItem, AgentToolException?> RefuseItem { get; init; } = _ => null;

    /// <summary>
    /// M108 (T661, T662): a rule on who the user is to the item (its author, its uploader), as the server decides it, told
    /// before the user is asked and checked again after the approval; null when none.
    /// </summary>
    public Func<TItem, AuthenticatedUserInfo?, AgentToolException?> RefuseForUser { get; init; } = (_, _) => null;

    /// <summary>
    /// M108: false when the item hangs off its parent without being part of the parent's own record, so a screen's copy of the
    /// parent is not stale after the deletion (<see cref="AgentEditPlan.MovesVersion"/>).
    /// </summary>
    public bool MovesVersion { get; init; } = true;

    /// <summary>M108 (T661): a screen holds the parent back while the deletion is applied (<see cref="AgentEditPlan.GuardsInFlight"/>).</summary>
    public bool GuardsInFlight { get; init; }

    // ---- what goes with it ------------------------------------------------------------------------------------------

    /// <summary>The required count argument: "expected_finding_count".</summary>
    public required string ExpectedCountArgument { get; init; }

    /// <summary>What the count counts, in the singular: "finding".</summary>
    public required string CountedNoun { get; init; }

    /// <summary>The field of <see cref="ReadTool"/>'s answer the count is taken from: "total_findings".</summary>
    public required string CountField { get; init; }

    /// <summary>The count argument's description; null for "every one of which is deleted with it".</summary>
    public string? ExpectedCountDescription { get; init; }

    /// <summary>What the agent's count is checked against and the rules read; read once the item passed its own checks.</summary>
    public required Func<int, TItem, CancellationToken, Task<TDependants>> ReadDependantsAsync { get; init; }

    /// <summary>
    /// What the dependants name that carries a classification, checked before the count is compared, so a withheld
    /// dependant is neither counted nor named — before the dialog, and again after it.
    /// </summary>
    public Func<TDependants, IEnumerable<AgentItemLinks>> DependantLinks { get; init; } = _ => [];

    /// <summary>The number <see cref="ExpectedCountArgument"/> must equal; any other is <c>stale</c>.</summary>
    public required Func<TDependants, int> Count { get; init; }

    /// <summary>A rule on what goes with the item that leaves the deletion to the user (open findings); null when none.</summary>
    public Func<TDependants, AgentToolException?> RefuseDependants { get; init; } = _ => null;

    /// <summary>
    /// What the dialog lists beyond what the agent counted (a host's services), added to the dependants. Read only once the
    /// count and every rule passed, so a refused call reads no more than it must. By default nothing more.
    /// </summary>
    public Func<int, TItem, TDependants, CancellationToken, Task<TDependants>> ListAsync { get; init; } =
        (_, _, dependants, _) => Task.FromResult(dependants);

    // ---- the dialog -------------------------------------------------------------------------------------------------

    /// <summary>The item's own rows, value before and nothing after (<see cref="AgentDeletionContract.Going"/>).</summary>
    public required Func<TItem, IEnumerable<AgentFieldChange>> ItemRows { get; init; }

    /// <summary>
    /// What goes with the item, one row each (<see cref="AgentDeletionContract.Deleted"/>). At least one: a deletion that
    /// cannot name its dependants is never shown (S80 D1).
    /// </summary>
    public required Func<TDependants, IEnumerable<AgentFieldChange>> DependantRows { get; init; }

    /// <summary>The box saying the deletion is permanent: always asked, always first.</summary>
    public required string PermanentAcknowledgementKey { get; init; }

    /// <summary>The boxes what goes with the item asks for, after the permanence box (the findings box when any).</summary>
    public Func<TDependants, IEnumerable<string>> DependantAcknowledgements { get; init; } = _ => [];

    /// <summary>The dialog line for what NetRisk does by itself when the deletion lands (S80 D2: physical, as the screen).</summary>
    public string? SideEffectsKey { get; init; }

    // ---- the write --------------------------------------------------------------------------------------------------

    /// <summary>
    /// The screen's delete, awaited and sent once, so a refusal reaches the agent as one; the contract reads the item again to
    /// tell whether it landed (T658). Exactly one of this and <see cref="DeleteInParentAsync"/> (T631).
    /// </summary>
    public Func<int, CancellationToken, Task>? DeleteAsync { get; init; }

    /// <summary>
    /// M105 (T654): the longest reason the screen's route records; null when it takes none. With one, the tool requires a
    /// <c>reason</c>, the dialog shows it, and <see cref="DeleteWithReasonAsync"/> takes the place of <see cref="DeleteAsync"/>.
    /// </summary>
    public int? ReasonMaxLength { get; init; }

    /// <summary>
    /// M106 (T655): with <see cref="ReasonMaxLength"/>, what the screen's route refuses a reason for (a person's own data in it),
    /// told before the user is asked; null when nothing.
    /// </summary>
    public Func<string, AgentToolException?> RefuseReason { get; init; } = _ => null;

    /// <summary>
    /// T658: what a rule of the server refusing the deletion (409, 422) means for this kind, in a fixed sentence without the
    /// server's words; null for a general one.
    /// </summary>
    public string? RuleRefusal { get; init; }

    /// <summary>With <see cref="ReasonMaxLength"/>: the screen's delete or retirement with the reason the user approved.</summary>
    public Func<int, string, CancellationToken, Task>? DeleteWithReasonAsync { get; init; }

    /// <summary>T631: whether the item is reached through a parent, checked whole: a half-declared kind never becomes a tool.</summary>
    internal bool HasParent
    {
        get
        {
            var parented = ParentIdArgument is not null;
            var pathed = PathArguments.Count > 0;
            var reasoned = ReasonMaxLength is not null;
            if (parented
                    ? ParentNoun is null || ChildKind is null || (ReadInParentAsync is null) != pathed
                      || (DeleteInParentAsync is null) != pathed || ReadAsync is not null || DeleteAsync is not null || reasoned
                    : ReadAsync is null || (DeleteAsync is null) != reasoned || ReadInParentAsync is not null
                      || DeleteInParentAsync is not null || ChildKind is not null || pathed)
                throw new InvalidOperationException(
                    $"{ToolName}: declare ReadAsync and DeleteAsync, or a parent with its noun, ChildKind, ReadInParentAsync and " +
                    "DeleteInParentAsync.");
            if (ReadParentLinksAsync is not null && !parented)
                throw new InvalidOperationException($"{ToolName}: ReadParentLinksAsync needs a parent.");
            if ((ReadAtPathAsync is not null) != pathed || (DeleteAtPathAsync is not null) != pathed)
                throw new InvalidOperationException(
                    $"{ToolName}: declare PathArguments, ReadAtPathAsync and DeleteAtPathAsync together.");
            if ((DeleteWithReasonAsync is not null) != reasoned)
                throw new InvalidOperationException($"{ToolName}: declare ReasonMaxLength and DeleteWithReasonAsync together.");
            return parented;
        }
    }

    internal Task<TItem> Read(AgentDeletionPath path, CancellationToken ct) =>
        ReadAtPathAsync is { } read ? read(path, ct)
        : path.ParentId is { } parent ? ReadInParentAsync!(parent, path.Id, ct) : ReadAsync!(path.Id, ct);

    internal Task Delete(AgentDeletionPath path, string? reason, CancellationToken ct) =>
        DeleteAtPathAsync is { } delete ? delete(path, ct)
        : path.ParentId is { } parent ? DeleteInParentAsync!(parent, path.Id, ct)
        : reason is not null ? DeleteWithReasonAsync!(path.Id, reason, ct) : DeleteAsync!(path.Id, ct);
}

/// <summary>
/// T625 (S80 D1, D3): the deletion contract every agent delete tool is built on, extracted from <c>delete_host</c> (S78 D7).
/// The id, the <c>version</c> and the expected count of what goes with the item are required; the tool always confirms
/// and spends no write budget; the dialog lists the item and every dependant, the permanence box first; after the approval
/// everything is read again under a fresh classification view, and anything other than what the user saw is <c>stale</c>.
/// The deletion is sent once and the item read a last time: only one NetRisk no longer has is reported and audited as
/// deleted, whatever the DELETE answered (T658). The agent gets ids and field names, the user the names (D3).
/// </summary>
public static class AgentDeletionContract
{
    /// <summary>What a landed deletion reports.</summary>
    public const string Outcome = "deleted";

    /// <summary>What a landed retirement reports (<see cref="AgentDeletionKind{TItem,TDependants}.Retires"/>).</summary>
    public const string RetiredOutcome = "retired";

    /// <summary>M105 (T654): the argument and the dialog row of a reason (<see cref="AgentDeletionKind{TItem,TDependants}.ReasonMaxLength"/>).</summary>
    public const string ReasonArgument = "reason";

    /// <summary>The delete tool of <paramref name="kind"/>: always confirmed, never a creation, outside the write budget.</summary>
    public static IAgentTool Tool<TItem, TDependants>(AgentDeletionKind<TItem, TDependants> kind)
        where TDependants : IEquatable<TDependants>
    {
        var parented = kind.HasParent; // a half-declared kind fails here, when the catalogue is built
        return new AgentEditTool(kind.ToolName, kind.Description, kind.Permission, Schema(kind),
            (call, args, ct) => PrepareAsync(kind, parented, call, args, ct), alwaysConfirms: true);
    }

    /// <summary>
    /// The id (after its parent's and the rest of its path, when it has one), the version and the expected count, and the reason of a kind that records
    /// one: all required, and nothing else.
    /// </summary>
    public static JsonObject Schema<TItem, TDependants>(AgentDeletionKind<TItem, TDependants> kind)
        where TDependants : IEquatable<TDependants>
    {
        var properties = new List<(string, JsonObject, bool)>();
        if (kind.HasParent)
            properties.Add(AgentSchema.Id(kind.ParentIdArgument!, $"The {kind.ParentNoun} the {kind.Noun} belongs to."));
        properties.AddRange(kind.PathArguments.Select(a => AgentSchema.Id(a.Argument, a.Description)));
        properties.Add(AgentSchema.Id(kind.IdArgument, $"The {kind.Noun} to {(kind.Retires ? "retire" : "delete")}."));
        properties.Add((AgentEditArgs.VersionArgument, new JsonObject
        {
            ["type"] = "string", ["maxLength"] = AgentEditLimits.VersionLength,
            ["description"] = $"The {kind.Noun}'s 'version' from {kind.ReadTool}. A stale version is refused: read again."
        }, true));
        properties.Add(AgentSchema.Int(kind.ExpectedCountArgument, 0, int.MaxValue, kind.ExpectedCountDescription
            ?? $"Required: the {kind.Noun}'s {kind.CountField} from {kind.ReadTool}, every one of which is deleted with it.")
            with { Item3 = true });
        if (kind.ReasonMaxLength is { } max)
            properties.Add(AgentWorkspaceWrites.Text(ReasonArgument, max,
                $"Why the {kind.Noun} is {(kind.Retires ? "retired" : "deleted")}, kept with it.", required: true,
                min: AgentWorkspaceWrites.ReasonMinLength));
        return AgentSchema.Object(properties.ToArray());
    }

    /// <summary>A value of the item that goes: one clean line for the dialog, so it cannot forge a row; null when empty.</summary>
    public static AgentFieldChange Going(string field, string? value) =>
        new(field, string.IsNullOrEmpty(value) ? null : AgentWriteDisplay.Line(value), null);

    /// <summary>A count of what is deleted with the item: N before, 0 after.</summary>
    public static AgentFieldChange Deleted(string field, int count) =>
        new(field, count.ToString(CultureInfo.InvariantCulture), 0.ToString(CultureInfo.InvariantCulture));

    /// <summary>The records of the item's kind on the same parent (<see cref="AgentSiblings"/>): N before, one less after.</summary>
    public static AgentFieldChange OneFewer(string field, int count) =>
        new(field, count.ToString(CultureInfo.InvariantCulture), (count - 1).ToString(CultureInfo.InvariantCulture));

    private static async Task<AgentEditPlan> PrepareAsync<TItem, TDependants>(AgentDeletionKind<TItem, TDependants> kind,
        bool parented, AgentToolCall call, AgentEditArgs args, CancellationToken ct) where TDependants : IEquatable<TDependants>
    {
        int? parentId = parented ? args.Id(kind.ParentIdArgument!) : null;
        var id = args.Id(kind.IdArgument);
        var path = new AgentDeletionPath(parentId, id,
            kind.PathArguments.ToDictionary(a => a.Argument, a => args.Id(a.Argument), StringComparer.Ordinal));
        var version = args.Version();
        var expected = args.OptionalInt(kind.ExpectedCountArgument, 0, int.MaxValue)
                       ?? throw new AgentToolException(AgentToolErrors.Invalid,
                           $"Argument '{kind.ExpectedCountArgument}' is required: pass {kind.ReadTool}'s {kind.CountField}. " +
                           "Nothing was written.");
        var reason = kind.ReasonMaxLength is { } max ? AgentWorkspaceWrites.Reason(args, ReasonArgument, max) : null;
        if (reason is not null && kind.RefuseReason(reason) is { } reasonRule) throw reasonRule;

        if (kind.ReadParentLinksAsync is { } parentLinks)
            await call.Classification.EnsureVisibleAsync(await parentLinks(path, ct), edit: true, ct);
        var item = await kind.Read(path, ct);
        await call.Classification.EnsureVisibleAsync(kind.Links(item), edit: true, ct);
        if (kind.Version(item) != version) throw AgentEditArgs.Stale(kind.ReadTool);
        if ((kind.RefuseItem(item) ?? kind.RefuseForUser(item, call.User)) is { } itemRule) throw itemRule;

        var counted = await kind.ReadDependantsAsync(id, item, ct);
        foreach (var links in kind.DependantLinks(counted))
            await call.Classification.EnsureVisibleAsync(links, edit: true, ct);
        if (kind.Count(counted) != expected)
            throw new AgentToolException(AgentToolErrors.Stale,
                $"The {kind.Noun}'s {kind.CountedNoun} count is not {kind.ExpectedCountArgument}. Nothing was written. Read " +
                $"it again with {kind.ReadTool} ({kind.CountField}) and retry only if the {(kind.Retires ? "retirement" : "deletion")} still applies.");
        if (kind.RefuseDependants(counted) is { } dependantRule) throw dependantRule;
        var shown = await kind.ListAsync(id, item, counted, ct);

        var dependantRows = kind.DependantRows(shown).ToList();
        if (dependantRows.Count == 0)
            throw new AgentToolException(AgentToolErrors.ToolFailed,
                "This tool could not list what goes with the item, so the user cannot be asked. Nothing was written.");
        var changes = kind.ItemRows(item).Concat(dependantRows).ToList();
        if (reason is not null) changes.Add(new AgentFieldChange(ReasonArgument, null, reason));
        var acknowledgements = new List<string> { kind.PermanentAcknowledgementKey };
        acknowledgements.AddRange(kind.DependantAcknowledgements(shown));

        // T631: an item reached through its parent is shown, logged and audited as its parent's, as its other tools do.
        return new AgentEditPlan(new AgentItemRef(kind.ItemKind, parentId ?? id), kind.Label(item), changes,
            kind.Retires ? RetiredOutcome : Outcome,
            async cancellation =>
            {
                // Only what the user saw: the same item, unchanged and still visible under a classification view of its
                // own, with the same dependants, still visible and within the rules, all read now.
                var fresh = await kind.Read(path, cancellation);
                if (kind.Version(fresh) != version) throw AgentEditArgs.ChangedSincePrepared(kind.ReadTool);
                // The item's own rule is not part of its version (a host an import claims while the dialog is open).
                if ((kind.RefuseItem(fresh) ?? kind.RefuseForUser(fresh, call.User)) is { } itemRule) throw itemRule;
                var classification = AgentEntityTools.FreshClassification(call);
                await classification.EnsureVisibleAsync(kind.Links(fresh), edit: true, cancellation);
                var now = await kind.ReadDependantsAsync(id, fresh, cancellation);
                foreach (var links in kind.DependantLinks(now))
                    await classification.EnsureVisibleAsync(links, edit: true, cancellation);
                now = await kind.ListAsync(id, fresh, now, cancellation);
                if (!now.Equals(shown) || kind.RefuseDependants(now) is not null)
                    throw AgentEditArgs.ChangedSincePrepared(kind.ReadTool);

                await DeleteAndReadBackAsync(kind, path, reason, cancellation);
                return null;
            }, version)
        {
            Deletes = !kind.Retires, SideEffectsKey = kind.SideEffectsKey, AcknowledgementKeys = acknowledgements,
            Child = parentId is null ? null : new AgentItemRef(kind.ChildKind!, id),
            MovesVersion = kind.MovesVersion, GuardsInFlight = kind.GuardsInFlight
        };
    }

    // ---- the write, and what NetRisk holds after it (T658) --------------------------------------------------------------

    /// <summary>
    /// The deletion, sent once, then the item read again as before it: only an item NetRisk no longer has is deleted. A clear
    /// refusal (401, 403, 404, 400, a rule's 409 or 422) is reported as one, nothing deleted; a server error with the item
    /// still there is that error. Anything else — no answer, a claimed success that left it, a read back that fails — cannot
    /// tell, and says so (<see cref="AgentAssessmentRunTools.WriteUnconfirmed"/>), never "nothing changed": a lost answer used
    /// to read as an outage and, had the deletion landed, no deletion was audited. A retirement deletes no row: its own write
    /// reads back what it wrote.
    /// </summary>
    private static async Task DeleteAndReadBackAsync<TItem, TDependants>(AgentDeletionKind<TItem, TDependants> kind,
        AgentDeletionPath path, string? reason, CancellationToken ct) where TDependants : IEquatable<TDependants>
    {
        if (kind.Retires)
        {
            await kind.Delete(path, reason, ct);
            return;
        }

        Exception? failure = null;
        try
        {
            await kind.Delete(path, reason, ct);
        }
        catch (Exception ex) when (AgentWorkspaceWrites.IsRuleRefusal(ex))
        {
            // The server's own sentence may name an item the policy withholds: never passed on.
            throw AgentWorkspaceWrites.RefusedByRule(kind.RuleRefusal ?? $"A rule of NetRisk's server keeps this {kind.Noun}.");
        }
        catch (Exception ex) when (!IsClearRefusal(ex))
        {
            failure = ex;
        }

        var held = await StillHeldAsync(kind, path, ct);
        if (held == false) return;
        if (held == true && failure is not null && AgentToolErrors.From(failure).Status == AgentToolErrors.ServerError)
            throw failure;
        throw new AgentToolException(AgentAssessmentRunTools.WriteUnconfirmed,
            $"NetRisk did not confirm this deletion, so it cannot tell whether the {kind.Noun} was deleted. Do not assume " +
            $"nothing changed and do not send it again: read it with {kind.ReadTool} first, and tell the user.")
            { MayHaveLanded = true };
    }

    /// <summary>
    /// An answer that says nothing was deleted: a refusal by status, or one the kind's own write named after telling it from
    /// a lost answer (<see cref="AgentToolException.MayHaveLanded"/>).
    /// </summary>
    private static bool IsClearRefusal(Exception ex) => ex is AgentToolException { MayHaveLanded: false }
        || AgentToolErrors.From(ex).Status is AgentToolErrors.Refused or AgentToolErrors.NotFound or AgentToolErrors.Invalid;

    /// <summary>False only when NetRisk says it has no such item; null when the read back could not tell.</summary>
    private static async Task<bool?> StillHeldAsync<TItem, TDependants>(AgentDeletionKind<TItem, TDependants> kind,
        AgentDeletionPath path, CancellationToken ct) where TDependants : IEquatable<TDependants>
    {
        try
        {
            return await kind.Read(path, ct) is null ? null : true;
        }
        catch (Exception ex)
        {
            if (AgentToolErrors.From(ex).Status == AgentToolErrors.NotFound) return false;
            Serilog.Log.Warning("{Tool}: the read back could not be done ({Error})", kind.ToolName, ex.GetType().Name);
            return null;
        }
    }
}
