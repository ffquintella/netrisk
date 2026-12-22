using System.Collections.Generic;
using System.Threading.Tasks;
using DAL.Entities;
using Model.Assessments;

namespace ClientServices.Interfaces;

/// <summary>
/// M87 (T549, S73): the awaited assessment structure calls. Each refuses with InvalidParameterException (400
/// <c>invalid_parameter</c>, naming the server's parameter), RuleBrokenException (400
/// <see cref="AssessmentStructureRules.QuestionHasNoOptionsRule"/>, 409 <see cref="AssessmentStructureRules.ConflictRule"/>),
/// DataNotFoundException (404), InvalidHttpRequestException keeping the status (403 and any other refusal) and
/// RestComunicationException (unreachable, 5xx, or a 200 whose body is <c>"Error"</c>) — so a rule is told from an outage.
/// </summary>
public partial interface IAssessmentsService
{
    /// <summary>The structure usage of an assessment (S73 D6): counts per question and option, and runs by status.</summary>
    Task<AssessmentStructureUsage> GetStructureUsageAsync(int assessmentId);

    /// <summary>The questions of an assessment, each with its options.</summary>
    Task<List<AssessmentQuestion>> GetStructureQuestionsAsync(int assessmentId);

    /// <summary>Saves an assessment's id, name, creation date and entity (<c>PUT /Assessments/{id}</c>).</summary>
    Task SaveAssessmentAsync(Assessment assessment);

    /// <summary>Creates a question; only its authored fields are sent, never its options. Answers the stored question.</summary>
    Task<AssessmentQuestion> AddQuestionAsync(int assessmentId, AssessmentQuestion question);

    /// <summary>Writes every authored field of an existing question (S71 D15); never its options. Answers the stored question.</summary>
    Task<AssessmentQuestion> SaveQuestionAsync(int assessmentId, AssessmentQuestion question);

    /// <summary>Deletes a question with its options.</summary>
    Task DeleteQuestionAsync(int assessmentId, int questionId);

    /// <summary>Creates options of a choice question. Answers the stored options.</summary>
    Task<List<AssessmentAnswer>> AddOptionsAsync(int assessmentId, int questionId, IReadOnlyList<AssessmentAnswer> options);

    /// <summary>Writes whole existing option rows of a question. Answers the stored options.</summary>
    Task<List<AssessmentAnswer>> SaveOptionsAsync(int assessmentId, int questionId, IReadOnlyList<AssessmentAnswer> options);

    /// <summary>Deletes one option of a question.</summary>
    Task DeleteOptionAsync(int assessmentId, int questionId, int optionId);

    /// <summary>
    /// M100 (T637): <c>POST /Assessments</c> with the name and entity only, as the Assessments screen creates one, sent once.
    /// Answers the stored assessment; a 409 is <see cref="AssessmentStructureRules.ConflictRule"/>.
    /// </summary>
    Task<Assessment> CreateAssessmentAsync(Assessment assessment);

    /// <summary>
    /// M100 (T638): <c>DELETE /Assessments/{id}</c>, the Assessments screen's delete, sent once: the assessment with its
    /// questions, options and runs, in one transaction on the server.
    /// </summary>
    Task DeleteAssessmentAsync(int assessmentId);
}
