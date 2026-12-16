using System;
using System.Collections.Generic;

namespace Model.Assessments;

/// <summary>
/// The rules of the risk links of an assessment run and of its answers (M86, T545, S72), shared by the server, the
/// desktop and the agent tools.
/// </summary>
public static class AssessmentRiskLinkRules
{
    /// <summary>The rule a write over a link whose risk the caller cannot see breaks (S72 D6); answered 409.</summary>
    public const string RiskOutsideScopeRule = "risk_outside_scope";

    /// <summary>The message of <see cref="RiskOutsideScopeRule"/>: the same whether the risk exists or not.</summary>
    public const string RiskOutsideScopeMessage = "The risk is outside your scope.";

    /// <summary>The longest subject a risk created from an answer may be given (S72 D4).</summary>
    public const int MaxSubjectLength = 1000;

    /// <summary>The one message for a risk that does not exist and one outside the caller's scope (S72 D2).</summary>
    public const string RiskNotLinkableMessage = "The risk does not exist or is outside your scope.";

    /// <summary>
    /// The rule a create-from-answer breaks when the risk was created but a later step failed (S72 D11): answered 409 with
    /// the new risk's id, never 404 or 500, so the caller links that risk rather than creating a second one.
    /// </summary>
    public const string RiskCreatedNotLinkedRule = "risk_created_not_linked";

    /// <summary>The message of <see cref="RiskCreatedNotLinkedRule"/>.</summary>
    public const string RiskCreatedNotLinkedMessage =
        "The risk was created but could not be linked to the answer. Link it instead of creating it again.";
}

/// <summary>
/// S72 D11: create-from-answer created the risk, then failed to associate its entity or to write the link. Carries the
/// new risk's id so the answer can name it (409 <see cref="AssessmentRiskLinkRules.RiskCreatedNotLinkedRule"/>) and the
/// client can offer to link it instead of creating a duplicate.
/// </summary>
public class AssessmentRiskCreatedNotLinkedException : Model.Exceptions.RuleBrokenException
{
    public AssessmentRiskCreatedNotLinkedException(int riskId, Exception? cause = null)
        : base(AssessmentRiskLinkRules.RiskCreatedNotLinkedMessage, AssessmentRiskLinkRules.RiskCreatedNotLinkedRule)
    {
        RiskId = riskId;
        Cause = cause;
    }

    /// <summary>The risk that now exists without the link.</summary>
    public int RiskId { get; }

    /// <summary>What failed after the risk was created; kept for the log, never sent to a client.</summary>
    public Exception? Cause { get; }
}

/// <summary>A risk a run or an answer is linked to, within the reader's scope.</summary>
public class AssessmentLinkedRisk
{
    public int RiskId { get; set; }

    public string Subject { get; set; } = "";

    public string? Status { get; set; }

    /// <summary>UTC: when the link was made.</summary>
    public DateTime LinkedAt { get; set; }

    public int? LinkedById { get; set; }
}

/// <summary>
/// The links of a run or of one answer (S72 D6): the risks within the reader's scope, and how many others there are —
/// never their id or subject.
/// </summary>
public class AssessmentRiskLinkList
{
    public List<AssessmentLinkedRisk> Risks { get; set; } = [];

    public int HiddenCount { get; set; }
}

/// <summary>The links of one answer of a run, with the question it answers.</summary>
public class AssessmentAnswerRiskLinks : AssessmentRiskLinkList
{
    public int AnswerId { get; set; }

    public int QuestionId { get; set; }
}

/// <summary>
/// Every link of a run in one read (S72 D5): the run's own, and those of each answer that has any (visible or not).
/// </summary>
public class AssessmentRunRiskLinks
{
    public int RunId { get; set; }

    public AssessmentRiskLinkList Run { get; set; } = new();

    public List<AssessmentAnswerRiskLinks> Answers { get; set; } = [];
}

/// <summary>
/// <c>POST …/answers/{answerId}/risks/create</c> (S72 D4). The subject defaults to the question's text; category and
/// source are what the risk creation service requires.
/// </summary>
public class AssessmentRiskFromAnswerRequest
{
    public string? Subject { get; set; }

    public int? CategoryId { get; set; }

    public int? SourceId { get; set; }
}

/// <summary>A run that cites a risk, from the risk's side (S72 D7): through the run itself, its answers, or both.</summary>
public class AssessmentRunCitation
{
    public int RunId { get; set; }

    public int AssessmentId { get; set; }

    public string? AssessmentName { get; set; }

    public DateTime? RunDate { get; set; }

    /// <summary>The run's entity; null when <see cref="EntityRedacted"/>.</summary>
    public int? EntityId { get; set; }

    /// <summary>The run's entity's name; null when <see cref="EntityRedacted"/>.</summary>
    public string? EntityName { get; set; }

    /// <summary>
    /// S72 D14: the run's entity is outside the reader's entity scope (a run is visible through its assessment's entity,
    /// not its own), so neither its id nor its name is sent — the S71 D16 rule for entity answers. A read-time property.
    /// </summary>
    public bool EntityRedacted { get; set; }

    public int Status { get; set; }

    /// <summary>True when the run itself is linked to the risk.</summary>
    public bool CitedByRun { get; set; }

    /// <summary>The questions whose answers are linked to the risk.</summary>
    public List<int> CitingQuestionIds { get; set; } = [];
}

/// <summary>The runs citing a risk that the reader may see, and how many others cite it.</summary>
public class AssessmentRunCitationList
{
    public List<AssessmentRunCitation> Runs { get; set; } = [];

    public int HiddenCount { get; set; }
}
