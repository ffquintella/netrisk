using System.Collections.Generic;
using System.Linq;
using DAL.Entities;

namespace Model.Assessments;

/// <summary>
/// What a submission of an assessment run raises a finding for (M88, T567; S74 Defect #3): the choice answers of the
/// questions shown when the run is submitted whose option has a positive risk score. One definition for the server, which
/// creates the findings, and the desktop's agent dialogs, which name them before the user approves. The option's
/// <c>submit_risk</c> flag is not read: a submission raises findings, never a risk (S72 D4).
/// </summary>
public static class AssessmentRunFindings
{
    /// <summary>The importer name every finding an assessment raised carries (<c>vulnerabilities.ImportSource</c>).</summary>
    public const string ImportSource = "assessment";

    /// <summary>
    /// The options that raise a finding, in question order. A question its show/hide rule hides raises none, whatever answer
    /// it kept; an answer names its option by id, or by its text when that is unique (<see cref="AssessmentAnswerLink"/>).
    /// </summary>
    public static IReadOnlyList<(AssessmentQuestion Question, AssessmentAnswer Option)> Raised(
        IEnumerable<AssessmentRunAnswer> answers, IEnumerable<AssessmentQuestion> questions, IEnumerable<AssessmentAnswer> options)
    {
        var rows = answers.GroupBy(a => a.AssessmentQuestionId).ToDictionary(g => g.Key, g => g.OrderBy(a => a.Id).First());
        var byQuestion = options.GroupBy(o => o.QuestionId)
            .ToDictionary(g => g.Key, g => (IReadOnlyCollection<AssessmentAnswer>)g.ToList());

        var raised = new List<(AssessmentQuestion, AssessmentAnswer)>();
        foreach (var question in questions.OrderBy(q => q.PageNumber).ThenBy(q => q.Order).ThenBy(q => q.Id))
        {
            if (!AssessmentAnswerTypeRules.IsScored(question.AnswerType)) continue;
            if (!rows.TryGetValue(question.Id, out var row) || !byQuestion.TryGetValue(question.Id, out var choices)) continue;
            if (!AssessmentQuestionVisibility.IsVisible(question.ConditionJson, id => rows.GetValueOrDefault(id)?.AnswerContentJson))
                continue;

            var text = AssessmentAnswerLink.DecodeText(row.AnswerContentJson);
            if (row.AssessmentAnswerId is null && text.Length == 0) continue;
            if (AssessmentAnswerLink.Resolve(choices, row.AssessmentAnswerId, text) is { RiskScore: > 0 } option)
                raised.Add((question, option));
        }

        return raised;
    }
}
