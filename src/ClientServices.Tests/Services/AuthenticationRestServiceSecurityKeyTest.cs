using System.Net;
using System.Text.Json;
using System.Threading.Tasks;
using ClientServices;
using ClientServices.Interfaces;
using ClientServices.Services;
using ClientServices.Tests.Mock;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Model.Authentication;
using Model.Authentication.SecurityKeys;
using NSubstitute;
using RestSharp;
using Serilog;
using Xunit;

namespace ClientServices.Tests.Services;

/// <summary>
/// The desktop's half of the key sign-in and of the enrolment-code sign-in (S60, T439): what is sent to the anonymous
/// routes, that the code exchanges identify the approved client, how a session is stored, and each refusal's answer.
/// </summary>
[TestSubject(typeof(AuthenticationRestService))]
public class AuthenticationRestServiceSecurityKeyTest
{
    private const string Redirect = "http://127.0.0.1:50123/netrisk/key-callback?state=s";
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    private readonly StubRestBackend _backend = new();
    private readonly IMutableConfigurationService _configuration = Substitute.For<IMutableConfigurationService>();
    private readonly AuthenticationRestService _service;

    public AuthenticationRestServiceSecurityKeyTest()
    {
        EnsureServiceProviderAccessor();
        var environment = Substitute.For<IEnvironmentService>();
        environment.DeviceID.Returns("device-1");
        _service = new AuthenticationRestService(Substitute.For<IRegistrationService>(), _backend, _configuration,
            environment);
    }

    private static T Body<T>(RecordedRequest request) => JsonSerializer.Deserialize<T>(request.Body, Json)!;

    private void SessionInfo(bool mustEnrol = false) =>
        _backend.OnGet("/Authentication/AuthenticatedUserInfo", new AuthenticatedUserInfo
        {
            UserId = 7, UserAccount = "pat", SignInMethod = SignInMethod.SecurityKey, MustEnrolSecurityKey = mustEnrol
        });

    // ---------------------------------------------------------------- start

    [Fact]
    public async Task TestStartSendsTheChallengeAndTheRedirectAndReturnsTheCeremony()
    {
        _backend.OnPost("/Authentication/key/signin", new KeySignInStartResponse
        {
            RequestId = "r1", CeremonyUrl = "https://api.test/Authentication/key/page#r=r1", ExpiresInSeconds = 300
        });

        var started = await _service.StartSecurityKeySignInAsync("challenge", Redirect);

        Assert.Equal("https://api.test/Authentication/key/page#r=r1", started!.CeremonyUrl);
        var sent = Body<KeySignInStartRequest>(_backend.LastRequest);
        Assert.Equal(("challenge", Redirect), (sent.CodeChallenge, sent.RedirectUri));
        Assert.False(_service.IsAuthenticated);
    }

    [Fact]
    public async Task TestARefusedStartIsNull()
    {
        _backend.OnPost("/Authentication/key/signin", new { error = "invalid_parameter" }, HttpStatusCode.BadRequest);

        Assert.Null(await _service.StartSecurityKeySignInAsync("challenge", "http://evil.test/"));
    }

    [Fact]
    public async Task TestAStartThatNeverReachesTheServerIsNull()
    {
        _backend.OnTransportFailure(Method.Post, "/Authentication/key/signin");

        Assert.Null(await _service.StartSecurityKeySignInAsync("challenge", Redirect));
    }

    [Fact]
    public async Task TestAStartAnsweredWithoutACeremonyIsNull()
    {
        _backend.OnContent(Method.Post, "/Authentication/key/signin", "<html/>", "text/html");

        Assert.Null(await _service.StartSecurityKeySignInAsync("challenge", Redirect));
    }

    // ---------------------------------------------------------------- code exchange

    [Fact]
    public async Task TestCompleteExchangesTheCodeAsTheApprovedClientAndStoresTheSession()
    {
        _backend.OnPost("/Authentication/key/token", "\"jwt-token\"");
        SessionInfo();

        var result = await _service.CompleteSecurityKeySignInAsync("the-code", "the-verifier", Redirect);

        Assert.Equal(0, result);
        var exchange = _backend.Requests[0];
        Assert.Equal("/Authentication/key/token", exchange.Path);
        Assert.Equal("device-1", exchange.Headers["ClientId"]);
        var sent = Body<KeySignInTokenRequest>(exchange);
        Assert.Equal(("the-code", "the-verifier", Redirect), (sent.Code, sent.CodeVerifier, sent.RedirectUri));

        Assert.True(_service.IsAuthenticated);
        Assert.Equal(AuthenticationType.JWT, _service.AuthenticationCredential.AuthenticationType);
        Assert.Equal("jwt-token", _service.AuthenticationCredential.JWTToken);
        _configuration.Received(1).SetConfigurationValue("AuthToken", "jwt-token");
        _configuration.Received(1).SetConfigurationValue("IsAuthenticate", "true");
        Assert.Equal(SignInMethod.SecurityKey, _service.AuthenticatedUserInfo!.SignInMethod);
    }

    [Fact]
    public async Task TestARefusedCodeIsOneAndStoresNothing()
    {
        _backend.OnPost("/Authentication/key/token", "\"The sign-in was not accepted.\"", HttpStatusCode.Unauthorized);

        Assert.Equal(1, await _service.CompleteSecurityKeySignInAsync("c", "v", Redirect));
        Assert.False(_service.IsAuthenticated);
        _configuration.DidNotReceive().SetConfigurationValue("AuthToken", Arg.Any<string>());
    }

    [Fact]
    public async Task TestAServerErrorOnTheExchangeIsMinusOne()
    {
        _backend.OnStatus(Method.Post, "/Authentication/key/token", HttpStatusCode.InternalServerError);

        Assert.Equal(-1, await _service.CompleteSecurityKeySignInAsync("c", "v", Redirect));
        Assert.False(_service.IsAuthenticated);
    }

    [Fact]
    public async Task TestAnExchangeThatNeverReachesTheServerIsMinusOne()
    {
        _backend.OnTransportFailure(Method.Post, "/Authentication/key/token");

        Assert.Equal(-1, await _service.CompleteSecurityKeySignInAsync("c", "v", Redirect));
    }

    [Fact]
    public async Task TestAnExchangeAnsweredWithAPageIsNotASession()
    {
        _backend.OnContent(Method.Post, "/Authentication/key/token", "<html>proxy</html>", "text/html");

        Assert.Equal(-1, await _service.CompleteSecurityKeySignInAsync("c", "v", Redirect));
        Assert.False(_service.IsAuthenticated);
    }

    [Fact]
    public async Task TestAnExchangeAnsweredWithAnEmptyTokenIsNotASession()
    {
        _backend.OnPost("/Authentication/key/token", "\"\"");

        Assert.Equal(-1, await _service.CompleteSecurityKeySignInAsync("c", "v", Redirect));
        Assert.False(_service.IsAuthenticated);
    }

    // ---------------------------------------------------------------- enrolment code

    [Fact]
    public async Task TestAnEnrolmentCodeOpensASessionThatMustEnrol()
    {
        _backend.OnPost("/Authentication/key/enrolment-code", "\"enrolment-jwt\"");
        SessionInfo(mustEnrol: true);

        var result = await _service.SignInWithEnrolmentCodeAsync("pat", "ABCD-EFGH");

        Assert.Equal(0, result);
        var exchange = _backend.Requests[0];
        Assert.Equal("device-1", exchange.Headers["ClientId"]);
        var sent = Body<EnrolmentCodeSignInRequest>(exchange);
        Assert.Equal(("pat", "ABCD-EFGH"), (sent.Login, sent.Code));
        Assert.True(_service.AuthenticatedUserInfo!.MustEnrolSecurityKey);
    }

    [Fact]
    public async Task TestARefusedEnrolmentCodeIsOne()
    {
        _backend.OnPost("/Authentication/key/enrolment-code", "\"The sign-in was not accepted.\"",
            HttpStatusCode.Unauthorized);

        Assert.Equal(1, await _service.SignInWithEnrolmentCodeAsync("pat", "wrong"));
        Assert.False(_service.IsAuthenticated);
    }

    // ---------------------------------------------------------------- sign-out

    [Fact]
    public async Task TestSignOutRevokesTheSessionOnTheServerAndDropsItHere()
    {
        _backend.OnPost("/Sessions/Logout", "");
        _service.IsAuthenticated = true;
        _service.AuthenticationCredential = new AuthenticationCredential
        {
            AuthenticationType = AuthenticationType.JWT, JWTToken = "jwt"
        };

        await _service.SignOutAsync();

        Assert.True(_backend.Sent(Method.Post, "/Sessions/Logout"));
        Assert.False(_service.IsAuthenticated);
        Assert.Null(_service.AuthenticationCredential.JWTToken);
        _configuration.Received().RemoveConfigurationValue("AuthToken");
    }

    [Fact]
    public async Task TestSignOutStillDropsTheSessionWhenTheServerRefuses()
    {
        _backend.OnStatus(Method.Post, "/Sessions/Logout", HttpStatusCode.InternalServerError);
        _service.IsAuthenticated = true;
        _service.AuthenticationCredential = new AuthenticationCredential
        {
            AuthenticationType = AuthenticationType.JWT, JWTToken = "jwt"
        };

        await _service.SignOutAsync();

        Assert.False(_service.IsAuthenticated);
        Assert.Null(_service.AuthenticationCredential.JWTToken);
    }

    [Fact]
    public async Task TestSignOutWithoutASessionCallsNothing()
    {
        await _service.SignOutAsync();

        Assert.Empty(_backend.Requests);
        Assert.False(_service.IsAuthenticated);
    }

    // ---------------------------------------------------------------- stored session (T440)

    private void StoredSession()
    {
        var token = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().WriteToken(
            new System.IdentityModel.Tokens.Jwt.JwtSecurityToken(expires: System.DateTime.UtcNow.AddHours(1)));
        _configuration.GetConfigurationValueAsync("IsAuthenticate").Returns("true");
        _configuration.GetConfigurationValueAsync("AuthToken").Returns(token);
        _configuration.GetConfigurationValue("IsAuthenticate").Returns("true");
        _configuration.GetConfigurationValue("AuthToken").Returns(token);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TestAStoredSessionThatMustEnrolIsResumedWithoutOpeningTheApplication(bool async)
    {
        StoredSession();
        SessionInfo(mustEnrol: true);
        var announced = 0;
        _service.AuthenticationSucceeded += (_, _) => announced++;

        Assert.True(async ? await _service.TryAuthenticateAsync() : _service.TryAuthenticate());

        Assert.Equal(0, announced);
        Assert.True(_service.AuthenticatedUserInfo!.MustEnrolSecurityKey);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TestAStoredSessionThatNeedNotEnrolIsAnnounced(bool async)
    {
        StoredSession();
        SessionInfo(mustEnrol: false);
        var announced = 0;
        _service.AuthenticationSucceeded += (_, _) => announced++;

        Assert.True(async ? await _service.TryAuthenticateAsync() : _service.TryAuthenticate());

        Assert.Equal(1, announced);
    }

    // ---------------------------------------------------------------- T495: the SAML sign-in and its second factor

    private const string SamlToken = "/Authentication/AppSAMLToken";

    /// <summary>[R] A 202 is the key step, not a session: nothing is stored and nothing is announced.</summary>
    [Fact]
    public async Task TestASamlAnswerAskingForTheKeyCarriesTheTicketAndStoresNoSession()
    {
        _backend.OnGet(SamlToken, new FederatedSecondFactorChallenge { Ticket = "the-ticket", ExpiresInSeconds = 120 },
            HttpStatusCode.Accepted);
        var announced = 0;
        _service.AuthenticationSucceeded += (_, _) => announced++;

        var poll = await _service.PollSamlSignInAsync("request-1");

        Assert.Equal(SamlSignInState.SecondFactorRequired, poll.State);
        Assert.Equal("the-ticket", poll.SecondFactorTicket);
        Assert.False(_service.IsAuthenticated);
        Assert.Equal(0, announced);
        _configuration.DidNotReceive().SetConfigurationValue("AuthToken", Arg.Any<string>());
        Assert.Equal("device-1", _backend.LastRequest.Headers["ClientId"]);
        Assert.Contains("requestId=request-1", _backend.LastRequest.Query);
    }

    [Fact]
    public async Task TestASamlTokenIsStoredButNotAnnouncedByThePoll()
    {
        _backend.OnGet(SamlToken, "\"saml-jwt\"");
        SessionInfo();
        var announced = 0;
        _service.AuthenticationSucceeded += (_, _) => announced++;

        var poll = await _service.PollSamlSignInAsync("request-1");

        Assert.Equal(SamlSignInState.SignedIn, poll.State);
        Assert.True(_service.IsAuthenticated);
        Assert.Equal("saml-jwt", _service.AuthenticationCredential.JWTToken);
        // The login window announces it, and only for a session that need not enrol.
        Assert.Equal(0, announced);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task TestAnUnapprovedSamlRequestIsStillPending(HttpStatusCode status)
    {
        _backend.OnGet(SamlToken, "\"Not accepted\"", status);

        Assert.Equal(SamlSignInState.Pending, (await _service.PollSamlSignInAsync("request-1")).State);
        Assert.False(_service.IsAuthenticated);
    }

    [Fact]
    public async Task TestAKeyStepWithoutATicketFails()
    {
        _backend.OnGet(SamlToken, new FederatedSecondFactorChallenge(), HttpStatusCode.Accepted);

        Assert.Equal(SamlSignInState.Failed, (await _service.PollSamlSignInAsync("request-1")).State);
    }

    [Fact]
    public async Task TestTheSecondFactorStartSendsTheTicket()
    {
        _backend.OnPost("/Authentication/key/signin", new KeySignInStartResponse
        {
            RequestId = "r2", CeremonyUrl = "https://api.test/Authentication/key/page#r=r2", ExpiresInSeconds = 300
        });

        var started = await _service.StartSecurityKeySecondFactorAsync("challenge", Redirect, "the-ticket");

        Assert.Equal("r2", started!.RequestId);
        var sent = Body<KeySignInStartRequest>(_backend.LastRequest);
        Assert.Equal(("challenge", Redirect, "the-ticket"), (sent.CodeChallenge, sent.RedirectUri, sent.SecondFactorTicket));
    }

    private static readonly object AccessorGate = new();

    /// <summary><c>ServiceBase</c> reads its logger from the process-wide accessor at construction.</summary>
    private static void EnsureServiceProviderAccessor()
    {
        lock (AccessorGate)
        {
            if (ServiceProviderAccessor.Provider != null) return;

            var services = new ServiceCollection();
            services.AddSingleton<ILogger>(new LoggerConfiguration().CreateLogger());
            ServiceProviderAccessor.Provider = services.BuildServiceProvider();
        }
    }
}
