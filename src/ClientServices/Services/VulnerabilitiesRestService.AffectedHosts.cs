using System;
using System.Globalization;
using System.Text.Json;
using System.Threading.Tasks;
using Model.Exceptions;
using Model.Findings;
using RestSharp;

namespace ClientServices.Services;

/// <summary>
/// The hosts showing one vulnerability (M82, T530, S70). Reads the server's refusal (<c>reportErrorResponses</c>), so a
/// 400 reaches the dialog as itself rather than as a transport failure.
/// </summary>
public partial class VulnerabilitiesRestService
{
    private const string AffectedHostsRoute = "/Vulnerabilities/AffectedHosts";

    public async Task<AffectedHostsPage> GetAffectedHostsAsync(AffectedHostsQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);

        using var client = RestService.GetReliableClient(reportErrorResponses: true);
        var request = new RestRequest(AffectedHostsRoute);
        request.AddQueryParameter("kind", query.Kind);
        request.AddQueryParameter("value", query.Value);
        if (!string.IsNullOrWhiteSpace(query.Source)) request.AddQueryParameter("source", query.Source);
        request.AddQueryParameter("includeClosed", query.IncludeClosed ? "true" : "false");
        request.AddQueryParameter("page", query.Page.ToString(CultureInfo.InvariantCulture));
        request.AddQueryParameter("pageSize", query.PageSize.ToString(CultureInfo.InvariantCulture));
        if (!string.IsNullOrWhiteSpace(query.Sort)) request.AddQueryParameter("sort", query.Sort);

        var response = await client.ExecuteAsync(request, Method.Get);

        ThrowIfRefused(response, AffectedHostsRoute, "GET", "Error listing the hosts affected by the vulnerability");

        try
        {
            if (!string.IsNullOrWhiteSpace(response.Content) &&
                JsonSerializer.Deserialize<AffectedHostsPage>(response.Content, JsonOptions) is { } page)
                return page;
        }
        catch (JsonException ex)
        {
            Logger.Error("Unreadable answer from GET {Route}: {Message}", AffectedHostsRoute, ex.Message);
        }

        throw new InvalidHttpRequestException("The server answered with an unreadable body.", AffectedHostsRoute, "GET");
    }
}
