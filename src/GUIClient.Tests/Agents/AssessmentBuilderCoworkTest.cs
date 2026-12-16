using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using JetBrains.Annotations;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M87 (T554, S73): the assessment builder's side of co-work. The builder never sends a card, a reorder or a deletion
/// whose copy was loaded before an agent's write to the assessment landed, nor any write while an approved agent write
/// to it is being applied; an agent's refresh keeps every card holding the user's unsaved work; and the cards an agent
/// changed are the ones lit. The decisions are here (Avalonia-free); that the builder routes every write through them is
/// checked on its source in <see cref="AgentScreenGuardTest"/>.
/// </summary>
[TestSubject(typeof(AssessmentBuilderCowork))]
public class AssessmentBuilderCoworkTest
{
    private static readonly AgentItemRef Assessment1 = new(AgentItemKinds.Assessment, 1);
    private static readonly DateTimeOffset T0 = DateTimeOffset.UnixEpoch;

    private static AssessmentBuilderCopy Copy(DateTimeOffset loadedAt) => new(loadedAt);

    // ---- the refusal to save over an agent change ------------------------------------------------------------------

    [Fact]
    public async Task TestACardSaveOverAnAgentsChangeIsRefusedAndNeverSent()
    {
        var presence = new AgentPresence();
        var cowork = new AssessmentBuilderCowork(presence, 1);
        presence.RecordChange(Assessment1, "Claude", new[] { "question_10.text" }, T0.AddSeconds(5));
        var sent = 0;

        var outcome = await cowork.SaveAsync(new[] { Copy(T0) }, () =>
        {
            sent++;
            return Task.FromResult(true);
        });

        Assert.Equal(0, sent);
        Assert.Equal(AssessmentBuilderSaveStatus.Refused, outcome.Status);
        Assert.False(outcome.Conflict!.InFlight);
        Assert.Equal("Claude", outcome.Conflict.Change.AgentName);
        Assert.Equal(new[] { "question_10.text" }, outcome.Conflict.Change.Fields);
    }

    [Fact]
    public async Task TestACopyLoadedAfterTheAgentsChangeIsSavedAndAFailedSaveIsReportedAsFailed()
    {
        var presence = new AgentPresence();
        var cowork = new AssessmentBuilderCowork(presence, 1);
        presence.RecordChange(Assessment1, "Claude", new[] { "question_10.text" }, T0.AddSeconds(5));

        var saved = await cowork.SaveAsync(new[] { Copy(T0.AddSeconds(6)) }, () => Task.FromResult(true));
        var failed = await cowork.SaveAsync(new[] { Copy(T0.AddSeconds(6)) }, () => Task.FromResult(false));

        Assert.Equal(AssessmentBuilderSaveStatus.Saved, saved.Status);
        Assert.Null(saved.Conflict);
        Assert.Equal(AssessmentBuilderSaveStatus.Failed, failed.Status);
        Assert.Null(failed.Conflict);
    }

    [Fact]
    public void TestTheOldestCopyOfAReorderDecides()
    {
        var presence = new AgentPresence();
        var cowork = new AssessmentBuilderCowork(presence, 1);
        presence.RecordChange(Assessment1, "Claude", new[] { "question_12.position" }, T0.AddSeconds(5));

        // One moved card was rebuilt after the change, the other still holds a copy from before it.
        Assert.NotNull(cowork.Conflict(new[] { Copy(T0.AddSeconds(10)), Copy(T0) }));
        Assert.Null(cowork.Conflict(new[] { Copy(T0.AddSeconds(10)), Copy(T0.AddSeconds(12)) }));
        // A card being added holds no server copy: nothing to compare once the write has landed.
        Assert.Null(cowork.Conflict(Array.Empty<AssessmentBuilderCopy>()));
    }

    [Fact]
    public void TestAnotherItemsChangeAnAppendAndNoAgentRuntimeAreNoConflict()
    {
        var presence = new AgentPresence();
        var cowork = new AssessmentBuilderCowork(presence, 1);

        presence.RecordChange(new AgentItemRef(AgentItemKinds.Assessment, 2), "Claude", new[] { "assessment.name" }, T0.AddSeconds(5));
        presence.RecordChange(new AgentItemRef(AgentItemKinds.AssessmentRun, 1), "Claude", new[] { "comments" }, T0.AddSeconds(5));
        presence.RecordChange(Assessment1, "Claude", new[] { "note" }, T0.AddSeconds(5), movesVersion: false);

        Assert.Null(cowork.Conflict(new[] { Copy(T0) }));
        Assert.Null(new AssessmentBuilderCowork(null, 1).Conflict(new[] { Copy(T0) }));
    }

    [Fact]
    public async Task TestNoBuilderWriteIsSentWhileAnApprovedAgentWriteIsBeingApplied()
    {
        var presence = new AgentPresence();
        var cowork = new AssessmentBuilderCowork(presence, 1);
        var sent = 0;
        Task<bool> Save()
        {
            sent++;
            return Task.FromResult(true);
        }

        using (presence.BeginWrite(Assessment1, "Claude", new[] { "question_11.text" }, T0))
        {
            // Nothing has landed yet, so no copy is older than a recorded change — but the write is on its way.
            Assert.Null(presence.ChangedSince(Assessment1, T0.AddSeconds(-1)));
            var copy = await cowork.SaveAsync(new[] { Copy(T0.AddSeconds(1)) }, Save);
            var newCard = await cowork.SaveAsync(Array.Empty<AssessmentBuilderCopy>(), Save);

            Assert.Equal(AssessmentBuilderSaveStatus.Refused, copy.Status);
            Assert.True(copy.Conflict!.InFlight);
            Assert.Equal(new[] { "question_11.text" }, copy.Conflict.Change.Fields);
            Assert.Equal(AssessmentBuilderSaveStatus.Refused, newCard.Status);
            Assert.Equal(0, sent);
        }

        Assert.Equal(AssessmentBuilderSaveStatus.Saved, (await cowork.SaveAsync(new[] { Copy(T0.AddSeconds(1)) }, Save)).Status);
        Assert.Equal(1, sent);
    }

    /// <summary>
    /// Review #1: sign-out, a user switch or the server stopping clears presence, and with it the change a stale card
    /// predates. The card still says it is stale, so its save, its deletion and any reorder moving it stay refused.
    /// </summary>
    [Fact]
    public async Task TestAStaleCardStaysRefusedForSaveDeleteAndReorderAfterPresenceIsCleared()
    {
        var presence = new AgentPresence();
        var cowork = new AssessmentBuilderCowork(presence, 1);
        presence.RecordChange(Assessment1, "Claude", new[] { "question_10.text" }, T0.AddSeconds(5));
        var change = cowork.Conflict(new[] { Copy(T0) })!.Change; // the refresh marks the kept card stale with it
        var stale = new AssessmentBuilderCopy(T0, change);
        var sent = 0;
        Task<bool> Save()
        {
            sent++;
            return Task.FromResult(true);
        }

        presence.Clear();

        Assert.Null(cowork.Conflict(new[] { Copy(T0) })); // presence alone would now let the old copy through
        var save = await cowork.SaveAsync(new[] { stale }, Save);                         // the card's save, or its deletion
        var reorder = await cowork.SaveAsync(new[] { Copy(T0.AddSeconds(10)), stale }, Save); // a reorder moving it
        Assert.Equal(AssessmentBuilderSaveStatus.Refused, save.Status);
        Assert.Equal(AssessmentBuilderSaveStatus.Refused, reorder.Status);
        Assert.Same(change, save.Conflict!.Change);
        Assert.False(save.Conflict.InFlight);
        Assert.Equal(0, sent);
    }

    [Fact]
    public void TestAWriteInFlightLastsUntilItsOwnScopeEndsAndOnlyForItsItem()
    {
        var presence = new AgentPresence();
        var first = presence.BeginWrite(Assessment1, "Claude", new[] { "question_10.text" }, T0);
        var second = presence.BeginWrite(Assessment1, "Claude", new[] { "option_100.text" }, T0.AddSeconds(1));

        Assert.Equal(new[] { "option_100.text" }, presence.WriteInFlight(Assessment1)!.Fields);
        Assert.Null(presence.WriteInFlight(new AgentItemRef(AgentItemKinds.Assessment, 2)));

        second.Dispose();
        Assert.Equal(new[] { "question_10.text" }, presence.WriteInFlight(Assessment1)!.Fields);
        second.Dispose(); // a second dispose ends nothing else
        Assert.NotNull(presence.WriteInFlight(Assessment1));

        presence.Clear(); // sign-out clears presence, but the write is still running
        Assert.NotNull(presence.WriteInFlight(Assessment1));
        first.Dispose();
        Assert.Null(presence.WriteInFlight(Assessment1));
    }

    // ---- the refresh after an agent's change keeps the user's unsaved work ------------------------------------------

    private sealed class Card(int id, bool editing = false, bool dirty = false)
    {
        public int Id { get; } = id;
        public bool Editing { get; } = editing;
        public bool Dirty { get; } = dirty;
    }

    private static AssessmentBuilderRefresh<Card> Plan(IReadOnlyList<Card> cards, int[] fresh, int[]? known = null) =>
        AssessmentBuilderCowork.PlanRefresh(cards, c => c.Id, c => c.Editing, c => c.Dirty, fresh,
            (known ?? cards.Select(c => c.Id).Where(i => i > 0).ToArray()).ToHashSet());

    [Fact]
    public void TestACleanListIsRebuiltWholeFromTheServer()
    {
        var plan = Plan(new[] { new Card(10), new Card(11) }, new[] { 10, 11 });

        Assert.Empty(plan.Kept);
        Assert.Empty(plan.Stale);
        Assert.Equal(new[] { 10, 11 }, plan.Rebuild);
        Assert.Null(plan.Reopen);
        Assert.Empty(plan.NewIds);
    }

    [Fact]
    public void TestACardWithUnsavedEditsIsKeptAndStaleWhetherOpenOrNot()
    {
        var open = new Card(11, editing: true, dirty: true);
        var collapsed = new Card(12, dirty: true); // the user opened another card without saving this one

        var plan = Plan(new[] { new Card(10), open, collapsed }, new[] { 10, 11, 12 });

        Assert.Equal(new[] { open, collapsed }, plan.Kept);
        Assert.Equal(new[] { open, collapsed }, plan.Stale);
        Assert.Equal(new[] { 10 }, plan.Rebuild); // the server's copies of 11 and 12 do not replace the user's cards
        Assert.Null(plan.Reopen);
    }

    [Fact]
    public void TestAnOpenCardWithoutEditsReopensOnTheNewCopy()
    {
        var plan = Plan(new[] { new Card(10), new Card(11, editing: true) }, new[] { 10, 11 });

        Assert.Empty(plan.Kept);
        Assert.Equal(new[] { 10, 11 }, plan.Rebuild);
        Assert.Equal(11, plan.Reopen);
    }

    [Fact]
    public void TestAQuestionTheAgentDeletedDisappearsUnlessItsCardHoldsUnsavedEdits()
    {
        var clean = Plan(new[] { new Card(10), new Card(12, editing: true) }, new[] { 10 });
        Assert.Equal(new[] { 10 }, clean.Rebuild);
        Assert.Null(clean.Reopen);
        Assert.Empty(clean.Kept);

        var edited = new Card(12, editing: true, dirty: true);
        var dirty = Plan(new[] { new Card(10), edited }, new[] { 10 });
        Assert.Equal(new[] { edited }, dirty.Kept); // shown so the user can copy the text; its save is refused
        Assert.Equal(new[] { edited }, dirty.Stale);
    }

    [Fact]
    public void TestACardBeingAddedIsKeptAndNeverStale()
    {
        var adding = new Card(0, editing: true);
        var added = new Card(0); // added, then another card opened

        var plan = Plan(new[] { new Card(10), adding, added }, new[] { 10 });

        Assert.Equal(new[] { adding, added }, plan.Kept);
        Assert.Empty(plan.Stale); // a creation writes no row an agent could have changed
        Assert.Equal(new[] { 10 }, plan.Rebuild);
    }

    /// <summary>
    /// Review #2: a reorder sends each moved question's row whole, so once the server took it the row is no longer an
    /// unsaved edit; an unsaved option edit on the same card still is.
    /// </summary>
    [Fact]
    public void TestARowTheServerTookIsNoLongerAnUnsavedEditButAnOptionEditStillIs()
    {
        var baseline = new AssessmentCardBaseline("row: page 2, order 0", "options");
        Assert.False(baseline.IsDirty("row: page 2, order 0", "options", removedOptions: 0));

        var moved = "row: page 2, order 1"; // the reorder rewrote its position
        Assert.True(baseline.IsDirty(moved, "options", 0));
        baseline.AcceptRow(moved);
        Assert.False(baseline.IsDirty(moved, "options", 0));

        Assert.True(baseline.IsDirty(moved, "options edited", 0));
        Assert.True(baseline.IsDirty(moved, "options", removedOptions: 1));
    }

    [Fact]
    public void TestAMovedCardTheServerTookIsRebuiltOnAnAgentsChangeAndNotKeptAsStale()
    {
        var baseline = new AssessmentCardBaseline("q12 page 2 order 0", "o");
        baseline.AcceptRow("q12 page 2 order 1"); // moved, and the reorder was saved
        var movedCard = new Card(12, dirty: baseline.IsDirty("q12 page 2 order 1", "o", 0));

        var plan = Plan(new[] { new Card(13), movedCard }, new[] { 12, 13 }); // then the agent changed question 12

        Assert.Empty(plan.Kept);
        Assert.Empty(plan.Stale);
        Assert.Contains(12, plan.Rebuild); // the card shows the agent's text
    }

    /// <summary>Review #4: a refresh that started earlier and answered later must not replace a newer one's cards.</summary>
    [Fact]
    public void TestALoadSupersededByANewerOneIsDropped()
    {
        var loads = new AssessmentBuilderLoads();

        var agentRefresh = loads.Begin();
        var ownSave = loads.Begin();

        Assert.False(loads.IsCurrent(agentRefresh));
        Assert.True(loads.IsCurrent(ownSave));
        var next = loads.Begin();
        Assert.False(loads.IsCurrent(ownSave));
        Assert.True(loads.IsCurrent(next));
    }

    /// <summary>Review #3: the assessment's rename bar sends a name read when the bar opened; an agent's change since refuses it.</summary>
    [Fact]
    public async Task TestARenameStartedBeforeAnAgentsChangeIsRefusedAndOneStartedAfterIsSent()
    {
        var presence = new AgentPresence();
        var cowork = new AssessmentBuilderCowork(presence, 1);
        var opened = Copy(T0);
        presence.RecordChange(Assessment1, "Claude", new[] { "assessment.name", "impact.runs" }, T0.AddSeconds(5));
        var sent = 0;

        var refused = await cowork.SaveAsync(new[] { opened }, () => Task.FromResult(++sent > 0));
        var reopened = await cowork.SaveAsync(new[] { Copy(T0.AddSeconds(6)) }, () => Task.FromResult(++sent > 0));

        Assert.Equal(AssessmentBuilderSaveStatus.Refused, refused.Status);
        Assert.Contains("assessment.name", refused.Conflict!.Change.Fields);
        Assert.Equal(AssessmentBuilderSaveStatus.Saved, reopened.Status);
        Assert.Equal(1, sent);
    }

    [Fact]
    public void TestQuestionsNoLoadOfThisBuilderHasSeenAreNew()
    {
        var plan = Plan(new[] { new Card(10) }, new[] { 10, 500, 501 }, known: new[] { 10, 501 });

        Assert.Equal(new HashSet<int> { 500 }, plan.NewIds);
        Assert.Equal(new[] { 10, 500, 501 }, plan.Rebuild);
    }

    // ---- which cards an agent's change lights --------------------------------------------------------------------

    private static readonly IReadOnlyDictionary<int, int> Owners = new Dictionary<int, int> { [100] = 10, [101] = 10, [130] = 13 };

    [Fact]
    public void TestTheCardOfEveryQuestionOptionAndRuleRowIsLitAndNoticeOnlyRowsLightNone()
    {
        var fields = new[]
        {
            "question_11.text", "question_12.position", "question_13.new_option_1.text", "rule_of_question_14",
            "option_101.text", "option_999.text", // an option this builder never loaded: named in the notice only
            "impact.rule_source_later_15", "impact.runs", "assessment.name", "item_1.text", McpDispatcher.BatchCreatedField,
            "question_x.text", "rule_of_question_", "option_.text", "question_16" // malformed: never a card, never a throw
        };

        Assert.Equal(new HashSet<int> { 10, 11, 12, 13, 14 }, AssessmentBuilderCowork.ChangedQuestions(fields, Owners));
        Assert.Empty(AssessmentBuilderCowork.ChangedQuestions(Array.Empty<string>(), Owners));
    }

    [Fact]
    public void TestSavingACardEndsTheHighlightOfItsOwnRowsOnly()
    {
        var fields = new[] { "question_10.text", "option_100.risk_score", "question_10.new_option_1.text", "rule_of_question_10",
            "question_11.text", "impact.runs", "item_1.text" };

        Assert.Equal(new[] { "question_10.text", "option_100.risk_score", "question_10.new_option_1.text", "rule_of_question_10" },
            AssessmentBuilderCowork.FieldsOfQuestion(fields, 10, Owners));
        Assert.Empty(AssessmentBuilderCowork.FieldsOfQuestion(fields, 12, Owners));
    }

    [Fact]
    public void TestOnlyABatchItemRowMeansTheAgentCreatedQuestions()
    {
        Assert.True(AssessmentBuilderCowork.CreatesQuestions(new[] { "impact.open_runs_unanswered", "item_2.text" }));
        Assert.False(AssessmentBuilderCowork.CreatesQuestions(new[] { "question_10.new_option_1.text", "impact.open_runs_unanswered" }));
    }

    /// <summary>A new row prefix in the structure tools must be decided here: lit on a card, lit as new, or notice only.</summary>
    [Fact]
    public void TestEveryRowPrefixTheStructureToolsWriteIsLitOnACardOrNamedInTheNoticeOnly()
    {
        var decided = AssessmentBuilderCowork.CardPrefixes
            .Concat(AssessmentBuilderCowork.NoticeOnlyPrefixes)
            .Append(AssessmentBuilderCowork.NewQuestionPrefix)
            .ToList();

        Assert.Equal(decided.Count, decided.Distinct().Count());
        Assert.Equal(AgentAssessmentStructureTools.FieldPrefixes.OrderBy(p => p, StringComparer.Ordinal),
            decided.OrderBy(p => p, StringComparer.Ordinal));
    }

    // ---- what the refusal names ----------------------------------------------------------------------------------

    [Fact]
    public void TestTheRefusalNamesAShortListOfTheChangedRows()
    {
        var many = Enumerable.Range(1, 40).Select(i => $"item_{i}.text").ToList();

        Assert.Equal("question_10.text, option_100.text", AssessmentBuilderCowork.Summary(new[] { "question_10.text", "option_100.text" }));
        Assert.Equal("item_1.text, item_2.text, item_3.text, item_4.text, item_5.text, item_6.text, … (+34)",
            AssessmentBuilderCowork.Summary(many));
    }

    [Fact]
    public void TestTheFingerprintTellsEveryPartApartAndIgnoresTheCulture()
    {
        Assert.Equal(AssessmentBuilderCowork.Fingerprint("a", 1, 2.5f, null, true),
            AssessmentBuilderCowork.Fingerprint("a", 1, 2.5f, null, true));
        Assert.NotEqual(AssessmentBuilderCowork.Fingerprint("ab", "c"), AssessmentBuilderCowork.Fingerprint("a", "bc"));
        Assert.NotEqual(AssessmentBuilderCowork.Fingerprint("", null), AssessmentBuilderCowork.Fingerprint(null, ""));
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("pt-BR");
            Assert.Equal("2.5", AssessmentBuilderCowork.Fingerprint(2.5f));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = culture;
        }
    }
}
