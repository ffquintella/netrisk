using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace Model.Assessments;

/// <summary>
/// Whether an assessment question is shown, given its "show only if" rule and the answers given so far. One definition for
/// the server (the wizard's pages and the submission score) and for the desktop preview, which has no run to ask the
/// server about, so a rule hides a question in the preview exactly as it does for the assessor.
/// </summary>
public static class AssessmentQuestionVisibility
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    /// <summary>
    /// Always true without a rule; else the rule on the referenced answer (<paramref name="contentOf"/> returns the stored
    /// content of a question's answer, or null when unanswered). A rule that cannot be read shows the question.
    /// </summary>
    public static bool IsVisible(string? conditionJson, Func<int, string?> contentOf)
    {
        if (string.IsNullOrEmpty(conditionJson)) return true;

        Rule? rule;
        try { rule = JsonSerializer.Deserialize<Rule>(conditionJson, JsonOptions); }
        catch (JsonException) { return true; }
        if (rule == null) return true;

        var answer = contentOf(rule.QuestionId)?.Trim('"');
        switch ((rule.Operator ?? "equals").ToLowerInvariant())
        {
            case "equals":
                return answer != null && answer.Equals(rule.Value, StringComparison.OrdinalIgnoreCase);
            case "notempty":
                return !string.IsNullOrEmpty(answer);
            case "in":
                if (answer == null || rule.Value == null) return false;
                return rule.Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Contains(answer, StringComparer.OrdinalIgnoreCase);
            case "gt":
                return TryCompare(answer, rule.Value, out var greater) && greater > 0;
            case "lt":
                return TryCompare(answer, rule.Value, out var smaller) && smaller < 0;
            default:
                return false;
        }
    }

    private static bool TryCompare(string? answer, string? value, out int comparison)
    {
        comparison = 0;
        if (!TryParse(answer, out var a) || !TryParse(value, out var v)) return false;
        comparison = a.CompareTo(v);
        return true;
    }

    // A comma is accepted as the decimal mark.
    private static bool TryParse(string? text, out decimal number)
    {
        number = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var normalized = text.Trim();
        if (normalized.Contains(',') && !normalized.Contains('.')) normalized = normalized.Replace(',', '.');
        return decimal.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out number);
    }

    private sealed class Rule
    {
        public int QuestionId { get; set; }
        public string? Operator { get; set; }
        public string? Value { get; set; }
    }
}
