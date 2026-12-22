using DAL.Entities;
using Model.DTO;

namespace ServerServices.Interfaces;

public interface IAssessmentsService
{
    /// <summary>
    /// List all assessments
    /// </summary>
    /// <returns>List of Assessments</returns>
    List<Assessment> List();
    
    /// <summary>
    /// Returns one assessment by id
    /// </summary>
    /// <param name="id">Assessment Id</param>
    /// <returns>Assessment Object Or Null if not found</returns>
    Assessment? Get(int id);
    
    
    /// <summary>
    /// Get all runs from one assessment
    /// </summary>
    /// <param name="id"></param>
    /// <returns></returns>
    List<AssessmentRun>? GetRuns(int id);
    
    /// <summary>
    /// Gets the run
    /// </summary>
    /// <param name="id"></param>
    /// <returns></returns>
    AssessmentRun? GetRun(int id);
    
    /// <summary>
    /// Deletes the run
    /// </summary>
    /// <param name="id"></param>
    void DeleteRun(int id);
    
    /// <summary>
    /// Creates a new run on the database
    /// </summary>
    /// <param name="run"></param>
    /// <param name="ignoreChecks"></param>
    /// <returns></returns>
    AssessmentRun CreateRun(AssessmentRun run);
    
    
    /// <summary>
    /// Updates an existing run on the database. M58, T280 (S39 D-16): <c>RunDate</c> is kept; a null status keeps the
    /// run's; moving into Submitted stamps <c>SubmittedAt</c> (UTC) and records the server's <c>Score</c>, a save that
    /// keeps it Submitted leaves both, and moving out of Submitted clears both.
    /// </summary>
    /// <param name="run"></param>
    void UpdateRun(AssessmentRunDto run);
    
    /// <summary>
    /// Creates a new run on the database
    /// </summary>
    /// <param name="run"></param>
    /// <returns></returns>
    AssessmentRun CreateRun(AssessmentRunDto run);
    
    /// <summary>
    /// Creates a new run on the database
    /// </summary>
    /// <param name="answer"></param>
    /// <returns></returns>
    AssessmentRunsAnswer CreateRunAnswer(AssessmentRunsAnswer answer);


    /// <summary>
    /// Deletes all answers from one run
    /// </summary>
    /// <param name="answer"></param>
    void DeleteAllRunAnswer(int assessmentId, int runId);
    
    /// <summary>
    /// Deletes the run answer
    /// </summary>
    /// <param name="assessmentId"></param>
    /// <param name="runId"></param>
    /// <param name="answerId"></param>
    void DeleteRunAnswer(int assessmentId, int runId, int answerId);
    
    /// <summary>
    /// Gets one run by it's id
    /// </summary>
    /// <param name="id"></param>
    /// <returns></returns>
    List<AssessmentRunsAnswer>? GetRunsAnswers(int runnId);
    
    /// <summary>
    /// Returns the list of answers from one assessment by id
    /// </summary>
    /// <param name="id">Assessment Id</param>
    /// <returns>AssessmentAnswer List Or Null if not found</returns>
    List<AssessmentAnswer>? GetAnswers(int id);


    /// <summary>
    /// Get all answers from one question
    /// </summary>
    /// <param name="questionId">Question id</param>
    /// <returns>List of answers </returns>
    List<AssessmentAnswer>? GetQuestionAnswers(int questionId);
    
    /// <summary>
    /// Gets one answer by it's identifiers
    /// </summary>
    /// <param name="assessmentId">Assessment Id</param>
    /// <param name="questionId">Question Id</param>
    /// <param name="answerText">The answer text</param>
    /// <returns>answer if found null if not</returns>
    AssessmentAnswer? GetAnswer(int assessmentId, int questionId, string answerText);

    /// <summary>
    /// Get assessment Answer by it
    /// </summary>
    /// <param name="answerId">answer id</param>
    /// <returns>Answer if ok null if error</returns>
    AssessmentAnswer? GetAnswerById(int answerId);
    
    /// <summary>
    /// Returns the list of questions from one assessment by id
    /// </summary>
    /// <param name="id">Assessment Id</param>
    /// <returns>AssessmentQuestion List Or Null if not found</returns>
    List<AssessmentQuestion>? GetQuestions(int id);
    
    /// <summary>
    /// Finds the question with the given id and question text
    /// </summary>
    /// <param name="id">Assessment ID</param>
    /// <param name="question">Question text</param>
    /// <returns>AssessmentQuestion or null</returns>
    AssessmentQuestion? GetQuestion(int id, string question);
    
    
    /// <summary>
    /// Finds the question using it's ID
    /// </summary>
    /// <param name="questionId">Question ID</param>
    /// <returns>AssessmentQuestion or null</returns>
    AssessmentQuestion? GetQuestionById(int questionId);
    
    /// <summary>
    /// Finds the question with the given id and question text
    /// </summary>
    /// <param name="id">Assessment ID</param>
    /// <param name="questionId">Question Id</param>
    /// <returns>AssessmentQuestion or null</returns>
    AssessmentQuestion? GetQuestionById(int id, int questionId);
    
    /// <summary>
    /// Saves the question on the database: every authored field, on create and on update (M85, S71 D15).
    /// </summary>
    /// <param name="question">Question</param>
    /// <exception cref="Model.Exceptions.InvalidParameterException">An unknown answer type, a number range whose lower
    /// bound is above the upper, an entity filter that is refused, a show/hide rule naming a question that is not a
    /// choice, or a type change that would leave another question's rule naming a non-choice question (S71 D6, D10).</exception>
    AssessmentQuestion? SaveQuestion(AssessmentQuestion question);
    
    /// <summary>
    /// Saves the answer on the database
    /// </summary>
    /// <param name="answer">Assessment Answer</param>
    /// <returns></returns>
    AssessmentAnswer? SaveAnswer(AssessmentAnswer answer);

    /// <summary>
    /// Delete Assessment Answer
    /// </summary>
    /// <param name="answer">the object to delete</param>
    /// <returns>0 if ok; -1 if error</returns>
    int DeleteAnswer(AssessmentAnswer answer);

    /// <summary>
    /// Deletes the assessment question
    /// </summary>
    /// <param name="question">the question object</param>
    /// <returns>0 if ok, -1 if error</returns>
    int DeleteQuestion(AssessmentQuestion question);
    /// <summary>
    /// Creates a new assessment on the database
    /// </summary>
    /// <param name="assessment"></param>
    /// <returns>-1 if error, 0 if ok, 1 if already exists</returns>
    Tuple<int,Assessment?> Create(Assessment assessment);
    
    /// <summary>
    /// Updates the assessment on the database
    /// </summary>
    /// <param name="assessment"></param>
    public void Update(Assessment assessment);

    /// <summary>
    /// M100 (T638, S80): deletes one assessment the caller can see, with its questions (nested ones included), their
    /// options and its runs, in one save — one transaction on a relational provider, audited as every tracked deletion is.
    /// What hangs off those rows goes with them through the database's cascading keys: the runs' answers, their evidence
    /// files and risk links. A finding a run raised keeps, without its run. Nothing is deleted when any part fails.
    /// </summary>
    /// <param name="assessmentId">The assessment to delete.</param>
    /// <exception cref="Model.Exceptions.DataNotFoundException">No such assessment, or it is outside the caller's scope.</exception>
    void DeleteAssessment(int assessmentId);

    /// <summary>
    /// Saves or updates a draft answer for an assessment run. M58, T280 (S39 D-16): the answer is linked to the option
    /// <paramref name="assessmentAnswerId"/> names — which must be one of the question's — or, when a client sends none,
    /// to the one option whose text the content carries; it stays unlinked when none or several do.
    /// </summary>
    /// <remarks>M85 (S71 D3–D10): the value must be of the question's type; see docs/features/assessment-answer-types.md.</remarks>
    /// <exception cref="Model.Exceptions.DataNotFoundException">The run or the question does not exist.</exception>
    /// <exception cref="Model.Exceptions.InvalidParameterException">The question is not the run's assessment's, the
    /// option is not the question's, or the value is not of the question's type.</exception>
    Task<AssessmentRunAnswer> SaveDraftAnswerAsync(int runId, int questionId, string answerContentJson,
        int? assessmentAnswerId = null, int? entityId = null);

    /// <summary>
    /// M85 (T535, S71 D10, D11): the entities an entity question of a run offers the caller — inside the caller's entity
    /// scope and the question's filter — whose name contains <paramref name="search"/> or whose id it is, by name.
    /// </summary>
    /// <exception cref="Model.Exceptions.DataNotFoundException">The run or the question does not exist in scope.</exception>
    /// <exception cref="Model.Exceptions.InvalidParameterException">The question is not an entity question of the run's
    /// assessment, or its stored filter can no longer be applied.</exception>
    Task<List<Model.Assessments.AssessmentEntityOption>> GetEntityOptionsAsync(int runId, int questionId, string? search,
        int? limit);

    /// <summary>M85 (T535, S71 D11): how many entities a filter would offer the caller; the builder's live preview.</summary>
    /// <exception cref="Model.Exceptions.InvalidParameterException">The filter is refused, as it would be on save.</exception>
    Task<Model.Assessments.AssessmentEntityFilterPreview> PreviewEntityFilterAsync(string? entityFilterJson);

    /// <summary>
    /// M58, T280 (S39 D-16): the answers that carry text but name no option — what the version 114 backfill (or a client
    /// older than the link) could not match — with why, so they can be fixed by hand. Read through the caller's scope.
    /// </summary>
    Task<List<Model.Assessments.AssessmentAnswerLinkGap>> GetUnlinkedAnswersAsync();

    /// <summary>
    /// M87 (T549, S73 D6): how much the assessment's structure is in use — per question and per option, counts only, and
    /// the runs by status — read through the caller's scope.
    /// </summary>
    /// <exception cref="Model.Exceptions.DataNotFoundException">The assessment does not exist or is outside the caller's scope.</exception>
    Task<Model.Assessments.AssessmentStructureUsage> GetStructureUsageAsync(int assessmentId);

    /// <summary>
    /// Retrieves all draft answers for a specific assessment run.
    /// </summary>
    Task<List<AssessmentRunAnswer>> GetDraftAnswersAsync(int runId);

    /// <summary>
    /// Retrieves all questions for a given page of an assessment run, evaluating show/hide conditions dynamically.
    /// </summary>
    Task<List<AssessmentQuestion>> GetVisibleQuestionsForPageAsync(int runId, int pageNumber);
}