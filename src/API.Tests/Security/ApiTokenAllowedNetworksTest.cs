using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Threading.Tasks;
using API.Security;
using API.Tests.Mock;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Model.Findings;
using NSubstitute;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using ServerServices.Findings;
using ServerServices.Interfaces;
using ServerServices.Security;
using ServerServices.Services;
using Xunit;

namespace API.Tests.Security;

/// <summary>
/// T596 (S77 D7, S82 N8): a token with allowed networks is refused — 401, the answer every other invalid token gets — from
/// any address outside them, before it is usable for anything and without its use being recorded. The address is the
/// connection's, exactly what <c>last_used_ip</c> records: a forwarded header counts only when the forwarded-headers
/// middleware (the framework's, configured by the operator) trusts the peer that sent it. No list, no change. Addresses
/// are from the documentation ranges; each token id is unique to its test, so the once-an-hour log state is not shared.
/// </summary>
[TestSubject(typeof(ApiTokenAuthenticationHandler))]
public class ApiTokenAllowedNetworksTest
{
    private const string PresentedToken = ApiToken.SecretPrefix + "0a1b2c3d4e5f6071_thesecretpart";
    private const int OwnerId = 10;

    private readonly InMemoryDalService _dal = new(Guid.NewGuid().ToString());
    private readonly IUsersService _usersService;
    private readonly IApiTokensService _tokensService = Substitute.For<IApiTokensService>();
    private readonly IApiTokenPolicySettings _policy = Substitute.For<IApiTokenPolicySettings>();
    private readonly List<LogEvent> _events = [];
    private readonly ILogger _log;

    public ApiTokenAllowedNetworksTest()
    {
        var permissions = Substitute.For<IPermissionsService>();
        permissions.GetUserPermissionsAsync(Arg.Any<User>()).Returns(new List<string> { "hosts" });
        _usersService = new UsersService(_dal, NullLoggerFactory.Instance, Substitute.For<IRolesService>(), permissions);
        _policy.GetAsync(Arg.Any<System.Threading.CancellationToken>()).Returns(ApiTokenPolicy.Default);
        _log = new LoggerConfiguration().MinimumLevel.Debug().WriteTo.Sink(new CollectingSink(_events)).CreateLogger();

        using var db = _dal.GetContext();
        var hosts = new Permission { Id = 1, Key = "hosts", Name = "hosts", Description = "hosts", Order = 1 };
        var owner = new User
        {
            Value = OwnerId, Enabled = true, Lockout = 0, Login = "integration", Name = "Integration",
            Email = "integration@example.invalid", Type = "local", Password = "secret"u8.ToArray()
        };
        owner.Permissions.Add(hosts);
        db.Permissions.Add(hosts);
        db.Users.Add(owner);
        db.SaveChanges();
    }

    /// <summary>A delegated token by default; <paramref name="legacy"/> for one issued before delegation.</summary>
    private void TokenIs(int id, string? allowedNetworks, bool legacy = false, int? rateLimit = null)
    {
        var token = new ApiToken
        {
            Id = id, KeyId = "0a1b2c3d4e5f6071", Name = "inventory sync", SecretHash = "h", UserId = OwnerId,
            Scopes = ApiTokenScopes.HostsRead, InheritsUserPermissions = legacy, AllowedNetworks = allowedNetworks,
            RateLimitPerMinute = rateLimit
        };
        if (!legacy) token.Permissions.Add(new ApiTokenPermission { Permission = new Permission { Key = "hosts", Name = "hosts" } });
        _tokensService.AuthenticateAsync(PresentedToken).Returns(token);
    }

    private ApiTokenAuthenticationHandler Handler()
    {
        var options = Substitute.For<IOptionsMonitor<AuthenticationSchemeOptions>>();
        options.Get(Arg.Any<string>()).Returns(new AuthenticationSchemeOptions());
        return new ApiTokenAuthenticationHandler(options, NullLoggerFactory.Instance, UrlEncoder.Default, _tokensService,
            _usersService, new PrincipalResolver(_dal, new PrincipalCache(TimeSpan.FromSeconds(30))), _dal, _policy, _log);
    }

    private async Task<AuthenticateResult> AuthenticateFrom(string? remote)
    {
        var handler = Handler();
        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = "Bearer " + PresentedToken;
        context.Connection.RemoteIpAddress = remote is null ? null : IPAddress.Parse(remote);

        await handler.InitializeAsync(
            new AuthenticationScheme(ApiTokenAuthenticationHandler.SchemeName, null, typeof(ApiTokenAuthenticationHandler)),
            context);
        return await handler.AuthenticateAsync();
    }

    private async Task AssertRefused(string? remote)
    {
        var result = await AuthenticateFrom(remote);
        Assert.False(result.Succeeded);
        Assert.Equal("Invalid API token", result.Failure?.Message);
    }

    private async Task AssertAccepted(string? remote)
    {
        var result = await AuthenticateFrom(remote);
        Assert.True(result.Succeeded, result.Failure?.Message);
    }

    private IEnumerable<LogEvent> Warnings => _events.Where(e => e.Level == LogEventLevel.Warning);

    // --- the decision ------------------------------------------------------------------------------------------------

    /// <summary>[R] Inside the list the token works and its use is recorded with the address, as before.</summary>
    [Theory]
    [InlineData("192.0.2.0/24", "192.0.2.10")]
    [InlineData("192.0.2.0/24", "192.0.2.255")]
    [InlineData("198.51.100.7/32", "198.51.100.7")]
    [InlineData("2001:db8::/32", "2001:db8:aa::5")]
    [InlineData("2001:db8::5/128", "2001:db8::5")]
    [InlineData("192.0.2.0/24,2001:db8::/32", "2001:db8::1")]
    public async Task TestAnAddressInsideTheListIsAccepted(string networks, string remote)
    {
        TokenIs(9001, networks);

        await AssertAccepted(remote);

        await _tokensService.Received(1).TouchAsync(9001, Arg.Any<DateTime>(), remote);
    }

    /// <summary>
    /// [R] Outside the list the token is refused with the answer any invalid token gets, and the refusal is not a use:
    /// <c>last_used_at</c> and <c>last_used_ip</c> are not written.
    /// </summary>
    [Theory]
    [InlineData("192.0.2.0/24", "192.0.3.1")]
    [InlineData("192.0.2.0/24", "198.51.100.7")]
    [InlineData("198.51.100.7/32", "198.51.100.8")]
    [InlineData("2001:db8::/32", "2001:db9::1")]
    [InlineData("2001:db8::5/128", "2001:db8::6")]
    [InlineData("192.0.2.0/24", "2001:db8::1")]
    [InlineData("2001:db8::/32", "192.0.2.10")]
    public async Task TestAnAddressOutsideTheListIsRefusedAndNotRecordedAsAUse(string networks, string remote)
    {
        TokenIs(9002, networks);

        await AssertRefused(remote);

        await _tokensService.DidNotReceiveWithAnyArgs().TouchAsync(default, default);
    }

    /// <summary>[R] A dual-stack listener sees an IPv4 client as an IPv4-mapped IPv6 address; it is matched as IPv4.</summary>
    [Fact]
    public async Task TestAnIPv4MappedAddressIsMatchedAsIPv4()
    {
        TokenIs(9003, "192.0.2.0/24");

        await AssertAccepted("::ffff:192.0.2.10");
        await AssertRefused("::ffff:198.51.100.7");
    }

    /// <summary>[R] With a list, a request whose address is unknown is refused: the list cannot be checked.</summary>
    [Fact]
    public async Task TestAnUnknownAddressIsRefusedWhenThereIsAList()
    {
        TokenIs(9004, "192.0.2.0/24");

        await AssertRefused(null);
    }

    /// <summary>
    /// No list is no restriction: a legacy token and a delegated one work from anywhere, an unknown address included,
    /// exactly as before version 142.
    /// </summary>
    [Theory]
    [InlineData(true, "198.51.100.7")]
    [InlineData(false, "198.51.100.7")]
    [InlineData(true, "2001:db8::1")]
    [InlineData(false, null)]
    public async Task TestATokenWithoutAListIsUnchanged(bool legacy, string? remote)
    {
        TokenIs(9005, null, legacy);

        await AssertAccepted(remote);
    }

    /// <summary>[R] A stored list that does not parse refuses the token (fail closed) and says so in the log.</summary>
    [Fact]
    public async Task TestAStoredListThatDoesNotParseRefusesTheToken()
    {
        TokenIs(9006, "192.0.2.0/24,app.example.com");

        await AssertRefused("192.0.2.10");

        Assert.Contains(_events, e => e.Level == LogEventLevel.Error && e.RenderMessage().Contains("0a1b2c3d4e5f6071"));
    }

    // --- the log -----------------------------------------------------------------------------------------------------

    /// <summary>
    /// [R] A refusal is logged as a Warning naming the token's id and key id and the offending address — a valid secret
    /// presented from outside the list is a sign the token leaked — once per token and hour, never the secret or the list.
    /// </summary>
    [Fact]
    public async Task TestARefusalIsLoggedOncePerTokenAndHourWithoutTheSecretOrTheList()
    {
        TokenIs(9007, "192.0.2.0/24");

        await AssertRefused("198.51.100.7");
        await AssertRefused("198.51.100.8");

        var warning = Assert.Single(Warnings);
        var text = warning.RenderMessage();
        Assert.Contains("9007", text);
        Assert.Contains("0a1b2c3d4e5f6071", text);
        Assert.Contains("198.51.100.7", text);
        Assert.DoesNotContain("thesecretpart", text);
        Assert.DoesNotContain("192.0.2.0", text);
    }

    [Fact]
    public void TestTheRefusalLogIsOncePerTokenPerHour()
    {
        var start = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);

        Assert.True(ApiTokenNetworkRefusals.ShouldLog(9101, start));
        Assert.False(ApiTokenNetworkRefusals.ShouldLog(9101, start.AddMinutes(59)));
        Assert.True(ApiTokenNetworkRefusals.ShouldLog(9102, start.AddMinutes(59)));
        Assert.True(ApiTokenNetworkRefusals.ShouldLog(9101, start.AddHours(1)));
    }

    // --- through a pipeline ------------------------------------------------------------------------------------------

    /// <summary>
    /// Authentication, the token rate limiter (as <c>Program.cs</c> orders them) and a terminal that challenges an
    /// unauthenticated request. <paramref name="forwarded"/>, when given, puts the framework's forwarded-headers middleware
    /// first, as <c>ASPNETCORE_FORWARDEDHEADERS_ENABLED</c> or an operator's own configuration would.
    /// </summary>
    private (RequestDelegate Run, IServiceProvider Services) Pipeline(ForwardedHeadersOptions? forwarded = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(_tokensService);
        services.AddSingleton(_usersService);
        services.AddSingleton<IPrincipalResolver>(new PrincipalResolver(_dal, new PrincipalCache(TimeSpan.FromSeconds(30))));
        services.AddSingleton<IDalService>(_dal);
        services.AddSingleton(_policy);
        services.AddSingleton(_log);
        services.AddSingleton<ApiTokenRateLimiter>();
        services.AddAuthentication(ApiTokenAuthenticationHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, ApiTokenAuthenticationHandler>(ApiTokenAuthenticationHandler.SchemeName,
                _ => { });

        var provider = services.BuildServiceProvider();
        var app = new ApplicationBuilder(provider);
        if (forwarded is not null) app.UseForwardedHeaders(forwarded);
        app.UseAuthentication();
        app.UseMiddleware<ApiTokenRateLimitMiddleware>();
        app.Run(async http =>
        {
            if (http.User.Identity?.IsAuthenticated != true)
            {
                await http.ChallengeAsync(ApiTokenAuthenticationHandler.SchemeName);
                return;
            }

            http.Response.StatusCode = StatusCodes.Status200OK;
        });
        return (app.Build(), provider);
    }

    private static async Task<HttpContext> Send((RequestDelegate Run, IServiceProvider Services) pipeline, string peer,
        string? forwardedFor = null)
    {
        using var scope = pipeline.Services.CreateScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Method = "GET";
        http.Request.Path = "/Systemic/v1/Hosts";
        http.Request.Headers.Authorization = "Bearer " + PresentedToken;
        if (forwardedFor is not null) http.Request.Headers["X-Forwarded-For"] = forwardedFor;
        http.Connection.RemoteIpAddress = IPAddress.Parse(peer);
        http.Response.Body = new MemoryStream();

        await pipeline.Run(http);
        return http;
    }

    private static string Body(HttpContext http) => Encoding.UTF8.GetString(((MemoryStream)http.Response.Body).ToArray());

    /// <summary>
    /// [R] A spoofed <c>X-Forwarded-For</c> naming an allowed address does not widen access: the API configures no
    /// forwarded-header handling, and the framework's middleware with its defaults trusts only loopback proxies.
    /// </summary>
    [Fact]
    public async Task TestASpoofedForwardedForFromAnUntrustedPeerIsIgnored()
    {
        TokenIs(9201, "192.0.2.0/24");

        var asConfigured = await Send(Pipeline(), "198.51.100.7", "192.0.2.10");
        Assert.Equal(StatusCodes.Status401Unauthorized, asConfigured.Response.StatusCode);

        var defaults = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor };
        var untrusted = await Send(Pipeline(defaults), "198.51.100.7", "192.0.2.10");
        Assert.Equal(StatusCodes.Status401Unauthorized, untrusted.Response.StatusCode);

        await _tokensService.DidNotReceiveWithAnyArgs().TouchAsync(default, default);
    }

    /// <summary>
    /// [R] Behind a proxy the operator trusts, the forwarded client address is the one checked — and the one recorded —
    /// because the framework's middleware has already made it the connection's.
    /// </summary>
    [Fact]
    public async Task TestATrustedProxysForwardedAddressIsTheOneChecked()
    {
        TokenIs(9202, "192.0.2.0/24");
        var trusted = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor };
        trusted.KnownProxies.Add(IPAddress.Parse("198.51.100.7"));
        var pipeline = Pipeline(trusted);

        Assert.Equal(StatusCodes.Status200OK, (await Send(pipeline, "198.51.100.7", "192.0.2.10")).Response.StatusCode);
        Assert.Equal(StatusCodes.Status401Unauthorized,
            (await Send(pipeline, "198.51.100.7", "203.0.113.5")).Response.StatusCode);

        await _tokensService.Received(1).TouchAsync(9202, Arg.Any<DateTime>(), "192.0.2.10");
    }

    /// <summary>[R] The refusal says nothing about the list: no body, no network, no hint the secret was right.</summary>
    [Fact]
    public async Task TestTheRefusalDoesNotRevealTheList()
    {
        TokenIs(9203, "192.0.2.0/24,2001:db8::/32");

        var refused = await Send(Pipeline(), "198.51.100.7");

        Assert.Equal(StatusCodes.Status401Unauthorized, refused.Response.StatusCode);
        var body = Body(refused);
        Assert.DoesNotContain("192.0.2", body);
        Assert.DoesNotContain("2001:db8", body);
        Assert.DoesNotContain(refused.Response.Headers, h => h.Value.ToString().Contains("192.0.2"));
    }

    /// <summary>
    /// [R] The rate limiter is unaffected: refused requests from outside never reach it, so they do not spend the token's
    /// budget, and the requests from inside are limited exactly as before (429 past the token's own limit).
    /// </summary>
    [Fact]
    public async Task TestRefusedRequestsDoNotSpendTheTokensBudget()
    {
        TokenIs(9204, "192.0.2.0/24", rateLimit: 2);
        var pipeline = Pipeline();

        for (var i = 0; i < 5; i++)
            Assert.Equal(StatusCodes.Status401Unauthorized, (await Send(pipeline, "198.51.100.7")).Response.StatusCode);

        Assert.Equal(StatusCodes.Status200OK, (await Send(pipeline, "192.0.2.10")).Response.StatusCode);
        Assert.Equal(StatusCodes.Status200OK, (await Send(pipeline, "192.0.2.10")).Response.StatusCode);
        Assert.Equal(StatusCodes.Status429TooManyRequests, (await Send(pipeline, "192.0.2.10")).Response.StatusCode);
    }

    private sealed class CollectingSink(List<LogEvent> events) : ILogEventSink
    {
        public void Emit(LogEvent logEvent)
        {
            lock (events) events.Add(logEvent);
        }
    }
}
