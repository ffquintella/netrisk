using DAL.Entities;
using Model.Assessments;

namespace ServerServices.Interfaces;

/// <summary>
/// Risk links of an assessment run and of each run answer (M86, T545, S72). The run and the answer are found through the
/// caller's entity scope (404 otherwise); a risk is judged by the caller's risk scope on every read and write (S72 D2,
/// D6). Links may change on a submitted run (S72 D3).
/// </summary>
public interface IAssessmentRiskLinksService
{
    /// <summary>The run's own links: the risks within the caller's scope and how many others there are.</summary>
    /// <exception cref="Model.Exceptions.DataNotFoundException">No such run in the caller's scope.</exception>
    Task<AssessmentRiskLinkList> GetRunRisksAsync(int runId);

    /// <summary>Links the risk to the run; linking it again is a no-op. Returns the link.</summary>
    /// <exception cref="Model.Exceptions.DataNotFoundException">No such run in the caller's scope.</exception>
    /// <exception cref="Model.Exceptions.InvalidParameterException"><c>riskId</c>: no such risk, or outside the scope.</exception>
    Task<AssessmentLinkedRisk> LinkRunRiskAsync(int runId, int riskId, User user);

    /// <summary>Removes the run's link to the risk.</summary>
    /// <exception cref="Model.Exceptions.DataNotFoundException">No such run, or no such link to a risk the caller sees.</exception>
    /// <exception cref="Model.Exceptions.RuleBrokenException"><c>risk_outside_scope</c>, whether the risk exists or not.</exception>
    Task UnlinkRunRiskAsync(int runId, int riskId);

    /// <summary>The links of one answer of the run.</summary>
    /// <exception cref="Model.Exceptions.DataNotFoundException">No such run, or the answer is not one of its.</exception>
    Task<AssessmentRiskLinkList> GetAnswerRisksAsync(int runId, int answerId);

    /// <summary>Links the risk to the answer (not to the run, S72 D5); linking it again is a no-op.</summary>
    /// <exception cref="Model.Exceptions.DataNotFoundException">No such run, or the answer is not one of its.</exception>
    /// <exception cref="Model.Exceptions.InvalidParameterException"><c>riskId</c>: no such risk, or outside the scope.</exception>
    Task<AssessmentLinkedRisk> LinkAnswerRiskAsync(int runId, int answerId, int riskId, User user);

    /// <summary>Removes the answer's link to the risk.</summary>
    /// <exception cref="Model.Exceptions.DataNotFoundException">No such run, answer, or link to a risk the caller sees.</exception>
    /// <exception cref="Model.Exceptions.RuleBrokenException"><c>risk_outside_scope</c>, whether the risk exists or not.</exception>
    Task UnlinkAnswerRiskAsync(int runId, int answerId, int riskId);

    /// <summary>
    /// Creates a risk from the answer through the risk creation service (S72 D4) and links it to the answer. Nothing is
    /// linked when the service refuses.
    /// </summary>
    /// <exception cref="Model.Exceptions.DataNotFoundException">No such run, or the answer is not one of its.</exception>
    /// <exception cref="Model.Exceptions.InvalidParameterException"><c>subject</c>, <c>categoryId</c> or <c>sourceId</c>.</exception>
    /// <exception cref="Model.Exceptions.RuleBrokenException"><c>risk_outside_scope</c>: the run's entity is outside the scope.</exception>
    Task<AssessmentLinkedRisk> CreateRiskFromAnswerAsync(int runId, int answerId, AssessmentRiskFromAnswerRequest request,
        User user);

    /// <summary>Every link of the run in one read: its own and each answer's (S72 D5).</summary>
    /// <exception cref="Model.Exceptions.DataNotFoundException">No such run in the caller's scope.</exception>
    Task<AssessmentRunRiskLinks> GetRunRiskLinksAsync(int runId);

    /// <summary>The runs citing the risk that the caller may see, newest first, and how many others do (S72 D7).</summary>
    /// <exception cref="Model.Exceptions.DataNotFoundException">No such risk in the caller's scope.</exception>
    Task<AssessmentRunCitationList> GetRunsCitingRiskAsync(int riskId);
}
