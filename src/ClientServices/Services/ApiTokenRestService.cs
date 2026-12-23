using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using Model.Exceptions;
using Model.Findings;
using RestSharp;

namespace ClientServices.Services;

/// <inheritdoc cref="IApiTokenService" />
/// <remarks>
/// Reads go through the reliable client and writes through the plain one (an issue retried is a second token), both asking
/// for error responses so a refusal's body reaches the screen. Only the method, route and status are ever logged: an issue
/// or a rotation answers with the token's secret.
/// </remarks>
public class ApiTokenRestService(IRestService restService) : RestServiceBase(restService), IApiTokenService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private static string Root(ApiTokenListMode mode) => mode == ApiTokenListMode.Own ? "/ApiTokens/mine" : "/ApiTokens";

    public async Task<List<ApiTokenSummary>> ListAsync(ApiTokenListMode mode, ApiTokenListQuery? query = null)
    {
        query ??= new ApiTokenListQuery();
        var route = Root(mode);

        var parameters = new List<(string, string)> { ("includeRevoked", query.IncludeRevoked ? "true" : "false") };
        if (mode == ApiTokenListMode.All && query.OwnerId is { } owner) parameters.Add(("userId", owner.ToString()));
        if (query.State is { } state) parameters.Add(("state", state.ToString()));

        return Read<List<ApiTokenSummary>>(await ExchangeAsync(route, Method.Get, null, parameters), route, Method.Get);
    }

    public async Task<List<ApiTokenScopeDefinition>> GetScopeCatalogAsync(ApiTokenListMode mode)
    {
        var route = Root(mode) + "/scope-catalog";
        return Read<List<ApiTokenScopeDefinition>>(await ExchangeAsync(route, Method.Get), route, Method.Get);
    }

    public async Task<ApiTokenDelegable> GetDelegableAsync(ApiTokenListMode mode, int? ownerId = null)
    {
        var route = Root(mode) + "/delegable";
        var parameters = mode == ApiTokenListMode.All && ownerId is { } owner
            ? new List<(string, string)> { ("userId", owner.ToString()) }
            : [];

        return Read<ApiTokenDelegable>(await ExchangeAsync(route, Method.Get, null, parameters), route, Method.Get);
    }

    public async Task<IssuedApiToken> IssueAsync(ApiTokenListMode mode, ApiTokenIssueRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var route = Root(mode);

        var scopes = string.Join(",", request.Scopes);
        var permissions = request.Permissions?.ToArray();

        // The self-service route refuses any field outside its own, a null one included, so the owner is not even named,
        // and the network list (T596) goes out only when there is one: an older API refuses the field there.
        var body = new Dictionary<string, object?>
        {
            ["name"] = request.Name, ["scopes"] = scopes, ["expiresAt"] = request.ExpiresAt,
            ["entityId"] = request.EntityId, ["permissions"] = permissions
        };
        if (mode != ApiTokenListMode.Own) body["actsAsUserId"] = request.ActsAsUserId;
        if (request.AllowedNetworks is { Count: > 0 } networks) body["allowedNetworks"] = networks.ToArray();

        return Read<IssuedApiToken>(await ExchangeAsync(route, Method.Post, body), route, Method.Post);
    }

    public async Task<IssuedApiToken> RotateAsync(ApiTokenListMode mode, int id)
    {
        var route = $"{Root(mode)}/{id}/rotate";
        return Read<IssuedApiToken>(await ExchangeAsync(route, Method.Post), route, Method.Post);
    }

    public async Task<ApiTokenSummary> RevokeAsync(ApiTokenListMode mode, int id)
    {
        var route = $"{Root(mode)}/{id}/revoke";
        return Read<ApiTokenSummary>(await ExchangeAsync(route, Method.Post), route, Method.Post);
    }

    public async Task<ApiTokenSummary> SetAllowedNetworksAsync(ApiTokenListMode mode, int id,
        IReadOnlyList<string> allowedNetworks)
    {
        ArgumentNullException.ThrowIfNull(allowedNetworks);
        var route = $"{Root(mode)}/{id}/allowed-networks";
        var body = new { allowedNetworks = allowedNetworks.ToArray() };
        return Read<ApiTokenSummary>(await ExchangeAsync(route, Method.Put, body), route, Method.Put);
    }

    public async Task<List<string>> GetScopesAsync()
    {
        const string route = "/ApiTokens/scopes";
        return Read<List<string>>(await ExchangeAsync(route, Method.Get), route, Method.Get);
    }

    // --- transport --------------------------------------------------------------------------

    private async Task<RestResponse> ExchangeAsync(string route, Method method, object? body = null,
        IReadOnlyList<(string Name, string Value)>? query = null)
    {
        var verb = method.ToString().ToUpperInvariant();
        using var client = method == Method.Get
            ? RestService.GetReliableClient(reportErrorResponses: true)
            : RestService.GetClient(reportErrorResponses: true);

        var request = new RestRequest(route);
        if (body != null) request.AddJsonBody(body);
        foreach (var (name, value) in query ?? []) request.AddQueryParameter(name, value);

        RestResponse response;
        try
        {
            response = await client.ExecuteAsync(request, method);
        }
        catch (HttpRequestException ex) when (ex.StatusCode is { } status)
        {
            // A client that still raises on a non-2xx: the body is gone, the status is not.
            Logger.Warning("{Method} {Route} refused with {Status}", verb, route, status);
            throw Refusal(route, verb, status, null);
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("{Method} {Route} did not reach the server: {Message}", verb, route, ex.Message);
            throw new RestComunicationException($"Error calling {route}", ex);
        }

        if (response.StatusCode == 0)
        {
            Logger.Error("{Method} {Route} did not reach the server: {Message}", verb, route, response.ErrorMessage);
            throw new RestComunicationException($"Error calling {route}",
                response.ErrorException ?? new HttpRequestException(response.ErrorMessage));
        }

        if (response.IsSuccessStatusCode) return response;

        Logger.Warning("{Method} {Route} refused with {Status}", verb, route, response.StatusCode);
        throw Refusal(route, verb, response.StatusCode, response.Content);
    }

    /// <summary>
    /// A 404 is a <see cref="DataNotFoundException"/> (a token gone, or another user's); anything else keeps the server's
    /// sentence as the message, its code and its status, or names the route and status when no sentence came.
    /// </summary>
    private static Exception Refusal(string route, string verb, HttpStatusCode status, string? content)
    {
        if (status == HttpStatusCode.NotFound) return new DataNotFoundException(route, route, new Exception("Not found"));

        var (code, sentence) = ReadRefusal(content);
        var message = sentence ?? $"{verb} {route}: the server answered {(int)status} {status}.";
        return new InvalidHttpRequestException(message, route, verb) { StatusCode = status, ErrorCode = code };
    }

    /// <summary>The <c>{ error, message }</c> body, a problem document's <c>title</c>, or a bare JSON string.</summary>
    private static (string? Code, string? Sentence) ReadRefusal(string? content)
    {
        if (string.IsNullOrWhiteSpace(content)) return (null, null);

        try
        {
            using var document = JsonDocument.Parse(content);
            var root = document.RootElement;

            if (root.ValueKind == JsonValueKind.String) return (null, Bounded(root.GetString()));
            if (root.ValueKind != JsonValueKind.Object) return (null, null);

            return (Text(root, "error"), Bounded(Text(root, "message") ?? Text(root, "title")));
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }

    private static string? Text(JsonElement root, string name)
    {
        foreach (var property in root.EnumerateObject())
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase) &&
                property.Value.ValueKind == JsonValueKind.String)
                return property.Value.GetString();
        return null;
    }

    /// <summary>A sentence, not a page: anything longer is not shown as the server's explanation.</summary>
    private static string? Bounded(string? sentence) =>
        string.IsNullOrWhiteSpace(sentence) || sentence.Length > 400 ? null : sentence;

    /// <summary>
    /// Reads an accepted body, or says what actually answered: a 2xx that is not JSON is a proxy's sign-in page or a
    /// server address aimed at the website, never a JSON problem in this API.
    /// </summary>
    private static T Read<T>(RestResponse response, string route, Method method)
    {
        var verb = method.ToString().ToUpperInvariant();

        if (string.IsNullOrWhiteSpace(response.Content))
            throw new InvalidHttpRequestException(
                $"{verb} {route}: the server answered {(int)response.StatusCode} with an empty body where JSON was expected.",
                route, verb);

        try
        {
            return JsonSerializer.Deserialize<T>(response.Content, JsonOptions)
                   ?? throw new InvalidHttpRequestException(
                       $"{verb} {route}: the server answered {(int)response.StatusCode} with an empty value.", route, verb);
        }
        catch (JsonException)
        {
            var mediaType = string.IsNullOrWhiteSpace(response.ContentType) ? "an unlabelled body" : response.ContentType;
            throw new InvalidHttpRequestException(
                $"{verb} {route}: the server answered {(int)response.StatusCode} with {mediaType} rather than JSON. " +
                "Whatever replied is not the NetRisk API — check the configured server address, and whether a proxy " +
                "or sign-in page is answering for it." + Snippet(response), route, verb);
        }
    }

    /// <summary>
    /// The start of a non-JSON body, enough to recognise a sign-in or gateway page. Never for a JSON answer, which a cut
    /// connection can leave unparseable with an issued secret in its first bytes, and never when a token prefix shows.
    /// </summary>
    private static string Snippet(RestResponse response)
    {
        if (response.ContentType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true) return string.Empty;

        var flat = string.Join(' ', response.Content!.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (flat.Contains("nrk_", StringComparison.OrdinalIgnoreCase)) return string.Empty;

        return $" The body begins: \"{(flat.Length <= 120 ? flat : flat[..120] + "…")}\"";
    }
}
