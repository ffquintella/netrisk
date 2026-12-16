using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using DAL.Enums;

namespace Model.Assessments;

/// <summary>
/// One "show only if" rule of an assessment question (M87, T551, S73), read and written in the JSON shape the builder writes
/// (<c>AssessmentQuestionCardViewModel.BuildConditionJson</c>: <c>{"QuestionId":n,"Operator":"equals","Value":"Sim"}</c>),
/// so the builder and <see cref="AssessmentQuestionVisibility"/> read back what an agent tool writes.
/// </summary>
public sealed record AssessmentCondition(int QuestionId, string Operator, string? Value)
{
    private static readonly JsonSerializerOptions ReadOptions = new() { PropertyNameCaseInsensitive = true };

    /// <summary>
    /// The rule a stored <c>condition_json</c> holds: true with a null rule for blank JSON, false when it does not parse.
    /// The operator is lower-cased and defaults to <c>equals</c>, as <see cref="AssessmentQuestionVisibility"/> reads it.
    /// </summary>
    public static bool TryParse(string? json, out AssessmentCondition? condition)
    {
        condition = null;
        if (string.IsNullOrEmpty(json)) return true;
        try
        {
            var stored = JsonSerializer.Deserialize<StoredCondition>(json, ReadOptions);
            if (stored is null) return false;
            condition = new AssessmentCondition(stored.QuestionId,
                (stored.Operator ?? AssessmentConditionOperators.EqualsOperator).ToLowerInvariant(), stored.Value);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>The rule as the builder stores it: <c>notempty</c> carries no value.</summary>
    public string ToJson() => JsonSerializer.Serialize(new StoredCondition
    {
        QuestionId = QuestionId,
        Operator = Operator,
        Value = Operator == AssessmentConditionOperators.NotEmpty ? null : Value
    });

    private sealed class StoredCondition
    {
        public int QuestionId { get; set; }
        public string? Operator { get; set; } = AssessmentConditionOperators.EqualsOperator;
        public string? Value { get; set; }
    }
}

/// <summary>The operators the builder offers, as <see cref="AssessmentQuestionVisibility"/> reads them.</summary>
public static class AssessmentConditionOperators
{
    public const string EqualsOperator = "equals";
    public const string In = "in";
    public const string GreaterThan = "gt";
    public const string LessThan = "lt";
    public const string NotEmpty = "notempty";

    public static IReadOnlyList<string> All { get; } = [EqualsOperator, In, GreaterThan, LessThan, NotEmpty];

    /// <summary>Whether a value is compared as a number (<c>gt</c>, <c>lt</c>).</summary>
    public static bool IsNumeric(string op) => op is GreaterThan or LessThan;

    /// <summary>Whether the value names options of the source (<c>equals</c>, <c>in</c>).</summary>
    public static bool NamesOptions(string op) => op is EqualsOperator or In;

    /// <summary>A number as the visibility rule parses one for <c>gt</c>/<c>lt</c>: invariant, a lone comma as the mark.</summary>
    public static bool TryParseNumber(string? text, out decimal number)
    {
        number = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var normalized = text.Trim();
        if (normalized.Contains(',') && !normalized.Contains('.')) normalized = normalized.Replace(',', '.');
        return decimal.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out number);
    }

    /// <summary>The option texts an <c>in</c> value names, split and trimmed as the visibility rule splits them.</summary>
    public static IReadOnlyList<string> InValues(string? value) =>
        value?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
}

/// <summary>What is wrong with a rule (S73 <c>condition_problem</c>), or why a proposed rule is refused.</summary>
public static class AssessmentConditionProblems
{
    /// <summary>The JSON does not parse, or it names an operator the builder does not offer.</summary>
    public const string Unreadable = "unreadable";

    /// <summary>The rule names a question the assessment does not have.</summary>
    public const string MissingSource = "missing_source";

    /// <summary>The rule names a question whose type cannot control a rule (S71 D6: not a choice).</summary>
    public const string SourceNotChoice = "source_not_choice";

    /// <summary>Following the rules from this question comes back to it (a rule naming its own question included).</summary>
    public const string Cycle = "cycle";

    /// <summary>An <c>equals</c>/<c>in</c> value no option of the source has, case aside, or a missing value.</summary>
    public const string ValueMatchesNoOption = "value_matches_no_option";

    /// <summary>A <c>gt</c>/<c>lt</c> value that is not a number as the visibility rule parses one.</summary>
    public const string ValueNotANumber = "value_not_a_number";
}

/// <summary>One question as the condition graph sees it: its id (negative before it is written), type, rule and options.</summary>
public sealed record AssessmentConditionNode(int Id, AssessmentAnswerType AnswerType, string? ConditionJson,
    IReadOnlyList<string> OptionTexts);

/// <summary>
/// The show/hide rules of one assessment as a graph (M87, T551, S73): each question has at most one source. One definition
/// for the read tool's <c>condition_problem</c> and the write tools' refusals, so a rule in which a question can never be
/// shown again (a cycle, its own question, a non-choice source, a value no option has) is refused before the user is asked.
/// </summary>
public sealed class AssessmentConditionGraph
{
    private readonly Dictionary<int, AssessmentConditionNode> _nodes;

    public AssessmentConditionGraph(IEnumerable<AssessmentConditionNode> questions)
    {
        ArgumentNullException.ThrowIfNull(questions);
        _nodes = new Dictionary<int, AssessmentConditionNode>();
        foreach (var node in questions) _nodes[node.Id] = node;
    }

    /// <summary>The questions of the graph, by id.</summary>
    public IReadOnlyCollection<int> QuestionIds => _nodes.Keys;

    public bool Contains(int questionId) => _nodes.ContainsKey(questionId);

    /// <summary>The stored rule of a question: null for none, and null too when it does not parse (see <see cref="ProblemOf"/>).</summary>
    public AssessmentCondition? RuleOf(int questionId) =>
        _nodes.TryGetValue(questionId, out var node) && AssessmentCondition.TryParse(node.ConditionJson, out var rule)
            ? rule
            : null;

    /// <summary>The questions whose readable rule names <paramref name="questionId"/>, by id.</summary>
    public IReadOnlyList<int> DependentsOf(int questionId) =>
        _nodes.Keys.Where(id => id != questionId && RuleOf(id)?.QuestionId == questionId).OrderBy(id => id).ToList();

    /// <summary>
    /// The questions whose <c>equals</c> or <c>in</c> rule on <paramref name="sourceId"/> names <paramref name="optionText"/>,
    /// case aside: those a rename or deletion of that option would leave testing a value no option has. By id.
    /// </summary>
    public IReadOnlyList<int> RulesNamingOption(int sourceId, string optionText) =>
        _nodes.Keys.Where(id =>
            RuleOf(id) is { } rule && rule.QuestionId == sourceId && NamesOption(rule, optionText)).OrderBy(id => id).ToList();

    /// <summary>The problem of a question's stored rule (<see cref="AssessmentConditionProblems"/>), or null when it is sound.</summary>
    public string? ProblemOf(int questionId)
    {
        if (!_nodes.TryGetValue(questionId, out var node)) return null;
        if (string.IsNullOrEmpty(node.ConditionJson)) return null;
        if (!AssessmentCondition.TryParse(node.ConditionJson, out var rule) || rule is null)
            return AssessmentConditionProblems.Unreadable;
        return Check(questionId, rule);
    }

    /// <summary>
    /// Why <paramref name="rule"/> on <paramref name="questionId"/> would be refused, the other rules as they are, or null
    /// when it may be written. A null rule (clearing it) is always sound.
    /// </summary>
    public string? Check(int questionId, AssessmentCondition? rule)
    {
        if (rule is null) return null;
        if (!AssessmentConditionOperators.All.Contains(rule.Operator, StringComparer.Ordinal))
            return AssessmentConditionProblems.Unreadable;
        if (rule.QuestionId == questionId) return AssessmentConditionProblems.Cycle;
        if (!_nodes.TryGetValue(rule.QuestionId, out var source)) return AssessmentConditionProblems.MissingSource;
        if (!AssessmentAnswerTypeRules.CanControlCondition(source.AnswerType)) return AssessmentConditionProblems.SourceNotChoice;
        if (ClosesCycle(questionId, rule.QuestionId)) return AssessmentConditionProblems.Cycle;

        if (AssessmentConditionOperators.IsNumeric(rule.Operator))
            return AssessmentConditionOperators.TryParseNumber(rule.Value, out _) ? null : AssessmentConditionProblems.ValueNotANumber;
        if (rule.Operator == AssessmentConditionOperators.EqualsOperator)
            return rule.Value is not null && source.OptionTexts.Contains(rule.Value, StringComparer.OrdinalIgnoreCase)
                ? null
                : AssessmentConditionProblems.ValueMatchesNoOption;
        if (rule.Operator == AssessmentConditionOperators.In)
        {
            var values = AssessmentConditionOperators.InValues(rule.Value);
            return values.Count > 0 && values.All(v => source.OptionTexts.Contains(v, StringComparer.OrdinalIgnoreCase))
                ? null
                : AssessmentConditionProblems.ValueMatchesNoOption;
        }
        return null; // notempty: no value to check
    }

    /// <summary>
    /// Whether following the sources from <paramref name="sourceId"/> returns to <paramref name="questionId"/>. Each question
    /// has at most one source, so the walk is a chain; a cycle elsewhere in the stored rules ends it.
    /// </summary>
    private bool ClosesCycle(int questionId, int sourceId)
    {
        var seen = new HashSet<int>();
        int? current = sourceId;
        while (current is { } id && seen.Add(id))
        {
            if (id == questionId) return true;
            current = RuleOf(id)?.QuestionId;
        }
        return false;
    }

    private static bool NamesOption(AssessmentCondition rule, string optionText) => rule.Operator switch
    {
        AssessmentConditionOperators.EqualsOperator => string.Equals(rule.Value, optionText, StringComparison.OrdinalIgnoreCase),
        AssessmentConditionOperators.In => AssessmentConditionOperators.InValues(rule.Value)
            .Contains(optionText.Trim(), StringComparer.OrdinalIgnoreCase),
        _ => false
    };
}
