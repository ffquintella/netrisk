using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using DAL.Entities;
using Model.Assessments;
using Model.Exceptions;

namespace GUIClient.Agents;

/// <summary>
/// M88 (T566): one question of a run as the server holds it — its value, option, entity (or that it is withheld), comment
/// and how many evidence files it has. What the run viewer compares to tell an agent's write from its own.
/// </summary>
public sealed record AssessmentRunAnswerState(string Value, int? OptionId, int? EntityId, bool Redacted, string Comment, int Evidence)
{
    public static AssessmentRunAnswerState Empty { get; } = new("", null, null, false, "", 0);

    /// <summary>The same answer: value, option, entity and redaction (not the comment, not the evidence).</summary>
    public bool SameAnswer(AssessmentRunAnswerState other) =>
        Value == other.Value && OptionId == other.OptionId && EntityId == other.EntityId && Redacted == other.Redacted;

    public bool SameComment(AssessmentRunAnswerState other) => Comment == other.Comment;
}

/// <summary>M88 (T566): what one reconciliation of the viewer's pending drafts with the server decided.</summary>
/// <param name="Deferred">An agent's write to the run is landing now: nothing may be saved yet; the drafts stay pending.</param>
/// <param name="Fresh">The server's answers read now, when they were read (an agent wrote since the viewer's copy).</param>
/// <param name="AgentChanged">The questions whose answer, comment or evidence an agent changed since the viewer's copy.</param>
/// <param name="DroppedAnswers">Pending answers not saved: an agent answered those questions meanwhile; its answer stays.</param>
/// <param name="DroppedComments">Pending comments not saved, for the same reason.</param>
public sealed record AssessmentRunReconciliation(bool Deferred, AgentItemChange? Writing,
    IReadOnlyDictionary<int, AssessmentRunAnswerState>? Fresh, IReadOnlySet<int> AgentChanged,
    IReadOnlySet<int> DroppedAnswers, IReadOnlySet<int> DroppedComments)
{
    public static AssessmentRunReconciliation Nothing { get; } = new(false, null, null, new HashSet<int>(), new HashSet<int>(),
        new HashSet<int>());
}

/// <summary>
/// M88 (T566, S74 D14): the run viewer's side of co-work, Avalonia-free so <c>GUIClient.Tests</c> runs it. It hears an
/// agent's write to the run the moment it lands; before a debounced draft is sent the answers are read again, and a draft
/// for a question the agent answered meanwhile is never sent. Nothing is sent while an agent's write is landing. The server
/// submits the run from the answers it holds (T567); what the viewer says when it did not is <see cref="SubmitFailureKey"/>.
/// </summary>
public sealed class AssessmentRunCowork : IDisposable
{
    private readonly AgentPresence? _presence;
    private readonly object _gate = new();
    private long _agentChanges;
    private long _baselineAt;
    private Dictionary<int, AssessmentRunAnswerState> _baseline = new();

    /// <summary>The viewer's notice when a draft was not saved over an agent's answer: {0} the agent, {1} the questions.</summary>
    public const string DraftNotSavedKey = "AssessmentRunAgentDraftNotSavedMSG";

    /// <summary>The viewer's line while an agent's write to the run is landing: {0} the agent.</summary>
    public const string AgentWritingKey = "AssessmentRunAgentWritingMSG";

    /// <summary>The viewer's notice when an answer could not be saved before a submission: nothing was submitted.</summary>
    public const string SubmitReadFailedKey = "AssessmentRunSubmitReadFailedMSG";

    // T567: why the server did not submit the run (SubmitFailureKey).
    public const string AlreadySubmittedKey = "AssessmentRunAlreadySubmittedMSG";
    public const string RunCancelledKey = "AssessmentRunCancelledMSG";
    public const string SubmitOutsideScopeKey = "AssessmentRunSubmitOutsideScopeMSG";
    public const string SubmitForbiddenKey = "AssessmentRunSubmitForbiddenMSG";
    public const string SubmitNotFoundKey = "AssessmentRunSubmitNotFoundMSG";
    public const string SubmitFailedKey = "AssessmentRunSubmitFailedMSG";

    /// <summary>The tooltip of a question an agent answered, commented or gave evidence: {0} the agent.</summary>
    public const string QuestionChangedTipKey = "AssessmentRunAgentQuestionTip";

    /// <summary>Every string the viewer's co-work shows (each resolves in the three cultures).</summary>
    public static IReadOnlyList<string> DialogKeys { get; } = new[]
    {
        DraftNotSavedKey, AgentWritingKey, SubmitReadFailedKey, QuestionChangedTipKey, AlreadySubmittedKey, RunCancelledKey,
        SubmitOutsideScopeKey, SubmitForbiddenKey, SubmitNotFoundKey, SubmitFailedKey
    };

    /// <param name="presence">The agent runtime's presence; null without one (a test host), when nothing is ever held back.</param>
    public AssessmentRunCowork(AgentPresence? presence, int runId)
    {
        _presence = presence;
        Item = new AgentItemRef(AgentItemKinds.AssessmentRun, runId);
        if (_presence is not null) _presence.ItemChanged += OnItemChanged;
    }

    /// <summary>The run, as presence and the run tools name it.</summary>
    public AgentItemRef Item { get; }

    /// <summary>Raised, on any thread, when an agent's write to this run landed (the viewer refreshes on the UI thread).</summary>
    public event Action<AgentItemChange>? AgentChanged;

    /// <summary>The last agent change heard on this run, if any.</summary>
    public AgentItemChange? LastChange { get; private set; }

    /// <summary>The server's answers as the viewer last read them, by question.</summary>
    public IReadOnlyDictionary<int, AssessmentRunAnswerState> Baseline
    {
        get
        {
            lock (_gate) return new Dictionary<int, AssessmentRunAnswerState>(_baseline);
        }
    }

    private void OnItemChanged(AgentItemChange change)
    {
        if (change.Item != Item) return;
        Interlocked.Increment(ref _agentChanges);
        LastChange = change;
        AgentChanged?.Invoke(change);
    }

    /// <summary>How many agent changes to this run were heard so far: read it before reading the answers, then <see cref="Load(IReadOnlyDictionary{int, AssessmentRunAnswerState}, long)"/>.</summary>
    public long Heard => Interlocked.Read(ref _agentChanges);

    /// <summary>The viewer read the server's answers: they are its copy, as of every agent change heard so far.</summary>
    public void Load(IReadOnlyDictionary<int, AssessmentRunAnswerState> snapshot) => Load(snapshot, Interlocked.Read(ref _agentChanges));

    /// <summary>The same for answers read after <paramref name="heard"/> (<see cref="Heard"/>) changes: a later one makes it stale.</summary>
    public void Load(IReadOnlyDictionary<int, AssessmentRunAnswerState> snapshot, long heard)
    {
        lock (_gate)
        {
            _baseline = new Dictionary<int, AssessmentRunAnswerState>(snapshot);
            _baselineAt = heard;
        }
    }

    /// <summary>The viewer's own save of a question landed: the server now holds <paramref name="state"/> for it.</summary>
    public void Saved(int questionId, AssessmentRunAnswerState state)
    {
        lock (_gate) _baseline[questionId] = state;
    }

    /// <summary>The state the viewer last knew for <paramref name="questionId"/>.</summary>
    public AssessmentRunAnswerState StateOf(int questionId)
    {
        lock (_gate) return _baseline.GetValueOrDefault(questionId) ?? AssessmentRunAnswerState.Empty;
    }

    /// <summary>The agents' changes to the run the user has not marked as seen (what the viewer keeps lit), or null.</summary>
    public AgentItemChange? Unacknowledged() => _presence?.Unacknowledged(Item);

    /// <summary>An agent's write to the run being applied now, if any (nothing may be sent meanwhile).</summary>
    public AgentItemChange? WriteInFlight() => _presence?.WriteInFlight(Item);

    /// <summary>
    /// Whether one draft may be sent now: no agent write to the run is landing and none landed since the viewer's copy.
    /// Asked right before each request, so the window an agent's write can slip into is one request wide.
    /// </summary>
    public bool MaySave()
    {
        if (_presence is null) return true;
        if (WriteInFlight() is not null) return false;
        lock (_gate) return _baselineAt == Interlocked.Read(ref _agentChanges);
    }

    /// <summary>
    /// Before any pending draft (question ids) is sent: with no agent change since the viewer's copy every draft may go;
    /// while an agent's write lands none may (deferred). Otherwise the answers are read again, a draft for a question whose
    /// answer or comment the agent changed is dropped, and the fresh read becomes the copy. A failed read defers.
    /// </summary>
    public async Task<AssessmentRunReconciliation> ReconcileAsync(IReadOnlyCollection<int> pendingAnswers,
        IReadOnlyCollection<int> pendingComments, Func<Task<IReadOnlyDictionary<int, AssessmentRunAnswerState>?>> readServer)
    {
        if (_presence is null) return AssessmentRunReconciliation.Nothing;
        if (WriteInFlight() is { } writing)
            return AssessmentRunReconciliation.Nothing with { Deferred = true, Writing = writing };
        var heard = Interlocked.Read(ref _agentChanges);
        Dictionary<int, AssessmentRunAnswerState> before;
        lock (_gate)
        {
            if (_baselineAt == heard) return AssessmentRunReconciliation.Nothing;
            before = new Dictionary<int, AssessmentRunAnswerState>(_baseline);
        }

        var fresh = await readServer();
        if (fresh is null) return AssessmentRunReconciliation.Nothing with { Deferred = true };
        var changed = Changed(before, fresh);
        var droppedAnswers = pendingAnswers.Where(q => !State(before, q).SameAnswer(State(fresh, q))).ToHashSet();
        var droppedComments = pendingComments.Where(q => !State(before, q).SameComment(State(fresh, q))).ToHashSet();
        Load(fresh, heard);
        return new AssessmentRunReconciliation(false, null, fresh, changed, droppedAnswers, droppedComments);
    }

    private static AssessmentRunAnswerState State(IReadOnlyDictionary<int, AssessmentRunAnswerState> states, int questionId) =>
        states.GetValueOrDefault(questionId) ?? AssessmentRunAnswerState.Empty;

    // ---- pure helpers -----------------------------------------------------------------------------------------------

    /// <summary>The server's answers by question: the viewer's rows (answer, comment) and the evidence files of each.</summary>
    public static IReadOnlyDictionary<int, AssessmentRunAnswerState> Snapshot(IEnumerable<AssessmentRunAnswer> drafts,
        IEnumerable<AssessmentAnswerEvidence> evidence)
    {
        var files = evidence.GroupBy(e => e.QuestionId).ToDictionary(g => g.Key, g => g.Count());
        var states = new Dictionary<int, AssessmentRunAnswerState>();
        foreach (var row in drafts.GroupBy(d => d.AssessmentQuestionId).Select(g => g.First()))
            states[row.AssessmentQuestionId] = row.EntityRedacted
                ? new AssessmentRunAnswerState("", null, null, true, row.Comment?.Trim() ?? "", files.GetValueOrDefault(row.AssessmentQuestionId))
                : new AssessmentRunAnswerState(AssessmentAnswerLink.DecodeText(row.AnswerContentJson), row.AssessmentAnswerId,
                    row.EntityId, false, row.Comment?.Trim() ?? "", files.GetValueOrDefault(row.AssessmentQuestionId));
        foreach (var (questionId, count) in files.Where(f => !states.ContainsKey(f.Key)))
            states[questionId] = AssessmentRunAnswerState.Empty with { Evidence = count };
        return states;
    }

    /// <summary>The state one row the server returned stands for (the viewer's own save), with the question's file count.</summary>
    public static AssessmentRunAnswerState FromRow(AssessmentRunAnswer row, int evidence) =>
        Snapshot(new[] { row }, Array.Empty<AssessmentAnswerEvidence>())[row.AssessmentQuestionId] with { Evidence = evidence };

    /// <summary>The questions whose answer, comment or evidence differ between two reads.</summary>
    public static IReadOnlySet<int> Changed(IReadOnlyDictionary<int, AssessmentRunAnswerState> before,
        IReadOnlyDictionary<int, AssessmentRunAnswerState> after) =>
        before.Keys.Union(after.Keys).Where(q => State(before, q) != State(after, q)).ToHashSet();

    /// <summary>
    /// T567: the line the viewer shows when the server did not submit the run, by what it answered — never its text. Anything
    /// that is not a typed answer (no answer, a time-out, a server error) says the run may be submitted: it is read again.
    /// </summary>
    public static string SubmitFailureKey(Exception ex) => ex switch
    {
        RuleBrokenException { RuleName: AssessmentRunSubmissionRules.RunSubmitted } => AlreadySubmittedKey,
        RuleBrokenException { RuleName: AssessmentRunSubmissionRules.RunCancelled } => RunCancelledKey,
        RuleBrokenException { RuleName: AssessmentRunSubmissionRules.EntityOutsideScope } => SubmitOutsideScopeKey,
        DataNotFoundException => SubmitNotFoundKey,
        InvalidHttpRequestException { StatusCode: HttpStatusCode.Forbidden } => SubmitForbiddenKey,
        _ => SubmitFailedKey
    };

    /// <summary>The questions a notice names: at most <paramref name="max"/> ids, then how many more.</summary>
    public static string Summary(IEnumerable<int> questionIds, int max = 6)
    {
        var ids = questionIds.OrderBy(i => i).Select(i => "#" + i.ToString(CultureInfo.InvariantCulture)).ToList();
        return ids.Count <= max
            ? string.Join(", ", ids)
            : string.Join(", ", ids.Take(max)) + ", … (+" + (ids.Count - max).ToString(CultureInfo.InvariantCulture) + ")";
    }

    public void Dispose()
    {
        if (_presence is not null) _presence.ItemChanged -= OnItemChanged;
    }
}
