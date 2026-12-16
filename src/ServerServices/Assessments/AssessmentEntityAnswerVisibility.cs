using DAL.Context;
using DAL.Entities;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Model.Assessments;
using Model.Exceptions;

namespace ServerServices.Assessments;

/// <summary>
/// Whether the reader of a run answer may see the entity it names (M85, S71 D16). The entity is the reader's scope's
/// business, not the scope of whoever chose it, so every read of a run answer goes through <see cref="Apply"/>.
/// </summary>
public static class AssessmentEntityAnswerVisibility
{
    /// <summary>
    /// Whether <paramref name="scope"/> may see the entity of an answer. A link is visible inside the scope; a label left
    /// by a deleted entity (no link, content kept) names an entity no scope holds any more, so only a global reader sees it.
    /// </summary>
    public static bool IsVisible(AssessmentRunAnswer answer, AssessmentAnswerType questionType, EntityScope scope)
    {
        if (answer.EntityId is { } entityId) return scope.Allows(entityId);
        if (questionType != AssessmentAnswerType.Entity) return true;
        return scope.IsUnrestricted || AssessmentAnswerLink.DecodeText(answer.AnswerContentJson).Length == 0;
    }

    /// <summary>The rule a write breaks when the answer names an entity the writer may not see (S71 D18); 409.</summary>
    public const string OutsideScopeRule = "entity_outside_scope";

    /// <summary>
    /// S71 D18: refuses a write to the (run, question) answer when it names an entity outside the writer's scope — one
    /// refusal whether the entity still exists or only its label is left, so it reveals nothing more than the read does.
    /// </summary>
    public static async Task EnsureWritableAsync(NRDbContext db, int runId, int questionId, EntityScope scope)
    {
        if (scope.IsUnrestricted) return;
        var answer = await db.AssessmentRunAnswers.AsNoTracking()
            .FirstOrDefaultAsync(a => a.AssessmentRunId == runId && a.AssessmentQuestionId == questionId);
        if (answer is null) return;
        var type = await db.AssessmentQuestions.AsNoTracking().Where(q => q.Id == questionId)
            .Select(q => q.AnswerType).FirstOrDefaultAsync();
        if (!IsVisible(answer, type, scope)) throw OutsideScope(questionId);
    }

    /// <summary>The same check for the synchronous legacy routes, over every question they touch.</summary>
    public static void EnsureWritable(NRDbContext db, int runId, IReadOnlyCollection<int> questionIds, EntityScope scope)
    {
        if (scope.IsUnrestricted || questionIds.Count == 0) return;
        var answers = db.AssessmentRunAnswers.AsNoTracking()
            .Where(a => a.AssessmentRunId == runId && questionIds.Contains(a.AssessmentQuestionId)).ToList();
        if (answers.Count == 0) return;
        var types = db.AssessmentQuestions.AsNoTracking().Where(q => questionIds.Contains(q.Id))
            .ToDictionary(q => q.Id, q => q.AnswerType);
        var hidden = answers.FirstOrDefault(a => !IsVisible(a, types.GetValueOrDefault(a.AssessmentQuestionId), scope));
        if (hidden is not null) throw OutsideScope(hidden.AssessmentQuestionId);
    }

    private static RuleBrokenException OutsideScope(int questionId) =>
        new($"Question {questionId} was answered with an entity outside your entity scope; you cannot change that answer.",
            OutsideScopeRule);

    /// <summary>
    /// Redacts, in place, every answer whose entity the reader may not see: no entity, no label, and
    /// <see cref="AssessmentRunAnswer.EntityRedacted"/> set, so the question still reads as answered by somebody.
    /// </summary>
    public static void Apply(IEnumerable<AssessmentRunAnswer> answers, IReadOnlyDictionary<int, AssessmentAnswerType> typeByQuestion,
        EntityScope scope)
    {
        foreach (var answer in answers)
        {
            var type = typeByQuestion.TryGetValue(answer.AssessmentQuestionId, out var known) ? known : AssessmentAnswerType.MultipleChoice;
            if (IsVisible(answer, type, scope)) continue;

            answer.EntityId = null;
            answer.Entity = null;
            answer.AnswerContentJson = null;
            answer.EntityRedacted = true;
        }
    }
}
