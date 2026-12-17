using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DAL.Entities;
using DAL.Enums;
using Model.Assessments;

namespace GUIClient.Tools;

/// <summary>One line of the runs list's answers grid: the answer as a reader sees it, whatever table it was stored in.</summary>
/// <param name="Id">The row's id: <c>assessment_run_answers.id</c>, or the legacy <c>assessment_runs_answers.id</c> when <paramref name="FromViewer"/> is false.</param>
/// <param name="Answer">The readable value; for an entity outside the reader's scope the redaction text, never the entity's name.</param>
/// <param name="FromViewer">True when the run viewer wrote it, false for a run answered only in the legacy table.</param>
public sealed record AssessmentRunAnswerRow(int Id, int QuestionId, string Question, string Answer, bool FromViewer);

/// <summary>
/// The pure half of the runs list's answers grid: the run viewer's answers (<c>assessment_run_answers</c>, which also hold
/// the date, number, text, entity and file answers) joined with the legacy choices (<c>assessment_runs_answers</c>), so a
/// run answered in the viewer is not shown empty and an old run keeps its answers. For one question the viewer's answer
/// prevails over the legacy one. No Avalonia types, so <c>GUIClient.Tests</c> compiles this file directly.
/// </summary>
public static class AssessmentRunAnswerRows
{
    /// <summary>The localization key of the "n files" text a file question shows; its argument is the count.</summary>
    public const string FilesKey = "AssessmentRunAnswerFilesFMT";

    /// <summary>The localization key of the text an entity answer outside the reader's scope shows (S71 D16).</summary>
    public const string EntityRedactedKey = "EntityAnswerRedactedMSG";

    /// <summary>Every key this file hands to the localizer; computed, so the source scan cannot see them.</summary>
    public static readonly string[] MessageKeys = [FilesKey, EntityRedactedKey];

    /// <summary>
    /// The rows of one run, in questionnaire order (page, then order; a question no longer in it last). A question with
    /// nothing answered — no value, no files, a comment only — has no row. <paramref name="legacy"/> rows carry their
    /// question and option; <paramref name="filesText"/> shows a file count and <paramref name="entityRedactedText"/> an
    /// entity outside the reader's scope; a date and a number are shown in <paramref name="culture"/>.
    /// </summary>
    public static IReadOnlyList<AssessmentRunAnswerRow> Build(
        IEnumerable<AssessmentQuestion>? questions,
        IEnumerable<AssessmentAnswer>? options,
        IEnumerable<AssessmentRunAnswer>? drafts,
        IEnumerable<AssessmentAnswerEvidence>? evidence,
        IEnumerable<AssessmentRunsAnswer>? legacy,
        Func<int, string> filesText,
        string entityRedactedText,
        CultureInfo culture)
    {
        var legacyRows = (legacy ?? []).ToList();
        var byQuestion = new Dictionary<int, AssessmentQuestion>();
        foreach (var question in questions ?? []) byQuestion[question.Id] = question;
        var listed = byQuestion.Keys.ToHashSet();
        // A legacy row carries its own question, so a question the questionnaire no longer lists still reads.
        foreach (var row in legacyRows)
            if (row.Question is { } own) byQuestion.TryAdd(own.Id, own);

        var optionsByQuestion = (options ?? []).GroupBy(o => o.QuestionId)
            .ToDictionary(g => g.Key, g => (IReadOnlyCollection<AssessmentAnswer>)g.ToList());
        var filesByQuestion = (evidence ?? []).GroupBy(e => e.QuestionId).ToDictionary(g => g.Key, g => g.ToList());

        var rows = new Dictionary<int, AssessmentRunAnswerRow>();

        foreach (var draft in drafts ?? [])
        {
            if (rows.ContainsKey(draft.AssessmentQuestionId)) continue;
            if (!byQuestion.TryGetValue(draft.AssessmentQuestionId, out var question)) continue;
            if (AssessmentAnswerTypeRules.IsFile(question.AnswerType)) continue; // a file question reads from its files below

            var answer = ViewerValue(question, draft, optionsByQuestion, entityRedactedText, culture);
            if (answer is not null)
                rows[question.Id] = new AssessmentRunAnswerRow(draft.Id, question.Id, question.Question, answer, true);
        }

        foreach (var (questionId, files) in filesByQuestion)
        {
            if (files.Count == 0 || rows.ContainsKey(questionId)) continue;
            if (!byQuestion.TryGetValue(questionId, out var question) || !AssessmentAnswerTypeRules.IsFile(question.AnswerType)) continue;
            rows[questionId] = new AssessmentRunAnswerRow(files[0].AssessmentRunAnswerId, questionId, question.Question,
                filesText(files.Count), true);
        }

        foreach (var row in legacyRows)
        {
            if (rows.ContainsKey(row.QuestionId)) continue; // the viewer's answer prevails
            var answer = row.Answer?.Answer;
            if (string.IsNullOrWhiteSpace(answer)) continue;
            var text = byQuestion.TryGetValue(row.QuestionId, out var question) ? question.Question : row.Question?.Question ?? string.Empty;
            rows[row.QuestionId] = new AssessmentRunAnswerRow(row.Id, row.QuestionId, text, answer, false);
        }

        return rows.Values
            .OrderBy(r => listed.Contains(r.QuestionId) ? 0 : 1)
            .ThenBy(r => listed.Contains(r.QuestionId) ? byQuestion[r.QuestionId].PageNumber : 0)
            .ThenBy(r => listed.Contains(r.QuestionId) ? byQuestion[r.QuestionId].Order : 0)
            .ThenBy(r => r.QuestionId)
            .ToList();
    }

    /// <summary>The readable value of a viewer row, or null when it holds no answer (a comment only, or an empty value).</summary>
    private static string? ViewerValue(AssessmentQuestion question, AssessmentRunAnswer draft,
        IReadOnlyDictionary<int, IReadOnlyCollection<AssessmentAnswer>> optionsByQuestion, string entityRedactedText,
        CultureInfo culture)
    {
        // S71 D16: the entity's id and label were withheld; the question is answered, the reader may not see with what.
        if (question.AnswerType == AssessmentAnswerType.Entity && draft.EntityRedacted) return entityRedactedText;

        var text = AssessmentAnswerLink.DecodeText(draft.AnswerContentJson);
        if (string.IsNullOrWhiteSpace(text)) return null;

        switch (question.AnswerType)
        {
            case AssessmentAnswerType.MultipleChoice:
            case AssessmentAnswerType.Dropdown:
                // The option's current text when the row names one that still exists, else the text the row stored.
                var chosen = optionsByQuestion.TryGetValue(question.Id, out var own)
                    ? AssessmentAnswerLink.Resolve(own, draft.AssessmentAnswerId, text)
                    : null;
                return string.IsNullOrWhiteSpace(chosen?.Answer) ? text : chosen.Answer;
            case AssessmentAnswerType.Date:
                return AssessmentAnswerValue.TryParseDate(text, out var date) ? date.ToString("d", culture) : text;
            case AssessmentAnswerType.Number:
                return AssessmentAnswerValue.TryParseNumber(text, out var number) ? number.ToString("0.######", culture) : text;
            default:
                return text;
        }
    }
}
