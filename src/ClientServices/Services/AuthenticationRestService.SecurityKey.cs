using System.Net;
using System.Text.Json;
using ClientServices.Http;
using ClientServices.Interfaces;
using Model.Authentication;
using Model.Authentication.SecurityKeys;
using RestSharp;
using RestSharp.Authenticators;

namespace ClientServices.Services;

// The security-key half of the desktop sign-in (S60, T439): the anonymous routes under /Authentication/key and the
// sign-out an enrolment-only session needs. Neither a code, a verifier nor a token is ever logged here.
public partial class AuthenticationRestService
{
    private const string KeySignInPath = "/Authentication/key/signin";
    private const string KeyTokenPath = "/Authentication/key/token";
    private const string EnrolmentCodePath = "/Authentication/key/enrolment-code";
    private const string LogoutPath = "/Sessions/Logout";
    private const string SamlTokenPath = "/Authentication/AppSAMLToken";

    /// <summary>
    /// Sends no credential. <c>RestService.GetClient</c> keeps the last authenticator on its shared options, so an
    /// anonymous call made after a password attempt would otherwise carry that password as Basic.
    /// </summary>
    internal sealed class AnonymousAuthenticator : IAuthenticator
    {
        public ValueTask Authenticate(IRestClient client, RestRequest request, CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;
    }

    public Task<KeySignInStartResponse?> StartSecurityKeySignInAsync(string codeChallenge, string redirectUri,
        CancellationToken cancellationToken = default) =>
        StartKeyCeremonyAsync(new KeySignInStartRequest { CodeChallenge = codeChallenge, RedirectUri = redirectUri },
            cancellationToken);

    public Task<KeySignInStartResponse?> StartSecurityKeySecondFactorAsync(string codeChallenge, string redirectUri,
        string secondFactorTicket, CancellationToken cancellationToken = default) =>
        StartKeyCeremonyAsync(new KeySignInStartRequest
        {
            CodeChallenge = codeChallenge, RedirectUri = redirectUri, SecondFactorTicket = secondFactorTicket
        }, cancellationToken);

    public async Task<SamlSignInPoll> PollSamlSignInAsync(string requestId, CancellationToken cancellationToken = default)
    {
        // Anonymous: the client registration (ClientId) is what the server binds the SAML sign-in to (NR-2026-001).
        var request = new RestRequest(SamlTokenPath).AddQueryParameter("requestId", requestId);
        request.AddHeader("ClientId", _environmentService.DeviceID);

        var response = await ExecuteAnonymousAsync(request, Method.Get, cancellationToken);
        if (response == null || string.IsNullOrWhiteSpace(response.Content)) return SamlSignInPoll.Pending;

        if (response.StatusCode == HttpStatusCode.Accepted)
        {
            FederatedSecondFactorChallenge? challenge = null;
            try
            {
                challenge = JsonSerializer.Deserialize<FederatedSecondFactorChallenge>(response.Content, CaseInsensitive);
            }
            catch (JsonException)
            {
                // Handled below: a second factor with no readable ticket cannot be answered.
            }

            if (string.IsNullOrWhiteSpace(challenge?.Ticket))
            {
                Logger.Error("The server asked for a second factor without a usable ticket");
                return SamlSignInPoll.Failed;
            }

            Logger.Information("The SAML sign-in asks for the account's security key");
            return SamlSignInPoll.SecondFactor(challenge.Ticket);
        }

        if (response.StatusCode != HttpStatusCode.OK
            || ServerResponseDescription.MarkupKindOf(response.Content, response.ContentType) != null)
            return SamlSignInPoll.Pending;

        string? token;
        try
        {
            token = JsonSerializer.Deserialize<string>(response.Content);
        }
        catch (JsonException)
        {
            token = null;
        }

        if (string.IsNullOrWhiteSpace(token)) return SamlSignInPoll.Pending;

        await StoreSessionAsync(token);
        Logger.Information("Signed in with SAML");
        return SamlSignInPoll.SignedIn;
    }

    private async Task<KeySignInStartResponse?> StartKeyCeremonyAsync(KeySignInStartRequest body,
        CancellationToken cancellationToken)
    {
        var request = new RestRequest(KeySignInPath).AddJsonBody(body);

        var response = await ExecuteAnonymousAsync(request, Method.Post, cancellationToken);
        if (response is not { StatusCode: HttpStatusCode.OK } || string.IsNullOrWhiteSpace(response.Content))
        {
            Logger.Warning("The server refused to start a security-key sign-in: {Status}", response?.StatusCode);
            return null;
        }

        try
        {
            var started = JsonSerializer.Deserialize<KeySignInStartResponse>(response.Content, CaseInsensitive);
            return string.IsNullOrWhiteSpace(started?.CeremonyUrl) ? null : started;
        }
        catch (JsonException)
        {
            Logger.Warning("The server answered the security-key sign-in with an unreadable body");
            return null;
        }
    }

    public Task<int> CompleteSecurityKeySignInAsync(string code, string codeVerifier, string redirectUri,
        CancellationToken cancellationToken = default)
    {
        var request = new RestRequest(KeyTokenPath).AddJsonBody(new KeySignInTokenRequest
        {
            Code = code, CodeVerifier = codeVerifier, RedirectUri = redirectUri
        });
        return ExchangeForSessionAsync(request, "security key", cancellationToken);
    }

    public Task<int> SignInWithEnrolmentCodeAsync(string login, string code, CancellationToken cancellationToken = default)
    {
        var request = new RestRequest(EnrolmentCodePath)
            .AddJsonBody(new EnrolmentCodeSignInRequest { Login = login, Code = code });
        return ExchangeForSessionAsync(request, "enrolment code", cancellationToken);
    }

    public async Task SignOutAsync(CancellationToken cancellationToken = default)
    {
        if (IsAuthenticated && !string.IsNullOrWhiteSpace(AuthenticationCredential.JWTToken))
        {
            try
            {
                using var client = RestService.GetClient(ignoreTimeVerification: true, reportErrorResponses: true);
                var response = await client.ExecuteAsync(new RestRequest(LogoutPath), Method.Post, cancellationToken);
                if (!response.IsSuccessful)
                    Logger.Warning("The server answered {Status} when ending this session", response.StatusCode);
            }
            catch (Exception ex)
            {
                // Signing out locally still happens: the token is dropped here whatever the server said.
                Logger.Warning("Could not end the session on the server: {Message}", ex.Message);
            }
        }

        Logout();
        _authenticationVerified = false;
        AuthenticationCredential.AuthenticationType = AuthenticationType.None;
        AuthenticationCredential.JWTToken = null;
        AuthenticatedUserInfo = null;
    }

    private static readonly JsonSerializerOptions CaseInsensitive = new() { PropertyNameCaseInsensitive = true };

    /// <summary>
    /// The code exchanges (key and enrolment code): approved client header, no credential, and on success the session
    /// stored exactly as a password sign-in stores it. 0 success, 1 refused, -1 anything else.
    /// </summary>
    private async Task<int> ExchangeForSessionAsync(RestRequest request, string method, CancellationToken cancellationToken)
    {
        request.AddHeader("ClientId", _environmentService.DeviceID);

        var response = await ExecuteAnonymousAsync(request, Method.Post, cancellationToken);
        if (response == null) return -1;

        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.BadRequest or HttpStatusCode.Forbidden)
        {
            Logger.Warning("Sign-in with a {Method} was refused: {Status}", method, response.StatusCode);
            return 1;
        }

        if (response.StatusCode != HttpStatusCode.OK || string.IsNullOrWhiteSpace(response.Content)
            || ServerResponseDescription.MarkupKindOf(response.Content, response.ContentType) != null)
        {
            Logger.Error("Sign-in with a {Method} failed: {Status}", method, response.StatusCode);
            return -1;
        }

        string? token;
        try
        {
            token = JsonSerializer.Deserialize<string>(response.Content);
        }
        catch (JsonException)
        {
            token = null;
        }

        if (string.IsNullOrWhiteSpace(token))
        {
            Logger.Error("Sign-in with a {Method} answered without a session token", method);
            return -1;
        }

        await StoreSessionAsync(token);
        Logger.Information("Signed in with a {Method}", method);
        return 0;
    }

    /// <summary>Stores a session exactly as a password sign-in stores it, then reads the account state.</summary>
    private async Task StoreSessionAsync(string token)
    {
        _mutableConfigurationService.SetConfigurationValue("IsAuthenticate", "true");
        _mutableConfigurationService.SetConfigurationValue("AuthToken", token);
        _mutableConfigurationService.SetConfigurationValue("AuthTokenTime", DateTime.Now.Ticks.ToString());
        AuthenticationCredential.AuthenticationType = AuthenticationType.JWT;
        AuthenticationCredential.JWTToken = token;
        IsAuthenticated = true;

        await GetAuthenticatedUserInfoAsync();
    }

    private async Task<RestResponse?> ExecuteAnonymousAsync(RestRequest request, Method method,
        CancellationToken cancellationToken)
    {
        try
        {
            using var client = RestService.GetClient(new AnonymousAuthenticator(), reportErrorResponses: true);
            var response = await client.ExecuteAsync(request, method, cancellationToken);
            if (response.StatusCode == 0)
            {
                Logger.Error("{Path} did not reach the server: {Message}", request.Resource, response.ErrorMessage);
                return null;
            }

            return response;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.Error("{Path} failed: {Message}", request.Resource, ex.Message);
            return null;
        }
    }
}
