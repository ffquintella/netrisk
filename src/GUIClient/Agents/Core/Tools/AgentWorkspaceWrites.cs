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
using Model.DecisionCycle;
using Model.Exceptions;

namespace GUIClient.Agents.EditTools;

/// <summary>
/// M102 (S80): what the write tools of the risk-level registers share — the risks a write names, read and classified the
/// same way before the dialog and after it, the arguments they have in common, and one reading of what the server answered:
/// a refusal of its rules, or no answer at all, which is never "nothing was written".
/// </summary>
internal static class AgentWorkspaceWrites
{
    /// <summary>The risks one call may name: the user reads a row for each (the finding batches' cap).</summary>
    internal const int MaxRisksPerCall = 50;

    /// <summary>A reason the agent gives: at least this long, as close_risk asks, so "ok" is not one.</summary>
    internal const int ReasonMinLength = AgentRiskReviewTools.ReasonMinLength;

    internal static (string, JsonObject, bool) Version(string noun, string readTool, bool required = true, string? description = null) =>
        (AgentEditArgs.VersionArgument, new JsonObject
        {
            ["type"] = "string", ["maxLength"] = AgentEditLimits.VersionLength,
            ["description"] = description ?? $"The {noun}'s 'version' from {readTool}. A stale version is refused: read again."
        }, required);

    /// <summary>A free text NetRisk stores as the user's (review M63 #9).</summary>
    internal static (string, JsonObject, bool) Text(string name, int max, string description, bool required = false, int min = 0)
    {
        var (_, schema, _) = AgentSchema.Text(name, max, description + " " + AgentEditToolCatalog.StoredAsUserText);
        if (min > 0) schema["minLength"] = min;
        return (name, schema, required);
    }

    /// <summary>A moment in UTC (<see cref="AgentEditArgs.OptionalUtc"/>).</summary>
    internal static (string, JsonObject, bool) Moment(string name, string description, bool required = false) =>
        (name, new JsonObject
        {
            ["type"] = "string",
            ["description"] = description + " UTC, as YYYY-MM-DD or YYYY-MM-DDTHH:MM:SSZ; never in the future."
        }, required);

    internal static (string, JsonObject, bool) RiskIds(string name, string description, bool required) =>
        AgentSchema.IdList(name, MaxRisksPerCall, description) with { Item3 = required };

    /// <summary>A required reason, at least <see cref="ReasonMinLength"/> characters.</summary>
    internal static string Reason(AgentEditArgs args, string name, int max)
    {
        var reason = args.Text(name, max, required: true)!;
        return reason.Length >= ReasonMinLength
            ? reason
            : throw AgentRiskReviewTools.Invalid(name, $"must be at least {ReasonMinLength} characters");
    }

    internal static AgentToolException Required(string argument) => AgentRiskReviewTools.Invalid(argument, "is required");

    internal static AgentToolException RefusedByRule(string why) => new(AgentToolErrors.RefusedByRule, why + " Nothing was written.");

    // ---- risks -----------------------------------------------------------------------------------------------------

    /// <summary>
    /// The risks named, in the order asked, from the register this user is shown (closed included): one it does not list —
    /// missing or out of scope — gets one answer, and a withheld one refuses the whole call (T362).
    /// </summary>
    internal static async Task<List<Risk>> RisksAsync(AgentClassificationScope classification, AgentEditServices s,
        IReadOnlyCollection<int> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return new List<Risk>();
        var register = await s.Risks.GetAllRisksAsync(includeClosed: true) ?? throw AgentToolErrors.NoAnswerError();
        var byId = register.GroupBy(r => r.Id).ToDictionary(g => g.Key, g => g.First());
        var risks = new List<Risk>(ids.Count);
        foreach (var id in ids)
        {
            var risk = byId.GetValueOrDefault(id) ?? throw new AgentToolException(AgentToolErrors.NotFound,
                $"NetRisk has no risk #{Number(id)} visible to this user. Nothing was written.");
            await classification.EnsureVisibleAsync(AgentItemLinks.ForRisk(risk), edit: true, ct);
            risks.Add(risk);
        }
        return risks;
    }

    /// <summary>What the dialog says of a risk: a rename, a move or a closing while it was open makes the call stale.</summary>
    internal static string Shown(IEnumerable<Risk> risks) => string.Join("|", risks.Select(r =>
        AgentItemVersion.Of(new AgentItemRef(AgentItemKinds.Risk, r.Id), r.Subject, r.Status, r.EntityId)));

    /// <summary>The same risks read after the approval, under a view of its own: moved or gone is stale, classified withheld.</summary>
    internal static async Task<List<Risk>> RisksUnchangedAsync(AgentClassificationScope classification, AgentEditServices s,
        IReadOnlyList<int> ids, string shown, string readTool, CancellationToken ct)
    {
        List<Risk> now;
        try
        {
            now = await RisksAsync(classification, s, ids, ct);
        }
        catch (AgentToolException ex) when (ex.Status == AgentToolErrors.NotFound)
        {
            throw AgentEditArgs.ChangedSincePrepared(readTool);
        }
        return Shown(now) == shown ? now : throw AgentEditArgs.ChangedSincePrepared(readTool);
    }

    /// <summary>“Subject” (#id), one clean line: the user's dialog only, never an answer to the agent (S80 D3).</summary>
    internal static string Named(Risk risk) => AgentEntityResponsibleTools.Quoted(risk.Subject) + " (#" + Number(risk.Id) + ")";

    internal static bool IsClosed(Risk risk) =>
        string.Equals(risk.Status, AgentRiskReviewTools.ClosedStatus, StringComparison.OrdinalIgnoreCase);

    // ---- reassessment ----------------------------------------------------------------------------------------------

    /// <summary>One dialog row per risk a reassessment event reaches, by what NetRisk does with it (S49 §4.7, S50 §4.3).</summary>
    internal const string ReassessedFieldPrefix = "reassessed risk #";
    internal const string ReopenedFieldPrefix = "reopened risk #";
    internal const string SkippedFieldPrefix = "skipped risk #";

    internal static IReadOnlyList<string> ReassessmentFieldPrefixes { get; } =
        new[] { ReassessedFieldPrefix, ReopenedFieldPrefix, SkippedFieldPrefix };

    /// <summary>
    /// What an event of one trigger type does to the risks it names: an open one gets a review request; a closed one is
    /// reopened when its live archive watches the type, and is otherwise skipped.
    /// </summary>
    internal sealed record Reassessment(IReadOnlyList<Risk> Reassessed, IReadOnlyList<Risk> Reopened, IReadOnlyList<Risk> Skipped)
    {
        internal static Reassessment None { get; } = new([], [], []);

        /// <summary>The risks the event writes on.</summary>
        internal IReadOnlyList<Risk> Reached => Reassessed.Concat(Reopened).ToList();

        internal IEnumerable<AgentFieldChange> Rows() =>
            Reassessed.Select(r => new AgentFieldChange(ReassessedFieldPrefix + Number(r.Id), null, Named(r)))
                .Concat(Reopened.Select(r => new AgentFieldChange(ReopenedFieldPrefix + Number(r.Id), null, Named(r))))
                .Concat(Skipped.Select(r => new AgentFieldChange(SkippedFieldPrefix + Number(r.Id), null, Named(r) + ": closed")));

        /// <summary>For presence: a review request on each risk reached, and the status of one that is reopened.</summary>
        internal IEnumerable<(AgentItemRef Item, IReadOnlyList<string> Fields)> Touched() =>
            Reassessed.Select(r => (Ref(r), (IReadOnlyList<string>)new[] { "review_requested" }))
                .Concat(Reopened.Select(r => (Ref(r), (IReadOnlyList<string>)new[] { "status", "review_requested" })));

        /// <summary>The same outcome for the same risks: what two reads are compared by.</summary>
        internal string Key => string.Join(";", new[] { Reassessed, Reopened, Skipped }.Select(Shown));

        private static AgentItemRef Ref(Risk risk) => new(AgentItemKinds.Risk, risk.Id);
    }

    /// <summary>Reads the live archive of each closed risk (<c>GET /RiskArchive/Risks/{riskId}</c>) to tell which are reopened.</summary>
    internal static async Task<Reassessment> ReassessmentOfAsync(IDecisionCycleService archives, IReadOnlyList<Risk> risks,
        ReassessmentTriggerType type)
    {
        var reopened = new List<Risk>();
        var skipped = new List<Risk>();
        foreach (var risk in risks.Where(IsClosed))
        {
            var live = (await archives.GetRiskArchivesAsync(risk.Id) ?? throw AgentToolErrors.NoAnswerError())
                .Any(a => a.State == RiskArchiveState.Live && (a.Conditions ?? new()).Any(c => c.TriggerType == type));
            (live ? reopened : skipped).Add(risk);
        }
        return new Reassessment(risks.Where(r => !IsClosed(r)).ToList(), reopened, skipped);
    }

    // ---- the write -------------------------------------------------------------------------------------------------

    /// <summary>
    /// The write, sent once. A refusal of the server's rules (409, 422) is answered <paramref name="refused"/>, never its own
    /// sentence, which may name an item the policy withholds. No answer — a transport failure or a server error, after which
    /// the change may still have landed — is <see cref="AgentAssessmentRunTools.WriteUnconfirmed"/>, unless
    /// <paramref name="landed"/> finds it in what NetRisk holds now.
    /// </summary>
    internal static async Task<T> SendAsync<T>(Func<Task<T>> write, string refused, string readTool,
        Func<Task<T?>>? landed = null) where T : class
    {
        T? answer;
        try
        {
            answer = await write();
        }
        catch (Exception ex) when (IsRuleRefusal(ex))
        {
            throw RefusedByRule(refused);
        }
        catch (Exception ex) when (MayHaveLanded(ex))
        {
            answer = null;
        }
        if (answer is not null) return answer;
        if (landed is not null && await TryReadAsync(landed) is { } found) return found;
        throw new AgentToolException(AgentAssessmentRunTools.WriteUnconfirmed,
            "NetRisk did not confirm this change, so it cannot tell whether it was made. Do not assume nothing changed and " +
            $"do not send it again: read it with {readTool} first.") { MayHaveLanded = true };
    }

    /// <summary><see cref="SendAsync{T}"/> for a call that answers nothing.</summary>
    internal static Task SendAsync(Func<Task> write, string refused, string readTool) => SendAsync(async () =>
    {
        await write();
        return Sent;
    }, refused, readTool);

    private static readonly object Sent = new();

    /// <summary>A read made for the answer only: null, logged, when it fails — the write it follows has landed.</summary>
    internal static async Task<T?> TryReadAsync<T>(Func<Task<T?>> read) where T : class
    {
        try
        {
            return await read();
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning("Workspace tool: a read back could not be done ({Error})", ex.GetType().Name);
            return null;
        }
    }

    internal static bool IsRuleRefusal(Exception ex) => ex switch
    {
        RuleBrokenException => true,
        InvalidHttpRequestException { StatusCode: { } status } => (int)status is 409 or 422,
        // T658: the clients that wrap the transport's exception keep the status there.
        RestComunicationException { InnerException: System.Net.Http.HttpRequestException { StatusCode: { } status } } =>
            (int)status is 409 or 422,
        _ => false
    };

    /// <summary>
    /// A 5xx does not say the write failed: recording a reading, for one, saves it and only then evaluates the indicator
    /// (<c>MonitoringService.RecordReadingAsync</c>). An answer with no status, or one that does not parse, is one that lost its body.
    /// </summary>
    private static bool MayHaveLanded(Exception ex) => AgentAssessmentRunTools.IsUnconfirmed(ex) || ex is InvalidHttpRequestException
        { StatusCode: null } || ex is InvalidHttpRequestException { StatusCode: { } status } && (int)status >= 500
        || ex is System.Text.Json.JsonException;

    // ---- how a value reads in the dialog ---------------------------------------------------------------------------

    internal static string Number(int id) => id.ToString(CultureInfo.InvariantCulture);

    internal static string Number(decimal value) => value.ToString("0.############", CultureInfo.InvariantCulture);

    internal static string Moment(DateTime utc) => utc.TimeOfDay == TimeSpan.Zero
        ? utc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
        : utc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " UTC";
}
