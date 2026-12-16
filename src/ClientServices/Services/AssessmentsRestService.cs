using System;
using System.Collections.Generic;
using System.Net;
using System.Threading.Tasks;
using DAL.Entities;
using RestSharp;
using Serilog;
using System.Text.Json;
using ClientServices.Interfaces;
using DAL.EntitiesDto;
using Model.Assessments;
using Model.DTO;
using Model.Exceptions;
using ReliableRestClient.Exceptions;


namespace ClientServices.Services;

public partial class AssessmentsRestService: RestServiceBase, IAssessmentsService
{
    public  AssessmentsRestService(IRestService restService) : base(restService)
    {
        
    }
    

    public async Task<List<Assessment>?> GetAssessmentsAsync()
    {
        using var client = RestService.GetClient();
        var request = new RestRequest("/Assessments");

        try
        {
            var response = await client.ExecuteGetAsync<List<Assessment>>(request);
            return response.Data;
        }
        catch (Exception ex)
        {
            Logger.Error("Error getting assessments: {0}", ex.Message);
            return null;
        }
    }

    public List<AssessmentRun>? GetAssessmentRuns(int assessmentId)
    {
        using var client = RestService.GetClient();
        var request = new RestRequest($"/Assessments/{assessmentId}/Runs");

        try
        {
            var response = client.Get<List<AssessmentRun>>(request);
            return response;
        }
        catch (Exception ex)
        {
            Logger.Error("Error getting assessments runs: {0}", ex.Message);
            return null;
        }
    }




    public bool UpdateAssessmentRun(AssessmentRunDto assessmentRun)
    {
        using var client = RestService.GetClient();
        var request = new RestRequest($"/Assessments/{assessmentRun.AssessmentId}/Runs/{assessmentRun.Id}");
        
        request.AddJsonBody(assessmentRun);
        
        try
        {
            var response = client.Put(request);
            
            if (response.StatusCode != HttpStatusCode.OK)
            {
                Logger.Error("Error updating assessment run: {0}", response.ErrorMessage);
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            Logger.Error("Error updating assessment run: {0}", ex.Message);
            return false;
        }
    }

    public void DeleteAllAnswers(int assessmentId, int runId)
    {
        using var client = RestService.GetClient();
        var request = new RestRequest($"/Assessments/{assessmentId}/Runs/{runId}/answers");
        
        try
        {
            var response = client.Delete(request);
            
            if (response.StatusCode != HttpStatusCode.OK)
            {
                Logger.Error("Error deleting assessment run answers: {0}", response.ErrorMessage);
            }
            
        }
        catch (Exception ex)
        {
            Logger.Error("Error deleting assessment run answers: {0}", ex.Message);
        }
    }

    public void DeleteRun(int assessmentId, int runId)
    {
        using var client = RestService.GetClient();
        var request = new RestRequest($"/Assessments/{assessmentId}/Runs/{runId}");
        
        try
        {
            var response = client.Delete(request);
            
            if (response.StatusCode != HttpStatusCode.OK)
            {
                Logger.Error("Error deleting assessment run: {0}", response.ErrorMessage);
                throw new RestException((int) response.StatusCode, "Error deleting assessment run");
            }
            
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error deleting assessment run: {0}", ex.Message);
            throw new RestComunicationException("Error deleting assessment run", ex);
        }
    }

    public List<AssessmentRunsAnswer>? GetAssessmentRunAnsers(int assessmentId, int runId)
    {
        using var client = RestService.GetClient();
        var request = new RestRequest($"/Assessments/{assessmentId}/Runs/{runId}/Answers");

        try
        {
            var response = client.Get<List<AssessmentRunsAnswer>>(request);
            return response;
        }
        catch (Exception ex)
        {
            Logger.Error("Error getting assessments runs: {0}", ex.Message);
            return null;
        } 
    }

    public Tuple<int, Assessment?> Create(Assessment assessment)
    {
        using var client = RestService.GetClient();
        var request = new RestRequest("/Assessments");
        request.AddJsonBody(assessment);
        
        try
        {
            var response = client.Post<Assessment>(request);
            
            if (response!= null)
            {
                
                return new Tuple<int, Assessment?>(0, response);
            }
            
            return new Tuple<int, Assessment?>(-1, null);
            
        }
        catch (Exception ex)
        {
            Logger.Error("Error creating assessment: {0}", ex.Message);
            return new Tuple<int, Assessment?>(-1, null);
        }
        
    }

    public async Task<Tuple<int, Assessment?>> CreateAsync(Assessment assessment)
    {
        using var client = RestService.GetClient();
        var request = new RestRequest("/Assessments");
        request.AddJsonBody(assessment);
        
        try
        {
            var response = await client.PostAsync<Assessment>(request);
            
            if (response!= null)
            {
                
                return new Tuple<int, Assessment?>(0, response);
            }
            
            return new Tuple<int, Assessment?>(-1, null);
            
        }
        catch (Exception ex)
        {
            Logger.Error("Error creating assessment: {0}", ex.Message);
            return new Tuple<int, Assessment?>(-1, null);
        }
    }
    
    public async Task<int> UpdateAsync(Assessment assessment)
    {
        using var client = RestService.GetClient();
        var request = new RestRequest($"/Assessments/{assessment.Id}");
        request.AddJsonBody(assessment);
        
        try
        {
            var response = await client.PutAsync(request);
            
            if (response.IsSuccessful && response.StatusCode == System.Net.HttpStatusCode.OK)
            {
                return 0;
            }
            
            return 1;
            
        }
        catch (Exception ex)
        {
            Logger.Error("Error updating assessment: {0}", ex.Message);
            return 1;
        }
    }

    public AssessmentRun? CreateAssessmentRun(AssessmentRunDto assessmentRun)
    {
        using var client = RestService.GetClient();
        
        if(assessmentRun.AssessmentId <= 0 || assessmentRun.AnalystId <= 0 || assessmentRun.EntityId <= 0)
            throw new InvalidParameterException("assessmentRun","Ids must be set");

        
        var request = new RestRequest($"/Assessments/{assessmentRun.AssessmentId}/Runs");
        
        request.AddJsonBody(assessmentRun);
        
        try
        {
            var response = client.Post<AssessmentRunDto>(request);
            
            if (response!= null)
            {

                return response;
            }

            throw new HttpRequestException("Error creating assessment run");

        }
        catch (Exception ex)
        {
            Logger.Error("Error creating assessment run : {0}", ex.Message);
            throw;
        }
        
    }

    public AssessmentRunsAnswer CreateRunAnswer(int assessmentId, AssessmentRunsAnswerDto answer)
    {
        using var client = RestService.GetClient();
        
        if(answer.AnswerId <= 0 || answer.QuestionId <= 0 || answer.RunId <= 0)
            throw new InvalidParameterException("AssessmentRunsAnswerDto","Ids must be set");

        
        var request = new RestRequest($"/Assessments/{assessmentId}/Runs/{answer.RunId}/Answers");
        
        request.AddJsonBody(answer);
        
        try
        {
            var response = client.Post<AssessmentRunsAnswer>(request);
            
            if (response!= null)
            {

                return response;
            }

            throw new HttpRequestException("Error creating assessment run answer");

        }
        catch (Exception ex)
        {
            Logger.Error("Error creating assessment run answer : {0}", ex.Message);
            throw;
        }
    }

    public Tuple<int, List<AssessmentAnswer>?> CreateAnswers(int assessmentId,
        int questionId,
        List<AssessmentAnswer> answers)
    {
        if (answers.Count == 0) return new Tuple<int, List<AssessmentAnswer>?>(0, answers);
        
        using var client = RestService.GetClient();
        var request = new RestRequest($"/Assessments/{assessmentId}/Questions/{questionId}/Answers");

        foreach (var answer in answers)
        {
            if (answer.Id != 0) 
                return new Tuple<int, List<AssessmentAnswer>?>(-1, null);
            answer.AssessmentId = assessmentId;
            answer.QuestionId = questionId;

        }
        
        
        
        request.AddJsonBody(answers);

        try
        {
            var response = client.Post(request);
            
            if (response.IsSuccessful && response.StatusCode == System.Net.HttpStatusCode.Created)
            {
                var options = new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                };
                var questionResponse = JsonSerializer.Deserialize<List<AssessmentAnswer>?>(response.Content!, options);
                return new Tuple<int, List<AssessmentAnswer>?>(0, questionResponse);
            }

            if (response.StatusCode == HttpStatusCode.Conflict)
            {
                return new Tuple<int, List<AssessmentAnswer>?>(1, null);    
            }
            
            return new Tuple<int, List<AssessmentAnswer>?>(-1, null);
        }
        catch (Exception ex)
        {
            Logger.Error("Error creating answers: {0}", ex.Message);
        }
        
        return new Tuple<int, List<AssessmentAnswer>?>(-1, null);
    }

    public Tuple<int, List<AssessmentAnswer>?> UpdateAnswers(int assessmentId,
        int questionId,
        List<AssessmentAnswer> answers)
    {

        if (answers.Count == 0) return new Tuple<int, List<AssessmentAnswer>?>(0, answers);
        
        using var client = RestService.GetClient();
        var request = new RestRequest($"/Assessments/{assessmentId}/Questions/{questionId}/Answers");

        foreach (var answer in answers)
        {
            if (answer.Id == 0) 
                return new Tuple<int, List<AssessmentAnswer>?>(-1, null);
            answer.AssessmentId = assessmentId;
            answer.QuestionId = questionId;
        }
        
        request.AddJsonBody(answers);

        try
        {
            var response = client.Put(request);
            
            if (response.IsSuccessful && response.StatusCode == System.Net.HttpStatusCode.OK)
            {
                var options = new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                };
                var questionResponse = JsonSerializer.Deserialize<List<AssessmentAnswer>?>(response.Content!, options);
                return new Tuple<int, List<AssessmentAnswer>?>(0, questionResponse);
            }

            if (response.StatusCode == HttpStatusCode.Conflict)
            {
                return new Tuple<int, List<AssessmentAnswer>?>(1, null);    
            }
            
            return new Tuple<int, List<AssessmentAnswer>?>(-1, null);
        }
        catch (Exception ex)
        {
            Logger.Error("Error updating answers: {0}", ex.Message);
        }
        return new Tuple<int, List<AssessmentAnswer>?>(-1, null);
    }
    
    public int DeleteAnswers(int assessmentId,
        int questionId,
        List<AssessmentAnswer> answers)
    {

        if (answers.Count == 0) return 0;
        
        using var client = RestService.GetClient();

        foreach (var answer in answers)
        {
            var request = new RestRequest($"/Assessments/{assessmentId}/Questions/{questionId}/Answers/{answer.Id}");
            var result = client.Delete<string>(request);
            if (result != "Ok")
            {
                Logger.Error("Error deleting answer {0}" , answer.Id);
                return -1;
            }
        }

        return 0;
    }
    
    public Tuple<int, AssessmentQuestion?> CreateQuestion(int assessmentId, AssessmentQuestion question)
    {
        using var client = RestService.GetClient();
        var request = new RestRequest($"/Assessments/{assessmentId}/Questions");
        request.AddJsonBody(question);
        
        try
        {
            var response = client.Post(request);
            
            if (response.IsSuccessful && response.StatusCode == System.Net.HttpStatusCode.Created)
            {
                var options = new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                };
                var questionResponse = JsonSerializer.Deserialize<AssessmentQuestion>(response.Content!, options);
                return new Tuple<int, AssessmentQuestion?>(0, questionResponse);
            }

            if (response.StatusCode == HttpStatusCode.Conflict)
            {
                return new Tuple<int, AssessmentQuestion?>(1, null);    
            }
            
            return new Tuple<int, AssessmentQuestion?>(-1, null);
            
        }
        catch (Exception ex)
        {
            Logger.Error("Error creating assessment question: {0}", ex.Message);
            return new Tuple<int, AssessmentQuestion?>(-1, null);
        }
    }
    
    public async Task<Tuple<int, AssessmentQuestion?>> CreateQuestionAsync(int assessmentId, AssessmentQuestion question)
    {
        using var client = RestService.GetClient();
        var request = new RestRequest($"/Assessments/{assessmentId}/Questions");
        request.AddJsonBody(question);
        
        try
        {
            var response = await client.PostAsync(request);
            
            if (response.IsSuccessful && response.StatusCode == System.Net.HttpStatusCode.Created)
            {
                var options = new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                };
                var questionResponse = JsonSerializer.Deserialize<AssessmentQuestion>(response.Content!, options);
                return new Tuple<int, AssessmentQuestion?>(0, questionResponse);
            }

            if (response.StatusCode == HttpStatusCode.Conflict)
            {
                return new Tuple<int, AssessmentQuestion?>(1, null);    
            }
            
            return new Tuple<int, AssessmentQuestion?>(-1, null);
            
        }
        catch (Exception ex)
        {
            Logger.Error("Error creating assessment question: {0}", ex.Message);
            return new Tuple<int, AssessmentQuestion?>(-1, null);
        }
    }
    
    public Tuple<int, AssessmentQuestion?> UpdateQuestion(int assessmentId, AssessmentQuestionDto question)
    {
        using var client = RestService.GetClient();
        var request = new RestRequest($"/Assessments/{assessmentId}/Questions");
        
        //questionDto = 
        
        request.AddJsonBody(question);
        
        try
        {
            var response = client.Put(request);
            
            if (response.IsSuccessful && response.StatusCode == System.Net.HttpStatusCode.OK)
            {
                var options = new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                };
                var questionResponse = JsonSerializer.Deserialize<AssessmentQuestion>(response.Content!, options);
                return new Tuple<int, AssessmentQuestion?>(0, questionResponse);
            }

            if (response.StatusCode == HttpStatusCode.Conflict)
            {
                return new Tuple<int, AssessmentQuestion?>(1, null);    
            }
            
            return new Tuple<int, AssessmentQuestion?>(-1, null);
            
        }
        catch (Exception ex)
        {
            Logger.Error("Error updating assessment question: {0}", ex.Message);
            return new Tuple<int, AssessmentQuestion?>(-1, null);
        }
    }

    public async Task<Tuple<int, AssessmentQuestion?>> UpdateQuestionAsync(int assessmentId, AssessmentQuestionDto question)
    {
        using var client = RestService.GetClient();
        var request = new RestRequest($"/Assessments/{assessmentId}/Questions");
        
        //questionDto = 
        
        request.AddJsonBody(question);
        
        try
        {
            var response = await client.PutAsync(request);
            
            if (response.IsSuccessful && response.StatusCode == System.Net.HttpStatusCode.OK)
            {
                var options = new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                };
                var questionResponse = JsonSerializer.Deserialize<AssessmentQuestion>(response.Content!, options);
                return new Tuple<int, AssessmentQuestion?>(0, questionResponse);
            }

            if (response.StatusCode == HttpStatusCode.Conflict)
            {
                return new Tuple<int, AssessmentQuestion?>(1, null);    
            }
            
            return new Tuple<int, AssessmentQuestion?>(-1, null);
            
        }
        catch (Exception ex)
        {
            Logger.Error("Error updating assessment question: {0}", ex.Message);
            return new Tuple<int, AssessmentQuestion?>(-1, null);
        } 
    }
    
    public int DeleteQuestion(int assessmentId, int assessmentQuestionId)
    {
        using var client = RestService.GetClient();
        var request = new RestRequest($"/Assessments/{assessmentId}/Questions/{assessmentQuestionId}");

        try
        {
            var response = client.Delete(request);
            // M87 (T549, S73): a 200 "Error" — how a failed delete was answered before T550 — is not a deletion.
            if(response.IsSuccessful && response.StatusCode == System.Net.HttpStatusCode.OK &&
               !IsStructureErrorBody(response.Content))
            {
                return 0;
            }

            return -1;
        }
        catch (Exception ex)
        {
            Logger.Error("Error deleting assessment question: {0} message: {1}", assessmentId, ex.Message);
            return -1;
        }
    }
    
    public int Delete(int assessmentId)
    {
        using var client = RestService.GetClient();
        var request = new RestRequest($"/Assessments/{assessmentId}");

        try
        {
            var response = client.Delete(request);
            if(response.IsSuccessful && response.StatusCode == System.Net.HttpStatusCode.OK)
            {
                return 0;
            }

            return -1;
        }
        catch (Exception ex)
        {
            Logger.Error("Error deleting assessment: {0} message: {1}", assessmentId, ex.Message);
            return -1;
        }
    }
    
    public List<AssessmentQuestion>? GetAssessmentQuestions(int assessmentId)
    {
        using var client = RestService.GetClient();
        var request = new RestRequest($"/Assessments/{assessmentId}/Questions");

        try
        {
            var response = client.Get<List<AssessmentQuestion>>(request);
            return response;
        }
        catch (Exception ex)
        {
            Logger.Error("Error getting assessments questions: {0}", ex.Message);
            return null;
        }
    }
    
    public List<AssessmentAnswer>? GetAssessmentAnswers(int assessmentId)
    {
        using var client = RestService.GetClient();
        var request = new RestRequest($"/Assessments/{assessmentId}/Answers");

        try
        {
            var response = client.Get<List<AssessmentAnswer>>(request);
            return response;
        }
        catch (Exception ex)
        {
            Logger.Error("Error getting assessments answers: {0}", ex.Message);
            return null;
        }
    }

    public async Task<List<AssessmentQuestion>?> GetVisibleQuestionsForPageAsync(int runId, int pageNumber)
    {
        using var client = RestService.GetClient();
        var request = new RestRequest($"/Assessments/runs/{runId}/pages/{pageNumber}/questions");

        try
        {
            var response = await client.ExecuteGetAsync<List<AssessmentQuestion>>(request);
            return response.Data;
        }
        catch (Exception ex)
        {
            Logger.Error("Error getting visible questions for run {0} page {1}: {2}", runId, pageNumber, ex.Message);
            return null;
        }
    }

    public async Task<List<AssessmentRunAnswer>?> GetDraftAnswersAsync(int runId)
    {
        using var client = RestService.GetClient();
        var request = new RestRequest($"/Assessments/runs/{runId}/answers/draft");

        try
        {
            var response = await client.ExecuteGetAsync<List<AssessmentRunAnswer>>(request);
            return response.Data;
        }
        catch (Exception ex)
        {
            Logger.Error("Error getting draft answers for run {0}: {1}", runId, ex.Message);
            return null;
        }
    }

    public async Task<AssessmentRunRiskLinks?> GetRunRiskLinksAsync(int runId)
    {
        using var client = RestService.GetClient();
        var request = new RestRequest($"/Assessments/runs/{runId}/risk-links");

        try
        {
            var response = await client.ExecuteGetAsync<AssessmentRunRiskLinks>(request);
            if (response.IsSuccessful) return response.Data;

            Logger.Error("Error getting the risk links of run {0}: {1}", runId, response.StatusCode);
            return null;
        }
        catch (Exception ex)
        {
            Logger.Error("Error getting the risk links of run {0}: {1}", runId, ex.Message);
            return null;
        }
    }

    public Task<AssessmentRiskLinkList?> GetRunRisksAsync(int runId) =>
        GetRiskLinkListAsync($"/Assessments/runs/{runId}/risks", runId);

    public Task<AssessmentRiskLinkList?> GetAnswerRisksAsync(int runId, int answerId) =>
        GetRiskLinkListAsync($"/Assessments/runs/{runId}/answers/{answerId}/risks", runId);

    private async Task<AssessmentRiskLinkList?> GetRiskLinkListAsync(string route, int runId)
    {
        using var client = RestService.GetClient();
        var request = new RestRequest(route);

        try
        {
            var response = await client.ExecuteGetAsync<AssessmentRiskLinkList>(request);
            if (response.IsSuccessful) return response.Data;

            Logger.Error("Error getting the risk links of run {RunId}: {Status}", runId, response.StatusCode);
            return null;
        }
        catch (Exception ex)
        {
            Logger.Error("Error getting the risk links of run {RunId}: {Error}", runId, ex.GetType().Name);
            return null;
        }
    }

    public Task<AssessmentLinkedRisk> LinkRunRiskAsync(int runId, int riskId) =>
        SendRiskLinkAsync($"/Assessments/runs/{runId}/risks/{riskId}", null,
            "Error linking a risk to the assessment run");

    public Task UnlinkRunRiskAsync(int runId, int riskId) =>
        DeleteRiskLinkAsync($"/Assessments/runs/{runId}/risks/{riskId}",
            "Error unlinking a risk from the assessment run");

    public Task<AssessmentLinkedRisk> LinkAnswerRiskAsync(int runId, int answerId, int riskId) =>
        SendRiskLinkAsync($"/Assessments/runs/{runId}/answers/{answerId}/risks/{riskId}", null,
            "Error linking a risk to the assessment answer");

    public Task UnlinkAnswerRiskAsync(int runId, int answerId, int riskId) =>
        DeleteRiskLinkAsync($"/Assessments/runs/{runId}/answers/{answerId}/risks/{riskId}",
            "Error unlinking a risk from the assessment answer");

    public Task<AssessmentLinkedRisk> CreateRiskFromAnswerAsync(int runId, int answerId,
        AssessmentRiskFromAnswerRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SendRiskLinkAsync($"/Assessments/runs/{runId}/answers/{answerId}/risks/create", request,
            "Error creating a risk from the assessment answer");
    }

    /// <summary>A risk-link POST (S72 D10): the link the server answers with, or the refusal raised.</summary>
    private async Task<AssessmentLinkedRisk> SendRiskLinkAsync(string route, object? body, string failure)
    {
        var request = new RestRequest(route, Method.Post);
        if (body is not null) request.AddJsonBody(body);

        var response = await ExecuteRiskLinkAsync(request, route, failure);
        try
        {
            var linked = string.IsNullOrWhiteSpace(response.Content)
                ? null
                : JsonSerializer.Deserialize<AssessmentLinkedRisk>(response.Content, RiskLinkJson);
            return linked ?? throw new RestComunicationException(failure);
        }
        catch (JsonException ex)
        {
            Logger.Error("POST {Route} answered a body that is not a risk link", route);
            throw new RestComunicationException(failure, ex);
        }
    }

    private static readonly JsonSerializerOptions RiskLinkJson = new() { PropertyNameCaseInsensitive = true };

    /// <summary>A risk-link DELETE (S72 D10): nothing on success, the refusal raised otherwise.</summary>
    private async Task DeleteRiskLinkAsync(string route, string failure) =>
        await ExecuteRiskLinkAsync(new RestRequest(route, Method.Delete), route, failure);

    /// <summary>
    /// One risk-link write (M86, S72 D10): the plain, non-retrying client — a write is sent once — reporting error
    /// responses, so a refusal reaches the run viewer as the exception its message is chosen by. The server's English
    /// text stays in the exception for the log; the screen shows its own localized sentence.
    /// </summary>
    private async Task<RestResponse> ExecuteRiskLinkAsync(RestRequest request, string route, string failure)
    {
        using var client = MutatingClient(reportErrorResponses: true);
        var method = request.Method.ToString().ToUpperInvariant();

        RestResponse response;
        try
        {
            response = await client.ExecuteAsync(request);
        }
        catch (Exception ex)
        {
            Logger.Error("{Method} {Route} failed: {Error}", method, route, ex.GetType().Name);
            throw new RestComunicationException(failure, ex);
        }

        switch (response.StatusCode)
        {
            case HttpStatusCode.BadRequest:
            {
                var refusal = ReadRiskLinkRefusal(response.Content);
                Logger.Warning("{Method} {Route} refused: invalid {Parameter}", method, route, refusal?.ParameterName);
                throw new InvalidParameterException(refusal?.ParameterName ?? "request",
                    string.IsNullOrWhiteSpace(refusal?.Message) ? failure : refusal.Message);
            }
            case HttpStatusCode.NotFound:
                Logger.Warning("{Method} {Route} refused: not found", method, route);
                throw new DataNotFoundException("assessment_risk_link", route);
            case HttpStatusCode.Conflict:
            {
                var refusal = ReadRiskLinkRefusal(response.Content);
                Logger.Warning("{Method} {Route} refused: {Rule}", method, route, refusal?.Error);

                // S72 D11: the risk exists, unlinked — its own refusal, carrying the id, so the screen never invites a
                // second create. Without a usable id it stays the plain rule refusal.
                if (refusal is { Error: AssessmentRiskLinkRules.RiskCreatedNotLinkedRule, RiskId: > 0 })
                    throw new AssessmentRiskCreatedNotLinkedException(refusal.RiskId.Value);

                throw new RuleBrokenException(string.IsNullOrWhiteSpace(refusal?.Message) ? failure : refusal.Message,
                    refusal?.Error ?? string.Empty);
            }
        }

        ThrowIfRefused(response, route, method, failure);
        return response;
    }

    /// <summary>
    /// The <c>{ error, parameterName, message }</c> body the risk-link endpoints refuse with; <c>riskId</c> on a
    /// <c>risk_created_not_linked</c> (S72 D11).
    /// </summary>
    private sealed class RiskLinkRefusal
    {
        public string? Error { get; set; }
        public string? ParameterName { get; set; }
        public string? Message { get; set; }
        public int? RiskId { get; set; }
    }

    private static RiskLinkRefusal? ReadRiskLinkRefusal(string? content)
    {
        if (string.IsNullOrWhiteSpace(content)) return null;
        try
        {
            return JsonSerializer.Deserialize<RiskLinkRefusal>(content, RiskLinkJson);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task<AssessmentRunAnswer?> SaveDraftAnswerAsync(int runId, int questionId, string answerContentJson,
        int? assessmentAnswerId = null, int? entityId = null)
    {
        using var client = RestService.GetClient();
        var request = new RestRequest($"/Assessments/runs/{runId}/answers");
        request.AddJsonBody(new
        {
            QuestionId = questionId, AnswerContentJson = answerContentJson, AssessmentAnswerId = assessmentAnswerId,
            EntityId = entityId
        });

        try
        {
            var response = await client.ExecuteAsync<AssessmentRunAnswer>(request, Method.Patch);
            if (!response.IsSuccessful)
            {
                Logger.Error("Error saving draft answer for run {0} question {1}: {2}", runId, questionId, response.ErrorMessage);
                return null;
            }
            return response.Data;
        }
        catch (Exception ex)
        {
            Logger.Error("Error saving draft answer for run {0} question {1}: {2}", runId, questionId, ex.Message);
            return null;
        }
    }

    public async Task<List<AssessmentEntityOption>> GetEntityOptionsAsync(int runId, int questionId, string? search,
        int? limit = null)
    {
        using var client = RestService.GetClient();
        var request = new RestRequest($"/Assessments/runs/{runId}/questions/{questionId}/entity-options");
        if (!string.IsNullOrWhiteSpace(search)) request.AddQueryParameter("search", search.Trim());
        if (limit is { } take) request.AddQueryParameter("limit", take.ToString(System.Globalization.CultureInfo.InvariantCulture));

        try
        {
            var response = await client.ExecuteGetAsync<List<AssessmentEntityOption>>(request);
            if (response.IsSuccessful && response.Data is not null) return response.Data;

            Logger.Error("Error reading the entity options of run {RunId}, question {QuestionId}: {Status}", runId, questionId,
                response.StatusCode);
            return [];
        }
        catch (Exception ex)
        {
            Logger.Error("Error reading the entity options of run {RunId}, question {QuestionId}: {Error}", runId, questionId,
                ex.GetType().Name);
            return [];
        }
    }

    public async Task<AssessmentEntityFilterPreview> PreviewEntityFilterAsync(string? entityFilterJson)
    {
        // The error-reporting client: a refused filter answers 400 with the reason, which the builder shows.
        using var client = RestService.GetClient(reportErrorResponses: true);
        var request = new RestRequest("/Assessments/entity-filter/preview", Method.Post);
        request.AddJsonBody(new { EntityFilterJson = entityFilterJson });

        RestResponse<AssessmentEntityFilterPreview> response;
        try
        {
            response = await client.ExecuteAsync<AssessmentEntityFilterPreview>(request);
        }
        catch (Exception ex)
        {
            Logger.Error("Error previewing an entity filter: {Error}", ex.GetType().Name);
            throw new InvalidOperationException("The entity filter preview could not be read.", ex);
        }

        if (response.IsSuccessful && response.Data is not null) return response.Data;

        if (response.StatusCode == HttpStatusCode.BadRequest)
            throw new Model.Exceptions.InvalidParameterException("entityFilterJson", ServerMessage(response.Content));

        Logger.Error("Error previewing an entity filter: {Status}", response.StatusCode);
        throw new InvalidOperationException("The entity filter preview could not be read.");
    }

    /// <summary>The <c>message</c> of a <c>{ error, message }</c> refusal, or the body as it came.</summary>
    private static string ServerMessage(string? content)
    {
        if (string.IsNullOrWhiteSpace(content)) return string.Empty;
        try
        {
            using var document = JsonDocument.Parse(content);
            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("message", out var message) &&
                message.ValueKind == JsonValueKind.String)
                return message.GetString() ?? string.Empty;
        }
        catch (JsonException)
        {
            // Not JSON: the body is the message.
        }

        return content;
    }

    public async Task<AssessmentImportPreview?> PreviewTemplateAsync(string filePath, string? assessmentName)
    {
        using var client = RestService.GetClient();
        var request = new RestRequest("/Imports/assessment/preview", Method.Post)
        {
            AlwaysMultipartFormData = true
        };

        if (!string.IsNullOrWhiteSpace(assessmentName))
            request.AddQueryParameter("assessmentName", assessmentName);

        // The API action parameter is named "file" (IFormFile file), so the form field must match.
        request.AddFile("file", filePath);

        try
        {
            var response = await client.ExecutePostAsync<AssessmentImportPreview>(request);

            if (response.IsSuccessful && response.Data != null)
                return response.Data;

            Logger.Error("Error validating assessment template: {0}", response.ErrorMessage ?? response.Content);
            return null;
        }
        catch (Exception ex)
        {
            Logger.Error("Error validating assessment template: {0}", ex.Message);
            return null;
        }
    }

    public async Task<Tuple<int, Assessment?>> ImportTemplateAsync(string filePath, string? assessmentName)
    {
        using var client = RestService.GetClient();
        var request = new RestRequest("/Imports/assessment", Method.Post)
        {
            AlwaysMultipartFormData = true
        };

        if (!string.IsNullOrWhiteSpace(assessmentName))
            request.AddQueryParameter("assessmentName", assessmentName);

        // The API action parameter is named "file" (IFormFile file), so the form field must match.
        request.AddFile("file", filePath);

        try
        {
            var response = await client.ExecutePostAsync<Assessment>(request);

            if (response.IsSuccessful && response.Data != null)
                return new Tuple<int, Assessment?>(0, response.Data);

            Logger.Error("Error importing assessment template: {0}", response.ErrorMessage ?? response.Content);
            return new Tuple<int, Assessment?>(-1, null);
        }
        catch (Exception ex)
        {
            Logger.Error("Error importing assessment template: {0}", ex.Message);
            return new Tuple<int, Assessment?>(-1, null);
        }
    }

}