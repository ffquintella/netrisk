using System;
using System.Collections.Generic;
using System.Linq;
using DAL.Enums;

namespace Model.Assessments;

/// <summary>
/// What each <see cref="AssessmentAnswerType"/> allows (M85, S71 D2, D5, D6): one definition for the server, which
/// enforces it, the desktop builder and viewer, the template import and the agent tools.
/// </summary>
public static class AssessmentAnswerTypeRules
{
    /// <summary>The name a type goes by in templates and agent tools — stable, lower-case, culture-free.</summary>
    private static readonly Dictionary<AssessmentAnswerType, string> WireNames = new()
    {
        [AssessmentAnswerType.MultipleChoice] = "multiple_choice",
        [AssessmentAnswerType.Dropdown] = "dropdown",
        [AssessmentAnswerType.Text] = "text",
        [AssessmentAnswerType.Date] = "date",
        [AssessmentAnswerType.Number] = "number",
        [AssessmentAnswerType.File] = "file",
        [AssessmentAnswerType.Entity] = "entity"
    };

    /// <summary>Every type, in the order the builder offers them.</summary>
    public static IReadOnlyList<AssessmentAnswerType> All { get; } = WireNames.Keys.ToList();

    /// <summary>Whether answers pick one of the question's options (<c>assessment_answers</c>).</summary>
    public static bool HasOptions(AssessmentAnswerType type) =>
        type is AssessmentAnswerType.MultipleChoice or AssessmentAnswerType.Dropdown;

    /// <summary>Whether answers count towards the run's score and raise vulnerabilities on submission: options only.</summary>
    public static bool IsScored(AssessmentAnswerType type) => HasOptions(type);

    /// <summary>Whether another question's show/hide rule may name a question of this type (S71 D6).</summary>
    public static bool CanControlCondition(AssessmentAnswerType type) => HasOptions(type);

    /// <summary>Whether the answer is the files attached to it (S44 evidence) rather than a stored value.</summary>
    public static bool IsFile(AssessmentAnswerType type) => type == AssessmentAnswerType.File;

    /// <summary>Whether <paramref name="type"/> is a member this build knows (a stored int could be newer).</summary>
    public static bool IsKnown(AssessmentAnswerType type) => WireNames.ContainsKey(type);

    public static string WireName(AssessmentAnswerType type) =>
        WireNames.TryGetValue(type, out var name) ? name : ((int)type).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The type a wire name names, case and surrounding blanks aside; blank is multiple choice. False when unknown.</summary>
    public static bool TryParseWireName(string? name, out AssessmentAnswerType type)
    {
        type = AssessmentAnswerType.MultipleChoice;
        if (string.IsNullOrWhiteSpace(name)) return true;

        var trimmed = name.Trim();
        foreach (var (candidate, wire) in WireNames)
        {
            if (!string.Equals(wire, trimmed, StringComparison.OrdinalIgnoreCase)) continue;
            type = candidate;
            return true;
        }

        return false;
    }
}
