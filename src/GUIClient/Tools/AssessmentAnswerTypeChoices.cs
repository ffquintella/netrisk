using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DAL.Enums;
using Model.Assessments;

namespace GUIClient.Tools;

/// <summary>
/// The pure half of the assessment builder's type picker and the run viewer's typed answers (M85, T536, T537, S71):
/// the label each type shows, what a control's value is stored as, and when a question counts as answered. No Avalonia
/// types, so <c>GUIClient.Tests</c> compiles this file directly.
/// </summary>
public static class AssessmentAnswerTypeChoices
{
    /// <summary>The localization key of each type's label in the builder's picker, in the order it offers them.</summary>
    public static readonly IReadOnlyList<(AssessmentAnswerType Type, string LabelKey)> Types =
    [
        (AssessmentAnswerType.MultipleChoice, "AnswerTypeMultipleChoice"),
        (AssessmentAnswerType.Dropdown, "AnswerTypeDropdown"),
        (AssessmentAnswerType.Text, "AnswerTypeText"),
        (AssessmentAnswerType.Date, "AnswerTypeDate"),
        (AssessmentAnswerType.Number, "AnswerTypeNumber"),
        (AssessmentAnswerType.File, "AnswerTypeFile"),
        (AssessmentAnswerType.Entity, "AnswerTypeEntity")
    ];

    public const string NumberRangeInvalidKey = "NumberRangeInvalidMSG";
    public const string ControlsConditionKey = "QuestionControlsConditionMSG";
    public const string FilterPreviewCountKey = "EntityFilterPreviewCountMSG";
    public const string FilterInvalidKey = "EntityFilterInvalidMSG";
    public const string FilterValidKey = "EntityFilterValidMSG";
    public const string FilterPreviewFailedKey = "EntityFilterPreviewFailedMSG";
    public const string NumberRangeKey = "NumberRangeMSG";
    public const string NumberMinKey = "NumberMinMSG";
    public const string NumberMaxKey = "NumberMaxMSG";

    /// <summary>
    /// Every key this file hands to the localizer. They are computed, so the coverage test that scans the source for
    /// literal lookups cannot see them; <c>AssessmentAnswerTypeChoicesTest</c> resolves each one in all three files.
    /// </summary>
    public static IEnumerable<string> MessageKeys =>
        Types.Select(t => t.LabelKey).Concat([
            NumberRangeInvalidKey, ControlsConditionKey, FilterPreviewCountKey, FilterInvalidKey, FilterValidKey, FilterPreviewFailedKey,
            NumberRangeKey, NumberMinKey, NumberMaxKey
        ]);

    public static string LabelKey(AssessmentAnswerType type) =>
        Types.FirstOrDefault(t => t.Type == type).LabelKey ?? Types[0].LabelKey;

    /// <summary>
    /// Whether a question counts as answered: a file question by its attached files, every other type by the value
    /// it stores (S71 D7). The value is the decoded content — the option text, the typed text, the date, the number or
    /// the entity's label.
    /// </summary>
    public static bool IsAnswered(AssessmentAnswerType type, string? decodedValue, int attachedFiles) =>
        AssessmentAnswerTypeRules.IsFile(type) ? attachedFiles > 0 : !string.IsNullOrWhiteSpace(decodedValue);

    /// <summary>What a date picker's value is stored as: its calendar date, never shifted to UTC (S71 D3).</summary>
    public static string DateContent(DateTimeOffset? picked) =>
        AssessmentAnswerValue.Encode(picked is { } value ? AssessmentAnswerValue.FormatDate(DateOnly.FromDateTime(value.Date)) : null);

    /// <summary>The date a stored value holds, as the date picker takes it; null when it holds none.</summary>
    public static DateTimeOffset? DateOf(string? decodedValue) =>
        AssessmentAnswerValue.TryParseDate(decodedValue, out var date)
            ? new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero)
            : null;

    /// <summary>
    /// What a number box's value is stored as: the invariant canonical text whatever the screen's culture (a pt-BR
    /// "1,5" is stored "1.5"), rounded to the stored scale. Empty for no value.
    /// </summary>
    public static string NumberContent(decimal? value) =>
        AssessmentAnswerValue.Encode(value is { } number
            ? AssessmentAnswerValue.FormatNumber(Math.Round(number, AssessmentAnswerValue.MaxNumberScale, MidpointRounding.AwayFromZero))
            : null);

    /// <summary>The number a stored value holds; null when it holds none.</summary>
    public static decimal? NumberOf(string? decodedValue) =>
        AssessmentAnswerValue.TryParseNumber(decodedValue, out var number) ? number : null;

    /// <summary>The key and the arguments of the hint under a number box: its range, or null when it has none.</summary>
    public static (string Key, string[] Args)? RangeHint(decimal? min, decimal? max, CultureInfo culture)
    {
        string Show(decimal value) => value.ToString("0.######", culture);
        return (min, max) switch
        {
            ({ } lo, { } hi) => (NumberRangeKey, [Show(lo), Show(hi)]),
            ({ } lo, null) => (NumberMinKey, [Show(lo)]),
            (null, { } hi) => (NumberMaxKey, [Show(hi)]),
            _ => null
        };
    }

    /// <summary>
    /// The entity filter a builder form describes, as the question stores it — null when it restricts nothing. Types
    /// are typed comma-separated. The structural rules are checked here; the server checks the rest on save.
    /// </summary>
    public static string? EntityFilterJson(int? rootEntityId, bool includeRoot, string? typesText, string? filterText,
        out string? error)
    {
        var types = (typesText ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        var filter = new AssessmentEntityFilter
        {
            RootEntityId = rootEntityId is > 0 ? rootEntityId : null,
            IncludeRoot = includeRoot,
            Types = types.Count > 0 ? types : null,
            Filter = string.IsNullOrWhiteSpace(filterText) ? null : filterText.Trim()
        };

        var json = filter.ToJson();
        AssessmentEntityFilter.Parse(json, out error);
        return error is null ? json : null;
    }

    /// <summary>The form fields a stored filter fills; an unreadable one fills nothing.</summary>
    public static (int? RootEntityId, bool IncludeRoot, string TypesText, string FilterText) EntityFilterFields(string? json)
    {
        var filter = AssessmentEntityFilter.Parse(json, out _);
        return filter is null
            ? (null, false, string.Empty, string.Empty)
            : (filter.RootEntityId, filter.IncludeRoot, string.Join(", ", filter.Types ?? []), filter.Filter ?? string.Empty);
    }
}
