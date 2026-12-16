using System;

namespace DAL.Entities;

/// <summary>
/// One risk an answer of an assessment run cites — <c>assessment_run_answer_risks</c>, many-to-many and optional (M86,
/// T544, S72 D1, D5). Both FKs cascade onto this row only. Visible when its answer is; its risk follows the reader's
/// scope (S72 D6).
/// </summary>
public class AssessmentRunAnswerRisk
{
    public int Id { get; set; }

    public int AssessmentRunAnswerId { get; set; }

    public int RiskId { get; set; }

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>Who linked it. Null once that user is deleted.</summary>
    public int? CreatedById { get; set; }

    public virtual AssessmentRunAnswer AssessmentRunAnswer { get; set; } = null!;

    public virtual Risk Risk { get; set; } = null!;

    public virtual User? CreatedBy { get; set; }
}
