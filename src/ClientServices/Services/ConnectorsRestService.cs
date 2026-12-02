using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using ClientServices.Exceptions;
using ClientServices.Interfaces;
using DAL.Entities;
using Model.Exceptions;
using Model.Integrations;
using RestSharp;

namespace ClientServices.Services;

/// <summary>
/// REST client for <c>/Connectors</c> (T30). Reads go through the retrying client; every write, the probe and the sync
/// go through <see cref="RestServiceBase.MutatingClient"/>, so one click is one request. A request body can carry a
/// typed secret, so nothing here logs a body or puts one in an exception message: only the route, the status and the
/// server's own refusal text, which never echoes a secret.
/// </summary>
public class ConnectorsRestService(IRestService restService) : RestServiceBase(restService), IConnectorsService
{
    private const string Root = "/Connectors";

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public Task<List<ConnectorKindView>> GetKindsAsync() =>
        GetAsync<List<ConnectorKindView>>($"{Root}/kinds", []);

    public Task<List<ConnectorConnectionView>> GetConnectionsAsync(string? kind = null) =>
        GetAsync<List<ConnectorConnectionView>>(Root, [], KindQuery(kind));

    public async Task<ConnectorConnectionView> GetConnectionAsync(int id) =>
        await GetAsync<ConnectorConnectionView?>($"{Root}/{id}", null)
        ?? throw new DataNotFoundException(nameof(ConnectorConnectionView), id.ToString());

    public Task<ConnectorConnectionView> CreateConnectionAsync(ConnectorConnectionUpsert connection) =>
        SendAsync<ConnectorConnectionView>(Root, Method.Post, Required(connection), null, HttpStatusCode.Created,
            HttpStatusCode.OK);

    public Task<ConnectorConnectionView> UpdateConnectionAsync(int id, ConnectorConnectionUpsert connection) =>
        SendAsync<ConnectorConnectionView>($"{Root}/{id}", Method.Put, Required(connection), null, HttpStatusCode.OK);

    public async Task DeleteConnectionAsync(int id)
    {
        var route = $"{Root}/{id}";
        using var client = MutatingClient(reportErrorResponses: true);
        var response = await ExecuteAsync(route, Method.Delete, () => client.ExecuteDeleteAsync(new RestRequest(route)));
        Accept(response, route, Method.Delete, HttpStatusCode.NoContent, HttpStatusCode.OK);
    }

    /// <summary>
    /// The probe of the stored connection. The API resolves each step's text by the request's Accept-Language
    /// (ConnectorsController.Test), so the app's current UI culture goes with it; the invariant culture sends none.
    /// </summary>
    public Task<ConnectorTestResultView> TestConnectionAsync(int id) =>
        SendAsync<ConnectorTestResultView>($"{Root}/{id}/test", Method.Post, null, AddUiCulture, HttpStatusCode.OK);

    public Task<ConnectorSyncQueuedDto> QueueSyncAsync(int id) =>
        SendAsync<ConnectorSyncQueuedDto>($"{Root}/{id}/sync", Method.Post, null, null, HttpStatusCode.Accepted,
            HttpStatusCode.OK);

    public Task<List<IntegrationSyncLog>> GetSyncLogAsync(string? kind = null, int limit = 50)
    {
        var query = new List<(string, string)> { ("limit", Math.Clamp(limit, 1, 500).ToString()) };
        query.AddRange(KindQuery(kind));
        return GetAsync<List<IntegrationSyncLog>>($"{Root}/log", [], query.ToArray());
    }

    // --- plumbing ---------------------------------------------------------------------------

    private static (string, string)[] KindQuery(string? kind) =>
        string.IsNullOrWhiteSpace(kind) ? [] : [("kind", kind.Trim())];

    private static ConnectorConnectionUpsert Required(ConnectorConnectionUpsert? connection) =>
        connection ?? throw new ArgumentNullException(nameof(connection));

    private async Task<T> GetAsync<T>(string route, T fallback, params (string Name, string Value)[] query)
    {
        using var client = RestService.GetReliableClient(reportErrorResponses: true);
        var request = new RestRequest(route);
        foreach (var (name, value) in query) request.AddQueryParameter(name, value);

        var response = await ExecuteAsync(route, Method.Get, () => client.ExecuteGetAsync(request));
        if (response.StatusCode == HttpStatusCode.NoContent) return fallback;

        Accept(response, route, Method.Get, HttpStatusCode.OK);
        return Deserialize(response, route, Method.Get, fallback);
    }

    /// <summary>The app's UI culture as <c>Accept-Language</c>, when it names one.</summary>
    internal static void AddUiCulture(RestRequest request)
    {
        var culture = CultureInfo.CurrentUICulture;
        if (!string.IsNullOrEmpty(culture.Name)) request.AddHeader("Accept-Language", culture.Name);
    }

    private async Task<T> SendAsync<T>(string route, Method method, object? body, Action<RestRequest>? prepare,
        params HttpStatusCode[] success)
    {
        using var client = MutatingClient(reportErrorResponses: true);
        var request = new RestRequest(route);
        if (body != null) request.AddJsonBody(body);
        prepare?.Invoke(request);

        var response = await ExecuteAsync(route, method, () => method == Method.Put
            ? client.ExecutePutAsync(request)
            : client.ExecutePostAsync(request));

        Accept(response, route, method, success);
        return Deserialize<T?>(response, route, method, default)
               ?? throw new InvalidHttpRequestException($"Empty answer from {route}", route, method.ToString());
    }

    /// <summary>Runs the exchange and turns "the server was never reached" into <see cref="RestComunicationException"/>.</summary>
    private async Task<RestResponse> ExecuteAsync(string route, Method method, Func<Task<RestResponse>> exchange)
    {
        RestResponse response;
        try
        {
            response = await exchange();
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("{Method} {Route} failed: {Message}", method, route, ex.Message);
            throw new RestComunicationException($"Error calling {route}: {ex.Message}", ex);
        }

        if (response.StatusCode != 0) return response;

        var reason = response.ErrorException?.Message ?? response.ErrorMessage ?? "The server could not be reached.";
        Logger.Error("{Method} {Route} did not reach the server: {Message}", method, route, reason);
        throw new RestComunicationException($"Error calling {route}: {reason}",
            response.ErrorException ?? new HttpRequestException(reason));
    }

    private void Accept(RestResponse response, string route, Method method, params HttpStatusCode[] success)
    {
        if (Array.IndexOf(success, response.StatusCode) >= 0) return;

        Logger.Warning("{Method} {Route} answered {Status}", method, route, (int)response.StatusCode);

        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new DataNotFoundException(route, route, new Exception("Not found"));

        var refusal = ReadRefusal(response);
        throw new ConnectorRefusedException(refusal?.Message ?? $"Error calling {route}", route, method.ToString(),
            refusal?.Field)
        {
            StatusCode = response.StatusCode,
            ErrorCode = refusal?.Error
        };
    }

    private T Deserialize<T>(RestResponse response, string route, Method method, T fallback)
    {
        if (string.IsNullOrWhiteSpace(response.Content)) return fallback;
        try
        {
            return JsonSerializer.Deserialize<T>(response.Content, JsonOptions) ?? fallback;
        }
        catch (JsonException ex)
        {
            Logger.Error("{Route} answered something that is not the expected JSON: {Message}", route, ex.Message);
            throw new InvalidHttpRequestException($"Unreadable answer from {route}", route, method.ToString());
        }
    }

    /// <summary>The <c>{ error, message, field }</c> body the connectors controller answers a refusal with, or null.</summary>
    private static Refusal? ReadRefusal(RestResponse response)
    {
        if (string.IsNullOrWhiteSpace(response.Content)) return null;
        try
        {
            var refusal = JsonSerializer.Deserialize<Refusal>(response.Content, JsonOptions);
            return string.IsNullOrWhiteSpace(refusal?.Message) ? null : refusal;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed class Refusal
    {
        public string? Error { get; set; }
        public string? Message { get; set; }
        public string? Field { get; set; }
    }
}
