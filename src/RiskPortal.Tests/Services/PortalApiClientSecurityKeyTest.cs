using System.Net;
using System.Text;
using System.Text.Json;
using JetBrains.Annotations;
using Microsoft.Extensions.Logging.Abstractions;
using Model.Authentication.SecurityKeys;
using NSubstitute;
using RiskPortal.Services;
using Xunit;

namespace RiskPortal.Tests.Services;

/// <summary>
/// S60 T441: what the portal sends the API for a key sign-in — the challenge and the configured redirect, the code with
/// its verifier as the approved client — and how each refusal comes back.
/// </summary>
[TestSubject(typeof(PortalApiClient))]
public class PortalApiClientSecurityKeyTest
{
    private const string Redirect = "https://portal.test/SignIn?handler=KeyCallback";

    private readonly List<(HttpRequestMessage Request, string? Body)> _sent = [];
    private Func<HttpRequestMessage, HttpResponseMessage> _answer = _ => new HttpResponseMessage(HttpStatusCode.OK);

    private PortalApiClient Client()
    {
        var registration = Substitute.For<IPortalRegistration>();
        registration.ClientId.Returns("portal-client");
        var http = new HttpClient(new Handler(this)) { BaseAddress = new Uri("https://api.test") };
        return new PortalApiClient(http, registration, NullLogger<PortalApiClient>.Instance);
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private T BodyOf<T>(int index = 0) =>
        JsonSerializer.Deserialize<T>(_sent[index].Body!, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

    [Fact]
    public async Task TheStartSendsTheChallengeAndTheRedirectAsTheApprovedClient()
    {
        _answer = _ => Json("""{"requestId":"r1","ceremonyUrl":"https://api.test/Authentication/key/page#r=r1","expiresInSeconds":300}""");

        var started = await Client().StartSecurityKeySignInAsync("challenge", Redirect);

        Assert.Equal("https://api.test/Authentication/key/page#r=r1", started!.CeremonyUrl);
        var (request, _) = Assert.Single(_sent);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/Authentication/key/signin", request.RequestUri!.AbsolutePath);
        Assert.Equal("portal-client", request.Headers.GetValues("ClientId").Single());
        Assert.Null(request.Headers.Authorization);
        var body = BodyOf<KeySignInStartRequest>();
        Assert.Equal(("challenge", Redirect), (body.CodeChallenge, body.RedirectUri));
    }

    [Fact]
    public async Task ARefusedUnreadableOrUnreachableStartIsNull()
    {
        _answer = _ => Json("""{"error":"invalid_parameter"}""", HttpStatusCode.BadRequest);
        Assert.Null(await Client().StartSecurityKeySignInAsync("c", Redirect));

        _answer = _ => Json("""{"requestId":"r1","ceremonyUrl":""}""");
        Assert.Null(await Client().StartSecurityKeySignInAsync("c", Redirect));

        _answer = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html/>") };
        Assert.Null(await Client().StartSecurityKeySignInAsync("c", Redirect));

        _answer = _ => throw new HttpRequestException("down");
        Assert.Null(await Client().StartSecurityKeySignInAsync("c", Redirect));
    }

    [Fact]
    public async Task TheExchangeSendsTheCodeVerifierAndRedirectAndReturnsTheToken()
    {
        _answer = _ => Json("\"jwt-token\"");

        var token = await Client().ExchangeSecurityKeyCodeAsync("the-code", "the-verifier", Redirect);

        Assert.Equal("jwt-token", token);
        var (request, _) = Assert.Single(_sent);
        Assert.Equal("/Authentication/key/token", request.RequestUri!.AbsolutePath);
        Assert.Equal("portal-client", request.Headers.GetValues("ClientId").Single());
        var body = BodyOf<KeySignInTokenRequest>();
        Assert.Equal(("the-code", "the-verifier", Redirect), (body.Code, body.CodeVerifier, body.RedirectUri));
    }

    [Fact]
    public async Task ARefusedOrMalformedExchangeIsNull()
    {
        _answer = _ => Json("\"The sign-in was not accepted.\"", HttpStatusCode.Unauthorized);
        Assert.Null(await Client().ExchangeSecurityKeyCodeAsync("c", "v", Redirect));

        _answer = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>proxy</html>") };
        Assert.Null(await Client().ExchangeSecurityKeyCodeAsync("c", "v", Redirect));

        _answer = _ => Json("\"\"");
        Assert.Null(await Client().ExchangeSecurityKeyCodeAsync("c", "v", Redirect));

        _answer = _ => throw new HttpRequestException("down");
        Assert.Null(await Client().ExchangeSecurityKeyCodeAsync("c", "v", Redirect));
    }

    [Fact]
    public async Task TheUserInfoIsReadWithTheNewToken()
    {
        _answer = _ => Json("""{"userAccount":"kreviewer","mustEnrolSecurityKey":false}""");

        var user = await Client().GetAuthenticatedUserInfoAsync("jwt-token");

        Assert.Equal("kreviewer", user!.UserAccount);
        var (request, _) = Assert.Single(_sent);
        Assert.Equal("/Authentication/AuthenticatedUserInfo", request.RequestUri!.AbsolutePath);
        Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
        Assert.Equal("jwt-token", request.Headers.Authorization.Parameter);
    }

    private sealed class Handler(PortalApiClientSecurityKeyTest test) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var body = request.Content == null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            test._sent.Add((request, body));
            return test._answer(request);
        }
    }
}
