using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using GUIClient.Agents.EditTools;

namespace GUIClient.Agents;

/// <summary>
/// M87 (T554): an agent's change that makes a copy the assessment builder holds older than the server's. While
/// <see cref="InFlight"/>, the change is an approved write still being applied (nothing of it may have landed yet).
/// </summary>
public sealed record AssessmentBuilderConflict(AgentItemChange Change, bool InFlight);

/// <summary>
/// M87 (T554): one server copy a builder write would send: when it was read, and — once an agent's change made it stale —
/// that change. <see cref="StaleBy"/> outlives <see cref="AgentPresence.Clear"/> (sign-out, user switch, server stop).
/// </summary>
public readonly record struct AssessmentBuilderCopy(DateTimeOffset LoadedAt, AgentItemChange? StaleBy = null);

/// <summary>M87 (T554): what became of one builder write.</summary>
public enum AssessmentBuilderSaveStatus
{
    /// <summary>Sent, and the server took it.</summary>
    Saved,

    /// <summary>Sent, and the server refused it or it failed.</summary>
    Failed,

    /// <summary>Never sent: an agent's change makes the builder's copy stale (<see cref="AssessmentBuilderSave.Conflict"/>).</summary>
    Refused
}

/// <summary>M87 (T554): the outcome of <see cref="AssessmentBuilderCowork.SaveAsync"/>.</summary>
public sealed record AssessmentBuilderSave(AssessmentBuilderSaveStatus Status, AssessmentBuilderConflict? Conflict = null);

/// <summary>M87 (T554): how the builder's cards follow an agent's change (<see cref="AssessmentBuilderCowork.PlanRefresh{T}"/>).</summary>
/// <param name="Kept">Cards that stay as they are: they hold unsaved work (being added, or edited and not saved).</param>
/// <param name="Rebuild">The server's questions to build a card for, in the server's order — every one but a kept card's.</param>
/// <param name="Reopen">The question whose card was open without edits: its new card opens in edit mode again.</param>
/// <param name="Stale">The kept cards of questions that exist on the server: their copy is older than the agent's change.</param>
/// <param name="NewIds">Questions no load of this builder has seen before (an agent's batch creation lights them).</param>
public sealed record AssessmentBuilderRefresh<T>(IReadOnlyList<T> Kept, IReadOnlyList<int> Rebuild, int? Reopen,
    IReadOnlyList<T> Stale, IReadOnlySet<int> NewIds) where T : class;

/// <summary>
/// M87 (T554, S73): the assessment builder's side of co-work, Avalonia-free so <c>GUIClient.Tests</c> runs it. A card, a
/// reorder or a deletion is never sent while an approved agent write to the assessment is being applied, nor when a copy
/// it would send was loaded before an agent's write to the assessment landed — one version for the whole structure (S73
/// D5), so any agent change to it makes every older copy stale. It also decides which cards an agent's change lights and
/// how the cards follow it without losing unsaved work.
/// </summary>
public sealed class AssessmentBuilderCowork
{
    private readonly AgentPresence? _presence;

    /// <param name="presence">The agent runtime's presence; null without one (a test host), when nothing is ever refused.</param>
    public AssessmentBuilderCowork(AgentPresence? presence, int assessmentId)
    {
        _presence = presence;
        Item = new AgentItemRef(AgentItemKinds.Assessment, assessmentId);
    }

    /// <summary>The assessment, as presence and the structure tools name it.</summary>
    public AgentItemRef Item { get; }

    /// <summary>
    /// The agent change that forbids sending <paramref name="copies"/>, or null. An approved write
    /// being applied forbids every write, a creation's included; otherwise the oldest copy decides (a reorder sends several),
    /// and a copy already marked stale refuses on its own. A card being added holds no server copy, so it contributes none.
    /// </summary>
    public AssessmentBuilderConflict? Conflict(IEnumerable<AssessmentBuilderCopy> copies)
    {
        if (_presence is null) return null;
        if (_presence.WriteInFlight(Item) is { } writing) return new AssessmentBuilderConflict(writing, true);
        var held = copies.ToList();
        if (held.Count == 0) return null;
        if (_presence.ChangedSince(Item, held.Min(c => c.LoadedAt)) is { } landed) return new AssessmentBuilderConflict(landed, false);
        // Review #1: a card marked stale stays refused once presence forgot the change (sign-out, user switch, server stop).
        return held.Select(c => c.StaleBy).OfType<AgentItemChange>().FirstOrDefault() is { } remembered
            ? new AssessmentBuilderConflict(remembered, false)
            : null;
    }

    /// <summary>
    /// Runs one builder write (<paramref name="save"/>) only when <see cref="Conflict"/> allows it; otherwise it is never
    /// called and the answer names the agent's change. An exception from the save reaches the caller.
    /// </summary>
    public async Task<AssessmentBuilderSave> SaveAsync(IEnumerable<AssessmentBuilderCopy> copies, Func<Task<bool>> save)
    {
        if (Conflict(copies) is { } conflict)
            return new AssessmentBuilderSave(AssessmentBuilderSaveStatus.Refused, conflict);
        return new AssessmentBuilderSave(await save() ? AssessmentBuilderSaveStatus.Saved : AssessmentBuilderSaveStatus.Failed);
    }

    /// <summary>The rows agents changed on the assessment that the user has not marked as seen or saved over yet.</summary>
    public IReadOnlyList<string> PendingFields() => _presence?.Unacknowledged(Item)?.Fields ?? Array.Empty<string>();

    // ---- which cards light -----------------------------------------------------------------------------------------

    /// <summary>Row prefixes that name a question (<c>question_&lt;id&gt;.…</c>, <c>rule_of_question_&lt;id&gt;</c>) or an option (<c>option_&lt;id&gt;.…</c>).</summary>
    public static IReadOnlyList<string> CardPrefixes { get; } = new[]
    {
        AgentAssessmentStructureTools.QuestionFieldPrefix, AgentAssessmentStructureTools.RuleFieldPrefix,
        AgentAssessmentStructureTools.OptionFieldPrefix
    };

    /// <summary>The row prefix of a batch's new question (<c>item_&lt;n&gt;.…</c>): by position, never by id.</summary>
    public static string NewQuestionPrefix => AgentAssessmentStructureTools.BatchItemFieldPrefix;

    /// <summary>Rows no card shows: the run impact and the assessment's own name. The builder's notice names them.</summary>
    public static IReadOnlyList<string> NoticeOnlyPrefixes { get; } = new[]
    {
        AgentAssessmentStructureTools.ImpactPrefix, AgentAssessmentStructureTools.AssessmentFieldPrefix
    };

    /// <summary>
    /// The questions whose card shows one of <paramref name="fields"/>: a question's or a rule's row by its id, an option's
    /// by the question <paramref name="optionOwners"/> says holds it. A row naming nothing the builder knows lights nothing
    /// (the notice still names it).
    /// </summary>
    public static IReadOnlySet<int> ChangedQuestions(IEnumerable<string> fields, IReadOnlyDictionary<int, int> optionOwners) =>
        fields.Select(f => QuestionOf(f, optionOwners)).OfType<int>().ToHashSet();

    /// <summary>The rows of <paramref name="fields"/> that light question <paramref name="questionId"/>'s card: what its save ends.</summary>
    public static IReadOnlyList<string> FieldsOfQuestion(IEnumerable<string> fields, int questionId,
        IReadOnlyDictionary<int, int> optionOwners) =>
        fields.Where(f => QuestionOf(f, optionOwners) == questionId).ToList();

    /// <summary>Whether an agent created questions in a batch (<c>item_&lt;n&gt;.…</c> rows).</summary>
    public static bool CreatesQuestions(IEnumerable<string> fields) =>
        fields.Any(f => f.StartsWith(NewQuestionPrefix, StringComparison.Ordinal));

    private static int? QuestionOf(string field, IReadOnlyDictionary<int, int> optionOwners)
    {
        if (Id(field, AgentAssessmentStructureTools.RuleFieldPrefix, wholeRest: true) is { } ruleOf) return ruleOf;
        if (Id(field, AgentAssessmentStructureTools.QuestionFieldPrefix, wholeRest: false) is { } question) return question;
        if (Id(field, AgentAssessmentStructureTools.OptionFieldPrefix, wholeRest: false) is { } option)
            return optionOwners.TryGetValue(option, out var owner) ? owner : null;
        return null;
    }

    /// <summary>The id after <paramref name="prefix"/>: the whole rest of the row, or the digits before its first dot.</summary>
    private static int? Id(string field, string prefix, bool wholeRest)
    {
        if (!field.StartsWith(prefix, StringComparison.Ordinal)) return null;
        var rest = field[prefix.Length..];
        var dot = rest.IndexOf('.');
        if (wholeRest ? dot >= 0 : dot <= 0) return null;
        var digits = wholeRest ? rest : rest[..dot];
        return digits.Length > 0 && digits.All(char.IsAsciiDigit) &&
               int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0
            ? id
            : null;
    }

    // ---- the refresh -----------------------------------------------------------------------------------------------

    /// <summary>
    /// How the builder's <paramref name="cards"/> follow an agent's change, given the server's question ids now
    /// (<paramref name="freshIds"/>) and every id this builder loaded before (<paramref name="knownIds"/>). A card with
    /// unsaved work — being added (id 0), or edited and not saved, open or not — is kept as it is, so nothing the user typed
    /// is lost; an existing one is then stale, and its save is refused until the user reloads it. Every other card is
    /// rebuilt from the server; one open without edits reopens on the new copy.
    /// </summary>
    public static AssessmentBuilderRefresh<T> PlanRefresh<T>(IReadOnlyList<T> cards, Func<T, int> id, Func<T, bool> editing,
        Func<T, bool> dirty, IReadOnlyCollection<int> freshIds, IReadOnlySet<int> knownIds) where T : class
    {
        var kept = cards.Where(c => id(c) <= 0 || dirty(c)).ToList();
        var keptIds = kept.Select(id).Where(i => i > 0).ToHashSet();
        var fresh = freshIds.ToHashSet();
        var reopen = cards.Where(c => id(c) > 0 && editing(c) && !dirty(c) && fresh.Contains(id(c)))
            .Select(c => (int?)id(c)).FirstOrDefault();
        return new AssessmentBuilderRefresh<T>(kept, freshIds.Where(i => !keptIds.Contains(i)).ToList(), reopen,
            kept.Where(c => id(c) > 0).ToList(), freshIds.Where(i => !knownIds.Contains(i)).ToHashSet());
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------

    /// <summary>The rows a refusal names: at most <paramref name="max"/>, then how many more.</summary>
    public static string Summary(IReadOnlyList<string> fields, int max = 6) =>
        fields.Count <= max
            ? string.Join(", ", fields)
            : string.Join(", ", fields.Take(max)) + ", … (+" + (fields.Count - max).ToString(CultureInfo.InvariantCulture) + ")";

    /// <summary>
    /// A card's editable values as one comparable string (whether the user changed anything since it was built): invariant
    /// culture, parts split by a control character and a null marked apart, so no two part lists collide.
    /// </summary>
    public static string Fingerprint(params object?[] parts) =>
        string.Join('\u001f', parts.Select(p => p is null ? "␀" : Convert.ToString(p, CultureInfo.InvariantCulture)));
}

/// <summary>M87 (T554, review #2): a card's values as built from the server — its question row and its options apart.</summary>
public sealed class AssessmentCardBaseline(string row, string options)
{
    private string _row = row;

    /// <summary>Whether the card holds an edit the server does not have.</summary>
    public bool IsDirty(string row, string options, int removedOptions) =>
        removedOptions > 0 || row != _row || options != Options;

    private string Options { get; } = options;

    /// <summary>The server took this row as the card holds it (a reorder sends each moved row whole).</summary>
    public void AcceptRow(string row) => _row = row;
}

/// <summary>M87 (T554, review #4): which of the builder's overlapping loads may still replace its cards.</summary>
public sealed class AssessmentBuilderLoads
{
    private int _current;

    /// <summary>Starts a load; every load started before it is superseded.</summary>
    public int Begin() => System.Threading.Interlocked.Increment(ref _current);

    /// <summary>Whether <paramref name="generation"/> is still the newest load.</summary>
    public bool IsCurrent(int generation) => System.Threading.Volatile.Read(ref _current) == generation;
}
