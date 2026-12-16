using Mapster;
using System.Text.Json;
using DAL;
using DAL.Entities;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Model.Assessments;
using Model.DTO;
using Model.Exceptions;
using ServerServices.Assessments;
using ServerServices.Interfaces;

namespace ServerServices.Services;
using ILogger = Serilog.ILogger;


public class AssessmentsService: ServiceBase, IAssessmentsService
{
    public AssessmentsService(ILogger logger, IDalService dalService): base(logger, dalService)
    {
    }
    
    public List<Assessment> List()
    {
        var srDbContext = DalService.GetContext();
        
        return srDbContext.Assessments.ToList();
        
    }

    public Assessment? Get(int id)
    {
        using var srDbContext = DalService.GetContext();
        return srDbContext.Assessments.Find(id);
    }

    public List<AssessmentRun> GetRuns(int id)
    {
        try
        {
            using var dbContext = DalService.GetContext(); 
            
            // first let's check if the assessment exists 
            var assessment = dbContext.Assessments.FirstOrDefault(a => a.Id == id);
            if (assessment is null)
            {
                throw new DataNotFoundException("assessment", id.ToString());
            }
            
            var runs = dbContext.AssessmentRuns.Where(r => r.AssessmentId == id)
                .Include(r=>r.Entity)
                .ThenInclude( e => e.EntitiesProperties)
                .ToList();

            return runs;

        }catch(Exception ex)
        {
            Logger.Error("Error getting assessment runs: {0}", ex.Message);
            throw new DataNotFoundException("assessment", id.ToString(), ex);
        }
        
    }

    public AssessmentRun CreateRun(AssessmentRunDto run)
    {
        run.Id = 0;

        try
        {
            using var dbContext = DalService.GetContext();



            var arun = new AssessmentRun()
            {
                Id = run.Id,
                AssessmentId = run.AssessmentId,
                AnalystId = run.AnalystId,
                EntityId = run.EntityId,
                HostId = run.HostId,
                Status = (int)AssessmentStatus.Open,
                RunDate = run.RunDate, 
                Comments = run.Comments
                
            };

            return CreateRun(arun);

        }catch(Exception ex)
        {
            Logger.Error("Error creating assessment run: {0}", ex.Message);
            throw;
        }
    }
    
    public AssessmentRun CreateRun(AssessmentRun run)
    {
        run.Id = 0;

        try
        {
            using var dbContext = DalService.GetContext();
            
            // check if assessment exists
            var assessment = dbContext.Assessments.Find(run.AssessmentId);
            if( assessment == null) throw new DataNotFoundException("assessment", run.AssessmentId.ToString());
            
            // check if entity exists
            var entity = dbContext.Entities.Find(run.EntityId);
            if(entity == null) throw new DataNotFoundException("entity", run.EntityId.ToString());
            
            // check if user exists
            var analyst = dbContext.Users.Find(run.AnalystId);
            if( analyst == null) throw new DataNotFoundException("user", run.AnalystId!.ToString()!);
            
            var result = dbContext.AssessmentRuns.Add(run);
            dbContext.SaveChanges();

            result.Entity.Analyst = null;
            
            return result.Entity;

        }catch(Exception ex)
        {
            Logger.Error("Error creating assessment run: {0}", ex.Message);
            throw;
        }

        
    }

    public void UpdateRun(AssessmentRunDto run)
    {
        try
        {
            using var dbContext = DalService.GetContext();
            
            // check if assessment exists
            var assessment = dbContext.Assessments.Find(run.AssessmentId);
            if( assessment == null) throw new DataNotFoundException("assessment", run.AssessmentId.ToString());
            
            // check if entity exists
            var entity = dbContext.Entities.Find(run.EntityId);
            if(entity == null) throw new DataNotFoundException("entity", run.EntityId.ToString());
            
            // check if user exists
            var analyst = dbContext.Users.Find(run.AnalystId);
            if( analyst == null) throw new DataNotFoundException("user", run.AnalystId!.ToString()!);
            
            // A run targets an entity, and optionally one of its hosts (M58, T280): a run without a host is saved, not
            // refused as a host "not found".
            Host? host = null;
            if (run.HostId is { } hostId)
            {
                host = dbContext.Hosts.Find(hostId);
                if (host == null) throw new DataNotFoundException("host", hostId.ToString());
            }
            
            //check if run exists 
            var dbRun = dbContext.AssessmentRuns.Find(run.Id);
            if(dbRun == null) throw new DataNotFoundException("run", run.Id.ToString());

            dbRun.Entity = entity;
            dbRun.Analyst = analyst;
            dbRun.Comments = run.Comments;
            dbRun.Host = host;
            dbRun.HostId = host?.Id;

            // M58, T280 (S39 D-16): RunDate is the date the run was created with, no longer "the last save". A status the
            // caller leaves out keeps the run's, so a save that only edits a comment cannot reopen a submitted run.
            var wasSubmitted = dbRun.Status == (int)AssessmentStatus.Submitted;
            if (run.Status != null) dbRun.Status = (int)run.Status;
            var isSubmitted = dbRun.Status == (int)AssessmentStatus.Submitted;

            if (isSubmitted && !wasSubmitted)
            {
                dbRun.SubmittedAt = DateTime.UtcNow;
                dbRun.Score = ScoreRun(dbContext, dbRun);
            }
            else if (!isSubmitted)
            {
                dbRun.SubmittedAt = null;
                dbRun.Score = null;
            }
            
            dbContext.SaveChanges();
            

        }catch(Exception ex)
        {
            Logger.Error("Error creating assessment run: {0}", ex.Message);
            throw;
        }
    }

    public AssessmentRunsAnswer CreateRunAnswer(AssessmentRunsAnswer answer)
    {
        answer.Id = 0;
        try
        {
            using var dbContext = DalService.GetContext();
            
            // check if run exists
            var run = dbContext.AssessmentRuns.Find(answer.RunId);
            if( run == null) throw new DataNotFoundException("AssessmentRuns", answer.RunId.ToString());

            // M85 (S71 D17): a submitted run is read-only, whichever route writes to it.
            EnsureRunAcceptsAnswers(run);
            
            // check if answer exists
            var baseAnswer = dbContext.AssessmentAnswers.Find(answer.AnswerId);
            if(baseAnswer == null) throw new DataNotFoundException("AssessmentAnswers", answer.AnswerId.ToString());
            
            // check if question exists
            var question = dbContext.AssessmentQuestions.Find(answer.QuestionId);
            if( question == null) throw new DataNotFoundException("AssessmentQuestions", answer.QuestionId.ToString());

            // M85 (S71 D18): not over an answer naming an entity this caller may not see.
            AssessmentEntityAnswerVisibility.EnsureWritable(dbContext, run.Id, [question.Id], DalService.GetCurrentEntityScope());
            

            var result = dbContext.AssessmentRunsAnswers.Add(answer);
            dbContext.SaveChanges();

            return result.Entity;

        }catch(Exception ex)
        {
            Logger.Error("Error creating assessment run answer: {0}", ex.Message);
            throw;
        }
    }

    /// <summary>M85 (S71 D17): every route that writes a run's answers refuses a submitted run, 409 <c>run_submitted</c>.</summary>
    private static void EnsureRunAcceptsAnswers(AssessmentRun run)
    {
        if (run.Status == (int)AssessmentStatus.Submitted)
            throw new RuleBrokenException("The run has been submitted; its answers are read-only.",
                AssessmentRunEvidenceService.RunSubmittedRule);
    }

    public  void DeleteAllRunAnswer(int assessmentId, int runId)
    {
        try
        {
            using var dbContext = DalService.GetContext();
            
            // check if assessment exists
            var assessment = dbContext.Assessments.Find(assessmentId);
            if( assessment == null) throw new DataNotFoundException("assessment", assessmentId.ToString());
            
            // check if run exists
            var run = dbContext.AssessmentRuns.Include(a => a.AssessmentRunsAnswers).FirstOrDefault(ar => ar.Id == runId);
            if( run == null) throw new DataNotFoundException("AssessmentRuns", runId.ToString());

            // M85 (S71 D17, D18): a submitted run is read-only, and no answer naming a hidden entity is the caller's to clear.
            EnsureRunAcceptsAnswers(run);
            AssessmentEntityAnswerVisibility.EnsureWritable(dbContext, runId,
                run.AssessmentRunsAnswers.Select(a => a.QuestionId).Distinct().ToList(), DalService.GetCurrentEntityScope());

            run.AssessmentRunsAnswers.Clear();
            
            dbContext.SaveChanges();


        }catch(Exception ex)
        {
            Logger.Error("Error creating assessment run answer: {0}", ex.Message);
            throw;
        }
    }

    public void DeleteRunAnswer(int assessmentId, int runId, int runAnswerId)
    {
        try
        {
            using var dbContext = DalService.GetContext();
            
            // check if run exists
            var run = dbContext.AssessmentRuns.Find(runId);
                if( run == null) throw new DataNotFoundException("AssessmentRuns", runId.ToString());
            
            // check if answer exists
            var runAnswer = dbContext.AssessmentRunsAnswers.Find(runAnswerId);
            if(runAnswer == null) throw new DataNotFoundException("AssessmentRunsAnswers", runAnswerId.ToString());
            
            // check if assessment exists
            var assessment = dbContext.Assessments.Find(assessmentId);
            if( assessment == null) throw new DataNotFoundException("assessment", assessmentId.ToString());
            
            // check if answer belongs to the run 
            if(runAnswer.RunId != runId) throw new RuleBrokenException("Answer does not belong to the run");

            // M85 (S71 D17, D18): a submitted run is read-only, and an answer naming a hidden entity is not the caller's.
            EnsureRunAcceptsAnswers(run);
            AssessmentEntityAnswerVisibility.EnsureWritable(dbContext, runId, [runAnswer.QuestionId],
                DalService.GetCurrentEntityScope());


            dbContext.AssessmentRunsAnswers.Remove(runAnswer);
            dbContext.SaveChanges();


        }catch(Exception ex)
        {
            Logger.Error("Error creating assessment run answer: {0}", ex.Message);
            throw;
        }
    }
    
    public AssessmentRun? GetRun(int id)
    {
        try
        {
            using var dbContext = DalService.GetContext();
            
            // first let's check if the assessment exists 
            var run = dbContext.AssessmentRuns.Where(r => r.Id == id)
                .Include(r=>r.Entity)
                .ThenInclude( e => e.EntitiesProperties)
                .FirstOrDefault();

            return run;

        }catch(Exception ex)
        {
            Logger.Error("Error getting assessment run: {0}", ex.Message);
            throw new DataNotFoundException("assessment", id.ToString(), ex);
        }
    }

    public void DeleteRun(int id)
    {
        try
        {
            using var dbContext = DalService.GetContext();
            
            var run = dbContext.AssessmentRuns.Find(id);
            if(run == null) throw new DataNotFoundException("AssessmentRuns", id.ToString());
            
            dbContext.AssessmentRuns.Remove(run);
            dbContext.SaveChanges();
            
        }
        catch (Exception e)
        {
            Logger.Error("Error deleting assessment run: {0}", e.Message);
            throw;
        } 
    }
    
    public List<AssessmentRunsAnswer>? GetRunsAnswers(int runnId)
    {
        try
        {
            using var srDbContext = DalService.GetContext(); 
            
            // first let's check if the assessment exists 
            var answers = srDbContext
                .AssessmentRunsAnswers
                .Include(a => a.Answer)
                .Include(a => a.Question)
                .Where(a => a.RunId == runnId).ToList();

            return answers;

        }catch(Exception ex)
        {
            Logger.Error("Error getting assessment runs awnswers: {0}", ex.Message);
            throw;
        } 
    }

    public int Delete(Assessment assessment)
    {
        using var srDbContext = DalService.GetContext();
        //Before we can delete an assessment we need to delete it's questions

        var assQuestions = GetQuestions(assessment.Id);

        if (assQuestions is null)
        {
            Logger.Error("Error loading assessment questions");
            return -1;
        }

        foreach (var question in assQuestions)
        {
            var qdel = DeleteQuestion(question);
            if (qdel != 0) return 1;
        }
        
        
        var result= srDbContext.Assessments.Remove(assessment);
        srDbContext.SaveChanges();
        if(result.State == EntityState.Detached)
            return 0;
        return -1;
    }
    
    public Tuple<int,Assessment?> Create(Assessment assessment)
    {
        using var dbContext = DalService.GetContext();
        try
        {
            var ass = dbContext.Assessments.Add(assessment);
            dbContext.SaveChanges();
            if (ass.IsKeySet)
            {
                return new Tuple<int, Assessment?>(0, ass.Entity);
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Error creating assessment: {0}", ex.Message);
            return new Tuple<int, Assessment?>(1, null);
        }
        Logger.Error("Unkown error creating assessment");
        return new Tuple<int, Assessment?>(-1, null);
    }

    public void Update(Assessment assessment)
    {
        using var dbContext = DalService.GetContext();
        try
        {
            var dbAssessment = dbContext.Assessments.FirstOrDefault(a => a.Id == assessment.Id);
            if (dbAssessment == null) throw new DataNotFoundException("assessment", assessment.Id.ToString());

            assessment.Created = dbAssessment.Created;
            
            assessment.Adapt(dbAssessment);
            dbContext.SaveChanges();
            return;

        }
        catch (Exception ex)
        {
            Logger.Error("Error updating assessment: {Message}", ex.Message);
            throw new DatabaseException($"Error updating assessment: {ex.Message}");

        }
    }
    
    public List<AssessmentAnswer>? GetAnswers(int id)
    {
        using var srDbContext = DalService.GetContext();
        return srDbContext.AssessmentAnswers.Where(a => a.AssessmentId == id).ToList();
    }
    
    public List<AssessmentAnswer>? GetQuestionAnswers(int questionId)
    {
        using var srDbContext = DalService.GetContext();
        return srDbContext.AssessmentAnswers.Where(a => a.QuestionId == questionId).ToList();
    }
    
    public AssessmentAnswer? GetAnswer(int assessmentId, int questionId, string answerText)
    {
        using var srDbContext = DalService.GetContext();
        return srDbContext.AssessmentAnswers.FirstOrDefault(a => a.AssessmentId == assessmentId
                                                                 && a.QuestionId == questionId
                                                                 && a.Answer == answerText);
    }

    public AssessmentAnswer? GetAnswerById(int answerId)
    {
        using var srDbContext = DalService.GetContext();
        return srDbContext.AssessmentAnswers.FirstOrDefault(a => a.Id == answerId);
    }
    
    public List<AssessmentQuestion>? GetQuestions(int id)
    {
        using var srDbContext = DalService.GetContext();
        return srDbContext.AssessmentQuestions.Include(aq => aq.AssessmentAnswers)
            .Where(a => a.AssessmentId == id).ToList();
    }

    public AssessmentQuestion? GetQuestion(int id, string question)
    {
        using var srDbContext = DalService.GetContext();
        return srDbContext.AssessmentQuestions.FirstOrDefault(a => a.AssessmentId == id && a.Question == question);
    }

    public AssessmentQuestion? GetQuestionById(int questionId)
    {
        using var srDbContext = DalService.GetContext();
        return srDbContext.AssessmentQuestions.FirstOrDefault(a => a.Id == questionId);
    }
    
    public AssessmentQuestion? GetQuestionById(int id, int questionId)
    {
        using var srDbContext = DalService.GetContext();
        return srDbContext.AssessmentQuestions.FirstOrDefault(a => a.AssessmentId == id && a.Id == questionId);
    }
    
    public AssessmentQuestion? SaveQuestion(AssessmentQuestion question)
    {
        var questionR = new AssessmentQuestion();
        using var srDbContext = DalService.GetContext();
        if (srDbContext.Assessments.FirstOrDefault(ass => ass.Id == question.AssessmentId) is null)
        {
            throw new InvalidReferenceException($"The assessment {question.AssessmentId} indicated on the question does not exists");
        }

        // M85 (S71): the type's settings are checked and put in their stored form before anything is written.
        NormalizeAnswerSettings(srDbContext, question);
        EnsureConditionSourceIsAChoice(srDbContext, question);

        if (question.Id == 0)
        {
            question.Adapt(questionR);
            questionR.Question = question.Question;
            CopyAnswerSettings(question, questionR);
            srDbContext.AssessmentQuestions.Add(questionR);
        }
        else
        {
            questionR = srDbContext.AssessmentQuestions.Find(question.Id);

            if (questionR == null) throw new DataNotFoundException("question","Question not found");

            if (questionR.AnswerType != question.AnswerType && !AssessmentAnswerTypeRules.CanControlCondition(question.AnswerType))
                EnsureNoConditionNames(srDbContext, questionR);

            // M85 (S71 D15): an update used to keep only the text, so a page, order, explanation or rule edited in the
            // builder was silently dropped. Every authored field is written now; the assessment does not move.
            questionR.Question = question.Question;
            questionR.Order = question.Order;
            questionR.PageNumber = question.PageNumber < 1 ? 1 : question.PageNumber;
            questionR.ConditionJson = question.ConditionJson;
            questionR.ExplanationMarkdown = question.ExplanationMarkdown;
            CopyAnswerSettings(question, questionR);
        }
        srDbContext.SaveChanges();
        return questionR;
    }

    private static void CopyAnswerSettings(AssessmentQuestion from, AssessmentQuestion to)
    {
        to.AnswerType = from.AnswerType;
        to.MinValue = from.MinValue;
        to.MaxValue = from.MaxValue;
        to.EntityFilterJson = from.EntityFilterJson;
    }

    /// <summary>
    /// M85 (S71 D4, D10): the settings a question's type reads, checked and stored canonically — a known type, a usable
    /// number range, an entity filter that applies inside the author's scope. Settings of another type are cleared.
    /// </summary>
    private void NormalizeAnswerSettings(DAL.Context.NRDbContext dbContext, AssessmentQuestion question)
    {
        if (!AssessmentAnswerTypeRules.IsKnown(question.AnswerType))
            throw new InvalidParameterException("answerType", $"Unknown answer type {(int)question.AnswerType}.");

        if (question.AnswerType == AssessmentAnswerType.Number)
        {
            if (!AssessmentAnswerValue.IsValidRange(question.MinValue, question.MaxValue))
                throw new InvalidParameterException("minValue",
                    "The number range is not valid: each bound must fit decimal(18,6) and the minimum may not exceed the maximum.");
        }
        else
        {
            question.MinValue = null;
            question.MaxValue = null;
        }

        question.EntityFilterJson = question.AnswerType == AssessmentAnswerType.Entity
            ? AssessmentEntityCandidates.Validate(dbContext, DalService.GetEntityTree(), DalService.GetCurrentEntityScope(),
                question.EntityFilterJson)
            : null;
    }

    /// <summary>
    /// M85 (S71 D6): a show/hide rule may only name a multiple-choice or drop-down question. A rule that cannot be read,
    /// or names a question outside the assessment, is left as it was before: the viewer shows such a question.
    /// </summary>
    private static void EnsureConditionSourceIsAChoice(DAL.Context.NRDbContext dbContext, AssessmentQuestion question)
    {
        var sourceId = ConditionSource(question.ConditionJson);
        if (sourceId is null) return;

        var source = dbContext.AssessmentQuestions.AsNoTracking()
            .FirstOrDefault(q => q.Id == sourceId && q.AssessmentId == question.AssessmentId);
        if (source is not null && !AssessmentAnswerTypeRules.CanControlCondition(source.AnswerType))
            throw new InvalidParameterException("conditionJson",
                $"Question {source.Id} is not a multiple-choice or drop-down question, so it cannot show or hide another.");
    }

    /// <summary>M85 (S71 D6): refuses turning a question that controls another's rule into a type that cannot.</summary>
    private static void EnsureNoConditionNames(DAL.Context.NRDbContext dbContext, AssessmentQuestion question)
    {
        var dependents = dbContext.AssessmentQuestions.AsNoTracking()
            .Where(q => q.AssessmentId == question.AssessmentId && q.Id != question.Id && q.ConditionJson != null)
            .Select(q => new { q.Id, q.ConditionJson })
            .ToList()
            .Where(q => ConditionSource(q.ConditionJson) == question.Id)
            .Select(q => q.Id)
            .ToList();

        if (dependents.Count > 0)
            throw new InvalidParameterException("answerType",
                $"Question {question.Id} shows or hides question(s) {string.Join(", ", dependents)}; remove those rules before changing its type.");
    }

    /// <summary>The question a stored show/hide rule names, or null when there is none or it cannot be read.</summary>
    private static int? ConditionSource(string? conditionJson)
    {
        if (string.IsNullOrWhiteSpace(conditionJson)) return null;
        try
        {
            var condition = JsonSerializer.Deserialize<QuestionCondition>(conditionJson,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            return condition is { QuestionId: > 0 } ? condition.QuestionId : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
    
    public AssessmentAnswer? SaveAnswer(AssessmentAnswer answer)
    {
        using var srDbContext = DalService.GetContext();
        if (srDbContext.Assessments.FirstOrDefault(ass => ass.Id == answer.AssessmentId) is null)
        {
            throw new InvalidReferenceException($"The assessment {answer.AssessmentId} indicated on the answer does not exists");
        }
        if (srDbContext.AssessmentQuestions.FirstOrDefault(ass => ass.Id == answer.QuestionId) is null)
        {
            throw new InvalidReferenceException($"The question {answer.QuestionId} indicated on the answer does not exists");
        }

        if (answer.Id == 0) srDbContext.AssessmentAnswers.Add(answer);
        else srDbContext.AssessmentAnswers.Update(answer);
        srDbContext.SaveChanges();
        return answer;
    }

    public int DeleteAnswer(AssessmentAnswer answer)
    {
        try
        {
            using var srDbContext = DalService.GetContext();
            var ent = srDbContext.AssessmentAnswers.FirstOrDefault(ass => ass.Id == answer.Id);
            if ( ent is null)
            {
                throw new InvalidReferenceException($"The answer {answer.Id} does not exists");
            }

            srDbContext.AssessmentAnswers.Remove(ent);
            srDbContext.SaveChanges();
            return 0;
        }
        catch (Exception ex)
        {
            Logger.Error("Unkown error: {0}", ex.Message);
            return -1;
        }

    }
    
    public int DeleteQuestion(AssessmentQuestion question)
    {
        try
        {
            using var srDbContext = DalService.GetContext();
            var ent = srDbContext.AssessmentQuestions.FirstOrDefault(ass => ass.Id == question.Id);
            if ( ent is null)
            {
                throw new InvalidReferenceException($"The answer {question.Id} does not exists");
            }
            
            //Before deleting a question we need to delete all the answers it has
            var answers = GetQuestionAnswers(question.Id);

            if (answers is null)
            {
                Logger.Error("Error loading asnswers from database");
                return -1;
            }
            
            foreach (var answer in answers)
            {
                var delAnsrRes = DeleteAnswer(answer);
                if (delAnsrRes != 0) return 1;
            }

            srDbContext.AssessmentQuestions.Remove(ent);
            srDbContext.SaveChanges();
            return 0;
        }
        catch (Exception ex)
        {
            Logger.Error("Unkown error: {0}", ex.Message);
            return -1;
        }

    }

    public async Task<AssessmentRunAnswer> SaveDraftAnswerAsync(int runId, int questionId, string answerContentJson,
        int? assessmentAnswerId = null, int? entityId = null)
    {
        Logger.Information("Saving draft answer for run {RunId}, question {QuestionId}", runId, questionId);
        using var dbContext = DalService.GetContext();

        var run = await dbContext.AssessmentRuns.FirstOrDefaultAsync(r => r.Id == runId)
                  ?? throw new DataNotFoundException("AssessmentRuns", runId.ToString());

        // M85 (S71 D17): a submitted run is read-only, as its comments and evidence already are (S44 D6).
        EnsureRunAcceptsAnswers(run);

        var question = await dbContext.AssessmentQuestions.FirstOrDefaultAsync(q => q.Id == questionId)
                       ?? throw new DataNotFoundException("AssessmentQuestions", questionId.ToString());
        if (question.AssessmentId != run.AssessmentId)
            throw new InvalidParameterException("questionId", $"Question {questionId} is not part of the run's assessment.");

        // M85 (S71 D18): an answer naming an entity this caller may not see is not this caller's to overwrite or clear.
        await AssessmentEntityAnswerVisibility.EnsureWritableAsync(dbContext, runId, questionId, DalService.GetCurrentEntityScope());

        // M85 (S71 D3): the value is checked against the question's type and stored in its canonical form.
        var (content, optionId, linkedEntityId) =
            await TypedValueAsync(dbContext, question, answerContentJson, assessmentAnswerId, entityId);

        var existingAnswer = await dbContext.AssessmentRunAnswers
            .FirstOrDefaultAsync(a => a.AssessmentRunId == runId && a.AssessmentQuestionId == questionId);

        if (existingAnswer != null)
        {
            existingAnswer.AnswerContentJson = content;
            existingAnswer.AssessmentAnswerId = optionId;
            existingAnswer.EntityId = linkedEntityId;
            existingAnswer.LastUpdatedAt = DateTime.UtcNow;
            dbContext.AssessmentRunAnswers.Update(existingAnswer);
            await dbContext.SaveChangesAsync();
            return existingAnswer;
        }

        var newAnswer = new AssessmentRunAnswer
        {
            AssessmentRunId = runId,
            AssessmentQuestionId = questionId,
            AnswerContentJson = content,
            AssessmentAnswerId = optionId,
            EntityId = linkedEntityId,
            LastUpdatedAt = DateTime.UtcNow
        };

        dbContext.AssessmentRunAnswers.Add(newAnswer);
        await dbContext.SaveChangesAsync();
        return newAnswer;
    }

    public async Task<List<AssessmentRunAnswer>> GetDraftAnswersAsync(int runId)
    {
        using var dbContext = DalService.GetContext();
        var answers = await dbContext.AssessmentRunAnswers.AsNoTracking()
            .Where(a => a.AssessmentRunId == runId)
            .ToListAsync();

        // M85 (S71 D16): the entity an answer names is withheld from a reader whose scope does not hold it, whoever chose it.
        var questionIds = answers.Select(a => a.AssessmentQuestionId).Distinct().ToList();
        var typeByQuestion = await dbContext.AssessmentQuestions.AsNoTracking()
            .Where(q => questionIds.Contains(q.Id))
            .ToDictionaryAsync(q => q.Id, q => q.AnswerType);
        AssessmentEntityAnswerVisibility.Apply(answers, typeByQuestion, DalService.GetCurrentEntityScope());
        return answers;
    }

    public async Task<List<AssessmentQuestion>> GetVisibleQuestionsForPageAsync(int runId, int pageNumber)
    {
        Logger.Information("Evaluating visible questions for run {RunId}, page {PageNumber}", runId, pageNumber);
        using var dbContext = DalService.GetContext();

        var run = await dbContext.AssessmentRuns.FindAsync(runId);
        if (run == null)
            throw new ArgumentException($"Assessment run {runId} not found", nameof(runId));

        var allPageQuestions = await dbContext.AssessmentQuestions
            .Where(q => q.AssessmentId == run.AssessmentId && q.PageNumber == pageNumber)
            .OrderBy(q => q.Order)
            .ToListAsync();

        var answers = await dbContext.AssessmentRunAnswers.AsNoTracking()
            .Where(a => a.AssessmentRunId == runId)
            .Select(a => new { a.AssessmentQuestionId, a.AnswerContentJson })
            .ToListAsync();
        var contentByQuestion = answers.GroupBy(a => a.AssessmentQuestionId)
            .ToDictionary(g => g.Key, g => g.First().AnswerContentJson);

        return allPageQuestions.Where(q => IsVisible(q, contentByQuestion)).ToList();
    }

    /// <summary>
    /// Whether a question is shown, given the run's stored answer contents by question id: always without a condition,
    /// else by its condition on the referenced answer. A condition that cannot be read shows the question (safe fallback).
    /// The wizard's pages and the submission score (T280) both use this, so the score counts what the assessor saw.
    /// </summary>
    private bool IsVisible(AssessmentQuestion question, IReadOnlyDictionary<int, string?> contentByQuestion)
    {
        if (string.IsNullOrEmpty(question.ConditionJson)) return true;

        try
        {
            var condition = JsonSerializer.Deserialize<QuestionCondition>(question.ConditionJson, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (condition == null) return true;

            var ansValue = contentByQuestion.GetValueOrDefault(condition.QuestionId)?.Trim('"');

            switch (condition.Operator.ToLowerInvariant())
            {
                case "equals":
                    return ansValue != null && ansValue.Equals(condition.Value, StringComparison.OrdinalIgnoreCase);
                case "notempty":
                    return !string.IsNullOrEmpty(ansValue);
                case "in":
                    if (ansValue == null || condition.Value == null) return false;
                    var allowedValues = condition.Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    return allowedValues.Contains(ansValue, StringComparer.OrdinalIgnoreCase);
                case "gt":
                    return TryCompareNumbers(ansValue, condition.Value, out var greater) && greater > 0;
                case "lt":
                    return TryCompareNumbers(ansValue, condition.Value, out var smaller) && smaller < 0;
                default:
                    return false;
            }
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error evaluating conditional logic for question {QuestionId}", question.Id);
            return true; // safe fallback
        }
    }

    /// <summary>
    /// The numeric comparison behind the "&gt;" and "&lt;" rules: both sides must read as numbers (a comma is accepted as the
    /// decimal mark), otherwise the rule is not met. Returns the sign of answer minus value.
    /// </summary>
    private static bool TryCompareNumbers(string? answer, string? value, out int comparison)
    {
        comparison = 0;
        if (!TryParseNumber(answer, out var a) || !TryParseNumber(value, out var v)) return false;
        comparison = a.CompareTo(v);
        return true;
    }

    private static bool TryParseNumber(string? text, out decimal number)
    {
        number = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var normalized = text.Trim();
        if (normalized.Contains(',') && !normalized.Contains('.')) normalized = normalized.Replace(',', '.');
        return decimal.TryParse(normalized, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out number);
    }

    /// <summary>
    /// M58, T280 (S39 §3.1, D-16): the score of a run being submitted — <see cref="AssessmentRunScore"/> over the questions
    /// visible with its answers, reading each answer's option by id.
    /// </summary>
    private double? ScoreRun(DAL.Context.NRDbContext dbContext, AssessmentRun run)
    {
        var questions = dbContext.AssessmentQuestions.AsNoTracking().Where(q => q.AssessmentId == run.AssessmentId).ToList();
        var options = dbContext.AssessmentAnswers.AsNoTracking().Where(a => a.AssessmentId == run.AssessmentId).ToList();
        var answers = dbContext.AssessmentRunAnswers.AsNoTracking().Where(a => a.AssessmentRunId == run.Id)
            .Select(a => new { a.AssessmentQuestionId, a.AnswerContentJson, a.AssessmentAnswerId })
            .ToList();

        var contentByQuestion = answers.GroupBy(a => a.AssessmentQuestionId)
            .ToDictionary(g => g.Key, g => g.First().AnswerContentJson);
        var chosen = answers.Where(a => a.AssessmentAnswerId != null).GroupBy(a => a.AssessmentQuestionId)
            .ToDictionary(g => g.Key, g => g.First().AssessmentAnswerId!.Value);
        // M85 (S71 D5): only choice questions score, so an option link left on a question whose type changed counts nothing.
        var visible = questions.Where(q => AssessmentAnswerTypeRules.IsScored(q.AnswerType) && IsVisible(q, contentByQuestion))
            .Select(q => q.Id);

        return AssessmentRunScore.Compute(visible, chosen, options);
    }

    /// <summary>
    /// The option a draft names (T280): the one the client sent, which must be the question's, else the question's one
    /// option with the content's text; null when the content is empty or the text matches none or several.
    /// </summary>
    private static async Task<int?> LinkOptionAsync(DAL.Context.NRDbContext dbContext, int questionId, string? answerContentJson,
        int? assessmentAnswerId)
    {
        var options = await dbContext.AssessmentAnswers.AsNoTracking().Where(a => a.QuestionId == questionId).ToListAsync();

        if (assessmentAnswerId is { } id)
        {
            if (options.All(o => o.Id != id))
                throw new InvalidParameterException("assessmentAnswerId",
                    $"Option {id} is not one of question {questionId}'s options.");
            return id;
        }

        var text = AssessmentAnswerLink.DecodeText(answerContentJson);
        return text.Length == 0 ? null : AssessmentAnswerLink.MatchByText(options, text).Option?.Id;
    }

    private const string ContentParameter = "answerContentJson";

    /// <summary>
    /// M85 (S71 D3–D10): what a draft stores for <paramref name="question"/>'s type — the content in canonical form, the
    /// option it links and the entity it names — or an <see cref="InvalidParameterException"/> for a value of the wrong
    /// kind. An empty value clears the answer of every type.
    /// </summary>
    private async Task<(string Content, int? OptionId, int? EntityId)> TypedValueAsync(DAL.Context.NRDbContext dbContext,
        AssessmentQuestion question, string? answerContentJson, int? assessmentAnswerId, int? entityId)
    {
        var type = question.AnswerType;
        if (assessmentAnswerId is not null && !AssessmentAnswerTypeRules.HasOptions(type))
            throw new InvalidParameterException("assessmentAnswerId", $"Question {question.Id} has no options to choose from.");
        if (entityId is not null && type != AssessmentAnswerType.Entity)
            throw new InvalidParameterException("entityId", $"Question {question.Id} is not answered with an entity.");

        var text = AssessmentAnswerLink.DecodeText(answerContentJson).Trim();
        var empty = AssessmentAnswerValue.Encode(string.Empty);

        switch (type)
        {
            case AssessmentAnswerType.MultipleChoice:
            case AssessmentAnswerType.Dropdown:
                // As before T533: the content as sent, linked by option id or unique text.
                return (answerContentJson ?? empty,
                    await LinkOptionAsync(dbContext, question.Id, answerContentJson, assessmentAnswerId), null);

            case AssessmentAnswerType.Text:
                if (!AssessmentAnswerValue.TryNormalizeText(AssessmentAnswerLink.DecodeText(answerContentJson), out var normalized))
                    throw new InvalidParameterException(ContentParameter,
                        $"The answer is longer than {AssessmentAnswerValue.MaxTextLength} characters.");
                return (AssessmentAnswerValue.Encode(normalized), null, null);

            case AssessmentAnswerType.Date:
                if (text.Length == 0) return (empty, null, null);
                if (!AssessmentAnswerValue.TryParseDate(text, out var date))
                    throw new InvalidParameterException(ContentParameter,
                        $"The answer is not a date in the form {AssessmentAnswerValue.DateFormat}.");
                return (AssessmentAnswerValue.Encode(AssessmentAnswerValue.FormatDate(date)), null, null);

            case AssessmentAnswerType.Number:
                if (text.Length == 0) return (empty, null, null);
                if (!AssessmentAnswerValue.TryParseNumber(text, out var number))
                    throw new InvalidParameterException(ContentParameter,
                        "The answer is not a number: use a dot as the decimal separator, at most " +
                        $"{AssessmentAnswerValue.MaxNumberScale} decimal places and no more than {AssessmentAnswerValue.MaxNumberMagnitude}.");
                if (!AssessmentAnswerValue.IsInRange(number, question.MinValue, question.MaxValue))
                    throw new InvalidParameterException(ContentParameter, "The answer is outside the range the question allows.");
                return (AssessmentAnswerValue.Encode(AssessmentAnswerValue.FormatNumber(number)), null, null);

            case AssessmentAnswerType.File:
                // S71 D8: the answer is the files attached as evidence (S44), through the evidence endpoints only.
                if (text.Length > 0)
                    throw new InvalidParameterException(ContentParameter,
                        "A file question is answered by attaching files as evidence, not with a value.");
                return (empty, null, null);

            case AssessmentAnswerType.Entity:
                if (text.Length > 0 && entityId is null)
                    throw new InvalidParameterException(ContentParameter, "An entity question is answered with entityId.");
                if (entityId is not { } id) return (empty, null, null);
                return (AssessmentAnswerValue.Encode(await EntityLabelAsync(dbContext, question, id)), null, id);

            default:
                throw new InvalidParameterException("answerType", $"Unknown answer type {(int)type}.");
        }
    }

    /// <summary>
    /// M85 (S71 D10): the label of an entity the caller may choose for <paramref name="question"/> — inside the caller's
    /// scope and the question's filter. An entity that does not exist, is outside the scope or outside the filter gets
    /// one and the same refusal, so the answer reveals nothing about entities the caller cannot see.
    /// </summary>
    private async Task<string> EntityLabelAsync(DAL.Context.NRDbContext dbContext, AssessmentQuestion question, int entityId)
    {
        var filter = AssessmentEntityCandidates.Parse(question.EntityFilterJson);
        var candidates = AssessmentEntityCandidates.Query(dbContext, DalService.GetEntityTree(),
            DalService.GetCurrentEntityScope(), filter);

        var option = await AssessmentEntityCandidates.Options(candidates.Where(e => e.Id == entityId)).FirstOrDefaultAsync();
        if (option is null)
        {
            Logger.Warning("Refused entity {EntityId} as the answer to question {QuestionId}: not one of its options for the caller",
                entityId, question.Id);
            throw new InvalidParameterException("entityId", $"Entity {entityId} is not one of this question's options.");
        }

        return option.Label;
    }

    /// <summary>Most entities one options request returns, and the default.</summary>
    private const int MaxEntityOptions = 100, DefaultEntityOptions = 50;

    /// <summary>Longest search text an options request accepts.</summary>
    private const int MaxEntitySearchLength = 100;

    public async Task<List<AssessmentEntityOption>> GetEntityOptionsAsync(int runId, int questionId, string? search, int? limit)
    {
        using var dbContext = DalService.GetContext();

        var run = await dbContext.AssessmentRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == runId)
                  ?? throw new DataNotFoundException("AssessmentRuns", runId.ToString());
        var question = await dbContext.AssessmentQuestions.AsNoTracking().FirstOrDefaultAsync(q => q.Id == questionId)
                       ?? throw new DataNotFoundException("AssessmentQuestions", questionId.ToString());
        if (question.AssessmentId != run.AssessmentId)
            throw new InvalidParameterException("questionId", $"Question {questionId} is not part of the run's assessment.");
        if (question.AnswerType != AssessmentAnswerType.Entity)
            throw new InvalidParameterException("questionId", $"Question {questionId} is not answered with an entity.");

        var query = AssessmentEntityCandidates.Query(dbContext, DalService.GetEntityTree(), DalService.GetCurrentEntityScope(),
            AssessmentEntityCandidates.Parse(question.EntityFilterJson));

        var term = search?.Trim();
        if (!string.IsNullOrEmpty(term))
        {
            if (term.Length > MaxEntitySearchLength) term = term[..MaxEntitySearchLength];
            var lowered = term.ToLowerInvariant();
            int? byId = int.TryParse(term.TrimStart('#'), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
            query = query.Where(e => e.EntitiesProperties.Any(p => p.Type == "name" && p.Value.ToLower().Contains(lowered))
                                     || (byId != null && e.Id == byId));
        }

        var take = Math.Clamp(limit ?? DefaultEntityOptions, 1, MaxEntityOptions);
        return await AssessmentEntityCandidates.Options(query).Take(take).ToListAsync();
    }

    public async Task<AssessmentEntityFilterPreview> PreviewEntityFilterAsync(string? entityFilterJson)
    {
        using var dbContext = DalService.GetContext();
        var tree = DalService.GetEntityTree();
        var scope = DalService.GetCurrentEntityScope();

        var canonical = AssessmentEntityCandidates.Validate(dbContext, tree, scope, entityFilterJson);
        var count = await AssessmentEntityCandidates.Query(dbContext, tree, scope, AssessmentEntityCandidates.Parse(canonical))
            .CountAsync();
        return new AssessmentEntityFilterPreview { Count = count };
    }

    public async Task<List<AssessmentAnswerLinkGap>> GetUnlinkedAnswersAsync()
    {
        using var dbContext = DalService.GetContext();

        var unlinked = await dbContext.AssessmentRunAnswers.AsNoTracking()
            .Where(a => a.AssessmentAnswerId == null && a.AnswerContentJson != null && a.AnswerContentJson != "")
            // M85 (S71 D5): a text, date, number or entity answer names no option by design; it is not a gap.
            .Where(a => a.AssessmentQuestion.AnswerType == AssessmentAnswerType.MultipleChoice
                        || a.AssessmentQuestion.AnswerType == AssessmentAnswerType.Dropdown)
            .Select(a => new { a.Id, a.AssessmentRunId, a.AssessmentQuestionId, a.AnswerContentJson, a.AssessmentRun.AssessmentId })
            .ToListAsync();

        var questionIds = unlinked.Select(a => a.AssessmentQuestionId).Distinct().ToList();
        var options = (await dbContext.AssessmentAnswers.AsNoTracking().Where(o => questionIds.Contains(o.QuestionId)).ToListAsync())
            .ToLookup(o => o.QuestionId);

        var gaps = new List<AssessmentAnswerLinkGap>();
        foreach (var answer in unlinked.OrderBy(a => a.AssessmentRunId).ThenBy(a => a.AssessmentQuestionId))
        {
            var text = AssessmentAnswerLink.DecodeText(answer.AnswerContentJson);
            if (text.Length == 0) continue;

            var (option, reason) = AssessmentAnswerLink.MatchByText(options[answer.AssessmentQuestionId], text);
            gaps.Add(new AssessmentAnswerLinkGap
            {
                RunAnswerId = answer.Id, RunId = answer.AssessmentRunId, AssessmentId = answer.AssessmentId,
                QuestionId = answer.AssessmentQuestionId, AnswerText = text,
                Reason = option is not null ? AssessmentAnswerLinkGap.Matchable
                    : reason == AssessmentAnswerLink.Unmatched.Ambiguous ? AssessmentAnswerLinkGap.Ambiguous
                    : AssessmentAnswerLinkGap.NoMatch
            });
        }

        return gaps;
    }
}

public class QuestionCondition
{
    public int QuestionId { get; set; }
    public string Operator { get; set; } = "equals";
    public string? Value { get; set; }
}