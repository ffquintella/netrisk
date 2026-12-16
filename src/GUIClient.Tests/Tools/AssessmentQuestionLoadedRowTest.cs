using System.Collections.Generic;
using System.Linq;
using DAL.Entities;
using DAL.Enums;
using GUIClient.Agents;
using GUIClient.Tools;
using JetBrains.Annotations;
using Xunit;

namespace GUIClient.Tests.Tools;

/// <summary>
/// T558: moving a card that was never opened must not clear its show/hide rule (or any other field the card did not edit).
/// The card is simulated as the builder holds it: a never-opened card builds its row with no rule, because the rule's
/// picker (the source question) is only filled when the card is opened.
/// </summary>
[TestSubject(typeof(AssessmentQuestionLoadedRow))]
public class AssessmentQuestionLoadedRowTest
{
    // As stored by another writer: not the card's own serialization, so only the verbatim string passes.
    private const string StoredRule = "{\"QuestionId\":7,\"Operator\":\"in\",\"Value\":\"Yes,Maybe\",\"Extra\":true}";
    private const string StoredFilter = "{\"rootEntityId\":12,\"includeRoot\":true,\"types\":[\"Server\"],\"filter\":\"name contains db\"}";

    private static AssessmentQuestion Stored() => new()
    {
        Id = 21, AssessmentId = 3, Question = "Is the server patched?", PageNumber = 2, Order = 1,
        ParentQuestionId = 5, ConditionJson = StoredRule, ExplanationMarkdown = "**Why** it matters",
        AnswerType = AssessmentAnswerType.Entity, MinValue = null, MaxValue = null, EntityFilterJson = StoredFilter
    };

    // The row a card builds (AssessmentBuilderViewModel.ToQuestion) before it is completed: every field the card
    // materialised from the question, but no rule — the bug — and no parent, which the card does not hold at all.
    private static AssessmentQuestion CardRow(AssessmentQuestion stored, int page, int order) => new()
    {
        Id = stored.Id, AssessmentId = stored.AssessmentId, Question = stored.Question, PageNumber = page, Order = order,
        ExplanationMarkdown = stored.ExplanationMarkdown, ConditionJson = null, AnswerType = stored.AnswerType,
        MinValue = stored.MinValue, MaxValue = stored.MaxValue, EntityFilterJson = null
    };

    private static string Rule(bool enabled, int? source, string op, string value) =>
        AssessmentBuilderCowork.Fingerprint(enabled, source, op, value);

    private static string Filter(AssessmentAnswerType type, int? root, bool includeRoot, string types, string text) =>
        AssessmentBuilderCowork.Fingerprint((int)type, root, includeRoot, types, text);

    private static AssessmentQuestionLoadedRow LoadedFrom(AssessmentQuestion stored) =>
        new(stored, Rule(true, 7, "in", "Yes,Maybe"), Filter(AssessmentAnswerType.Entity, 12, true, "Server", "name contains db"));

    [Fact]
    public void TestAMovedCardThatWasNeverOpenedKeepsTheRuleAsStored()
    {
        var stored = Stored();
        var loaded = LoadedFrom(stored);

        var sent = loaded.Complete(CardRow(stored, page: 1, order: 4),
            Rule(true, 7, "in", "Yes,Maybe"), Filter(AssessmentAnswerType.Entity, 12, true, "Server", "name contains db"));

        Assert.Equal(StoredRule, sent.ConditionJson);
        Assert.Equal(5, sent.ParentQuestionId);
    }

    [Fact]
    public void TestAMovedCardChangesOnlyItsPositionAndKeepsEveryOtherStoredField()
    {
        var stored = Stored();
        var loaded = LoadedFrom(stored);

        var sent = loaded.Complete(CardRow(stored, page: 1, order: 4),
            Rule(true, 7, "in", "Yes,Maybe"), Filter(AssessmentAnswerType.Entity, 12, true, "Server", "name contains db"));

        Assert.Equal(1, sent.PageNumber);
        Assert.Equal(4, sent.Order);
        Assert.Equal(stored.Id, sent.Id);
        Assert.Equal(stored.AssessmentId, sent.AssessmentId);
        Assert.Equal(stored.Question, sent.Question);
        Assert.Equal(stored.ExplanationMarkdown, sent.ExplanationMarkdown);
        Assert.Equal(stored.AnswerType, sent.AnswerType);
        Assert.Equal(stored.MinValue, sent.MinValue);
        Assert.Equal(stored.MaxValue, sent.MaxValue);
        Assert.Equal(StoredFilter, sent.EntityFilterJson);
    }

    [Fact]
    public void TestANumberQuestionKeepsItsRangeAndHasNoRuleToInvent()
    {
        var stored = new AssessmentQuestion
        {
            Id = 30, AssessmentId = 3, Question = "How many?", PageNumber = 1, Order = 0, AnswerType = AssessmentAnswerType.Number,
            MinValue = -2.5m, MaxValue = 10m
        };
        var loaded = new AssessmentQuestionLoadedRow(stored, Rule(false, null, "equals", ""), Filter(AssessmentAnswerType.Number, null, false, "", ""));

        var sent = loaded.Complete(CardRow(stored, 1, 1), Rule(false, null, "equals", ""), Filter(AssessmentAnswerType.Number, null, false, "", ""));

        Assert.Null(sent.ConditionJson);
        Assert.Null(sent.EntityFilterJson);
        Assert.Equal(-2.5m, sent.MinValue);
        Assert.Equal(10m, sent.MaxValue);
    }

    [Fact]
    public void TestARuleTheUserEditedIsSentAsTheCardBuildsIt()
    {
        var stored = Stored();
        var loaded = LoadedFrom(stored);
        var row = CardRow(stored, 2, 1);
        row.ConditionJson = "{\"QuestionId\":8,\"Operator\":\"equals\",\"Value\":\"No\"}";

        var sent = loaded.Complete(row, Rule(true, 8, "equals", "No"), Filter(AssessmentAnswerType.Entity, 12, true, "Server", "name contains db"));

        Assert.Equal("{\"QuestionId\":8,\"Operator\":\"equals\",\"Value\":\"No\"}", sent.ConditionJson);
        Assert.Equal(StoredFilter, sent.EntityFilterJson);
    }

    [Fact]
    public void TestARuleTheUserSwitchedOffIsCleared()
    {
        var stored = Stored();
        var loaded = LoadedFrom(stored);

        var sent = loaded.Complete(CardRow(stored, 2, 1),
            Rule(false, null, "in", "Yes,Maybe"), Filter(AssessmentAnswerType.Entity, 12, true, "Server", "name contains db"));

        Assert.Null(sent.ConditionJson);
    }

    [Fact]
    public void TestAFilterTheUserEditedIsSentAsTheCardBuildsIt()
    {
        var stored = Stored();
        var loaded = LoadedFrom(stored);
        var row = CardRow(stored, 2, 1);
        row.EntityFilterJson = "{\"rootEntityId\":12}";

        var sent = loaded.Complete(row, Rule(true, 7, "in", "Yes,Maybe"), Filter(AssessmentAnswerType.Entity, 12, false, "", ""));

        Assert.Equal("{\"rootEntityId\":12}", sent.EntityFilterJson);
        Assert.Equal(StoredRule, sent.ConditionJson);
    }

    [Fact]
    public void TestSwitchingTheAnswerTypeAwayFromEntityDropsTheFilter()
    {
        var stored = Stored();
        var loaded = LoadedFrom(stored);

        var sent = loaded.Complete(CardRow(stored, 2, 1),
            Rule(true, 7, "in", "Yes,Maybe"), Filter(AssessmentAnswerType.Text, 12, true, "Server", "name contains db"));

        Assert.Null(sent.EntityFilterJson);
    }

    [Fact]
    public void TestACardBeingAddedIsSentAsBuilt()
    {
        var row = new AssessmentQuestion { Question = "New", PageNumber = 1, Order = 0, ConditionJson = "{\"QuestionId\":1}" };

        var sent = AssessmentQuestionLoadedRow.None.Complete(row, Rule(true, 1, "equals", ""), Filter(AssessmentAnswerType.MultipleChoice, null, false, "", ""));

        Assert.Same(row, sent);
        Assert.Equal("{\"QuestionId\":1}", sent.ConditionJson);
        Assert.Null(sent.ParentQuestionId);
    }

    [Fact]
    public void TestEveryCardMovedByAReorderKeepsItsRule()
    {
        // Three cards on page 1, each with its own stored rule; the last is moved to the top. All three change position,
        // none of them was opened: each row sent must still carry the rule its own card was loaded with.
        var cards = Enumerable.Range(0, 3).Select(i => new Card(i)).ToList();

        var changed = AssessmentQuestionReorder.Move(cards, cards[2], -1);
        changed = AssessmentQuestionReorder.Move(cards, cards[2], -1).Concat(changed).Distinct().ToList();

        Assert.NotEmpty(changed);
        foreach (var card in changed)
        {
            var sent = card.Loaded.Complete(card.BuiltRow(), card.RuleNow, card.FilterNow);
            Assert.Equal(card.StoredRule, sent.ConditionJson);
            Assert.Equal(card.Page, sent.PageNumber);
            Assert.Equal(card.Order, sent.Order);
        }
    }

    private sealed class Card : IPlacedQuestion
    {
        private readonly AssessmentQuestion _stored;

        public Card(int i)
        {
            StoredRule = $"{{\"QuestionId\":{100 + i},\"Operator\":\"equals\",\"Value\":\"v{i}\"}}";
            _stored = new AssessmentQuestion
            {
                Id = 40 + i, AssessmentId = 3, Question = $"Q{i}", PageNumber = 1, Order = i, ConditionJson = StoredRule
            };
            Page = 1;
            Order = i;
            RuleNow = Rule(true, 100 + i, "equals", $"v{i}");
            Loaded = new AssessmentQuestionLoadedRow(_stored, RuleNow, FilterNow);
        }

        public string StoredRule { get; }
        public AssessmentQuestionLoadedRow Loaded { get; }
        public string RuleNow { get; }
        public string FilterNow { get; } = Filter(AssessmentAnswerType.MultipleChoice, null, false, "", "");
        public int Page { get; set; }
        public int Order { get; set; }

        public AssessmentQuestion BuiltRow() => CardRow(_stored, Page, Order);
    }
}
