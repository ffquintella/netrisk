using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.EntitiesDto;
using Model.Assessments;
using Model.DTO;

namespace ClientServices.Interfaces;

public partial interface IAssessmentsService
{
    
    /// <summary>
    /// Get the list of assessments from the server
    /// </summary>
    /// <returns></returns>
    Task<List<Assessment>?> GetAssessmentsAsync();
    
    /// <summary>
    /// Gets the runs for one assessment
    /// </summary>
    /// <param name="assessmentId"></param>
    /// <returns></returns>
    List<AssessmentRun>? GetAssessmentRuns(int assessmentId);
    
    /// <summary>
    /// Gets the answers for one run
    /// </summary>
    /// <param name="runId"></param>
    /// <returns></returns>
    List<AssessmentRunsAnswer>? GetAssessmentRunAnsers(int assessmentId, int runId);
    
    /// <summary>
    /// Creates a new Assessment
    /// </summary>
    /// <param name="assessment"></param>
    /// <returns>0 if ok, -1 if error</returns>
    Tuple<int, Assessment?> Create(Assessment assessment);
    
    /// <summary>
    /// Creates a new Assessment
    /// </summary>
    /// <param name="assessment"></param>
    /// <returns></returns>
    public Task<Tuple<int, Assessment?>> CreateAsync(Assessment assessment);
    
    /// <summary>
    /// Updates an existing Assessment
    /// </summary>
    /// <param name="assessment"></param>
    public Task<int> UpdateAsync(Assessment assessment);
    
    /// <summary>
    /// Creates a new AssessmentRun
    /// </summary>
    /// <param name="assessmentRun"></param>
    /// <returns></returns>
    AssessmentRun? CreateAssessmentRun(AssessmentRunDto assessmentRun);
    
    
    /// <summary>
    /// Updates an existing AssessmentRun
    /// </summary>
    /// <param name="assessmentRun"></param>
    /// <returns>Whether the server took the update (200). A refusal or a transport failure is logged and answers false.</returns>
    bool UpdateAssessmentRun(AssessmentRunDto assessmentRun);
    
    /// <summary>
    /// Creates a new AssessmentRunAnswer
    /// </summary>
    /// <param name="answer"></param>
    /// <returns></returns>
    AssessmentRunsAnswer CreateRunAnswer(int assessmentId, AssessmentRunsAnswerDto answer);
    
    /// <summary>
    /// Saves the question on the server
    /// </summary>
    /// <param name="assessmentId">Assessment ID of the question</param>
    /// <param name="question">Question</param>
    /// <returns>0 if ok, -1 if error, 1 if alredy exists</returns>
    Tuple<int, AssessmentQuestion?> CreateQuestion(int assessmentId, AssessmentQuestion question);

    
    /// <summary>
    /// Saves the question on the server
    /// </summary>
    /// <param name="assessmentId">Assessment ID of the question</param>
    /// <param name="question">Question</param>
    /// <returns>0 if ok, -1 if error, 1 if alredy exists</returns>
    Task<Tuple<int, AssessmentQuestion?>> CreateQuestionAsync(int assessmentId, AssessmentQuestion question);

    /// <summary>
    /// Updates the apointed question
    /// </summary>
    /// <param name="assessmentId">Assessment ID</param>
    /// <param name="question">The question object</param>
    /// <returns>0 if ok; -1 if internal error, 1 if not found</returns>
    Tuple<int, AssessmentQuestion?> UpdateQuestion(int assessmentId, AssessmentQuestionDto question);
    
    /// <summary>
    /// Updates the apointed question
    /// </summary>
    /// <param name="assessmentId">Assessment ID</param>
    /// <param name="question">The question object</param>
    /// <returns>0 if ok; -1 if internal error, 1 if not found</returns>
    Task<Tuple<int, AssessmentQuestion?>> UpdateQuestionAsync(int assessmentId, AssessmentQuestionDto question);
    
    /// <summary>
    /// Creates new answers on the server
    /// </summary>
    /// <param name="assessmentId">Assessment ID of the question</param>
    /// <param name="questionId">Question ID of the question</param>
    /// <param name="answers">List of assessment answers</param>
    /// <returns>0 if ok, -1 if error</returns>
    Tuple<int, List<AssessmentAnswer>?> CreateAnswers(int assessmentId,
        int questionId,
        List<AssessmentAnswer> answers);
    
    /// <summary>
    /// Updates existing answers on the server
    /// </summary>
    /// <param name="assessmentId">Assessment ID of the question</param>
    /// <param name="questionId">Question ID of the question</param>
    /// <param name="answers">List of assessment answers</param>
    /// <returns>0 if ok, -1 if error</returns>
    Tuple<int, List<AssessmentAnswer>?> UpdateAnswers(int assessmentId,
        int questionId,
        List<AssessmentAnswer> answers);
    
    /// <summary>
    /// Deletes all answers for one run
    /// </summary>
    /// <param name="assessmentId"></param>
    /// <param name="runId"></param>
    public void DeleteAllAnswers(int assessmentId, int runId);


    /// <summary>
    /// Delete a list of answers
    /// </summary>
    /// <param name="assessmentId">Assessment ID of the answer</param>
    /// <param name="questionId">Question Id of the answer</param>
    /// <param name="answers">list of answers</param>
    /// <returns>0 if ok; -1 if error.</returns>
    int DeleteAnswers(int assessmentId,
        int questionId,
        List<AssessmentAnswer> answers);
    
    /// <summary>
    /// Deletes one assessment
    /// </summary>
    /// <param name="assessmentId">The asssessment id</param>
    /// <returns>0 if ok, -1 if error</returns>
    int Delete(int assessmentId);
    
    /// <summary>
    /// Deletes one assessment run
    /// </summary>
    /// <param name="assessmentId"></param>
    /// <param name="runId"></param>
    void DeleteRun(int assessmentId, int runId);

    /// <summary>
    /// Deletes the assessment question
    /// </summary>
    /// <param name="assessmentId">The asssessment id</param>
    /// <param name="assessmentQuestionId">The assessment question ID</param>
    /// <returns>0 if ok, -1 if error;</returns>
    int DeleteQuestion(int assessmentId, int assessmentQuestionId);
    
    /// <summary>
    /// Get the assessment questions from the server
    /// </summary>
    /// <param name="assessmentId"></param>
    /// <returns>The question list or null if not found</returns>
    List<AssessmentQuestion>? GetAssessmentQuestions(int assessmentId);

    /// <summary>
    /// Get the assessment answers from the server
    /// </summary>
    /// <param name="assessmentId"></param>
    /// <returns></returns>
    List<AssessmentAnswer>? GetAssessmentAnswers(int assessmentId);

    /// <summary>
    /// Gets the visible questions for a page of a run, with the server evaluating the
    /// conditional show/hide logic against the run's saved draft answers.
    /// </summary>
    /// <param name="runId">The assessment run id</param>
    /// <param name="pageNumber">The page (group) number</param>
    /// <returns>The visible questions for the page or null on error</returns>
    Task<List<AssessmentQuestion>?> GetVisibleQuestionsForPageAsync(int runId, int pageNumber);

    /// <summary>
    /// Gets the saved draft answers for a run (used to resume an in-progress run).
    /// </summary>
    /// <param name="runId">The assessment run id</param>
    /// <returns>The list of draft answers or null on error</returns>
    Task<List<AssessmentRunAnswer>?> GetDraftAnswersAsync(int runId);

    /// <summary>
    /// M86 (S72 D5, D8): every risk link of a run — its own and each answer's — within the caller's risk scope, with how
    /// many links name a risk outside it. Null on error.
    /// </summary>
    Task<AssessmentRunRiskLinks?> GetRunRiskLinksAsync(int runId);

    /// <summary>M86 (S72 D5): the run's own risk links within the caller's risk scope. Null on error.</summary>
    Task<AssessmentRiskLinkList?> GetRunRisksAsync(int runId);

    /// <summary>M86 (S72 D5): the risk links of one run answer (<c>assessment_run_answers.id</c>). Null on error.</summary>
    Task<AssessmentRiskLinkList?> GetAnswerRisksAsync(int runId, int answerId);

    /// <summary>
    /// M86 (S72 D3, D10): links an existing risk to the run (idempotent, allowed on a submitted run). Every risk-link
    /// write refuses with: InvalidParameterException (400, naming the parameter), DataNotFoundException (404),
    /// RuleBrokenException with the rule (409 <c>risk_outside_scope</c>), InvalidHttpRequestException with the status
    /// (403), RestComunicationException (unreachable or 5xx).
    /// </summary>
    Task<AssessmentLinkedRisk> LinkRunRiskAsync(int runId, int riskId);

    /// <summary>M86 (S72 D10): removes the run's link to a risk. Refusals as <see cref="LinkRunRiskAsync"/>.</summary>
    Task UnlinkRunRiskAsync(int runId, int riskId);

    /// <summary>M86 (S72 D5, D10): links an existing risk to one run answer. Refusals as <see cref="LinkRunRiskAsync"/>.</summary>
    Task<AssessmentLinkedRisk> LinkAnswerRiskAsync(int runId, int answerId, int riskId);

    /// <summary>M86 (S72 D10): removes one run answer's link to a risk. Refusals as <see cref="LinkRunRiskAsync"/>.</summary>
    Task UnlinkAnswerRiskAsync(int runId, int answerId, int riskId);

    /// <summary>
    /// M86 (S72 D4, D11): creates a risk from one run answer through the risk creation service and links it to the
    /// answer. Refusals as <see cref="LinkRunRiskAsync"/>; a 400 names categoryId, sourceId or subject.
    /// </summary>
    Task<AssessmentLinkedRisk> CreateRiskFromAnswerAsync(int runId, int answerId, AssessmentRiskFromAnswerRequest request);

    /// <summary>Saves (upserts) a single draft answer for a question in a run. Used by the viewer's auto-save.</summary>
    /// <param name="runId">The assessment run id</param>
    /// <param name="questionId">The question id being answered</param>
    /// <param name="answerContentJson">The answer content, JSON-encoded</param>
    /// <param name="assessmentAnswerId">The option chosen (M58, T280); the server links the answer to it</param>
    /// <param name="entityId">The entity chosen for an entity question (M85, S71); null clears it</param>
    /// <returns>The saved draft answer or null on error</returns>
    Task<AssessmentRunAnswer?> SaveDraftAnswerAsync(int runId, int questionId, string answerContentJson,
        int? assessmentAnswerId = null, int? entityId = null);

    /// <summary>
    /// M88 (T561, S74): <c>POST /Assessments/{id}/runs</c>, awaited and sent once. The server binds the run to the route's
    /// assessment and makes the caller its analyst. Raises <see cref="Model.Exceptions.InvalidParameterException"/> with the
    /// server's parameter (<c>entityId</c>, <c>hostId</c>), <see cref="Model.Exceptions.DataNotFoundException"/> for a 404,
    /// <see cref="Model.Exceptions.RestComunicationException"/> when the server was not reached or failed.
    /// </summary>
    Task<AssessmentRun> CreateAssessmentRunAsync(AssessmentRunDto assessmentRun);

    /// <summary>
    /// M88 (T561, S74): the draft save (<c>PATCH /Assessments/runs/{runId}/answers</c>), awaited and sent once, raising
    /// what the server said instead of answering null: <see cref="Model.Exceptions.InvalidParameterException"/> with the
    /// parameter, <see cref="Model.Exceptions.RuleBrokenException"/> carrying <c>run_submitted</c> or
    /// <c>entity_outside_scope</c>, <see cref="Model.Exceptions.DataNotFoundException"/> for a 404.
    /// </summary>
    Task<AssessmentRunAnswer> SaveRunAnswerAsync(int runId, int questionId, string answerContentJson,
        int? assessmentAnswerId = null, int? entityId = null);

    /// <summary>
    /// M100 (T639): the run list's delete (<c>DELETE /Assessments/{id}/runs/{runId}</c>), awaited and sent once, raising
    /// what the server said where <see cref="DeleteRun"/> answers nothing: a 404 — no such run in that assessment — is a
    /// <see cref="Model.Exceptions.DataNotFoundException"/>, any other refusal keeps its status.
    /// </summary>
    Task DeleteRunAsync(int assessmentId, int runId);

    /// <summary>
    /// M88 (T567): <c>POST /Assessments/runs/{runId}/submit</c>, awaited and sent once: the server scores the run, raises its
    /// findings and closes it in one transaction. Raises <see cref="Model.Exceptions.RuleBrokenException"/> with one of
    /// <see cref="AssessmentRunSubmissionRules"/>, <see cref="Model.Exceptions.DataNotFoundException"/> for a 404, and
    /// <see cref="Model.Exceptions.InvalidHttpRequestException"/> with its status for a 403 (the run raises findings and the
    /// user may not create one). After any of them nothing was written.
    /// </summary>
    /// <param name="runId">The run to submit</param>
    /// <param name="expectedOptionIds">The options the user was shown as raising a finding: another set is refused. Null: whatever it raises</param>
    Task<AssessmentRunSubmission> SubmitRunAsync(int runId, IReadOnlyCollection<int>? expectedOptionIds = null);

    /// <summary>
    /// M85 (T535, S71): the entities an entity question of a run offers the signed-in user — inside their scope and the
    /// question's filter — whose name contains <paramref name="search"/> or whose id it is. Empty on any failure.
    /// </summary>
    Task<List<AssessmentEntityOption>> GetEntityOptionsAsync(int runId, int questionId, string? search, int? limit = null);

    /// <summary>
    /// M85 (T535, S71): how many entities <paramref name="entityFilterJson"/> would offer the signed-in user. Throws
    /// <see cref="Model.Exceptions.InvalidParameterException"/> with the server's reason when the filter is refused, and
    /// <see cref="InvalidOperationException"/> when the server cannot be reached or fails.
    /// </summary>
    Task<AssessmentEntityFilterPreview> PreviewEntityFilterAsync(string? entityFilterJson);

    /// <summary>
    /// Dry-run validation of an assessment template file (JSON or Excel). Returns the
    /// summary (pages, questions, warnings, row-level errors) without importing anything.
    /// </summary>
    /// <param name="filePath">The local path of the template file</param>
    /// <param name="assessmentName">Optional name override (used for Excel imports)</param>
    /// <returns>The import preview, or null on a communication error</returns>
    Task<AssessmentImportPreview?> PreviewTemplateAsync(string filePath, string? assessmentName);

    /// <summary>
    /// Imports an assessment template from a JSON or Excel (.xlsx) file.
    /// </summary>
    /// <param name="filePath">The local path of the template file</param>
    /// <param name="assessmentName">Optional name override (used for Excel imports)</param>
    /// <returns>0 and the created assessment if ok; -1 and null on error</returns>
    Task<Tuple<int, Assessment?>> ImportTemplateAsync(string filePath, string? assessmentName);
}