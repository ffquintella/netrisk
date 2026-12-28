using System;
using System.Collections.Generic;
using System.Linq;
using DAL.Entities;

namespace Model.Assessments;

/// <summary>
/// The score of a submitted assessment run (M58, T280; S39 §3.1): <c>Σ risk score of the chosen option ÷ Σ highest risk
/// score of the question</c>, over the visible questions whose answer names an option. Negative scores count as 0, as in
/// the index's interim reading. Null when no answered question has a positive maximum — nothing to score, not a 0.
/// </summary>
public static class AssessmentRunScore
{
    /// <param name="visibleQuestionIds">The questions shown to the assessor when the run was submitted.</param>
    /// <param name="chosenOptionIds">The option each answered question names, by question id.</param>
    /// <param name="options">Every option of the assessment.</param>
    public static double? Compute(IEnumerable<int> visibleQuestionIds, IReadOnlyDictionary<int, int> chosenOptionIds,
        IEnumerable<AssessmentAnswer> options)
    {
        var byQuestion = options.GroupBy(o => o.QuestionId).ToDictionary(g => g.Key, g => g.ToList());

        double got = 0, max = 0;
        foreach (var questionId in visibleQuestionIds.Distinct())
        {
            if (!chosenOptionIds.TryGetValue(questionId, out var optionId)) continue;
            if (!byQuestion.TryGetValue(questionId, out var questionOptions)) continue;
            var chosen = questionOptions.FirstOrDefault(o => o.Id == optionId);
            if (chosen is null) continue;

            max += Math.Max(0, questionOptions.Max(o => (double)o.RiskScore));
            got += Math.Max(0, (double)chosen.RiskScore);
        }

        if (max <= 0) return null;
        return Math.Clamp(got / max, 0, 1);
    }

    /// <summary>
    /// The score of a run as its answers stand: over the choice questions (M85, S71 D5) its answers show, each answer's
    /// option read by id.
    /// </summary>
    public static double? OfRun(IEnumerable<AssessmentRunAnswer> answers, IEnumerable<AssessmentQuestion> questions,
        IEnumerable<AssessmentAnswer> options)
    {
        var rows = answers.GroupBy(a => a.AssessmentQuestionId).ToDictionary(g => g.Key, g => g.OrderBy(a => a.Id).ToList());
        var chosen = rows.Where(r => r.Value.Any(a => a.AssessmentAnswerId != null))
            .ToDictionary(r => r.Key, r => r.Value.First(a => a.AssessmentAnswerId != null).AssessmentAnswerId!.Value);
        // An option link left on a question whose type changed counts nothing.
        var visible = questions.Where(q => AssessmentAnswerTypeRules.IsScored(q.AnswerType) &&
                                           AssessmentQuestionVisibility.IsVisible(q.ConditionJson,
                                               id => rows.GetValueOrDefault(id)?[0].AnswerContentJson))
            .Select(q => q.Id);

        return Compute(visible, chosen, options);
    }
}
