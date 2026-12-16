using DAL.Enums;

namespace DAL.Entities;

/// <summary>
/// The kind of answer a question takes and the settings that kind reads (M85, T533, S71).
///
/// Kept in a partial so the generated entity stays regenerable from the database.
/// </summary>
public partial class AssessmentQuestion
{
    /// <summary><c>assessment_questions.answer_type</c>; 0 (<see cref="AssessmentAnswerType.MultipleChoice"/>) by default.</summary>
    public AssessmentAnswerType AnswerType { get; set; } = AssessmentAnswerType.MultipleChoice;

    /// <summary>The lowest number a <see cref="AssessmentAnswerType.Number"/> answer may hold; null for no bound or another type.</summary>
    public decimal? MinValue { get; set; }

    /// <summary>The highest number a <see cref="AssessmentAnswerType.Number"/> answer may hold; null for no bound or another type.</summary>
    public decimal? MaxValue { get; set; }

    /// <summary>
    /// Which entities an <see cref="AssessmentAnswerType.Entity"/> answer may name, as
    /// <c>Model.Assessments.AssessmentEntityFilter</c> JSON; null for every entity of the caller's scope, and for any
    /// other type. Never widens the caller's scope: it is always applied inside it.
    /// </summary>
    public string? EntityFilterJson { get; set; }
}
