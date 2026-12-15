using System;
using System.Collections.Generic;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;
using Model.Exceptions;
using Model.Findings;
using RestSharp;

namespace ClientServices.Services;

/// <summary>
/// The findings filter helper's calls (M81, S69): facet counts (T524) and saved views (T528). Every call reads the
/// server's refusal (<c>reportErrorResponses</c>), so a 400/403/404 reaches the screen as itself; the writes go through
/// the non-retrying client.
/// </summary>
public partial class VulnerabilitiesRestService
{
    private const string FilterViewsRoute = "/Vulnerabilities/FilterViews";

    public async Task<List<FindingFacet>> GetFacetsAsync(string? filter, IEnumerable<string> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        const string route = "/Vulnerabilities/Facets";

        using var client = RestService.GetReliableClient(reportErrorResponses: true);
        var request = new RestRequest(route);
        // No `culture`, as GetFilteredAsync (the list call the helper's results come from) sends none: the server
        // replaces it with the user's language in GetUser() either way, and refuses any culture but en-US/pt-BR, so
        // sending CultureInfo.CurrentCulture.Name would only break facets on an en-GB or de-DE desktop (M81 review).
        request.AddQueryParameter("fields", string.Join(",", fields));
        if (!string.IsNullOrWhiteSpace(filter)) request.AddQueryParameter("filters", filter);

        var response = await client.ExecuteAsync(request, Method.Get);

        // The list's contract: 400 is a value that does not fit, 409 a field the list does not filter on.
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict)
            throw new BadFilterException(filter ?? string.Empty, response.Content ?? string.Empty);

        ThrowIfRefused(response, route, "GET", "Error reading the findings facets");
        return ReadBody<List<FindingFacet>>(response, route, "GET");
    }

    public async Task<List<FindingFilterViewDto>> GetFilterViewsAsync()
    {
        using var client = RestService.GetReliableClient(reportErrorResponses: true);
        var response = await client.ExecuteAsync(new RestRequest(FilterViewsRoute), Method.Get);

        ThrowIfRefused(response, FilterViewsRoute, "GET", "Error listing the saved findings views");
        return ReadBody<List<FindingFilterViewDto>>(response, FilterViewsRoute, "GET");
    }

    public async Task<FindingFilterViewDto> CreateFilterViewAsync(FindingFilterViewRequest view)
    {
        ArgumentNullException.ThrowIfNull(view);

        using var client = MutatingClient(reportErrorResponses: true);
        var request = new RestRequest(FilterViewsRoute).AddJsonBody(view);
        var response = await client.ExecuteAsync(request, Method.Post);

        ThrowIfRefused(response, FilterViewsRoute, "POST", "Error saving the findings view");
        return ReadBody<FindingFilterViewDto>(response, FilterViewsRoute, "POST");
    }

    public async Task<FindingFilterViewDto> UpdateFilterViewAsync(int id, FindingFilterViewRequest view)
    {
        ArgumentNullException.ThrowIfNull(view);
        var route = $"{FilterViewsRoute}/{id}";

        using var client = MutatingClient(reportErrorResponses: true);
        var response = await client.ExecuteAsync(new RestRequest(route).AddJsonBody(view), Method.Put);

        ThrowIfViewNotFound(response, route, id);
        ThrowIfRefused(response, route, "PUT", "Error saving the findings view");
        return ReadBody<FindingFilterViewDto>(response, route, "PUT");
    }

    public async Task DeleteFilterViewAsync(int id)
    {
        var route = $"{FilterViewsRoute}/{id}";

        using var client = MutatingClient(reportErrorResponses: true);
        var response = await client.ExecuteAsync(new RestRequest(route), Method.Delete);

        ThrowIfViewNotFound(response, route, id);
        ThrowIfRefused(response, route, "DELETE", "Error deleting the findings view");
    }

    private static void ThrowIfViewNotFound(RestResponse response, string route, int id)
    {
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new DataNotFoundException("vulnerability_filter_views", id.ToString(),
                new Exception($"{route} not found"));
    }

    private T ReadBody<T>(RestResponse response, string route, string method)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(response.Content) &&
                JsonSerializer.Deserialize<T>(response.Content, JsonOptions) is { } body)
                return body;
        }
        catch (JsonException ex)
        {
            Logger.Error("Unreadable answer from {Method} {Route}: {Message}", method, route, ex.Message);
        }

        throw new InvalidHttpRequestException("The server answered with an unreadable body.", route, method);
    }
}
