using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace GUIClient.Agents;

/// <summary>The kinds of item an agent call can name: what presence, the activity panel and the write dialog show.</summary>
public static class AgentItemKinds
{
    public const string Risk = "risk";
    public const string Finding = "finding";
    public const string Incident = "incident";
    public const string ResponsePlan = "response_plan";

    /// <summary>T658: a task of a response plan. Only ever a plan's child: its tools show, and presence follows, the plan.</summary>
    public const string ResponsePlanTask = "response_plan_task";
    public const string Assessment = "assessment";
    public const string AssessmentRun = "assessment_run";
    public const string Entity = "entity";
    public const string Host = "host";

    /// <summary>T521: the documents of one business process (the item id is the entity's).</summary>
    public const string EntityDocument = "entity_document";

    /// <summary>
    /// M108 (S80): an evidence file of a run's answer and an entry of an incident's timeline. Only ever a child, as a plan's
    /// task is: their tools show, and presence follows, the run and the incident (a deleted document's, its process).
    /// </summary>
    public const string AssessmentEvidence = "assessment_evidence";
    public const string IncidentTimelineEntry = "incident_timeline_entry";

    /// <summary>M102 (S80): a declared correlation between two risks, a key risk indicator and a reassessment event.</summary>
    public const string RiskCorrelation = "risk_correlation";
    public const string Kri = "kri";
    public const string ReassessmentEvent = "reassessment_event";

    /// <summary>M103 (S80): a risk committee. A member and a decision are rows of it, never items of their own.</summary>
    public const string RiskCommittee = "risk_committee";

    /// <summary>M104 (S80): a third party. A link and what it declared are rows of it, never items of their own.</summary>
    public const string ThirdParty = "third_party";

    /// <summary>
    /// M105 (S80): a data-catalogue record (the item id is its entity's), a legal requirement and an impact report. A purpose, a
    /// location and what a report covers are rows of them, never items of their own.
    /// </summary>
    public const string DataCatalogueRecord = "data_catalogue_record";
    public const string LegalRequirement = "legal_requirement";
    public const string Dpia = "dpia";

    /// <summary>M106 (S80): an AI model. Its data uses, its readings and the risks linked to it are rows of it, never items of their own.</summary>
    public const string AiModel = "ai_model";
}

/// <summary>One item, by kind and id.</summary>
public sealed record AgentItemRef(string Kind, int Id)
{
    // The id arguments the tools declare, most specific first: a run inside an assessment is the run.
    // M102: an indicator, an event or a correlation named beside a risk is the item its tool works on; M104: so is a third
    // party named beside the entity it is linked to; M105: a requirement beside its counterparty, a report beside what it covers;
    // M106: an AI model beside its vendor or the risk it is linked to.
    private static readonly (string Argument, string Kind)[] IdArguments =
    {
        ("kri_id", AgentItemKinds.Kri), ("event_id", AgentItemKinds.ReassessmentEvent),
        ("correlation_id", AgentItemKinds.RiskCorrelation), ("committee_id", AgentItemKinds.RiskCommittee),
        ("requirement_id", AgentItemKinds.LegalRequirement), ("dpia_id", AgentItemKinds.Dpia),
        ("model_id", AgentItemKinds.AiModel), ("third_party_id", AgentItemKinds.ThirdParty),
        ("risk_id", AgentItemKinds.Risk), ("finding_id", AgentItemKinds.Finding),
        ("incident_id", AgentItemKinds.Incident), ("plan_id", AgentItemKinds.ResponsePlan),
        ("run_id", AgentItemKinds.AssessmentRun), ("assessment_id", AgentItemKinds.Assessment),
        ("entity_id", AgentItemKinds.Entity), ("host_id", AgentItemKinds.Host)
    };

    public override string ToString() => Kind + " " + Id.ToString(CultureInfo.InvariantCulture);

    /// <summary>The item a call names through its id argument, or null (a search, or no valid id).</summary>
    public static AgentItemRef? FromArguments(JsonObject? arguments)
    {
        if (arguments is null) return null;
        foreach (var (argument, kind) in IdArguments)
        {
            if (arguments[argument] is JsonValue v && v.GetValueKind() == JsonValueKind.Number &&
                v.TryGetValue<double>(out var d) && d == Math.Floor(d) && d is >= 1 and <= int.MaxValue)
                return new AgentItemRef(kind, (int)d);
        }
        return null;
    }
}

/// <summary>One field an edit changes, before and after, as the write dialog shows it. Never logged.</summary>
public sealed record AgentFieldChange(string Field, string? Before, string? After);

/// <summary>
/// The result shape of every edit tool: what changed, by name, and the item's new version. No value is echoed.
/// <see cref="ChildType"/> and <see cref="ChildId"/> are there only when the change was to an item reached through
/// <see cref="ItemId"/> (T658: the task or the run a deletion removed, <see cref="AgentEditPlan.Child"/>).
/// </summary>
public sealed record AgentEditResult(string Outcome, string ItemType, int ItemId, string? Version,
    IReadOnlyList<string> ChangedFields,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ChildType = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ChildId = null);

/// <summary>
/// What a creation made (T354): the new item's id and version; <see cref="Withheld"/> when the server filed it where the
/// classification policy withholds it (the agent then gets no id); <see cref="NotWritten"/> names fields a later step of
/// the creation could not save (the item exists without them).
/// </summary>
public sealed record AgentCreatedItem(int Id, string? Version, bool Withheld = false, IReadOnlyList<string>? NotWritten = null);

/// <summary>
/// An edit an edit tool has prepared and not yet made: the item, the exact field changes, and the one call that makes it.
/// The dispatcher shows it for confirmation when the lease asks for that, checks the gate again, and only then applies it.
/// </summary>
public sealed class AgentEditPlan
{
    private readonly Func<CancellationToken, Task<string?>> _apply;

    /// <param name="apply">Makes the change through ClientServices; returns the item's new version when it can read it.</param>
    public AgentEditPlan(AgentItemRef item, string itemLabel, IReadOnlyList<AgentFieldChange> changes, string outcome,
        Func<CancellationToken, Task<string?>> apply, string? currentVersion = null)
    {
        CurrentVersion = currentVersion;
        Item = item;
        ItemLabel = itemLabel;
        Changes = changes;
        Outcome = outcome;
        _apply = apply;
    }

    /// <summary>
    /// T354: a new item of <paramref name="kind"/> (id 0 until created). Every change is a new value; the user approves it
    /// as a whole "new item", and the dispatcher reports the id <paramref name="create"/> returns.
    /// </summary>
    /// <param name="acknowledgementKeys">T575: boxes the user ticks before Approve arms (<see cref="AcknowledgementKeys"/>);
    /// a creating tool always confirms, so the dispatcher admits them.</param>
    public static AgentEditPlan NewItem(string kind, string itemLabel, IReadOnlyList<AgentFieldChange> changes,
        Func<CancellationToken, Task<AgentCreatedItem>> create, string? sideEffectsKey = null,
        IReadOnlyList<string>? acknowledgementKeys = null)
    {
        AgentEditPlan? plan = null;
        plan = new AgentEditPlan(new AgentItemRef(kind, 0), itemLabel,
            changes.Select(c => c with { Before = null }).ToList(), "created", async ct =>
            {
                var created = await create(ct).ConfigureAwait(false);
                plan!.Created = created;
                return created.Version;
            })
        {
            CreatesItem = true, SideEffectsKey = sideEffectsKey,
            AcknowledgementKeys = acknowledgementKeys ?? Array.Empty<string>()
        };
        return plan;
    }

    /// <summary>
    /// T506: several new items of <paramref name="kind"/> approved as one. <paramref name="create"/> makes them and must
    /// record the answer with <see cref="ReportResult"/>; it throws only while nothing has been written yet.
    /// </summary>
    /// <param name="movesVersion">M88 (T565): false when the new items hang off <paramref name="itemId"/> without changing its record.</param>
    /// <param name="guardsInFlight">M88 (T565): <see cref="GuardsInFlight"/>.</param>
    /// <param name="existingItem">M88 (T568): <see cref="ShowsExistingItem"/>; the rows then keep their before values.</param>
    /// <param name="acknowledgementKeys">M88 (T568): <see cref="AcknowledgementKeys"/>.</param>
    /// <param name="acknowledgementCounts">M88 (T568): <see cref="AcknowledgementCounts"/>.</param>
    public static AgentEditPlan NewItems(string kind, string itemLabel, IReadOnlyList<AgentFieldChange> changes,
        Func<AgentEditPlan, CancellationToken, Task> create, string? sideEffectsKey = null, int itemId = 0,
        bool writeBudgetSpent = false, bool movesVersion = true, bool guardsInFlight = false, bool existingItem = false,
        IReadOnlyList<string>? acknowledgementKeys = null, IReadOnlyDictionary<string, int>? acknowledgementCounts = null)
    {
        AgentEditPlan? plan = null;
        plan = new AgentEditPlan(new AgentItemRef(kind, itemId), itemLabel,
            existingItem ? changes : changes.Select(c => c with { Before = null }).ToList(), "created", async ct =>
            {
                await create(plan!, ct).ConfigureAwait(false);
                return null;
            })
        {
            CreatesItem = true, SideEffectsKey = sideEffectsKey, WriteBudgetSpent = writeBudgetSpent, MovesVersion = movesVersion,
            GuardsInFlight = guardsInFlight, ShowsExistingItem = existingItem && itemId > 0,
            AcknowledgementKeys = acknowledgementKeys ?? Array.Empty<string>(), AcknowledgementCounts = acknowledgementCounts
        };
        return plan;
    }

    /// <summary>T521: the tool already spent this write from the lease's budget (when it read the file), so landing spends none.</summary>
    public bool WriteBudgetSpent { get; private init; }

    /// <summary>True for a plan that creates a new item (<see cref="NewItem"/>): <see cref="Item"/> has id 0 until then.</summary>
    public bool CreatesItem { get; private init; }

    /// <summary>
    /// M102 (T642): the row an upsert is about to write does not exist yet (<see cref="Item"/> has id 0), though its tool is
    /// not a creating one: the dialog then says "new", never "a batch". What landed is reported by <see cref="ReportResult(object, IEnumerable{AgentItemRef}?, string?, IReadOnlyList{string}?)"/>.
    /// </summary>
    public bool ShowsAsNew { get; init; }

    /// <summary>
    /// M88 (T568): the plan creates items by changing one that exists — a run's submission raises its findings — so the
    /// dialog names that item by its id, never as "new (not created yet)". It is still a creation: always confirmed, and
    /// one write of the lease's budget.
    /// </summary>
    public bool ShowsExistingItem { get; private init; }

    /// <summary>
    /// T356 review: false for an append (a finding note, an incident timeline entry) that leaves the item's own record
    /// and version as they were. It is shown and highlighted, but a screen's older copy of the item is not stale after it.
    /// </summary>
    public bool MovesVersion { get; init; } = true;

    /// <summary>
    /// M88 (T566): a write that leaves the item's record as it was (<see cref="MovesVersion"/> false) but adds to what a
    /// screen holds of it — an assessment run's answers and evidence. While it is applied, presence marks it in flight
    /// (<see cref="AgentPresence.BeginWrite"/>), so the run viewer holds its drafts back instead of saving over it.
    /// </summary>
    public bool GuardsInFlight { get; init; }

    /// <summary>
    /// T354 review: a localization key for what NetRisk itself does when the change lands (notifications, automations), shown
    /// in the confirmation dialog; null when nothing beyond the change happens.
    /// </summary>
    public string? SideEffectsKey { get; init; }

    /// <summary>
    /// M72 D4: localization keys of facts the user must tick, one box each, before the write dialog's Approve arms
    /// (<see cref="AgentWriteApproval.CanApprove"/>). Only a tool that declares <see cref="IAgentEditTool.AlwaysConfirms"/>
    /// may hand the dispatcher a plan with any: an acknowledgement is worth something only if the dialog is certain to
    /// appear, so the dispatcher refuses any other mix (<c>tool_failed</c>, nothing written).
    /// </summary>
    public IReadOnlyList<string> AcknowledgementKeys { get; init; } = Array.Empty<string>();

    /// <summary>
    /// M88 (T568): the number a box states, by its key ("{0} finding(s) will be created"); null when no box has one. Numbers
    /// only, so no text an agent or an item supplied ever reaches a box.
    /// </summary>
    public IReadOnlyDictionary<string, int>? AcknowledgementCounts { get; init; }

    /// <summary>What the creation made, once applied; null before, and for every other plan.</summary>
    public AgentCreatedItem? Created { get; private set; }

    /// <summary>
    /// M72: the fields of an update made in several calls (<c>update_risk_classification</c>: the risk, then its entity,
    /// then its score) that did not land because a later call failed after an earlier one had. Empty when the whole change
    /// landed. The dispatcher then answers <c>written_partially</c> and never "nothing was written".
    /// </summary>
    public IReadOnlyList<string> NotWritten { get; private set; } = Array.Empty<string>();

    /// <summary>Records, from inside the apply, the fields that did not land (<see cref="NotWritten"/>).</summary>
    public void ReportNotWritten(IEnumerable<string> fields) => NotWritten = fields.Distinct(StringComparer.Ordinal).ToList();

    /// <summary>
    /// T506: the answer of a tool whose result is not one <see cref="AgentEditResult"/> (a batch creation names every item
    /// it made or skipped). Set by the tool before it hands the plan over (nothing to write) or from inside the apply; the
    /// dispatcher checks it against the tool's declared <see cref="IAgentTool.ResultType"/> like any other result.
    /// </summary>
    public object? Result { get; private set; }

    /// <summary>The items a batch wrote, for presence and the activity panel (T506); empty for a single-item plan.</summary>
    public IReadOnlyList<AgentItemRef> Touched { get; private set; } = Array.Empty<AgentItemRef>();

    /// <summary>T506: the audit line of a batch — counts and ids only, composed by the tool, never a value.</summary>
    public string? AuditSummary { get; private set; }

    /// <summary>T521: the fields presence records for each touched item; null names each one created.</summary>
    public IReadOnlyList<string>? TouchedFields { get; private set; }

    /// <summary>
    /// T667: the fields presence records for each touched item when they differ from item to item (a batch over several
    /// findings: one moved its lifecycle, another got a risk link); null when <see cref="TouchedFields"/> names them all.
    /// </summary>
    public IReadOnlyDictionary<AgentItemRef, IReadOnlyList<string>>? TouchedFieldsByItem { get; private set; }

    /// <summary>Records a batch's answer, the items it wrote and its audit line (<see cref="Result"/>).</summary>
    public void ReportResult(object result, IEnumerable<AgentItemRef>? touched = null, string? auditSummary = null,
        IReadOnlyList<string>? touchedFields = null)
    {
        Result = result;
        Touched = touched?.ToList() ?? new List<AgentItemRef>();
        AuditSummary = auditSummary;
        TouchedFields = touchedFields;
        TouchedFieldsByItem = null;
    }

    /// <summary>T667: a batch's answer with the fields it wrote on each item, in the order the items were written.</summary>
    public void ReportResult(object result, IReadOnlyList<(AgentItemRef Item, IReadOnlyList<string> Fields)> touched,
        string? auditSummary)
    {
        Result = result;
        Touched = touched.Select(t => t.Item).Distinct().ToList();
        AuditSummary = auditSummary;
        TouchedFields = null;
        var byItem = new Dictionary<AgentItemRef, IReadOnlyList<string>>();
        foreach (var (item, fields) in touched)
            byItem[item] = byItem.TryGetValue(item, out var earlier) ? earlier.Concat(fields).Distinct().ToList() : fields;
        TouchedFieldsByItem = byItem;
    }

    /// <summary>The fields presence records for <paramref name="item"/>: its own (T667), else the batch's, else null.</summary>
    public IReadOnlyList<string>? FieldsTouchedOn(AgentItemRef item) =>
        TouchedFieldsByItem is { } byItem && byItem.TryGetValue(item, out var fields) ? fields : TouchedFields;

    /// <summary>
    /// T508: a plan that deletes (<c>delete_entity</c>). Only a tool that always confirms may hand one over — the dispatcher
    /// refuses any other mix — and its landing is audited as <see cref="AgentAuditKind.ToolDeleted"/>.
    /// </summary>
    public bool Deletes { get; init; }

    public AgentItemRef Item { get; }

    /// <summary>
    /// T658: the item the plan is really about when the dialog, presence and the activity panel show its parent as
    /// <see cref="Item"/> (a plan's task, an assessment's run): the audit and the answer name both. Null when it is the item.
    /// </summary>
    public AgentItemRef? Child { get; init; }

    /// <summary>What the audit calls the plan's item: "response_plan 1", or "response_plan 1 response_plan_task 11".</summary>
    public string AuditName => Child is null ? Item.ToString() : Item + " " + Child;

    /// <summary>The item's title as NetRisk holds it, clipped. Item text: shown to the user, never to the agent.</summary>
    public string ItemLabel { get; }

    public IReadOnlyList<AgentFieldChange> Changes { get; }

    /// <summary>The item's version as read: what an "unchanged" answer reports.</summary>
    public string? CurrentVersion { get; }

    /// <summary>"updated" or "created" — what the result reports once applied.</summary>
    public string Outcome { get; }

    public Task<string?> ApplyAsync(CancellationToken cancellationToken) => _apply(cancellationToken);
}

/// <summary>
/// A tool that changes data (T354). It never writes from <see cref="IAgentTool.InvokeAsync"/>: it prepares an
/// <see cref="AgentEditPlan"/>, and the dispatcher alone applies it after the edit lease, the per-write confirmation (when
/// the lease asks for it) and a second gate check. The registry refuses an edit tool that is not one of these.
/// </summary>
public interface IAgentEditTool : IAgentTool
{
    Task<AgentEditPlan> PrepareAsync(AgentToolCall call, JsonObject arguments, CancellationToken cancellationToken);

    /// <summary>
    /// T354: a tool that creates new items. Every one of its writes waits for the user's approval, whatever the lease, and
    /// only such a tool may hand the dispatcher a <see cref="AgentEditPlan.NewItem"/> plan.
    /// </summary>
    bool CreatesItems => false;

    /// <summary>
    /// M72 D1: every write of this tool waits for the user's approval, whatever the lease says — including a lease without
    /// confirm-each-write. A creating tool always confirms. The inventory pins it by name
    /// (<see cref="ReviewedAgentTool.AlwaysConfirms"/>), so a tool cannot quietly stop confirming.
    /// </summary>
    bool AlwaysConfirms => CreatesItems;

    /// <summary>
    /// M72 D1: whether a landed write of this tool spends the lease's <see cref="AgentWriteBudget"/>. A write that is always
    /// confirmed cannot be the one that tips a lease into "confirmed", nor be used up in a loop to reach a state where a
    /// cheaper tool runs unconfirmed, so it does not count — except a creation, which counts as it always did (T359 #6).
    /// The registry refuses a tool that declares anything else.
    /// </summary>
    bool CountsTowardsWriteBudget => !AlwaysConfirms || CreatesItems;
}

/// <summary>The bounds on what an agent may write (NRM §5.3.5 a maximum size on every input).</summary>
public static class AgentEditLimits
{
    // The shared limits (T588): the systemic API's entity writes are held to the same lengths.
    public const int TitleLength = SharedServices.DataPolicy.EntityEditLimits.TitleLength;
    public const int TextLength = SharedServices.DataPolicy.EntityEditLimits.TextLength;
    public const int NoteLength = SharedServices.DataPolicy.EntityEditLimits.NoteLength;
    public const int VersionLength = 32;

    /// <summary>A finding note or an incident timeline entry: <c>nr_actions.Message</c> is <c>varchar(255)</c> (T354).</summary>
    public const int ActionNoteLength = Model.DTO.IncidentTimelineEntryDto.MaxTextLength;

    /// <summary>T359 review #5: a value of more lines, or more blank lines in a row, could hide text below the fold.</summary>
    public const int MaxLines = 20;
    public const int MaxConsecutiveBlankLines = 3;
}

/// <summary>
/// T359 review #6: how many writes a lease without confirm-each-write may make before every further write of that lease
/// waits for the user's approval. A constant, so no agent request can raise it.
/// </summary>
public static class AgentWriteBudget
{
    public const int WritesWithoutConfirmation = 20;

    /// <summary>The activity panel's result for the notice that the budget was reached.</summary>
    public const string ConfirmationRequired = "confirmation_required";
}

/// <summary>
/// The item's concurrency token as the agent sees it (T354). None of the edited records has a server-side token, so the
/// version is a digest of the fields an agent can read and change plus the record's own update stamp. A tool reads the
/// item fresh, compares, and refuses a stale write; withheld fields are never part of it, so it reveals nothing.
/// </summary>
public static class AgentItemVersion
{
    public const string Prefix = "rev-";

    public static string Of(AgentItemRef item, params object?[] parts)
    {
        var text = new StringBuilder(item.ToString());
        foreach (var part in parts)
        {
            var value = part switch
            {
                null => "␀",
                DateTime dt => dt.ToString("O", CultureInfo.InvariantCulture),
                DateTimeOffset dto => dto.ToString("O", CultureInfo.InvariantCulture),
                IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                _ => part.ToString() ?? ""
            };
            text.Append('|').Append(value.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(value);
        }
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString()));
        return Prefix + Convert.ToHexString(digest, 0, 8).ToLowerInvariant();
    }
}

/// <summary>
/// Reads and screens an edit tool's arguments (T354). Every argument must be one the tool declares; a name that reads like
/// a credential, a value that looks like one, control characters or text over its bound are refused with a clean error
/// that never repeats what the agent sent.
/// </summary>
public sealed class AgentEditArgs
{
    public const string VersionArgument = "version";

    private readonly JsonObject _arguments;

    public AgentEditArgs(JsonObject arguments, JsonObject schema)
    {
        _arguments = arguments;
        var declared = schema["properties"] as JsonObject ?? new JsonObject();
        foreach (var (name, _) in arguments)
        {
            if (AgentSecretNames.IsCredentialLike(name))
                throw new AgentToolException(AgentToolErrors.Invalid,
                    "NetRisk never accepts a credential field from an agent. Nothing was written.");
            if (!declared.ContainsKey(name))
                throw new AgentToolException(AgentToolErrors.Invalid,
                    "An argument this tool does not declare was sent. Nothing was written.");
        }
    }

    public bool Has(string name) => _arguments[name] is not null;

    public int Id(string name)
    {
        var value = Integer(name) ?? throw Invalid(name, "is required and must be a positive integer");
        if (value < 1) throw Invalid(name, "must be a positive integer");
        return value;
    }

    public int? OptionalId(string name)
    {
        if (!Has(name)) return null;
        return Id(name);
    }

    /// <summary>
    /// The version the agent read: required, the token format only. <paramref name="name"/> is the argument that carries
    /// it — <c>version</c>, or M72's <c>techniques_version</c> for a risk's technique links.
    /// </summary>
    public string Version(string name = VersionArgument)
    {
        var text = String(name) ?? throw Invalid(name,
            $"is required: pass the '{name}' the read tool returned for this item");
        if (text.Length > AgentEditLimits.VersionLength || !text.StartsWith(AgentItemVersion.Prefix, StringComparison.Ordinal))
            throw Invalid(name, "is not a version NetRisk issued");
        return text;
    }

    /// <summary>
    /// M72: a required list of short strings (technique ids): a JSON array of <paramref name="minItems"/> to
    /// <paramref name="maxItems"/> strings, each trimmed, non-empty and at most <paramref name="maxLength"/> characters.
    /// Refused, never cut; the refusal names the item's position, never its text.
    /// </summary>
    public IReadOnlyList<string> Strings(string name, int minItems, int maxItems, int maxLength)
    {
        if (!Has(name)) throw Invalid(name, "is required");
        if (_arguments[name] is not JsonArray array) throw Invalid(name, "must be an array of strings");
        if (array.Count < minItems || array.Count > maxItems)
            throw Invalid(name, $"must hold {minItems} to {maxItems} items");
        var values = new List<string>(array.Count);
        for (var i = 0; i < array.Count; i++)
        {
            if (array[i] is not JsonValue v || v.GetValueKind() != JsonValueKind.String)
                throw Invalid(name, "must be an array of strings");
            var text = v.GetValue<string>().Trim();
            if (text.Length == 0 || text.Length > maxLength)
                throw Invalid(name, $"item {i + 1} must be 1 to {maxLength} characters");
            values.Add(text);
        }
        return values;
    }

    /// <summary>
    /// Text to store as the user's content, or null when absent. Trimmed; refused (never cut) over
    /// <paramref name="maxLength"/>, with control characters other than line breaks and tabs, or when it looks like a
    /// credential (<see cref="AgentDataPolicy.LooksLikeSecretValue"/>).
    /// </summary>
    public string? Text(string name, int maxLength, bool required = false, bool allowEmpty = false)
    {
        var raw = String(name);
        if (raw is null)
        {
            if (required) throw Invalid(name, "is required");
            return null;
        }
        var text = raw.Trim();
        if (text.Length == 0 && (required || !allowEmpty)) throw Invalid(name, "must not be empty");
        if (text.Length > maxLength) throw Invalid(name, $"must be at most {maxLength} characters");
        if (text.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')) ||
            text.Any(c => CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.Format or UnicodeCategory.LineSeparator
                or UnicodeCategory.ParagraphSeparator or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned))
            throw Invalid(name, "contains control or formatting characters");
        if (TooManyLineBreaks(text))
            throw Invalid(name, $"has too many line breaks (at most {AgentEditLimits.MaxLines} lines and " +
                                $"{AgentEditLimits.MaxConsecutiveBlankLines} blank lines in a row)");
        if (AgentDataPolicy.LooksLikeSecretValue(text))
            throw new AgentToolException(AgentToolErrors.Invalid,
                $"Argument '{name}' looks like a credential, which NetRisk never accepts from an agent. Nothing was written.");
        return text;
    }

    private static bool TooManyLineBreaks(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n', '\r');
        if (lines.Length > AgentEditLimits.MaxLines) return true;
        var blank = 0;
        foreach (var line in lines)
        {
            blank = line.Trim().Length == 0 ? blank + 1 : 0;
            if (blank > AgentEditLimits.MaxConsecutiveBlankLines) return true;
        }
        return false;
    }

    /// <summary>M77: an integer from <paramref name="min"/> to <paramref name="max"/>, or null when absent.</summary>
    public int? OptionalInt(string name, int min, int max)
    {
        if (!Has(name)) return null;
        var value = Integer(name) ?? throw Invalid(name, "must be an integer");
        if (value < min || value > max) throw Invalid(name, $"must be from {min} to {max}");
        return value;
    }

    /// <summary>
    /// M102: a number from <paramref name="min"/> to <paramref name="max"/> with at most <paramref name="decimals"/> decimal
    /// places, or null when absent. More places are refused, never rounded: the user approves the value that is stored.
    /// </summary>
    public decimal? OptionalNumber(string name, decimal min, decimal max, int decimals)
    {
        if (!Has(name)) return null;
        if (_arguments[name] is not JsonValue v || v.GetValueKind() != JsonValueKind.Number || !decimal.TryParse(v.ToJsonString(),
                NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
                CultureInfo.InvariantCulture, out var value))
            throw Invalid(name, "must be a number in range");
        if (value < min || value > max)
            throw Invalid(name, "must be from " + min.ToString(CultureInfo.InvariantCulture) + " to " +
                                max.ToString(CultureInfo.InvariantCulture));
        if (decimal.Round(value, decimals) != value) throw Invalid(name, $"must have at most {decimals} decimal places");
        return value;
    }

    /// <summary>
    /// M102: a moment in UTC written <c>yyyy-MM-dd</c> (its first instant) or <c>yyyy-MM-ddTHH:mm:ssZ</c>, or null when absent;
    /// refused (never guessed) in any other form, before <paramref name="min"/> or after <paramref name="max"/>.
    /// </summary>
    public DateTime? OptionalUtc(string name, DateTime min, DateTime max)
    {
        var text = String(name);
        if (text is null) return null;
        if (!DateTime.TryParseExact(text, new[] { "yyyy-MM-dd", "yyyy-MM-dd'T'HH:mm:ss'Z'" }, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var moment))
            throw Invalid(name, "must be written YYYY-MM-DD or YYYY-MM-DDTHH:MM:SSZ (UTC)");
        if (moment < min) throw Invalid(name, "is before " + min.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        if (moment > max) throw Invalid(name, "is in the future");
        return moment;
    }

    /// <summary>M102: a value of <typeparamref name="TEnum"/> by its snake_case name (<see cref="ReadTools.AgentSchema.Choice{TEnum}"/>), or null.</summary>
    public TEnum? OptionalChoice<TEnum>(string name) where TEnum : struct, Enum
    {
        var values = Enum.GetValues<TEnum>();
        var chosen = Choice(name, values.Select(ReadTools.AgentSchema.ChoiceName).ToArray());
        return chosen is null ? null : values.First(v => ReadTools.AgentSchema.ChoiceName(v) == chosen);
    }

    /// <summary>
    /// M77: a calendar date written <c>yyyy-MM-dd</c>, or null when absent; refused (never guessed) in any other form or
    /// outside <paramref name="min"/> to <paramref name="max"/>.
    /// </summary>
    public DateOnly? OptionalDate(string name, DateOnly min, DateOnly max)
    {
        var text = String(name);
        if (text is null) return null;
        if (text.Length != 10 || !DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var date))
            throw Invalid(name, "must be a date written yyyy-MM-dd");
        if (date < min || date > max)
            throw Invalid(name, "must be from " + min.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " to " +
                                max.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        return date;
    }

    /// <summary>
    /// M78: a list of 1 to <paramref name="maxItems"/> positive ids, or null when absent; refused (never cut or deduplicated)
    /// when it is not an array of positive integers, is empty or too long, or names an id twice.
    /// </summary>
    public IReadOnlyList<int>? IdList(string name, int maxItems)
    {
        if (!Has(name)) return null;
        if (_arguments[name] is not JsonArray array) throw Invalid(name, "must be an array of ids");
        if (array.Count < 1 || array.Count > maxItems) throw Invalid(name, $"must hold 1 to {maxItems} ids");
        var ids = new List<int>(array.Count);
        foreach (var item in array)
        {
            if (item is not JsonValue v || v.GetValueKind() != JsonValueKind.Number || !v.TryGetValue<double>(out var d)
                || d != Math.Floor(d) || d is < 1 or > int.MaxValue)
                throw Invalid(name, "must be an array of positive integer ids");
            ids.Add((int)d);
        }
        if (ids.Distinct().Count() != ids.Count) throw Invalid(name, "names an id twice");
        return ids;
    }

    /// <summary>
    /// T506: a required list of <paramref name="minItems"/> to <paramref name="maxItems"/> objects, each screened by the same
    /// rules as a whole call against <paramref name="itemSchema"/> (no undeclared or credential-like name). A problem in
    /// one item is refused with its position, never its text.
    /// </summary>
    public IReadOnlyList<AgentEditArgs> Objects(string name, int minItems, int maxItems, JsonObject itemSchema)
    {
        if (!Has(name)) throw Invalid(name, "is required");
        if (_arguments[name] is not JsonArray array) throw Invalid(name, "must be an array of objects");
        if (array.Count < minItems || array.Count > maxItems) throw Invalid(name, $"must hold {minItems} to {maxItems} items");
        var items = new List<AgentEditArgs>(array.Count);
        for (var i = 0; i < array.Count; i++)
        {
            if (array[i] is not JsonObject item) throw Invalid(name, $"item {i + 1} must be an object");
            try
            {
                items.Add(new AgentEditArgs(item, itemSchema));
            }
            catch (AgentToolException ex)
            {
                throw new AgentToolException(ex.Status, $"Item {i + 1} of '{name}': {ex.Message}");
            }
        }
        return items;
    }

    /// <summary>
    /// M87: an optional nested object, screened by the same rules as a whole call against <paramref name="schema"/> (no
    /// undeclared or credential-like name), or null when absent. A problem inside it is refused naming the object.
    /// </summary>
    public AgentEditArgs? Object(string name, JsonObject schema)
    {
        if (!Has(name)) return null;
        if (_arguments[name] is not JsonObject value) throw Invalid(name, "must be an object");
        try
        {
            return new AgentEditArgs(value, schema);
        }
        catch (AgentToolException ex)
        {
            throw new AgentToolException(ex.Status, $"In '{name}': {ex.Message}");
        }
    }

    /// <summary>T521: a string as sent, at most <paramref name="maxLength"/> long, unscreened (its own rules check it).</summary>
    public string? Raw(string name, int maxLength)
    {
        var text = String(name);
        if (text is not null && text.Length > maxLength) throw Invalid(name, $"must be at most {maxLength} characters");
        return text;
    }

    /// <summary>T506: a short identifier (letters, digits, '_', '-', '.'), or null when absent.</summary>
    public string? Identifier(string name, int maxLength)
    {
        var text = String(name);
        if (text is null) return null;
        if (text.Length == 0 || text.Length > maxLength ||
            !text.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.'))
            throw Invalid(name, $"must be 1 to {maxLength} letters, digits, '_', '-' or '.'");
        return text;
    }

    /// <summary>A boolean argument, or null when absent; any other JSON type is refused.</summary>
    public bool? Flag(string name)
    {
        if (!Has(name)) return null;
        if (_arguments[name] is JsonValue v && v.GetValueKind() is JsonValueKind.True or JsonValueKind.False)
            return v.GetValue<bool>();
        throw Invalid(name, "must be true or false");
    }

    /// <summary>One of <paramref name="allowed"/> (lower-case snake case), or null when absent.</summary>
    public string? Choice(string name, IReadOnlyCollection<string> allowed)
    {
        var value = String(name);
        if (value is null) return null;
        if (!allowed.Contains(value, StringComparer.Ordinal))
            throw Invalid(name, "must be one of: " + string.Join(", ", allowed));
        return value;
    }

    private string? String(string name)
    {
        if (!Has(name)) return null;
        if (_arguments[name] is JsonValue v && v.GetValueKind() == JsonValueKind.String) return v.GetValue<string>();
        throw Invalid(name, "must be a string");
    }

    private int? Integer(string name) =>
        _arguments[name] is JsonValue v && v.GetValueKind() == JsonValueKind.Number
        && v.TryGetValue<double>(out var d) && d == Math.Floor(d) && d is >= int.MinValue and <= int.MaxValue
            ? (int)d
            : null;

    private static AgentToolException Invalid(string name, string problem) =>
        new(AgentToolErrors.Invalid, $"Argument '{name}' {problem}. Nothing was written.");

    /// <summary>
    /// The refusal of a write whose item changed after the plan was made — typically while the change waited for the
    /// user's approval (review M63 #2). Nothing was written; the agent must read again.
    /// </summary>
    public static AgentToolException ChangedSincePrepared(string readTool) =>
        new(AgentToolErrors.Stale,
            "This item changed after your change was prepared (for example while it waited for the user's approval). " +
            $"Nothing was written. Read it again with {readTool} and retry with the new 'version' only if your change " +
            "still applies.");

    /// <summary>The refusal of a write against an item that changed since the agent read it (T354).</summary>
    public static AgentToolException Stale(string readTool) =>
        new(AgentToolErrors.Stale,
            $"This item changed since you read it. Nothing was written. Read it again with {readTool} and retry with the " +
            "new 'version' only if your change still applies.");
}

/// <summary>
/// An edit tool (T354): a name, a description, the permission it needs, its argument schema and one delegate that reads
/// the item fresh through ClientServices, checks the agent's version, validates as the GUI does and returns the plan.
/// </summary>
public sealed class AgentEditTool : IAgentEditTool
{
    private readonly JsonObject _schema;
    private readonly Func<AgentToolCall, AgentEditArgs, CancellationToken, Task<AgentEditPlan>> _prepare;

    /// <param name="resultType">
    /// T506: the result record when it is not <see cref="AgentEditResult"/> (a batch); the registry checks it is a clean
    /// allowlist and the dispatcher checks every answer against it.
    /// </param>
    public AgentEditTool(string name, string description, AgentToolPermission permission, JsonObject schema,
        Func<AgentToolCall, AgentEditArgs, CancellationToken, Task<AgentEditPlan>> prepare, bool createsItems = false,
        bool alwaysConfirms = false, Type? resultType = null)
    {
        Name = name;
        Description = description;
        Permission = permission;
        _schema = schema;
        _prepare = prepare;
        CreatesItems = createsItems;
        // A creating tool always confirms (T354), whatever the caller passed.
        AlwaysConfirms = alwaysConfirms || createsItems;
        ResultType = resultType ?? typeof(AgentEditResult);
    }

    public string Name { get; }
    public string Description { get; }
    public bool RequiresEdit => true;

    /// <inheritdoc />
    public bool CreatesItems { get; }

    /// <inheritdoc />
    public bool AlwaysConfirms { get; }
    public AgentToolPermission Permission { get; }
    public Type ResultType { get; }

    public JsonObject InputSchema() => (JsonObject)_schema.DeepClone();

    public Task<AgentEditPlan> PrepareAsync(AgentToolCall call, JsonObject arguments, CancellationToken cancellationToken) =>
        _prepare(call, new AgentEditArgs(arguments, _schema), cancellationToken);

    /// <summary>Never writes: an edit runs only through the dispatcher's confirmation gate (<see cref="PrepareAsync"/>).</summary>
    public Task<JsonObject> InvokeAsync(AgentToolCall call, JsonObject arguments, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Edit tools run only through the dispatcher's gate.");
}
