using DAL.Entities;
using Model.Assessments;

namespace ServerServices.Interfaces;

/// <summary>
/// The submission of an assessment run (M88, T567; S74 Defect #3): its score, its findings and its status in one database
/// transaction, so a run is submitted with every finding it raises or not at all.
/// </summary>
public interface IAssessmentRunSubmissionService
{
    /// <summary>
    /// Submits an open run as <paramref name="user"/>, who becomes its analyst. A finding is created for each
    /// <see cref="AssessmentRunFindings.Raised"/> answer the run has none for yet (by import hash); never a risk.
    /// </summary>
    /// <param name="mayCreateFindings">Whether the caller may create findings; read only when the run raises a new one.</param>
    /// <param name="expectedOptionIds">The options the caller was shown as raising a finding, or null when it was shown none.</param>
    /// <exception cref="Model.Exceptions.DataNotFoundException">No such run in the caller's scope.</exception>
    /// <exception cref="Model.Exceptions.RuleBrokenException">
    /// One of <see cref="AssessmentRunSubmissionRules"/>. Nothing was written.
    /// </exception>
    /// <exception cref="Model.Exceptions.PermissionInvalidException">
    /// The run raises a new finding and <paramref name="mayCreateFindings"/> is false. Nothing was written.
    /// </exception>
    Task<AssessmentRunSubmission> SubmitAsync(int runId, User user, bool mayCreateFindings,
        IReadOnlyCollection<int>? expectedOptionIds = null);
}
