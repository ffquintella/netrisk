using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.EntitiesDto;
using Model.Assessments;
using Model.Exceptions;
using RestSharp;

namespace ClientServices.Services;

/// <summary>
/// M87 (T549, S73): the awaited assessment structure calls. Unlike the builder's tuple methods, which answer -1 for a
/// refusal and an outage alike, these raise what the server said (see the interface) — and a 200 whose body is
/// <c>"Error"</c>, what a failed delete answered before T550, is a failure, never a success.
/// </summary>
public partial class AssessmentsRestService
{
    private static readonly JsonSerializerOptions StructureJson = new() { PropertyNameCaseInsensitive = true };

    public async Task<AssessmentStructureUsage> GetStructureUsageAsync(int assessmentId)
    {
        const string failure = "Error reading the assessment structure usage";
        var route = $"/Assessments/{assessmentId}/structure/usage";
        var response = await SendStructureAsync(new RestRequest(route), route, failure);
        return ReadStructure<AssessmentStructureUsage>(response, route, failure);
    }

    public async Task<List<AssessmentQuestion>> GetStructureQuestionsAsync(int assessmentId)
    {
        const string failure = "Error reading the assessment questions";
        var route = $"/Assessments/{assessmentId}/questions";
        var response = await SendStructureAsync(new RestRequest(route), route, failure);
        return ReadStructure<List<AssessmentQuestion>>(response, route, failure);
    }

    public async Task SaveAssessmentAsync(Assessment assessment)
    {
        ArgumentNullException.ThrowIfNull(assessment);
        var route = $"/Assessments/{assessment.Id}";
        var request = new RestRequest(route, Method.Put);
        // The scalar fields only: the server adapts the whole body onto the stored row.
        request.AddJsonBody(new Assessment
        {
            Id = assessment.Id, Name = assessment.Name, Created = assessment.Created, EntityId = assessment.EntityId
        });
        await SendStructureAsync(request, route, "Error saving the assessment");
    }

    public async Task<AssessmentQuestion> AddQuestionAsync(int assessmentId, AssessmentQuestion question)
    {
        ArgumentNullException.ThrowIfNull(question);
        const string failure = "Error creating the assessment question";
        var route = $"/Assessments/{assessmentId}/questions";
        var request = new RestRequest(route, Method.Post);
        request.AddJsonBody(AuthoredQuestion(assessmentId, question, id: 0));
        var response = await SendStructureAsync(request, route, failure);
        return ReadStructure<AssessmentQuestion>(response, route, failure);
    }

    public async Task<AssessmentQuestion> SaveQuestionAsync(int assessmentId, AssessmentQuestion question)
    {
        ArgumentNullException.ThrowIfNull(question);
        if (question.Id <= 0) throw new ArgumentException("Only a stored question can be saved.", nameof(question));
        const string failure = "Error saving the assessment question";
        var route = $"/Assessments/{assessmentId}/questions";
        var request = new RestRequest(route, Method.Put);
        request.AddJsonBody(AuthoredQuestion(assessmentId, question, question.Id));
        var response = await SendStructureAsync(request, route, failure);
        return ReadStructure<AssessmentQuestion>(response, route, failure);
    }

    public async Task DeleteQuestionAsync(int assessmentId, int questionId)
    {
        var route = $"/Assessments/{assessmentId}/questions/{questionId}";
        await SendStructureAsync(new RestRequest(route, Method.Delete), route, "Error deleting the assessment question");
    }

    public async Task<List<AssessmentAnswer>> AddOptionsAsync(int assessmentId, int questionId,
        IReadOnlyList<AssessmentAnswer> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Count == 0) return [];
        if (options.Any(o => o.Id != 0)) throw new ArgumentException("A new option has no id.", nameof(options));

        const string failure = "Error creating the question options";
        var route = $"/Assessments/{assessmentId}/questions/{questionId}/answers";
        var request = new RestRequest(route, Method.Post);
        request.AddJsonBody(options.Select(o => OptionRow(assessmentId, questionId, o)).ToList());
        var response = await SendStructureAsync(request, route, failure);
        return ReadStructure<List<AssessmentAnswer>>(response, route, failure);
    }

    public async Task<List<AssessmentAnswer>> SaveOptionsAsync(int assessmentId, int questionId,
        IReadOnlyList<AssessmentAnswer> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Count == 0) return [];
        if (options.Any(o => o.Id <= 0)) throw new ArgumentException("Only stored options can be saved.", nameof(options));

        const string failure = "Error saving the question options";
        var route = $"/Assessments/{assessmentId}/questions/{questionId}/answers";
        var request = new RestRequest(route, Method.Put);
        request.AddJsonBody(options.Select(o => OptionRow(assessmentId, questionId, o)).ToList());
        var response = await SendStructureAsync(request, route, failure);
        return ReadStructure<List<AssessmentAnswer>>(response, route, failure);
    }

    public async Task DeleteOptionAsync(int assessmentId, int questionId, int optionId)
    {
        var route = $"/Assessments/{assessmentId}/questions/{questionId}/answers/{optionId}";
        await SendStructureAsync(new RestRequest(route, Method.Delete), route, "Error deleting the question option");
    }

    public async Task<Assessment> CreateAssessmentAsync(Assessment assessment)
    {
        ArgumentNullException.ThrowIfNull(assessment);
        if (string.IsNullOrWhiteSpace(assessment.Name)) throw new ArgumentException("A name is required.", nameof(assessment));

        const string failure = "Error creating the assessment";
        const string route = "/Assessments";
        var request = new RestRequest(route, Method.Post);
        // What the Assessments screen sends: the name, and the entity when there is one. The id and date are the server's.
        request.AddJsonBody(new Assessment { Name = assessment.Name, EntityId = assessment.EntityId });
        var response = await SendStructureAsync(request, route, failure);
        return ReadStructure<Assessment>(response, route, failure);
    }

    public async Task DeleteAssessmentAsync(int assessmentId)
    {
        var route = $"/Assessments/{assessmentId}";
        await SendStructureAsync(new RestRequest(route, Method.Delete), route, "Error deleting the assessment");
    }

    /// <summary>A question's authored fields (S71 D15) and nothing else: its options would be created with it on a POST.</summary>
    private static AssessmentQuestionDto AuthoredQuestion(int assessmentId, AssessmentQuestion question, int id) => new()
    {
        Id = id,
        AssessmentId = assessmentId,
        Question = question.Question,
        Order = question.Order,
        PageNumber = question.PageNumber,
        ParentQuestionId = question.ParentQuestionId,
        ConditionJson = question.ConditionJson,
        ExplanationMarkdown = question.ExplanationMarkdown,
        AnswerType = question.AnswerType,
        MinValue = question.MinValue,
        MaxValue = question.MaxValue,
        EntityFilterJson = question.EntityFilterJson
    };

    /// <summary>The whole option row, bound to the route's assessment and question — the server writes every column.</summary>
    private static AssessmentAnswerDto OptionRow(int assessmentId, int questionId, AssessmentAnswer option) => new()
    {
        Id = option.Id,
        AssessmentId = assessmentId,
        QuestionId = questionId,
        Answer = option.Answer,
        SubmitRisk = option.SubmitRisk,
        RiskSubject = option.RiskSubject ?? [],
        RiskScore = option.RiskScore,
        AssessmentScoringId = option.AssessmentScoringId,
        RiskOwner = option.RiskOwner,
        Order = option.Order
    };

    /// <summary>
    /// One structure request, sent once (no retry) over the error-reporting client, answered or raised as the interface
    /// says. The server's English text stays in the exception for the log; a caller chooses its own words.
    /// </summary>
    private async Task<RestResponse> SendStructureAsync(RestRequest request, string route, string failure)
    {
        var method = request.Method.ToString().ToUpperInvariant();
        using var client = request.Method == Method.Get
            ? RestService.GetClient(reportErrorResponses: true)
            : MutatingClient(reportErrorResponses: true);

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
                var refusal = ReadStructureRefusal(response.Content);
                var message = StructureMessage(response.Content, refusal, failure);
                Logger.Warning("{Method} {Route} refused: {Error} {Parameter}", method, route, refusal?.Error,
                    refusal?.ParameterName);
                if (refusal?.Error == AssessmentStructureRules.QuestionHasNoOptionsRule)
                    throw new RuleBrokenException(message, AssessmentStructureRules.QuestionHasNoOptionsRule);
                throw new InvalidParameterException(
                    string.IsNullOrWhiteSpace(refusal?.ParameterName) ? "request" : refusal.ParameterName, message);
            }
            case HttpStatusCode.NotFound:
                Logger.Warning("{Method} {Route} refused: not found", method, route);
                throw new DataNotFoundException("assessment_structure", route);
            case HttpStatusCode.Conflict:
                Logger.Warning("{Method} {Route} refused: conflict", method, route);
                throw new RuleBrokenException(StructureMessage(response.Content, ReadStructureRefusal(response.Content), failure),
                    AssessmentStructureRules.ConflictRule);
        }

        ThrowIfRefused(response, route, method, failure);

        if (IsStructureErrorBody(response.Content))
        {
            Logger.Error("{Method} {Route} answered {Status} with an error body", method, route, response.StatusCode);
            throw new RestComunicationException(failure, new HttpRequestException(failure, null, response.StatusCode));
        }

        return response;
    }

    private T ReadStructure<T>(RestResponse response, string route, string failure) where T : class
    {
        try
        {
            var value = string.IsNullOrWhiteSpace(response.Content)
                ? null
                : JsonSerializer.Deserialize<T>(response.Content, StructureJson);
            if (value is not null) return value;
        }
        catch (JsonException ex)
        {
            Logger.Error("{Route} answered a body that could not be read", route);
            throw new RestComunicationException(failure, ex);
        }

        Logger.Error("{Route} answered an empty body", route);
        throw new RestComunicationException(failure);
    }

    /// <summary>Whether a successful status carries the <c>"Error"</c> body a failed delete was answered with before T550.</summary>
    internal static bool IsStructureErrorBody(string? content)
    {
        if (string.IsNullOrWhiteSpace(content)) return false;
        var text = content.Trim();
        try
        {
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind != JsonValueKind.String) return false;
            text = document.RootElement.GetString() ?? string.Empty;
        }
        catch (JsonException)
        {
            // Not JSON: the body is the text.
        }

        return string.Equals(text.Trim(), "Error", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The <c>{ error, parameterName, message }</c> body the structure routes refuse with.</summary>
    private sealed class StructureRefusal
    {
        public string? Error { get; set; }
        public string? ParameterName { get; set; }
        public string? Message { get; set; }
    }

    private static StructureRefusal? ReadStructureRefusal(string? content)
    {
        if (string.IsNullOrWhiteSpace(content)) return null;
        try
        {
            using var document = JsonDocument.Parse(content);
            return document.RootElement.ValueKind == JsonValueKind.Object
                ? document.RootElement.Deserialize<StructureRefusal>(StructureJson)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The refusal's message, a bare JSON string body, the raw body, or <paramref name="failure"/> — in that order.</summary>
    private static string StructureMessage(string? content, StructureRefusal? refusal, string failure)
    {
        if (!string.IsNullOrWhiteSpace(refusal?.Message)) return refusal.Message;
        if (string.IsNullOrWhiteSpace(content) || refusal is not null) return failure;
        try
        {
            using var document = JsonDocument.Parse(content);
            if (document.RootElement.ValueKind == JsonValueKind.String)
                return document.RootElement.GetString() is { Length: > 0 } text ? text : failure;
        }
        catch (JsonException)
        {
            // Not JSON: the body is the message.
        }

        return content;
    }
}
