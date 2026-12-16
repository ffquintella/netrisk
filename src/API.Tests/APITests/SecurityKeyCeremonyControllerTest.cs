using System;
using System.Collections.Generic;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using API.Controllers;
using API.Middleware;
using API.Security;
using API.Tests.Mock;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Model.Authentication.SecurityKeys;
using Model.Authentication.WebAuthn;
using NSubstitute;
using ServerServices.Auth;
using ServerServices.Interfaces;
using ServerServices.Services;
using Tools.Security;
using Xunit;

namespace API.Tests.APITests;

/// <summary>
/// S60 T432, T433, T437 over HTTP: the key sign-in's start (400 before any ceremony for a bad challenge or redirect),
/// the code and enrolment-code exchanges (approved clients only, one uniform 401), and the ceremony page (served by the
/// API, no inline script or style, its own strict CSP with frame-ancestors 'none', en and pt). The page's behaviour in
/// a browser with a real key is NOT observed here: these tests read the documents the API serves.
/// </summary>
[TestSubject(typeof(SecurityKeyCeremonyController))]
public class SecurityKeyCeremonyControllerTest : BaseControllerTest
{
    private const string ClientId = "desktop-1", PendingClientId = "desktop-2";
    private const string Origin = "https://netrisk.example";

    private readonly InMemoryDalService _dal = new(Guid.NewGuid().ToString());
    private readonly ISecurityKeyAccountService _accounts = MockedSecurityKeyAccountService.Create();
    private readonly IKeySignInService _signIn = MockedKeySignInService.Create();
    private readonly IEnrolmentTicketService _tickets = MockedEnrolmentTicketService.Create();

    public SecurityKeyCeremonyControllerTest()
    {
        using var db = _dal.GetContext();
        db.ClientRegistrations.AddRange(
            new ClientRegistration
            {
                Id = 1, ExternalId = ClientId, Name = "Desktop", Status = "approved", Hostname = "h", LoggedAccount = "l"
            },
            new ClientRegistration
            {
                Id = 2, ExternalId = PendingClientId, Name = "Desktop 2", Status = "requested", Hostname = "h",
                LoggedAccount = "l"
            });
        db.SaveChanges();
    }

    private SecurityKeyCeremonyController Controller(string? clientId = ClientId, string? acceptLanguage = null)
    {
        var environment = Substitute.For<IEnvironmentService>();
        environment.ServerSecretToken.Returns(Convert.ToBase64String(Enumerable.Repeat((byte)7, 32).ToArray()));

        var controller = ResolveController<SecurityKeyCeremonyController>(s =>
        {
            s.AddSingleton<IDalService>(_dal);
            s.AddSingleton(_accounts);
            s.AddSingleton(_signIn);
            s.AddSingleton(_tickets);
            s.AddSingleton(environment);
            s.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["authentication:webauthn:origins"] = Origin }).Build());
            s.AddSingleton<ILogger<SecurityKeyCeremonyController>>(NullLogger<SecurityKeyCeremonyController>.Instance);
        });

        var http = new DefaultHttpContext();
        http.Connection.RemoteIpAddress = System.Net.IPAddress.Parse("10.4.4.4");
        if (clientId != null) http.Request.Headers[ApprovedClients.HeaderName] = clientId;
        if (acceptLanguage != null) http.Request.Headers.AcceptLanguage = acceptLanguage;
        controller.ControllerContext = new ControllerContext { HttpContext = http };
        return controller;
    }

    private static string Challenge() => KeySignInPkce.ChallengeFor(KeySignInPkce.CreateVerifier());

    // --- start -------------------------------------------------------------------------------------------------------

    [Fact]
    public void AStartedSignInPointsAtThePageWithTheRequestInTheFragment()
    {
        var result = Controller().StartSignIn(new KeySignInStartRequest
        {
            CodeChallenge = Challenge(), RedirectUri = "http://127.0.0.1:50123/cb"
        });

        var started = Assert.IsType<KeySignInStartResponse>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal("request-1", started.RequestId);
        Assert.Equal(Origin + "/Authentication/key/page#mode=signin&request=request-1", started.CeremonyUrl);
        Assert.Equal(300, started.ExpiresInSeconds);
    }

    [Theory]
    [InlineData("not-a-challenge", "http://127.0.0.1:50123/cb", "codeChallenge")]
    [InlineData(null, "http://127.0.0.1:50123/cb", "codeChallenge")]
    [InlineData("valid", "https://evil.example/cb", "redirectUri")]
    public void ABadStartIsA400(string? challenge, string redirect, string parameter)
    {
        var result = Controller().StartSignIn(new KeySignInStartRequest
        {
            CodeChallenge = challenge == "valid" ? Challenge() : challenge, RedirectUri = redirect
        });

        var bad = Assert.IsType<BadRequestObjectResult>(result.Result);
        Assert.Contains(parameter, System.Text.Json.JsonSerializer.Serialize(bad.Value));
    }

    /// <summary>
    /// [R] Review finding 4: a start refused for capacity is a 429 with Retry-After, the rate limiter's answer, and the
    /// service is told the caller's address so it can keep one address to its share.
    /// </summary>
    [Fact]
    public void AStartOverCapacityIsA429LikeTheRateLimiter()
    {
        var controller = Controller();
        _signIn.Start(Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>())
            .Returns(_ => throw new KeySignInCapacityException());

        var result = controller.StartSignIn(new KeySignInStartRequest
        {
            CodeChallenge = Challenge(), RedirectUri = "http://127.0.0.1:50123/cb"
        });

        Assert.Equal(StatusCodes.Status429TooManyRequests, Assert.IsAssignableFrom<Microsoft.AspNetCore.Mvc.Infrastructure.IStatusCodeActionResult>(result.Result).StatusCode);
        Assert.Equal("60", controller.Response.Headers.RetryAfter.ToString());
        _signIn.Received(1).Start(Arg.Any<string?>(), "http://127.0.0.1:50123/cb", "10.4.4.4");
    }

    // --- T495: the second factor of a SAML sign-in -------------------------------------------------------------------

    [Fact]
    public void ATicketStartsTheBoundSecondFactorAndNeverTheUsernamelessSignIn()
    {
        var result = Controller().StartSignIn(new KeySignInStartRequest
        {
            CodeChallenge = Challenge(), RedirectUri = "http://127.0.0.1:50123/cb",
            SecondFactorTicket = MockedKeySignInService.ValidSecondFactorTicket
        });

        var started = Assert.IsType<KeySignInStartResponse>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(Origin + "/Authentication/key/page#mode=signin&request=request-2", started.CeremonyUrl);
        _signIn.Received(1).StartSecondFactor(Arg.Any<string?>(), "http://127.0.0.1:50123/cb",
            MockedKeySignInService.ValidSecondFactorTicket, Arg.Any<string?>());
        _signIn.DidNotReceiveWithAnyArgs().Start(default, default, default);
    }

    [Fact]
    public void AnUnknownOrSpentTicketIsA400()
    {
        var result = Controller().StartSignIn(new KeySignInStartRequest
        {
            CodeChallenge = Challenge(), RedirectUri = "http://127.0.0.1:50123/cb", SecondFactorTicket = "spent"
        });

        var bad = Assert.IsType<BadRequestObjectResult>(result.Result);
        Assert.Contains("secondFactorTicket", System.Text.Json.JsonSerializer.Serialize(bad.Value));
    }

    /// <summary>The exchange is told which registration asked, so a second-factor code goes only to its own client.</summary>
    [Fact]
    public async Task TheExchangeIsToldWhichClientAsked()
    {
        await Controller().Token(new KeySignInTokenRequest
        {
            Code = MockedKeySignInService.ValidCode, CodeVerifier = "v", RedirectUri = "http://127.0.0.1:50123/cb"
        });

        await _signIn.Received(1).ExchangeAsync(MockedKeySignInService.ValidCode, "v", "http://127.0.0.1:50123/cb",
            Arg.Any<string?>(), ClientId, Arg.Any<CancellationToken>());
    }

    // --- the code exchange -------------------------------------------------------------------------------------------

    [Fact]
    public async Task AValidCodeFromAnApprovedClientBecomesASessionJwt()
    {
        var result = await Controller().Token(new KeySignInTokenRequest
        {
            Code = MockedKeySignInService.ValidCode, CodeVerifier = "v", RedirectUri = "http://127.0.0.1:50123/cb"
        });

        var token = Assert.IsType<string>(Assert.IsType<OkObjectResult>(result.Result).Value);
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(token);
        Assert.Equal("alice", jwt.Claims.First(c => c.Type == "unique_name" || c.Type.EndsWith("/name")).Value);
        Assert.False(string.IsNullOrEmpty(jwt.Id));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("unknown-client")]
    [InlineData(PendingClientId)]
    public async Task OnlyAnApprovedClientMayExchangeACode(string? clientId)
    {
        var result = await Controller(clientId).Token(new KeySignInTokenRequest
        {
            Code = MockedKeySignInService.ValidCode, CodeVerifier = "v", RedirectUri = "http://127.0.0.1:50123/cb"
        });

        Assert.Equal("Invalid Client", Assert.IsType<UnauthorizedObjectResult>(result.Result).Value);
        // Checked before the code is touched, so a refused client cannot burn someone's code.
        await _signIn.DidNotReceiveWithAnyArgs().ExchangeAsync(default, default, default, default, default);
    }

    [Fact]
    public async Task ARefusedExchangeIsTheUniformAnswer()
    {
        var result = await Controller().Token(new KeySignInTokenRequest { Code = "wrong", CodeVerifier = "v" });

        Assert.Equal(SecurityKeyCeremonyController.UniformRefusal,
            Assert.IsType<UnauthorizedObjectResult>(result.Result).Value);
    }

    // --- the native sign-in (T446) ------------------------------------------------------------------------------------

    [Fact]
    public async Task ANativeStartAnswersTheOptionsAndIsBoundToTheClientThatAsked()
    {
        var challenge = Challenge();
        var result = await Controller().StartNativeSignIn(new NativeKeySignInStartRequest { CodeChallenge = challenge });

        var started = Assert.IsType<NativeKeySignInStartResponse>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal("request-3", started.RequestId);
        Assert.Equal(MockedKeySignInService.NativeOptions, started.OptionsJson);
        await _signIn.Received(1).StartNativeAsync(challenge, null, ClientId, "10.4.4.4", Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("unknown-client")]
    [InlineData(PendingClientId)]
    public async Task OnlyAnApprovedClientMayStartOrFinishANativeSignIn(string? clientId)
    {
        var start = await Controller(clientId).StartNativeSignIn(new NativeKeySignInStartRequest
        {
            CodeChallenge = Challenge()
        });
        var assert = await Controller(clientId).NativeSignInAssert(new NativeKeySignInAssertRequest
        {
            RequestId = "request-3", Assertion = MockedKeySignInService.ValidAssertion, CodeVerifier = "v"
        });

        Assert.Equal("Invalid Client", Assert.IsType<UnauthorizedObjectResult>(start.Result).Value);
        Assert.Equal("Invalid Client", Assert.IsType<UnauthorizedObjectResult>(assert.Result).Value);
        await _signIn.DidNotReceiveWithAnyArgs().StartNativeAsync(default, default, default, default, default);
        await _signIn.DidNotReceiveWithAnyArgs().AssertNativeAsync(default, default, default, default, default, default);
    }

    [Theory]
    [InlineData("plain", null, "codeChallenge")]
    [InlineData(null, "spent-ticket", "secondFactorTicket")]
    public async Task ABadNativeStartIsA400(string? challenge, string? ticket, string parameter)
    {
        var result = await Controller().StartNativeSignIn(new NativeKeySignInStartRequest
        {
            CodeChallenge = challenge ?? Challenge(), SecondFactorTicket = ticket
        });

        var bad = Assert.IsType<BadRequestObjectResult>(result.Result);
        Assert.Contains(parameter, System.Text.Json.JsonSerializer.Serialize(bad.Value));
    }

    [Fact]
    public async Task AThrottledNativeStartIsTheUniformAnswer()
    {
        _signIn.StartNativeAsync(Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(),
            Arg.Any<CancellationToken>()).Returns(Task.FromResult<KeyNativeSignInStart?>(null));

        var result = await Controller().StartNativeSignIn(new NativeKeySignInStartRequest { CodeChallenge = Challenge() });

        Assert.Equal(SecurityKeyCeremonyController.UniformRefusal,
            Assert.IsType<UnauthorizedObjectResult>(result.Result).Value);
    }

    [Fact]
    public async Task AValidNativeAssertionBecomesASessionJwtAndTheServiceIsToldWhichClientAsked()
    {
        var result = await Controller().NativeSignInAssert(new NativeKeySignInAssertRequest
        {
            RequestId = "request-3", Assertion = MockedKeySignInService.ValidAssertion, CodeVerifier = "the-verifier"
        });

        var token = Assert.IsType<string>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal("alice",
            new JwtSecurityTokenHandler().ReadJwtToken(token).Claims
                .First(c => c.Type == "unique_name" || c.Type.EndsWith("/name")).Value);
        await _signIn.Received(1).AssertNativeAsync("request-3", MockedKeySignInService.ValidAssertion, "the-verifier",
            ClientId, "10.4.4.4", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ARefusedNativeAssertionIsTheUniformAnswer()
    {
        var result = await Controller().NativeSignInAssert(new NativeKeySignInAssertRequest
        {
            RequestId = "request-3", Assertion = "{}", CodeVerifier = "v"
        });

        Assert.Equal(SecurityKeyCeremonyController.UniformRefusal,
            Assert.IsType<UnauthorizedObjectResult>(result.Result).Value);
    }

    /// <summary>The desktop reads the ticket step through its own contract; the two shapes must not drift apart.</summary>
    [Fact]
    public void ThePageStepAndTheDesktopStepHaveTheSameShape()
    {
        static string[] Names(Type type) =>
            type.GetProperties().Select(p => $"{p.Name}:{p.PropertyType.Name}").OrderBy(n => n, StringComparer.Ordinal)
                .ToArray();

        Assert.Equal(Names(typeof(KeyPageTicketStep)), Names(typeof(SecurityKeyTicketStep)));
    }

    // --- the enrolment-code exchange ---------------------------------------------------------------------------------

    [Fact]
    public async Task AnEnrolmentCodeBecomesASessionWhoseJtiIsRemembered()
    {
        var result = await Controller().RedeemEnrolmentCode(new EnrolmentCodeSignInRequest
        {
            Login = "alice", Code = MockedKeySignInService.ValidEnrolmentCode
        });

        var token = Assert.IsType<string>(Assert.IsType<OkObjectResult>(result.Result).Value);
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(token);
        _accounts.Received(1).RecordEnrolmentCodeSession(MockedKeySignInService.KnownUser.Value,
            Arg.Is<RequesterSession>(s => s.Jti == jwt.Id));
    }

    [Fact]
    public async Task AWrongEnrolmentCodeIsTheUniformAnswerAndAnUnapprovedClientIsRefusedFirst()
    {
        var wrong = await Controller().RedeemEnrolmentCode(new EnrolmentCodeSignInRequest { Login = "alice", Code = "nope" });
        var unapproved = await Controller(PendingClientId).RedeemEnrolmentCode(new EnrolmentCodeSignInRequest
        {
            Login = "alice", Code = MockedKeySignInService.ValidEnrolmentCode
        });

        Assert.Equal(SecurityKeyCeremonyController.UniformRefusal, Assert.IsType<UnauthorizedObjectResult>(wrong.Result).Value);
        Assert.Equal("Invalid Client", Assert.IsType<UnauthorizedObjectResult>(unapproved.Result).Value);
        _accounts.DidNotReceiveWithAnyArgs().RecordEnrolmentCodeSession(default, default!);
    }

    // --- the ticket step ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task ATicketStepReachesThePageAsLowerCamelStrings()
    {
        _tickets.AdvanceAsync(Arg.Is<string?>("t"), Arg.Is<string?>(r => r == null), Arg.Any<string?>(),
                Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new EnrolmentTicketStep(EnrolmentTicketStage.Register, "Pat", "pat", "ada", true, "{}"));
        _tickets.AdvanceAsync(Arg.Is<string?>("t"), Arg.Is<string?>("r"), Arg.Any<string?>(), Arg.Any<string?>(),
                Arg.Any<CancellationToken>())
            .Returns(new EnrolmentTicketStep(EnrolmentTicketStage.Failed,
                Failure: SecurityKeyRegistrationFailure.BackupEligible));

        var register = Assert.IsType<KeyPageTicketStep>(Assert.IsType<OkObjectResult>(
            (await Controller().Ticket(new KeyPageTicketRequest { Ticket = "t" })).Result).Value);
        var failed = Assert.IsType<KeyPageTicketStep>(Assert.IsType<OkObjectResult>(
            (await Controller().Ticket(new KeyPageTicketRequest { Ticket = "t", Response = "r" })).Result).Value);

        Assert.Equal("register", register.Stage);
        Assert.Null(register.Failure);
        Assert.Equal("Pat", register.AccountName);
        Assert.True(register.OnBehalf);
        Assert.Equal("failed", failed.Stage);
        Assert.Equal("backupEligible", failed.Failure);
    }

    // --- the page ----------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(nameof(SecurityKeyCeremonyController.Page))]
    [InlineData(nameof(SecurityKeyCeremonyController.Script))]
    [InlineData(nameof(SecurityKeyCeremonyController.Style))]
    public void EveryPageDocumentCarriesThePagePolicy(string action)
    {
        var attribute = typeof(SecurityKeyCeremonyController).GetMethod(action)!
            .GetCustomAttribute<PageContentSecurityPolicyAttribute>();

        Assert.NotNull(attribute);
        Assert.Equal(SecurityKeyPage.ContentSecurityPolicy, attribute!.Policy);
    }

    [Fact]
    public void ThePagePolicyIsStrict()
    {
        var policy = SecurityKeyPage.ContentSecurityPolicy;

        Assert.Contains("default-src 'none'", policy);
        Assert.Contains("script-src 'self'", policy);
        Assert.Contains("style-src 'self'", policy);
        Assert.Contains("connect-src 'self'", policy);
        Assert.Contains("frame-ancestors 'none'", policy);
        Assert.Contains("form-action 'none'", policy);
        Assert.Contains("base-uri 'none'", policy);
        Assert.DoesNotContain("unsafe", policy);
        Assert.DoesNotContain("http", policy);
        Assert.DoesNotContain("*", policy);
    }

    [Fact]
    public void ThePageHasNoInlineScriptOrStyleAndNoThirdPartyResource()
    {
        var controller = Controller();
        var html = controller.Page().Content!;

        Assert.Equal("no-store", controller.Response.Headers.CacheControl.ToString());
        Assert.Equal(SecurityKeyPage.PermissionsPolicy, controller.Response.Headers["Permissions-Policy"].ToString());
        Assert.Single(Regex.Matches(html, "<script", RegexOptions.IgnoreCase));
        Assert.Contains("<script src=\"page.js\"></script>", html);
        Assert.Contains("<link rel=\"stylesheet\" href=\"page.css\">", html);
        Assert.DoesNotContain("<style", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch(new Regex(@"\sstyle\s*=", RegexOptions.IgnoreCase), html);
        Assert.DoesNotMatch(new Regex(@"\son[a-z]+\s*=", RegexOptions.IgnoreCase), html);
        Assert.DoesNotContain("http:", html);
        Assert.DoesNotContain("https:", html);
        Assert.DoesNotContain("//", html.Replace("<!doctype html>", string.Empty));
        Assert.Contains("<meta name=\"referrer\" content=\"no-referrer\">", html);
    }

    [Fact]
    public void TheScriptReadsTheFragmentAndClearsItWithoutWritingMarkup()
    {
        var script = Controller().Script();

        Assert.StartsWith("text/javascript", script.ContentType);
        Assert.Contains("window.location.hash", script.Content);
        Assert.Contains("history.replaceState", script.Content);
        Assert.Contains("credentials: 'omit'", script.Content);
        Assert.DoesNotContain("innerHTML", script.Content);
        Assert.DoesNotContain("outerHTML", script.Content);
        Assert.DoesNotContain("document.write", script.Content);
        Assert.DoesNotContain("eval(", script.Content);
        Assert.DoesNotContain("location.search", script.Content);
        Assert.DoesNotContain("localStorage", script.Content);
        Assert.DoesNotContain("http", script.Content);
    }

    [Fact]
    public void BothCeremoniesAskTheBrowserForAHardwareKeyRatherThanTheGenericPasskeyPicker()
    {
        // Sign-in uses an empty allowCredentials, so without the hint the browser lists every passkey provider
        // and can ignore the YubiKey that is plugged in.
        var script = Controller().Script().Content;

        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(script, @"o\.hints = \['security-key'\];").Count);
    }

    [Theory]
    [InlineData(null, "en", "NetRisk security key")]
    [InlineData("en-GB,en;q=0.8", "en", "NetRisk security key")]
    [InlineData("*, pt;q=0.5", "pt", "Chave de segurança NetRisk")]
    [InlineData("fr-FR", "en", "NetRisk security key")]
    [InlineData("pt-BR,pt;q=0.9,en;q=0.5", "pt", "Chave de segurança NetRisk")]
    public void ThePageSpeaksTheBrowsersLanguage(string? acceptLanguage, string language, string title)
    {
        var html = Controller(acceptLanguage: acceptLanguage).Page().Content!;

        Assert.Contains($"<html lang=\"{language}\">", html);
        Assert.Contains($"<title>{System.Net.WebUtility.HtmlEncode(title)}</title>", html);
    }

    [Fact]
    public void BothLanguagesCarryTheSameStrings()
    {
        var en = SecurityKeyPage.Strings("en");
        var pt = SecurityKeyPage.Strings("pt");

        Assert.Equal(en.Keys.OrderBy(k => k), pt.Keys.OrderBy(k => k));
        Assert.All(pt, entry => Assert.False(string.IsNullOrWhiteSpace(entry.Value), entry.Key));
        Assert.NotEqual(en["title"], pt["title"]);
    }

    // --- the sign-in screen offers the key only while the feature is on (T442) ----------------------------------------

    [Theory]
    [InlineData(null, true)]
    [InlineData("true", true)]
    [InlineData("false", false)]
    public void TheMethodListOffersTheKeyWhileTheFeatureIsOn(string? enabled, bool offered)
    {
        var controller = ResolveController<AuthenticationController>(s =>
        {
            s.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { [ServerServices.Security.SecurityKeyPolicy.EnabledKey] = enabled }).Build());
            s.AddSingleton<ILogger<AuthenticationController>>(NullLogger<AuthenticationController>.Instance);
            s.AddSingleton(Substitute.For<IEnvironmentService>());
            s.AddSingleton(Substitute.For<IRolesService>());
            s.AddSingleton(Substitute.For<Microsoft.Extensions.Caching.Memory.IMemoryCache>());
            s.AddSingleton(Substitute.For<IClientRegistrationService>());
            s.AddSingleton<IDalService>(_dal);
        });

        var methods = controller.GetAllAuthenticationMethods().Select(m => m.Type).ToList();

        Assert.Contains("Basic", methods);
        Assert.Equal(offered, methods.Contains("SecurityKey"));
    }

    // --- the middleware applies the page's policy, and only to the page ----------------------------------------------

    private sealed class StartingFeature : HttpResponseFeature
    {
        private readonly List<(Func<object, Task> Callback, object State)> _starting = [];

        public override void OnStarting(Func<object, Task> callback, object state) => _starting.Add((callback, state));

        public async Task StartAsync()
        {
            foreach (var (callback, state) in Enumerable.Reverse(_starting)) await callback(state);
        }
    }

    private static async Task<IHeaderDictionary> HeadersFor(params object[] endpointMetadata)
    {
        var feature = new StartingFeature();
        var http = new DefaultHttpContext();
        http.Features.Set<IHttpResponseFeature>(feature);
        http.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(endpointMetadata), "test"));

        var middleware = new SecurityHeadersMiddleware(_ => Task.CompletedTask,
            SecurityHeadersMiddleware.PolicyFrom(new ConfigurationBuilder().Build()));
        await middleware.InvokeAsync(http);
        await feature.StartAsync();

        return http.Response.Headers;
    }

    [Fact]
    public async Task TheMiddlewareGivesThePageItsOwnPolicyAndEverythingElseTheApis()
    {
        var page = await HeadersFor(new PageContentSecurityPolicyAttribute(SecurityKeyPage.ContentSecurityPolicy));
        var data = await HeadersFor();

        Assert.Equal(SecurityKeyPage.ContentSecurityPolicy, page.ContentSecurityPolicy.ToString());
        Assert.Equal(SecurityHeaderPolicy.ApiContentSecurityPolicy, data.ContentSecurityPolicy.ToString());
        Assert.Equal("no-referrer", page["Referrer-Policy"].ToString());
        Assert.Equal("nosniff", page["X-Content-Type-Options"].ToString());
    }
}
