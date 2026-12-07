using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using Model.DecisionCycle;
using Model.Exceptions;
using RestSharp;

namespace ClientServices.Services;

/// <summary>
/// REST client for the committee secretary (S65, T491). Same transport as <see cref="DecisionCycleRestService"/>: every
/// call goes through the error-reporting client, so a refusal — not the serving secretary (403), a capacity other than the
/// committee (422 <c>committee_secretary_capacity</c>), a recused secretary (422 <c>committee_secretary_recused</c>), minutes
/// already registered (409) — reaches the person with the server's sentence.
/// </summary>
public class CommitteeSecretaryRestService(IRestService restService) : RestServiceBase(restService),
    ICommitteeSecretaryService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: true) }
    };

    private static string Id(int value) => value.ToString(CultureInfo.InvariantCulture);

    // --- the designation ---------------------------------------------------------------------

    public async Task<RiskCommitteeSecretaryStateDto> GetSecretaryAsync(int committeeId) =>
        Read<RiskCommitteeSecretaryStateDto>(await ExecuteAsync($"/RiskCommittees/{Id(committeeId)}/Secretary",
            Method.Get));

    public async Task<RiskCommitteeSecretaryStateDto> AppointSecretaryAsync(int committeeId, int userId) =>
        Read<RiskCommitteeSecretaryStateDto>(await ExecuteAsync($"/RiskCommittees/{Id(committeeId)}/Secretary",
            Method.Put, new RiskCommitteeSecretaryAppointRequest { UserId = userId }));

    public async Task<RiskCommitteeSecretaryStateDto> EndSecretaryAsync(int committeeId) =>
        Read<RiskCommitteeSecretaryStateDto>(await ExecuteAsync($"/RiskCommittees/{Id(committeeId)}/Secretary",
            Method.Delete));

    // --- meetings ----------------------------------------------------------------------------

    public async Task<List<RiskCommitteeMeetingDto>> GetMeetingsAsync(int committeeId) =>
        Read<List<RiskCommitteeMeetingDto>>(await ExecuteAsync($"/RiskCommittees/{Id(committeeId)}/Meetings",
            Method.Get));

    public async Task<RiskCommitteeMeetingDto> RequestMeetingAsync(int committeeId, RiskCommitteeMeetingRequest request) =>
        Read<RiskCommitteeMeetingDto>(await ExecuteAsync($"/RiskCommittees/{Id(committeeId)}/Meetings", Method.Post,
            request ?? throw new ArgumentNullException(nameof(request))));

    public async Task<RiskCommitteeMeetingDto> GetMeetingAsync(int meetingId) =>
        Read<RiskCommitteeMeetingDto>(await ExecuteAsync($"/RiskCommittees/Meetings/{Id(meetingId)}", Method.Get));

    public async Task<RiskCommitteeMeetingDto> UpdateMeetingAsync(int meetingId,
        RiskCommitteeMeetingUpdateRequest request) =>
        Read<RiskCommitteeMeetingDto>(await ExecuteAsync($"/RiskCommittees/Meetings/{Id(meetingId)}", Method.Put,
            request ?? throw new ArgumentNullException(nameof(request))));

    // --- minutes and resolutions -------------------------------------------------------------

    public async Task<List<RiskCommitteeMinutesDto>> GetMinutesAsync(int meetingId) =>
        Read<List<RiskCommitteeMinutesDto>>(await ExecuteAsync($"/RiskCommittees/Meetings/{Id(meetingId)}/Minutes",
            Method.Get));

    public async Task<RiskCommitteeMinutesDto> RegisterMinutesAsync(int meetingId, RiskCommitteeMinutesRequest request) =>
        Read<RiskCommitteeMinutesDto>(await ExecuteAsync($"/RiskCommittees/Meetings/{Id(meetingId)}/Minutes",
            Method.Post, request ?? throw new ArgumentNullException(nameof(request))));

    public async Task<List<RiskCommitteeResolutionDto>> GetResolutionsAsync(int meetingId) =>
        Read<List<RiskCommitteeResolutionDto>>(await ExecuteAsync(
            $"/RiskCommittees/Meetings/{Id(meetingId)}/Resolutions", Method.Get));

    public async Task<RiskCommitteeResolutionDto> RegisterResolutionAsync(int meetingId,
        RiskCommitteeResolutionRequest request) =>
        Read<RiskCommitteeResolutionDto>(await ExecuteAsync($"/RiskCommittees/Meetings/{Id(meetingId)}/Resolutions",
            Method.Post, request ?? throw new ArgumentNullException(nameof(request))));

    // --- transport ---------------------------------------------------------------------------

    private static T Read<T>(RestResponse response)
    {
        if (string.IsNullOrWhiteSpace(response.Content))
            throw new InvalidHttpRequestException("The server answered with an empty body.",
                response.ResponseUri?.AbsolutePath ?? "", response.Request.Method.ToString());

        return JsonSerializer.Deserialize<T>(response.Content, JsonOptions)
               ?? throw new InvalidHttpRequestException("The server answered with an unreadable body.",
                   response.ResponseUri?.AbsolutePath ?? "", response.Request.Method.ToString());
    }

    private async Task<RestResponse> ExecuteAsync(string route, Method method, object? body = null)
    {
        using var client = RestService.GetClient(reportErrorResponses: true);

        var request = new RestRequest(route);
        if (body != null) request.AddJsonBody(body);

        try
        {
            var response = await client.ExecuteAsync(request, method);

            // No status at all means the server was never reached — the transport failure, distinct from a refusal.
            if (response.StatusCode == 0)
                throw new RestComunicationException($"Error calling {route}",
                    response.ErrorException ?? new HttpRequestException(response.ErrorMessage));

            Reject(route, method, response.StatusCode, response.Content);

            return response;
        }
        catch (HttpRequestException ex)
        {
            if (ex.StatusCode is { } status)
            {
                Reject(route, method, status, null);
                throw new InvalidHttpRequestException($"Error calling {route}", route, method.ToString());
            }

            Logger.Error("Error calling {Route} message:{Message}", route, ex.Message);
            throw new RestComunicationException($"Error calling {route}", ex);
        }
    }

    /// <summary>
    /// 404 is a not-found; 400, 403, 409 and 422 carry a sentence written for a person and are passed through; anything
    /// else that is not a success is a generic failure.
    /// </summary>
    private void Reject(string route, Method method, HttpStatusCode status, string? content)
    {
        if (status == HttpStatusCode.NotFound)
            throw new DataNotFoundException(route, route, new Exception("Not found"));

        if (status is HttpStatusCode.BadRequest or HttpStatusCode.Conflict
            or HttpStatusCode.UnprocessableEntity or HttpStatusCode.Forbidden)
        {
            Logger.Warning("{Method} {Route} refused with {Status}", method, route, status);
            throw new InvalidHttpRequestException(
                string.IsNullOrWhiteSpace(content) ? $"Error calling {route}" : content, route, method.ToString());
        }

        if (status is not (HttpStatusCode.OK or HttpStatusCode.Created or HttpStatusCode.NoContent))
        {
            Logger.Error("Error calling {Route}: {Status}", route, status);
            throw new InvalidHttpRequestException($"Error calling {route}", route, method.ToString());
        }
    }
}
