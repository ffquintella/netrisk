using System.Collections.Generic;

namespace Model.Assessments;

/// <summary>
/// How much an assessment's structure is in use (M87, T549, S73 D6): counts only, read by the server through the caller's
/// scope — <c>GET /Assessments/{id}/structure/usage</c>. It reveals nothing a run read does not: an answered question
/// already reads as answered (S71 D16). Usage is deliberately not part of the structure version, because assessors
/// answer all day; a dialog that shows these counts reads them again at the write (S73 D10).
/// </summary>
public class AssessmentStructureUsage
{
    public int AssessmentId { get; set; }

    /// <summary>The assessment's runs by status.</summary>
    public AssessmentRunTotals Runs { get; set; } = new();

    /// <summary>Every question of the assessment, with zeros when nothing uses it, by page, order and id.</summary>
    public List<AssessmentQuestionUsage> Questions { get; set; } = [];
}

/// <summary>An assessment's runs by status (<see cref="AssessmentStatus"/>); a status outside it counts in the total only.</summary>
public class AssessmentRunTotals
{
    public int Total { get; set; }

    public int Open { get; set; }

    public int Submitted { get; set; }

    public int Cancelled { get; set; }
}

/// <summary>
/// What deleting one question removes (S73, "What the database does on a deletion"): its run answers — current rows with
/// a value, a comment or a file, plus legacy rows — the runs and submitted runs those belong to, their evidence files and
/// their risk links.
/// </summary>
public class AssessmentQuestionUsage
{
    public int QuestionId { get; set; }

    /// <summary>Current answers with a value (text, option or entity), a comment or a file, plus legacy answer rows.</summary>
    public int Answers { get; set; }

    /// <summary>Distinct runs holding one of <see cref="Answers"/>.</summary>
    public int Runs { get; set; }

    /// <summary>Those of <see cref="Runs"/> that are submitted.</summary>
    public int SubmittedRuns { get; set; }

    /// <summary>Evidence files attached to the question's answers (S44).</summary>
    public int EvidenceFiles { get; set; }

    /// <summary>Risk links of the question's answers (M86, S72), whichever risk they name.</summary>
    public int RiskLinks { get; set; }

    /// <summary>Every option of the question, with zeros when none chose it, by order and id.</summary>
    public List<AssessmentOptionUsage> Options { get; set; } = [];
}

/// <summary>
/// What deleting one option affects (S73): the answers that chose it — current answers linked to it, which keep their
/// text and lose the link, plus legacy rows, which are deleted — their runs, and the pending risks raised from it.
/// </summary>
public class AssessmentOptionUsage
{
    public int OptionId { get; set; }

    /// <summary>Current answers linked to the option plus legacy rows naming it.</summary>
    public int Chosen { get; set; }

    /// <summary>Distinct runs holding one of <see cref="Chosen"/>.</summary>
    public int Runs { get; set; }

    /// <summary>Those of <see cref="Runs"/> that are submitted.</summary>
    public int SubmittedRuns { get; set; }

    /// <summary>Pending risks (any status) raised from the option that the caller can see.</summary>
    public int PendingRisks { get; set; }
}

/// <summary>
/// The refusals the assessment structure routes answer with (M85 S71 D12, M87 S73), shared by the server and the
/// awaited client calls so a caller can tell a rule from an outage.
/// </summary>
public static class AssessmentStructureRules
{
    /// <summary>Options were sent for a question that is not a multiple-choice or drop-down question (S71 D12); 400.</summary>
    public const string QuestionHasNoOptionsRule = "question_has_no_options";

    /// <summary>
    /// The server refused the write as conflicting with what it stores — a question or option text the question or
    /// assessment already has, or a body that does not match the route; 409. The client raises it with this rule.
    /// </summary>
    public const string ConflictRule = "conflict";
}
