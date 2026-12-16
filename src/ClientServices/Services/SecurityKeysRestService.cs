using System.Net;
using System.Text.Json;
using ClientServices.Interfaces;
using Model.Authentication.SecurityKeys;
using Model.Authentication.WebAuthn;
using Model.Exceptions;
using Model.Users;
using RestSharp;

namespace ClientServices.Services;

/// <inheritdoc cref="ISecurityKeysService" />
public class SecurityKeysRestService(IRestService restService) : RestServiceBase(restService), ISecurityKeysService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public async Task<List<WebAuthnCredentialView>> GetMyKeysAsync(bool includeRevoked = false) =>
        Read<List<WebAuthnCredentialView>>(await SendAsync("/WebAuthn/credentials", Method.Get,
            query: ("includeRevoked", includeRevoked ? "true" : "false")), "/WebAuthn/credentials", Method.Get);

    public async Task<List<WebAuthnCredentialView>> GetUserKeysAsync(int userId, bool includeRevoked = false)
    {
        var route = $"/WebAuthn/credentials/user/{userId}";
        return Read<List<WebAuthnCredentialView>>(await SendAsync(route, Method.Get,
            query: ("includeRevoked", includeRevoked ? "true" : "false")), route, Method.Get);
    }

    public async Task<HardwareFactorStatus> GetMyStatusAsync() =>
        Read<HardwareFactorStatus>(await SendAsync("/WebAuthn/status", Method.Get), "/WebAuthn/status", Method.Get);

    public async Task<HardwareFactorStatus> GetUserStatusAsync(int userId)
    {
        var route = $"/WebAuthn/status/{userId}";
        return Read<HardwareFactorStatus>(await SendAsync(route, Method.Get), route, Method.Get);
    }

    public async Task<EnrolmentTicketResponse> RequestEnrolmentTicketAsync(EnrolmentTicketRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        const string route = "/WebAuthn/enrolment-tickets";
        return Read<EnrolmentTicketResponse>(await SendAsync(route, Method.Post, request), route, Method.Post);
    }

    public async Task<SecurityKeyTicketStep> AdvanceEnrolmentTicketAsync(EnrolmentTicketAdvanceRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        const string route = "/WebAuthn/enrolment-tickets/advance";
        return Read<SecurityKeyTicketStep>(await SendAsync(route, Method.Post, request), route, Method.Post);
    }

    public async Task<WebAuthnCredentialView> RenameMyKeyAsync(int credentialId, string name)
    {
        var route = $"/WebAuthn/credentials/{credentialId}/name";
        return Read<WebAuthnCredentialView>(await SendAsync(route, Method.Put, new SecurityKeyRenameRequest { Name = name }),
            route, Method.Put);
    }

    public async Task RemoveMyKeyAsync(int credentialId) =>
        await SendAsync($"/WebAuthn/credentials/{credentialId}", Method.Delete);

    public async Task<WebAuthnCredentialView> RevokeKeyAsync(int credentialId)
    {
        var route = $"/WebAuthn/credentials/{credentialId}/revoke";
        return Read<WebAuthnCredentialView>(await SendAsync(route, Method.Post), route, Method.Post);
    }

    public async Task<SecurityKeySignInState> SetEnrolmentRequiredAsync(int userId, bool required)
    {
        var route = $"/Users/{userId}/security-key/enrolment-required";
        return Read<SecurityKeySignInState>(await SendAsync(route, Method.Put,
            new SecurityKeyEnrolmentRequiredRequest { Required = required }), route, Method.Put);
    }

    public async Task<SecurityKeySignInState> ReturnToPasswordAsync(int userId)
    {
        var route = $"/Users/{userId}/security-key/return-to-password";
        return Read<SecurityKeySignInState>(await SendAsync(route, Method.Post), route, Method.Post);
    }

    public async Task<SecurityKeyEnrolmentCodeIssued> IssueEnrolmentCodeAsync(int userId)
    {
        var route = $"/Users/{userId}/security-key/enrolment-code";
        return Read<SecurityKeyEnrolmentCodeIssued>(await SendAsync(route, Method.Post), route, Method.Post);
    }

    // --- transport --------------------------------------------------------------------------

    /// <summary>The error body of a refused proof: <c>{ error, message }</c>.</summary>
    private sealed class Refusal
    {
        public string? Error { get; set; }
    }

    /// <summary>
    /// One exchange on the error-reporting client (writes are not retried). A refused proof is told apart before
    /// <see cref="RestServiceBase.ThrowIfRefused"/> maps the rest. Bodies are never logged: a ticket URL or a code is one.
    /// </summary>
    private async Task<RestResponse> SendAsync(string route, Method method, object? body = null,
        params (string Name, string Value)[] query)
    {
        using var client = RestService.GetClient(reportErrorResponses: true);

        var request = new RestRequest(route);
        if (body != null) request.AddJsonBody(body);
        foreach (var (name, value) in query) request.AddQueryParameter(name, value);

        RestResponse response;
        try
        {
            response = await client.ExecuteAsync(request, method);
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("{Method} {Route} failed: {Message}", method, route, ex.Message);
            throw new RestComunicationException($"Error calling {route}", ex);
        }

        if (response.StatusCode == HttpStatusCode.Forbidden && IsProofRefusal(response.Content))
        {
            Logger.Warning("{Method} {Route} refused: the proof was not accepted", method, route);
            throw new SecurityKeyProofRefusedException();
        }

        ThrowIfRefused(response, route, method.ToString().ToUpperInvariant(), $"Error calling {route}");
        return response;
    }

    private static bool IsProofRefusal(string? content)
    {
        if (string.IsNullOrWhiteSpace(content)) return false;
        try
        {
            return JsonSerializer.Deserialize<Refusal>(content, JsonOptions)?.Error == SecurityKeyProofRefusedException.Rule;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static T Read<T>(RestResponse response, string route, Method method)
    {
        if (string.IsNullOrWhiteSpace(response.Content))
            throw new InvalidHttpRequestException("The server answered with an empty body.", route, method.ToString());

        try
        {
            return JsonSerializer.Deserialize<T>(response.Content, JsonOptions)
                   ?? throw new InvalidHttpRequestException("The server answered with an empty body.", route,
                       method.ToString());
        }
        catch (JsonException)
        {
            throw new InvalidHttpRequestException("The server answered with an unreadable body.", route,
                method.ToString());
        }
    }
}
