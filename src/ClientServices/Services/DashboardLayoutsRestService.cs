using System;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using Model.Exceptions;
using Model.Layouts;
using RestSharp;

namespace ClientServices.Services;

/// <summary>
/// M71, T452 (S61 §8.3) — REST client for <c>/DashboardLayouts</c>. Every call reads the server's refusal
/// (<c>reportErrorResponses</c>), so a layout rule reaches the screen as its code; the writes go through the non-retrying
/// client, since a replayed save would only collide with itself as stale.
/// </summary>
public class DashboardLayoutsRestService(IRestService restService)
    : RestServiceBase(restService), IDashboardLayoutsService
{
    private const string Route = "/DashboardLayouts";

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public async Task<DashboardLayoutLookup> GetAsync(string key = DashboardLayoutRules.MainKey)
    {
        var route = RouteOf(key);

        using var client = RestService.GetReliableClient(reportErrorResponses: true);
        var response = await client.ExecuteAsync(new RestRequest(route), Method.Get);

        switch (response.StatusCode)
        {
            case HttpStatusCode.NoContent:
                return DashboardLayoutLookup.None;
            case HttpStatusCode.NotFound:
                // A server older than T452 has no such route: the default layout, with customising disabled (S61 §8.3).
                Logger.Information("GET {Route} answered 404: the server does not keep dashboard layouts", route);
                return DashboardLayoutLookup.Unsupported;
        }

        ThrowIfRefused(response, route, "GET", "Error reading the dashboard layout");
        return DashboardLayoutLookup.Found(ReadBody<DashboardLayoutDto>(response, route, "GET"));
    }

    public async Task<DashboardLayoutDto> SaveAsync(DashboardLayoutSaveRequest request,
        string key = DashboardLayoutRules.MainKey)
    {
        ArgumentNullException.ThrowIfNull(request);
        var route = RouteOf(key);

        using var client = MutatingClient(reportErrorResponses: true);
        var response = await client.ExecuteAsync(new RestRequest(route).AddJsonBody(request), Method.Put);

        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict)
            throw Refusal(response);

        ThrowIfRefused(response, route, "PUT", "Error saving the dashboard layout");
        return ReadBody<DashboardLayoutDto>(response, route, "PUT");
    }

    public async Task ResetAsync(string key = DashboardLayoutRules.MainKey)
    {
        var route = RouteOf(key);

        using var client = MutatingClient(reportErrorResponses: true);
        var response = await client.ExecuteAsync(new RestRequest(route), Method.Delete);

        ThrowIfRefused(response, route, "DELETE", "Error restoring the default dashboard layout");
    }

    private static string RouteOf(string key) =>
        $"{Route}/{Uri.EscapeDataString(key ?? throw new ArgumentNullException(nameof(key)))}";

    /// <summary>The server's <c>{ error, message }</c>; without one, the status decides the code (409 stale, 400 invalid).</summary>
    private DashboardLayoutRefusedException Refusal(RestResponse response)
    {
        var fallback = response.StatusCode == HttpStatusCode.Conflict
            ? DashboardLayoutRules.LayoutStale
            : DashboardLayoutRules.LayoutInvalid;

        RefusalBody? body = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(response.Content))
                body = JsonSerializer.Deserialize<RefusalBody>(response.Content, JsonOptions);
        }
        catch (JsonException)
        {
            // Not the API's refusal document; the status alone still says what kind of refusal it is.
        }

        var code = string.IsNullOrWhiteSpace(body?.Error) ? fallback : body.Error;
        Logger.Warning("The server refused the dashboard layout: {Code}", code);
        return new DashboardLayoutRefusedException(code,
            string.IsNullOrWhiteSpace(body?.Message) ? "The server refused the dashboard layout." : body.Message);
    }

    private sealed class RefusalBody
    {
        public string? Error { get; set; }
        public string? Message { get; set; }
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
