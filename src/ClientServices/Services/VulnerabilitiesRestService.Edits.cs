using System;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using DAL.Entities;
using Model.Exceptions;
using RestSharp;

namespace ClientServices.Services;

/// <summary>
/// T636 (S80): the awaited finding writes the agent's <c>create_finding</c> and <c>update_finding_fields</c> call. Each is one
/// request over the plain client, reporting error responses, so a refusal keeps its status and a lost answer carries none.
/// </summary>
public partial class VulnerabilitiesRestService
{
    private static readonly JsonSerializerOptions FindingJson = new() { PropertyNameCaseInsensitive = true };

    /// <summary>
    /// The finding's columns: every value or text it holds. Its navigations — the host, the team, the risks, the notes — are
    /// never sent, so a write can neither create one nor carry a stale copy of it.
    /// </summary>
    private static readonly PropertyInfo[] FindingColumns = typeof(Vulnerability)
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p is { CanRead: true, CanWrite: true } && (p.PropertyType.IsValueType || p.PropertyType == typeof(string)))
        .ToArray();

    public async Task<Vulnerability> CreateFindingAsync(Vulnerability finding)
    {
        ArgumentNullException.ThrowIfNull(finding);
        const string route = "/Vulnerabilities";
        const string failure = "Error creating vulnerability";
        var row = ColumnsOf(finding);
        row.Id = 0; // the server's to give

        var response = await SendFindingAsync(new RestRequest(route, Method.Post).AddJsonBody(row), route, failure);
        try
        {
            if (!string.IsNullOrWhiteSpace(response.Content)
                && JsonSerializer.Deserialize<Vulnerability>(response.Content, FindingJson) is { Id: > 0 } created)
                return created;
        }
        catch (JsonException ex)
        {
            Logger.Error("POST {Route} answered a body that could not be read", route);
            throw new RestComunicationException(failure, ex);
        }

        // Accepted, but which finding it made is unknown: no status, so no caller reads it as a refusal.
        Logger.Error("POST {Route} answered no finding", route);
        throw new RestComunicationException(failure);
    }

    public async Task UpdateFindingAsync(Vulnerability finding)
    {
        ArgumentNullException.ThrowIfNull(finding);
        if (finding.Id <= 0) throw new ArgumentException("Only a stored finding can be updated.", nameof(finding));

        var route = $"/Vulnerabilities/{finding.Id}";
        await SendFindingAsync(new RestRequest(route, Method.Put).AddJsonBody(ColumnsOf(finding)), route,
            "Error updating vulnerability");
    }

    private static Vulnerability ColumnsOf(Vulnerability finding)
    {
        var row = new Vulnerability();
        foreach (var column in FindingColumns) column.SetValue(row, column.GetValue(finding));
        return row;
    }

    /// <summary>One finding write, sent once. The server's text stays in the exception for the log; a caller has its own words.</summary>
    private async Task<RestResponse> SendFindingAsync(RestRequest request, string route, string failure)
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
                var parameter = RefusedParameter(response.Content);
                Logger.Warning("{Method} {Route} refused: invalid {Parameter}", method, route, parameter);
                throw new InvalidParameterException(parameter, failure);
            case HttpStatusCode.NotFound:
                Logger.Warning("{Method} {Route} refused: not found", method, route);
                throw new DataNotFoundException("vulnerabilities", route);
        }

        ThrowIfRefused(response, route, method, failure);
        return response;
    }

    /// <summary>The field a 400 names (<c>{ error, parameterName, message }</c>), or "request" when it names none.</summary>
    private static string RefusedParameter(string? content)
    {
        try
        {
            var refusal = string.IsNullOrWhiteSpace(content)
                ? null
                : JsonSerializer.Deserialize<FindingRefusal>(content, FindingJson);
            return string.IsNullOrWhiteSpace(refusal?.ParameterName) ? "request" : refusal.ParameterName;
        }
        catch (JsonException)
        {
            return "request";
        }
    }

    private sealed record FindingRefusal(string? Error, string? ParameterName);
}
