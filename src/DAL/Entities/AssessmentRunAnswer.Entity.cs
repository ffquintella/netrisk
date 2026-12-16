namespace DAL.Entities;

/// <summary>
/// The entity an <see cref="DAL.Enums.AssessmentAnswerType.Entity"/> answer names (M85, T535, S71), in
/// <c>assessment_run_answers.entity_id</c>, FK <c>fk_assessment_run_answers_entity_id</c> ON DELETE SET NULL.
///
/// Kept in a partial so the generated entity stays regenerable from the database.
/// </summary>
public partial class AssessmentRunAnswer
{
    /// <summary>
    /// The entity chosen. Null for every other type, for an unanswered entity question, and once the entity is deleted —
    /// the answer then keeps the label <see cref="AnswerContentJson"/> recorded when it was chosen.
    /// </summary>
    public int? EntityId { get; set; }

    public virtual Entity? Entity { get; set; }

    /// <summary>
    /// Not stored (S71 D16): set on a read when the answer names an entity outside the reader's scope, whose id and label
    /// were then withheld. The question is answered; the reader may not see with what.
    /// </summary>
    public bool EntityRedacted { get; set; }
}
