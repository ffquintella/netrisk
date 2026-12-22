using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.EntitiesDto;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Mapster;
using Model.Assessments;
using Model.DTO;
using Model.Exceptions;
using ServerServices;
using ServerServices.Interfaces;

namespace API.Controllers;

[Authorize(Policy = "RequireAssessmentAccess")]
[ApiController]
[Route("[controller]")]
public class AssessmentsController : ApiBaseController
{

    private IAssessmentsService _assessmentsService;
    public AssessmentsController(Serilog.ILogger logger,
        IAssessmentsService assessmentsService,
        IHttpContextAccessor httpContextAccessor,
        IUsersService usersService) : base(logger, httpContextAccessor, usersService)
    {
        _assessmentsService = assessmentsService;
    }
  
    /// <summary>
    /// List all assessments
    /// </summary>
    /// <returns></returns>
    [HttpGet]
    [Route("")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<Assessment>))]
    public ActionResult<List<Assessment>> GetAll()
    {

        try
        {
            var assessments = _assessmentsService.List();
            Logger.Debug("Listing all assessments");
            return assessments;

        }catch(Exception ex)
        {
            Logger.Error(ex, "Error listing all assessments");
            return StatusCode(500, "Error listing all assessments");
        }

    }
    
    /// <summary>
    /// Gets the detail of the assessment
    /// </summary>
    /// <param name="assessmentId">The ID of the assessment</param>
    /// <returns></returns>
    [HttpGet]
    [Route("{assessmentId}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(Assessment))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(string))]
    public ActionResult<Assessment> GetAssessment(int assessmentId)
    {

        try
        {
            Logger.Debug("Searching assessment with id {id}", assessmentId);
            var assessment = _assessmentsService.Get(assessmentId);
            if (assessment == null)
            {
                Logger.Error("Assessment with id {id} not found", assessmentId);
                return NotFound("Assessment not found");
            }
            
            return assessment;

        }catch(Exception ex)
        {
            Logger.Error(ex, "Error finding assessment");
            return StatusCode(500, "Error finding assessment");
        }

    }
    
    /// <summary>
    /// Gets the list of runs for this assessment
    /// </summary>
    /// <param name="assessmentId">The ID of the assessment</param>
    /// <returns></returns>
    [HttpGet]
    [Route("{assessmentId}/runs")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(Assessment))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(string))]
    public ActionResult<List<AssessmentRun>> GetAssessmentRuns(int assessmentId)
    {

        try
        {
            Logger.Debug("Searching assessment with id {id}", assessmentId);
            var assessmentRuns = _assessmentsService.GetRuns(assessmentId);
            if (assessmentRuns == null)
            {
                Logger.Error("Assessment with id {id} not found", assessmentId);
                return NotFound("Assessment not found");
            }
            
            return assessmentRuns;

        }catch(Exception ex)
        {
            Logger.Error(ex, "Error finding assessment");
            return StatusCode(500, "Error finding assessment");
        }

    }
    
    
    
    /// <summary>
    /// M88 (T561, S74 Defects #2): creates a run on the route's assessment (never the body's) with the caller as analyst
    /// (as PUT does). An unknown entity is 400 entityId, a host outside the caller's scope 400 hostId; the run is 201.
    /// </summary>
    /// <param name="assessmentId">The ID of the assessment</param>
    /// <param name="run">The run: its entity, optional host, comments and date. Its assessment and analyst are ignored.</param>
    [HttpPost]
    [Route("{assessmentId}/runs")]
    [ProducesResponseType(StatusCodes.Status201Created, Type = typeof(AssessmentRun))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(string))]
    public ActionResult<AssessmentRun> CreateAssessmentRun(int assessmentId, [FromBody] AssessmentRunDto run)
    {
        var user = GetUser();
        try
        {
            Logger.Debug("Searching assessment with id {id}", assessmentId);
            var assessmentRuns = _assessmentsService.GetRuns(assessmentId);
            if (assessmentRuns == null)
            {
                Logger.Error("Assessment with id {id} not found", assessmentId);
                return NotFound("Assessment not found");
            }

            run.AssessmentId = assessmentId;
            run.AnalystId = user.Value;

            var result = _assessmentsService.CreateRun(run);
            Logger.Information("User:{UserValue} created assessment run {RunId} on assessment {AssessmentId}", user.Value,
                result.Id, assessmentId);

            return Created($"/Assessments/{assessmentId}/runs/{result.Id}", result);
        }
        catch (DataNotFoundException ex) when (ex.DatabaseName == "entity")
        {
            return BadRequest(new { error = "invalid_parameter", ParameterName = "entityId", Message = "The entity does not exist." });
        }
        catch (DataNotFoundException ex) when (ex.DatabaseName == "host")
        {
            return BadRequest(new { error = "invalid_parameter", ParameterName = "hostId", Message = "The host does not exist or is outside your scope." });
        }
        catch (DataNotFoundException ex) when (ex.DatabaseName == "assessment")
        {
            Logger.Warning("Assessment with id {id} not found", assessmentId);
            return NotFound("Assessment not found");
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error creating assessment run");
            return StatusCode(500, "Error creating assessment run");
        }

    }
    
    [HttpPut]
    [Route("{assessmentId}/runs/{runId}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(Assessment))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(string))]
    public ActionResult<string> UpdateAssessmentRun(int assessmentId, int runId, [FromBody] AssessmentRunDto run)
    {
        var user = GetUser();
        try
        {
            Logger.Debug("Searching assessment with id {id}", assessmentId);
            var assessmentRuns = _assessmentsService.GetRuns(assessmentId);
            if (assessmentRuns == null)
            {
                Logger.Error("Assessment with id {id} not found", assessmentId);
                return NotFound("Assessment not found");
            }

            var dbRun = assessmentRuns.FirstOrDefault(r => r.Id == runId);

            if (dbRun == null)
            {
                Logger.Error("Assessment Run with id {id} not found", runId);
                return NotFound("Assessment run not found");
            }

            run.AnalystId = user.Value;
            // The run the route names, which was found in the assessment above — not whichever id the body carries.
            run.Id = runId;
            run.AssessmentId = assessmentId;
            
            _assessmentsService.UpdateRun(run);

            return Ok("Run updated");

            //return result;

        }catch(Exception ex)
        {
            Logger.Error(ex, "Error updating assessment run");
            return StatusCode(500, "Error updating assessment run");
        }

    }
    
    [HttpDelete]
    [Route("{assessmentId}/runs/{runId}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(Assessment))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(string))]
    public ActionResult DeleteAssessmentRun(int assessmentId, int runId)
    {
        var user = GetUser();
        try
        {
            Logger.Debug("Deleting assessment run with id {id}", runId);

            var assessmentRuns = _assessmentsService.GetRun(runId);
            // M100 (T639): the run must be the route's assessment's. A run of another assessment was deleted here before,
            // whatever the route named — the agent's delete_assessment_run classifies the run through that assessment.
            if (assessmentRuns == null || assessmentRuns.AssessmentId != assessmentId)
            {
                Logger.Error("Assessment run {RunId} of assessment {AssessmentId} not found", runId, assessmentId);
                return NotFound("Assessment not found");
            }

            _assessmentsService.DeleteRun(runId);
            Logger.Information("User:{UserValue} deleted run {RunId} of assessment {AssessmentId}", user.Value, runId,
                assessmentId);

            return Ok("Deleted ok");


        }catch(Exception ex)
        {
            Logger.Error(ex, "Error Deleting assessment run");
            return StatusCode(500, "Error Deleting assessment run");
        }

    }
    
    [HttpGet]
    [Route("{assessmentId}/Runs/{runId}/answers")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(Assessment))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(string))]
    public ActionResult<List<AssessmentRunsAnswer>?> GetAssessmentRunsQuestions(int assessmentId, int runId)
    {

        try
        {
            
            var assessmentRuns = _assessmentsService.GetRunsAnswers(runId);
            
            return assessmentRuns;

        }catch(Exception ex)
        {
            Logger.Error(ex, "Error finding assessment run answers");
            return StatusCode(500, "Error finding assessment run answers");
        }

    }
    
    [HttpDelete]
    [Route("{assessmentId}/Runs/{runId}/answers")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(Assessment))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(string))]
    public ActionResult<string> DeleteAllRunAnswers(int assessmentId, int runId)
    {

        try
        {
            var assessmentRuns = _assessmentsService.GetRun(runId);
            if (assessmentRuns == null)
            {
                Logger.Error("Assessment run with id {id} not found", assessmentId);
                return NotFound("Assessment not found");
            }
            
            _assessmentsService.DeleteAllRunAnswer(assessmentId, runId);
            
            return Ok("Deleted");

        }
        catch (RuleBrokenException ex)
        {
            // M85 (S71 D17, D18): run_submitted or entity_outside_scope, 409 with the rule.
            return Conflict(new { error = ex.RuleName, ex.Message });
        }
        catch(Exception ex)
        {
            Logger.Error(ex, "Error deleting assessment run answers");
            return StatusCode(500, "Error deleting assessment run answers");
        }

    }
    
    [HttpPost]
    [Route("{assessmentId}/Runs/{runId}/answers")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(Assessment))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(string))]
    public ActionResult<AssessmentRunsAnswer?> CreateAssessmentRunsQuestion(int assessmentId, int runId, [FromBody] AssessmentRunsAnswerDto answer)
    {

        try
        {
            var ara = new AssessmentRunsAnswer()
            {
                AnswerId = answer.AnswerId,
                QuestionId = answer.QuestionId,
                RunId = answer.RunId
            };
            
        
            
            var assessmentRunsAnswer = _assessmentsService.CreateRunAnswer(ara);
            
            return assessmentRunsAnswer;

        }
        catch (RuleBrokenException ex)
        {
            // M85 (S71 D17, D18): run_submitted or entity_outside_scope — 409 with the rule, as the comment and evidence routes answer.
            return Conflict(new { error = ex.RuleName, ex.Message });
        }
        catch(Exception ex)
        {
            Logger.Error(ex, "Error creating assessment run answers");
            return StatusCode(500, "Error creating assessment run answers");
        }

    }
    
    [HttpDelete]
    [Route("{assessmentId}/Runs/{runId}/answers/{runAnswerId}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(Assessment))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(string))]
    public ActionResult<string> CreateAssessmentRunsQuestion(int assessmentId, int runId, int runAnswerId)
    {

        try
        {
            
            _assessmentsService.DeleteRunAnswer(assessmentId, runId, runAnswerId);
            
            return Ok("Deleted ok");

        }
        catch (RuleBrokenException ex)
        {
            // M85 (S71 D17, D18): run_submitted or entity_outside_scope, 409 with the rule.
            return Conflict(new { error = ex.RuleName, ex.Message });
        }
        catch(Exception ex)
        {
            Logger.Error(ex, "Error deleting assessment run answers");
            return StatusCode(500, "Error deleting assessment run answers");
        }

    }
    
    /// <summary>
    /// Deletes the assessment
    /// </summary>
    /// <param name="assessmentId">If of the assessment</param>
    /// <retf:urns></returns>
    [HttpDelete]
    [Route("{assessmentId}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public ActionResult DeleteAssessment(int assessmentId)
    {
        var user = GetUser();
        try
        {
            // M100 (T638, S80): the assessment, its questions, their options and its runs in one transaction, or nothing.
            _assessmentsService.DeleteAssessment(assessmentId);
            Logger.Information("User:{UserValue} deleted assessment {AssessmentId}", user.Value, assessmentId);
            return Ok();
        }
        catch (DataNotFoundException)
        {
            Logger.Warning("User:{UserValue} asked to delete assessment {AssessmentId}, which was not found", user.Value,
                assessmentId);
            return NotFound("Assessment not found");
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error deleting assessment {AssessmentId}", assessmentId);
            return StatusCode(500, "Error deleting assessment");
        }
    }
    
    /// <summary>
    /// Creates an assessment
    /// </summary>
    /// <param name="assessment">The assessment object</param>
    /// <returns></returns>
    [HttpPost]
    [Route("")]
    [ProducesResponseType(StatusCodes.Status201Created, Type = typeof(Assessment))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(string))]
    public ActionResult<Assessment> CreateAssessment([FromBody] Assessment assessment)
    {

        try
        {
            Logger.Debug("Creating new assessment");
            var operResult = _assessmentsService.Create(assessment);
            if (operResult.Item2 is null)
            {
                return StatusCode(500, "Error creating assessment");
            }
            
            if (operResult.Item1 == 1)
            {
                return Conflict("Assessment already exists");
            }

            if (operResult.Item1 == 0)
            {
                return Created($"/Assessments/{operResult.Item2.Id}", operResult.Item2);
                //return CreatedAtAction(nameof(GetAssessment), new { id = assessment.Id }, assessment);
            }
            
            return StatusCode(500, "Error creating assessment");
            

        }catch(Exception ex)
        {
            Logger.Error("Error creating assessment: {0}", ex.Message);
            return StatusCode(500, "Error creating assessment");
        }

    }
    
    /// <summary>
    /// Updates an assessment
    /// </summary>
    /// <param name="assessment">The assessment object</param>
    /// <returns></returns>
    [HttpPut]
    [Route("{assessmentId}")]
    [ProducesResponseType(StatusCodes.Status201Created, Type = typeof(Assessment))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(string))]
    public ActionResult<string> UpdateAssessment(int assessmentId, [FromBody] Assessment assessment)
    {

        try
        {
            Logger.Debug("Updating assessment");
            
            if(assessmentId != assessment.Id) assessment.Id = assessmentId;
            
            _assessmentsService.Update(assessment);
            
            return Ok("Assessment Updated");
            

        }catch(Exception ex)
        {
            Logger.Error("Error Updating assessment: {0}", ex.Message);
            return StatusCode(500, "Error Updating assessment");
        }

    }
    
    /// <summary>
    /// Gets all the answers for this assessment
    /// </summary>
    /// <param name="assessmentId">the Id of the assessment</param>
    /// <returns></returns>
    [HttpGet]
    [Route("{assessmentId}/answers")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<AssessmentAnswer>))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(string))]
    public ActionResult<List<AssessmentAnswer>> ListAssessmentAnswers(int assessmentId)
    {

        try
        {
            Logger.Debug("Searching answers for assessment with id {id}", assessmentId);
            var assessmentAnswers = _assessmentsService.GetAnswers(assessmentId);
            if (assessmentAnswers == null)
            {
                Logger.Error("Answers for assessment with id {id} not found", assessmentId);
                return NotFound("Assessment not found");
            }
            
            return assessmentAnswers;

        }catch(Exception ex)
        {
            Logger.Error(ex, "Error finding assessment answers");
            return StatusCode(500, "Answers not found");
        }

    }
    
    [HttpGet]
    [Route("{assessmentId}/questions")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<AssessmentQuestion>))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(string))]
    public ActionResult<List<AssessmentQuestion>> ListAssessmentQuestions(int assessmentId)
    {

        try
        {
            // First we check if the assessment exists
            Logger.Debug("Searching for assessment with id {assessmentId}", assessmentId);
            var assessment = _assessmentsService.Get(assessmentId);
            if (assessment == null)
            {
                Logger.Error("Assessment with id {assessmentId} not found", assessmentId);
                return NotFound("Assessment not found");
            }
            
            Logger.Debug("Searching questions for assessment with id {id}", assessmentId);
            var assessmentQuestions = _assessmentsService.GetQuestions(assessmentId);
            if (assessmentQuestions == null)
            {
                Logger.Error("Questions for assessment with id {id} not found", assessmentId);
                return NotFound("Questions not found");
            }
            
            return assessmentQuestions;

        }catch(Exception ex)
        {
            Logger.Error(ex, "Error finding assessment questions");
            return StatusCode(500, "Questions not found");
        }

    }

    /// <summary>
    /// Creates a new assessment question
    /// </summary>
    /// <param name="assessmentId">The id of the parent assessment</param>
    /// <param name="question">The question to be created</param>
    /// <returns></returns>
    [HttpPost]
    [Route("{assessmentId}/questions")]
    [ProducesResponseType(StatusCodes.Status201Created, Type = typeof(AssessmentQuestion))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(string))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(string))]
    public ActionResult<AssessmentQuestion> CreateAssessmentQuestion(int assessmentId, [FromBody] AssessmentQuestionDto question)
    {

        try
        {
            if (question.Id != 0) question.Id = 0;
            
            // First we check if the assessment exists
            Logger.Debug("Searching for assessment with id {assessmentId}", assessmentId);
            var assessment = _assessmentsService.Get(assessmentId);
            if (assessment == null)
            {
                Logger.Error("Assessment with id {assessmentId} not found", assessmentId);
                return NotFound("Assessment not found");
            }
            
            if (question.Question == null) return BadRequest("Question cannot be null");
            
            // Now we know it exists let´s check if the question we are tring to create already exists
            Logger.Debug("Searching for question with text {0}", question.Question);
            
            var dbQuestion = _assessmentsService.GetQuestion(assessmentId, question.Question);

            if (dbQuestion is not null)
            {
                Logger.Error("A question with the same text already exists for {assessmentId}", assessmentId);
                return Conflict("Question already exists");
            }

            var result = _assessmentsService.SaveQuestion(question);
            
            if(result == null) return StatusCode(500, "Error creating question");
            
            Logger.Information("Creating question id: {0} for assessment: {1}", result.Id, assessmentId);
            return Created($"/Assessments/{assessmentId}/Questions/{result.Id}", result);

        }
        catch (InvalidParameterException ex)
        {
            // M85 (S71): a type setting the server refuses — range, entity filter, show/hide rule — is the caller's error.
            Logger.Warning("Refused a question of assessment {AssessmentId}: {Parameter}", assessmentId, ex.ParameterName);
            return BadRequest(new { error = "invalid_parameter", ex.ParameterName, ex.Message });
        }
        catch(Exception ex)
        {
            Logger.Error(ex, "Error finding assessment questions");
            return StatusCode(500, "Questions not found");
        }

    }

    /// <summary>
    /// Updates a assessment question
    /// </summary>
    /// <param name="assessmentId">The id of the parent assessment</param>
    /// <param name="question">The question to be created</param>
    /// <returns></returns>
    [HttpPut]
    [Route("{assessmentId}/questions")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(AssessmentQuestion))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(string))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(string))]
    public ActionResult<AssessmentQuestion> UpdateAssessmentQuestion(int assessmentId, [FromBody] AssessmentQuestionDto question)
    {

        try
        {
            // First we check if the assessment exists
            Logger.Debug("Searching for assessment with id {assessmentId}", assessmentId);
            var assessment = _assessmentsService.Get(assessmentId);
            if (assessment == null)
            {
                Logger.Error("Assessment with id {assessmentId} not found", assessmentId);
                return NotFound("Assessment not found");
            }
            
            if (question.Id == 0)
            {
                Logger.Error("This is a new question and cannot be updated");
                return Conflict("Trying to update new question");
            }
            
            if (question.AssessmentId != assessmentId)
            {
                Logger.Error("This question does not belong to the apointed assessment");
                return Conflict("Trying to update wrong question");
            }
            
            // Now we know it exists let´s check if the question we are tring to create already exists
            Logger.Debug("Searching for question with id {0}", question.Id);

            var dbQuestion = _assessmentsService.GetQuestionById(question.Id);

            // M87 (T550, S73): the stored question must be the route's assessment's — the body's AssessmentId alone let a
            // question of another visible assessment be rewritten through this route.
            if (dbQuestion is null || dbQuestion.AssessmentId != assessmentId)
            {
                Logger.Error("Question {QuestionId} is not a question of assessment {AssessmentId}", question.Id, assessmentId);
                return NotFound("Question not found");
            }

            var questionEnt = new AssessmentQuestion();
            question.Adapt(questionEnt);
            var result = _assessmentsService.SaveQuestion(questionEnt);
            
            if(result == null) return StatusCode(500, "Error updating question");
            
            Logger.Information("Updating question id: {0} for assessment: {1}", result.Id, assessmentId);
            return Ok(result);

        }
        catch (InvalidParameterException ex)
        {
            Logger.Warning("Refused question {QuestionId} of assessment {AssessmentId}: {Parameter}", question.Id,
                assessmentId, ex.ParameterName);
            return BadRequest(new { error = "invalid_parameter", ex.ParameterName, ex.Message });
        }
        catch(Exception ex)
        {
            Logger.Error(ex, "Error finding assessment questions");
            return StatusCode(500, "Questions not found");
        }

    }
    
    
    /// <summary>
    /// Creates a new assessment question answers
    /// </summary>
    /// <param name="assessmentId">The id of the parent assessment</param>
    /// <param name="questionId">The id of the parent assessment question</param>
    /// <param name="answers">The answers to be created</param>
    /// <returns></returns>
    [HttpPost]
    [Route("{assessmentId}/questions/{questionId}/answers")]
    [ProducesResponseType(StatusCodes.Status201Created, Type = typeof(List<AssessmentAnswer>))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(string))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(string))]
    public ActionResult<List<AssessmentQuestion>> CreateAssessmentAnswers(int assessmentId, int questionId,
        [FromBody] AssessmentAnswerDto[] answers)
    {

        try
        {
            // First we check if the assessment exists
            Logger.Debug("Searching for assessment with id {assessmentId}", assessmentId);
            var assessment = _assessmentsService.Get(assessmentId);
            if (assessment == null)
            {
                Logger.Error("Assessment with id {assessmentId} not found", assessmentId);
                return NotFound("Assessment not found");
            }
            
            //Now let's check if the question exists 
            var question = _assessmentsService.GetQuestionById(assessmentId, questionId);
            if (question == null)
            {
                Logger.Error("Assessment question with id {questionId} for and assessment {assessmentId} not found",questionId,assessmentId);
                return NotFound("Question not found");
            }
            
            // M85 (S71 D12): only a multiple-choice or drop-down question has options.
            if (answers.Length > 0 && !AssessmentAnswerTypeRules.HasOptions(question.AnswerType))
            {
                Logger.Warning("Refused options for question {QuestionId}, which has none", questionId);
                return BadRequest(new
                {
                    error = AssessmentStructureRules.QuestionHasNoOptionsRule,
                    message = $"Question {questionId} is not a multiple-choice or drop-down question."
                });
            }

            //Checking if all of the answers belongs to the assessment question
            foreach (var answer in answers)
            {
                if (answer.AssessmentId != assessmentId || answer.QuestionId != questionId)
                {
                    Logger.Error("Trying to save inconsistent answer",questionId,assessmentId);
                    return Conflict("Trying to save inconsistent answer");
                }

            }

            //Checking if all of the answers are new
            foreach (var answer in answers)
            {
                // First let's check if it already exists
                var dbAnswer = _assessmentsService.GetAnswer(assessmentId, questionId, answer.Answer);

                if (dbAnswer is not null)
                {
                    Logger.Error("A answer with the same text already exists for {assessmentId} & {questionId}", assessmentId, questionId);
                    return Conflict("One of the answers already exists");
                }
            }

            var result = new List<AssessmentAnswer>();
            //Saving the answers
            foreach (var answer in answers)
            {
                var resAnswer = _assessmentsService.SaveAnswer(answer);
                result.Add(resAnswer!);
            }

            return Created($"{assessmentId}/questions/{questionId}/answers",result);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error creating assessment answers");
            return StatusCode(500, "Error creating assessment answers");
        }
        
        
    }
    
    /// <summary>
    /// Updates some assessment question answers
    /// </summary>
    /// <param name="assessmentId">The id of the parent assessment</param>
    /// <param name="questionId">The id of the parent assessment question</param>
    /// <param name="answers">The answers to be created</param>
    /// <returns></returns>
    [HttpPut]
    [Route("{assessmentId}/questions/{questionId}/answers")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<AssessmentAnswer>))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(string))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(string))]
    public ActionResult<List<AssessmentQuestion>> UpdateAssessmentAnswers(int assessmentId, int questionId,
        [FromBody] AssessmentAnswerDto[] answers)
    {

        try
        {
            // First we check if the assessment exists
            Logger.Debug("Searching for assessment with id {assessmentId}", assessmentId);
            var assessment = _assessmentsService.Get(assessmentId);
            if (assessment == null)
            {
                Logger.Error("Assessment with id {assessmentId} not found", assessmentId);
                return NotFound("Assessment not found");
            }
            
            //Now let's check if the question exists 
            var question = _assessmentsService.GetQuestionById(assessmentId, questionId);
            if (question == null)
            {
                Logger.Error("Assessment question with id {questionId} for and assessment {assessmentId} not found",questionId,assessmentId);
                return NotFound("Question not found");
            }
            
            // M85 (S71 D12): only a multiple-choice or drop-down question has options.
            if (answers.Length > 0 && !AssessmentAnswerTypeRules.HasOptions(question.AnswerType))
            {
                Logger.Warning("Refused options for question {QuestionId}, which has none", questionId);
                return BadRequest(new
                {
                    error = AssessmentStructureRules.QuestionHasNoOptionsRule,
                    message = $"Question {questionId} is not a multiple-choice or drop-down question."
                });
            }

            //Checking if all of the answers belongs to the assessment question
            foreach (var answer in answers)
            {
                if (answer.AssessmentId != assessmentId || answer.QuestionId != questionId)
                {
                    Logger.Error("Trying to save inconsistent answer",questionId,assessmentId);
                    return Conflict("Trying to save inconsistent answer");
                }

            }

            //Checking if all of the answers already exists
            foreach (var answer in answers)
            {
                // First let's check if it already exists
                var dbAnswer = _assessmentsService.GetAnswerById(answer.Id);

                if (dbAnswer is null)
                {
                    Logger.Error("A answer with the same text already exists for {assessmentId} & {questionId}", assessmentId, questionId);
                    return Conflict("One of the answers already exists");
                }

                // M87 (T550, S73): the stored option must be the route's question's — saving the body's QuestionId over an
                // option of another question moved it here.
                if (dbAnswer.QuestionId != questionId)
                {
                    Logger.Error("Option {OptionId} is not an option of question {QuestionId}", answer.Id, questionId);
                    return NotFound("Answer not found");
                }
            }

            var result = new List<AssessmentAnswer>();
            //Saving the answers
            foreach (var answer in answers)
            {
                var resAnswer = _assessmentsService.SaveAnswer(answer);
                result.Add(resAnswer!);
            }

            return Ok(result);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error creating assessment answers");
            return StatusCode(500, "Error creating assessment answers");
        }
        
        
    }
    
    [HttpDelete]
    [Route("{assessmentId}/questions/{questionId}/answers/{answerId}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(string))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(string))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(string))]
    public ActionResult<string> DeleteAssessmentAnswer(int assessmentId, int questionId,
        int answerId)
    {

        try
        {
            // First we check if the assessment exists
            Logger.Debug("Searching for assessment with id {assessmentId}", assessmentId);
            var assessment = _assessmentsService.Get(assessmentId);
            if (assessment == null)
            {
                Logger.Error("Assessment with id {assessmentId} not found", assessmentId);
                return NotFound("Assessment not found");
            }
            
            //Now let's check if the question exists 
            var question = _assessmentsService.GetQuestionById(assessmentId, questionId);
            if (question == null)
            {
                Logger.Error("Assessment question with id {questionId} for and assessment {assessmentId} not found",questionId,assessmentId);
                return NotFound("Question not found");
            }
            
            //Now let's find the answer
            var dbAnswer = _assessmentsService.GetAnswerById(answerId);

            // M87 (T550, S73): only an option of the route's question is deleted through this route.
            if (dbAnswer is null || dbAnswer.QuestionId != questionId)
            {
                Logger.Error("Option {OptionId} is not an option of question {QuestionId}", answerId, questionId);
                return NotFound("Answer not found");
            }

            var resAnswer = _assessmentsService.DeleteAnswer(dbAnswer);

            // M87 (T550, S73): a failed delete is a 500, never 200 "Error" — a client reading the status took it as done.
            if (resAnswer != 0)
            {
                Logger.Error("Error deleting option {OptionId} of question {QuestionId}", answerId, questionId);
                return StatusCode(500, "Error deleting assessment answer");
            }

            return Ok("Ok");
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error deleting assessment answer");
            return StatusCode(500, "Error deleting assessment answer");
        }
        
        
    }
    
    [HttpDelete]
    [Route("{assessmentId}/questions/{questionId}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(string))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(string))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(string))]
    public ActionResult<string> DeleteAssessmentQuestion(int assessmentId, int questionId)
    {

        try
        {
            // First we check if the assessment exists
            Logger.Debug("Searching for assessment with id {assessmentId}", assessmentId);
            var assessment = _assessmentsService.Get(assessmentId);
            if (assessment == null)
            {
                Logger.Error("Assessment with id {assessmentId} not found", assessmentId);
                return NotFound("Assessment not found");
            }
            
            //Now let's check if the question exists 
            var question = _assessmentsService.GetQuestionById(assessmentId, questionId);
            if (question == null)
            {
                Logger.Error("Assessment question with id {questionId} for and assessment {assessmentId} not found",questionId,assessmentId);
                return NotFound("Question not found");
            }
            
            
            var resAnswer = _assessmentsService.DeleteQuestion(question);

            // M87 (T550, S73): a failed delete — a question with a nested one, an option that would not go — is a 500,
            // never 200 "Error", which the builder reported as a deletion that did not happen.
            if (resAnswer != 0)
            {
                Logger.Error("Error deleting question {QuestionId} of assessment {AssessmentId}", questionId, assessmentId);
                return StatusCode(500, "Error deleting assessment question");
            }

            return Ok("Ok");
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error deleting assessment question");
            return StatusCode(500, "Error deleting assessment question");
        }
        
        
    }

    [HttpPatch]
    [Route("runs/{runId}/answers")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(AssessmentRunAnswer))]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<AssessmentRunAnswer>> SaveDraftAnswer(int runId, [FromBody] SaveDraftAnswerRequest request)
    {
        var user = GetUser();
        Logger.Information("User:{UserValue} requested save draft answer for run {RunId}, question {QuestionId}", user.Value, runId, request.QuestionId);

        try
        {
            var answer = await _assessmentsService.SaveDraftAnswerAsync(runId, request.QuestionId, request.AnswerContentJson,
                request.AssessmentAnswerId, request.EntityId);
            return Ok(answer);
        }
        catch (InvalidParameterException ex)
        {
            return BadRequest(new { error = "invalid_parameter", ex.ParameterName, ex.Message });
        }
        catch (RuleBrokenException ex)
        {
            // M85 (S71 D17, D18): run_submitted or entity_outside_scope — 409 with the rule, as for comments and evidence (S44 D6).
            return Conflict(new { error = ex.RuleName, ex.Message });
        }
        catch (DataNotFoundException)
        {
            return NotFound();
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error saving draft answer for run {RunId}", runId);
            return StatusCode(500, "Error saving draft answer");
        }
    }

    [HttpGet]
    [Route("runs/{runId}/answers/draft")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<AssessmentRunAnswer>))]
    public async Task<ActionResult<List<AssessmentRunAnswer>>> GetDraftAnswers(int runId)
    {
        var user = GetUser();
        Logger.Information("User:{UserValue} requested draft answers for run {RunId}", user.Value, runId);

        try
        {
            var answers = await _assessmentsService.GetDraftAnswersAsync(runId);
            return Ok(answers);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error retrieving draft answers for run {RunId}", runId);
            return StatusCode(500, "Error retrieving draft answers");
        }
    }

    /// <summary>
    /// M87 (T549, S73 D6): how much the assessment's structure is in use — per question its answers, runs, submitted runs,
    /// evidence files and risk links, per option the answers that chose it, their runs and pending risks, and the runs by
    /// status. Counts only, read through the caller's scope: an assessment outside it is 404.
    /// </summary>
    [HttpGet]
    [Route("{assessmentId}/structure/usage")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(AssessmentStructureUsage))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(string))]
    public async Task<ActionResult<AssessmentStructureUsage>> GetStructureUsage(int assessmentId)
    {
        var user = GetUser();

        try
        {
            var usage = await _assessmentsService.GetStructureUsageAsync(assessmentId);
            Logger.Information("User:{UserValue} read the structure usage of assessment {AssessmentId}", user.Value,
                assessmentId);
            return Ok(usage);
        }
        catch (DataNotFoundException)
        {
            Logger.Warning("Assessment {AssessmentId} not found for a structure usage read", assessmentId);
            return NotFound("Assessment not found");
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error reading the structure usage of assessment {AssessmentId}", assessmentId);
            return StatusCode(500, "Error reading the structure usage");
        }
    }

    /// <summary>
    /// M58, T280 (S39 D-16): the run answers that carry text but name no option — what the version 114 backfill could not
    /// match, with why (<c>no_match</c>, <c>ambiguous</c>, <c>matchable</c>) — read through the caller's scope.
    /// </summary>
    [HttpGet]
    [Route("runs/answers/unlinked")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<AssessmentAnswerLinkGap>))]
    public async Task<ActionResult<List<AssessmentAnswerLinkGap>>> GetUnlinkedAnswers()
    {
        var user = GetUser();

        try
        {
            var gaps = await _assessmentsService.GetUnlinkedAnswersAsync();
            Logger.Information("User:{UserValue} read the {Count} assessment answers not linked to an option", user.Value,
                gaps.Count);
            return Ok(gaps);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error reading the assessment answers not linked to an option");
            return StatusCode(500, "Error reading the unlinked answers");
        }
    }

    /// <summary>
    /// M85 (T535, S71 D10, D11): the entities an entity question offers the caller — inside the caller's entity scope and
    /// the question's filter — whose name contains <paramref name="search"/> or whose id it is.
    /// </summary>
    [HttpGet]
    [Route("runs/{runId}/questions/{questionId}/entity-options")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<AssessmentEntityOption>))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<List<AssessmentEntityOption>>> GetEntityOptions(int runId, int questionId,
        [FromQuery] string? search = null, [FromQuery] int? limit = null)
    {
        var user = GetUser();

        try
        {
            var options = await _assessmentsService.GetEntityOptionsAsync(runId, questionId, search, limit);
            Logger.Information("User:{UserValue} read {Count} entity options of run {RunId}, question {QuestionId}",
                user.Value, options.Count, runId, questionId);
            return Ok(options);
        }
        catch (InvalidParameterException ex)
        {
            return BadRequest(new { error = "invalid_parameter", ex.ParameterName, ex.Message });
        }
        catch (DataNotFoundException)
        {
            return NotFound();
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error reading the entity options of run {RunId}, question {QuestionId}", runId, questionId);
            return StatusCode(500, "Error reading the entity options");
        }
    }

    /// <summary>
    /// M85 (T535, S71 D11): how many entities a filter would offer the caller, for the builder's live preview. Refused
    /// with 400, as on save, when the filter is.
    /// </summary>
    [HttpPost]
    [Route("entity-filter/preview")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(AssessmentEntityFilterPreview))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<AssessmentEntityFilterPreview>> PreviewEntityFilter([FromBody] EntityFilterPreviewRequest request)
    {
        var user = GetUser();

        try
        {
            var preview = await _assessmentsService.PreviewEntityFilterAsync(request.EntityFilterJson);
            Logger.Information("User:{UserValue} previewed an entity filter matching {Count} entities", user.Value, preview.Count);
            return Ok(preview);
        }
        catch (InvalidParameterException ex)
        {
            return BadRequest(new { error = "invalid_parameter", ex.ParameterName, ex.Message });
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error previewing an entity filter");
            return StatusCode(500, "Error previewing the entity filter");
        }
    }

    [HttpGet]
    [Route("runs/{runId}/pages/{pageNumber}/questions")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<AssessmentQuestion>))]
    public async Task<ActionResult<List<AssessmentQuestion>>> GetVisibleQuestionsForPage(int runId, int pageNumber)
    {
        var user = GetUser();
        Logger.Information("User:{UserValue} requested visible questions for run {RunId}, page {PageNumber}", user.Value, runId, pageNumber);

        try
        {
            var questions = await _assessmentsService.GetVisibleQuestionsForPageAsync(runId, pageNumber);
            return Ok(questions);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error retrieving visible questions for run {RunId}", runId);
            return StatusCode(500, "Error retrieving visible questions");
        }
    }
}

public class SaveDraftAnswerRequest
{
    public int QuestionId { get; set; }
    public string AnswerContentJson { get; set; } = null!;

    /// <summary>The option chosen (M58, T280). Optional for older clients: the server then matches the text.</summary>
    public int? AssessmentAnswerId { get; set; }

    /// <summary>The entity chosen for an entity question (M85, S71 D9); null clears it. Refused for any other type.</summary>
    public int? EntityId { get; set; }
}

/// <summary>The body of <c>POST /Assessments/entity-filter/preview</c> (M85, S71 D11).</summary>
public class EntityFilterPreviewRequest
{
    /// <summary>The filter as the question would store it; blank for none.</summary>
    public string? EntityFilterJson { get; set; }
}