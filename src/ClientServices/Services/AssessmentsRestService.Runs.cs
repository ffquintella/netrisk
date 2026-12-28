using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using DAL.Entities;
using Model.Assessments;
using Model.DTO;
using Model.Exceptions;
using RestSharp;

namespace ClientServices.Services;

/// <summary>
/// M88 (T561, S74): the awaited run writes. Unlike <see cref="CreateAssessmentRun"/> and
/// <see cref="SaveDraftAnswerAsync"/>, which answer a refusal and an outage alike, these raise what the server said.
/// </summary>
public partial class AssessmentsRestService
{
    public async Task<AssessmentRun> CreateAssessmentRunAsync(AssessmentRunDto assessmentRun)
    {
        ArgumentNullException.ThrowIfNull(assessmentRun);
        if (assessmentRun.AssessmentId <= 0) throw new ArgumentException("An assessment is required.", nameof(assessmentRun));
        if (assessmentRun.EntityId <= 0) throw new ArgumentException("An entity is required.", nameof(assessmentRun));

        const string failure = "Error creating the assessment run";
        var route = $"/Assessments/{assessmentRun.AssessmentId}/runs";
        var request = new RestRequest(route, Method.Post);
        // What the server reads: the target, the comments and the date. The analyst and the assessment come from the
        // session and the route (T561), so neither is sent.
        request.AddJsonBody(new AssessmentRunDto
        {
            AssessmentId = assessmentRun.AssessmentId, EntityId = assessmentRun.EntityId, HostId = assessmentRun.HostId,
            Comments = assessmentRun.Comments, RunDate = assessmentRun.RunDate ?? DateTime.Now,
            Status = (int)AssessmentStatus.Open
        });
        var response = await SendRunWriteAsync(request, route, failure);
        return ReadStructure<AssessmentRun>(response, route, failure);
    }

    public async Task<AssessmentRunAnswer> SaveRunAnswerAsync(int runId, int questionId, string answerContentJson,
        int? assessmentAnswerId = null, int? entityId = null)
    {
        const string failure = "Error saving the run answer";
        var route = $"/Assessments/runs/{runId}/answers";
        var request = new RestRequest(route, Method.Patch);
        request.AddJsonBody(new
        {
            QuestionId = questionId, AnswerContentJson = answerContentJson, AssessmentAnswerId = assessmentAnswerId,
            EntityId = entityId
        });
        var response = await SendRunWriteAsync(request, route, failure);
        return ReadStructure<AssessmentRunAnswer>(response, route, failure);
    }

    public async Task DeleteRunAsync(int assessmentId, int runId)
    {
        var route = $"/Assessments/{assessmentId}/runs/{runId}";
        await SendRunWriteAsync(new RestRequest(route, Method.Delete), route, "Error deleting the assessment run");
    }

    public async Task<AssessmentRunSubmission> SubmitRunAsync(int runId, IReadOnlyCollection<int>? expectedOptionIds = null)
    {
        const string failure = "Error submitting the assessment run";
        var route = $"/Assessments/runs/{runId}/submit";
        var request = new RestRequest(route, Method.Post);
        request.AddJsonBody(new AssessmentRunSubmissionRequest { ExpectedOptionIds = expectedOptionIds?.ToList() });
        var response = await SendRunWriteAsync(request, route, failure);
        return ReadStructure<AssessmentRunSubmission>(response, route, failure);
    }

    /// <summary>
    /// One run write, sent once over the error-reporting client: a 400 raises the parameter, a 409 the rule
    /// (<c>run_submitted</c>, <c>entity_outside_scope</c>), a 404 not-found, anything else as <see cref="ThrowIfRefused"/>.
    /// </summary>
    private async Task<RestResponse> SendRunWriteAsync(RestRequest request, string route, string failure)
    {
        var method = request.Method.ToString().ToUpperInvariant();
        using var client = MutatingClient(reportErrorResponses: true);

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
                Logger.Warning("{Method} {Route} refused: invalid {Parameter}", method, route, refusal?.ParameterName);
                throw new InvalidParameterException(
                    string.IsNullOrWhiteSpace(refusal?.ParameterName) ? "request" : refusal.ParameterName,
                    StructureMessage(response.Content, refusal, failure));
            }
            case HttpStatusCode.NotFound:
                Logger.Warning("{Method} {Route} refused: not found", method, route);
                throw new DataNotFoundException("assessment_run", route);
            case HttpStatusCode.Conflict:
            {
                var refusal = ReadStructureRefusal(response.Content);
                Logger.Warning("{Method} {Route} refused: {Rule}", method, route, refusal?.Error);
                throw new RuleBrokenException(StructureMessage(response.Content, refusal, failure), refusal?.Error ?? string.Empty);
            }
        }

        ThrowIfRefused(response, route, method, failure);
        return response;
    }
}
