using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Model.Assessments;

namespace GUIClient.Tools.AssessmentRiskLinks;

/// <summary>The localized text of the risk screen's "Assessments citing this risk" list (T547, S72 D7).</summary>
public sealed class AssessmentRunCitationStrings
{
    public string StatusOpen { get; init; } = string.Empty;
    public string StatusSubmitted { get; init; } = string.Empty;
    public string StatusCancelled { get; init; } = string.Empty;
    public string CitedByRun { get; init; } = string.Empty;
    public string CitedByOneAnswer { get; init; } = string.Empty;
    public string CitedByAnswersFormat { get; init; } = "{0}";
    public string HiddenOne { get; init; } = string.Empty;
    public string HiddenManyFormat { get; init; } = "{0}";

    /// <summary>"An entity outside your scope" — what a run's withheld entity reads as (S72 D14).</summary>
    public string EntityOutsideScope { get; init; } = string.Empty;

    /// <summary>"N more runs you cannot see" — a count, never an id or a name (S72 D6); empty for none.</summary>
    public string Hidden(int count) => count switch
    {
        <= 0 => string.Empty,
        1 => HiddenOne,
        _ => string.Format(CultureInfo.CurrentCulture, HiddenManyFormat, count)
    };
}

/// <summary>One run citing the risk, as the risk screen lists it: assessment, run date, entity, status, and how.</summary>
public sealed class AssessmentRunCitationRow
{
    public required AssessmentRunCitation Citation { get; init; }

    public int RunId => Citation.RunId;

    public int AssessmentId => Citation.AssessmentId;

    public required string AssessmentText { get; init; }

    public required string RunDateText { get; init; }

    public required string EntityText { get; init; }

    public required string StatusText { get; init; }

    /// <summary>Through the run itself, its answers, or both.</summary>
    public required string CitedByText { get; init; }
}

/// <summary>The pure half of the risk screen's citing-runs list: rows in the server's order (newest first).</summary>
public static class AssessmentRunCitationRows
{
    public static IReadOnlyList<AssessmentRunCitationRow> Build(AssessmentRunCitationList? list,
        AssessmentRunCitationStrings strings, CultureInfo culture)
    {
        if (list is null) return [];

        return list.Runs.Select(run => new AssessmentRunCitationRow
        {
            Citation = run,
            AssessmentText = string.IsNullOrWhiteSpace(run.AssessmentName)
                ? $"#{run.AssessmentId.ToString(CultureInfo.InvariantCulture)}"
                : run.AssessmentName,
            // The run's date as recorded: a calendar date, so no time-zone shift (midnight UTC would read as the day before).
            RunDateText = run.RunDate?.ToString("d", culture) ?? string.Empty,
            EntityText = EntityText(run, strings),
            StatusText = StatusText(run.Status, strings),
            CitedByText = CitedByText(run, strings, culture)
        }).ToList();
    }

    /// <summary>
    /// The run's entity: its name, else its id; one the server withheld (S72 D14) reads as "an entity outside your
    /// scope" — never an id or a name, which the server did not send.
    /// </summary>
    public static string EntityText(AssessmentRunCitation run, AssessmentRunCitationStrings strings)
    {
        if (run.EntityRedacted) return strings.EntityOutsideScope;
        if (!string.IsNullOrWhiteSpace(run.EntityName)) return run.EntityName;
        return run.EntityId is { } id ? $"#{id.ToString(CultureInfo.InvariantCulture)}" : string.Empty;
    }

    public static string StatusText(int status, AssessmentRunCitationStrings strings) => status switch
    {
        (int)AssessmentStatus.Open => strings.StatusOpen,
        (int)AssessmentStatus.Submitted => strings.StatusSubmitted,
        (int)AssessmentStatus.Cancelled => strings.StatusCancelled,
        _ => status.ToString(CultureInfo.InvariantCulture)
    };

    public static string CitedByText(AssessmentRunCitation run, AssessmentRunCitationStrings strings, CultureInfo culture)
    {
        var answers = run.CitingQuestionIds.Distinct().Count();
        var byAnswers = answers switch
        {
            0 => string.Empty,
            1 => strings.CitedByOneAnswer,
            _ => string.Format(culture, strings.CitedByAnswersFormat, answers)
        };

        if (!run.CitedByRun) return byAnswers;
        return byAnswers.Length == 0 ? strings.CitedByRun : $"{strings.CitedByRun} · {byAnswers}";
    }
}
