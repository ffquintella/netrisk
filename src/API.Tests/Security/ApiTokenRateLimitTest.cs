using System;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Threading.Tasks;
using API.Security;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Model.Findings;
using Xunit;

namespace API.Tests.Security;

/// <summary>
/// T586 (S77 G6): each API token has its own budget, keyed by its id, of its own <c>rate_limit_per_minute</c> or the
/// policy's default; over it the token gets 429 with <c>Retry-After</c>, and its owner's own session is not throttled by
/// it. Through authentication and the middleware, as <c>Program.cs</c> orders them. [R]: seen failing before the change.
/// </summary>
[TestSubject(typeof(ApiTokenRateLimitMiddleware))]
public class ApiTokenRateLimitTest
{
    private const string OwnerLogin = "pipeline-owner";

    private static ClaimsPrincipal Token(int id, string? limit)
    {
        var claims = new[]
        {
            new Claim(ClaimTypes.Name, OwnerLogin), new Claim(ClaimTypes.Sid, "41"),
            new Claim(ApiTokenAuthenticationHandler.TokenIdClaimType, id.ToString()),
            new Claim(ApiTokenAuthenticationHandler.ScopeClaimType, ApiTokenScopes.VulnerabilitiesRead)
        }.ToList();
        if (limit is not null) claims.Add(new Claim(ApiTokenAuthenticationHandler.RateLimitClaimType, limit));

        return new ClaimsPrincipal(new ClaimsIdentity(claims, ApiTokenAuthenticationHandler.SchemeName));
    }

    /// <summary>Signs the request in as the principal named by the <c>X-Principal</c> header.</summary>
    private sealed class TestScheme(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var principal = Request.Headers["X-Principal"].ToString() switch
            {
                "token-a" => Token(1, "2"),
                "token-b" => Token(2, "2"),
                "default-token" => Token(3, null),
                "zero-token" => Token(4, "0"),
                _ => new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, OwnerLogin)], "Bearer"))
            };
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
        }
    }

    private static (RequestDelegate Pipeline, IServiceProvider Services) Pipeline()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthentication("Bearer").AddScheme<AuthenticationSchemeOptions, TestScheme>("Bearer", _ => { });
        services.AddSingleton<ApiTokenRateLimiter>();

        var provider = services.BuildServiceProvider();
        var app = new ApplicationBuilder(provider);
        app.UseAuthentication();
        app.UseMiddleware<ApiTokenRateLimitMiddleware>();
        app.Run(http =>
        {
            http.Response.StatusCode = StatusCodes.Status200OK;
            return Task.CompletedTask;
        });

        return (app.Build(), provider);
    }

    private static async Task<HttpContext> Send(RequestDelegate pipeline, IServiceProvider services, string principal)
    {
        using var scope = services.CreateScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Method = "GET";
        http.Request.Path = "/Vulnerabilities/1";
        http.Request.Headers["X-Principal"] = principal;
        http.Response.Body = new MemoryStream();

        await pipeline(http);
        return http;
    }

    private static string Body(HttpContext http) => Encoding.UTF8.GetString(((MemoryStream)http.Response.Body).ToArray());

    /// <summary>
    /// [R] G6: a token over its own limit is refused 429 with <c>Retry-After</c> and a stable error, while its owner's
    /// session keeps going.
    /// </summary>
    [Fact]
    public async Task TestATokenOverItsLimitIs429AndItsOwnerIsNot()
    {
        var (pipeline, services) = Pipeline();

        Assert.Equal(StatusCodes.Status200OK, (await Send(pipeline, services, "token-a")).Response.StatusCode);
        Assert.Equal(StatusCodes.Status200OK, (await Send(pipeline, services, "token-a")).Response.StatusCode);

        var refused = await Send(pipeline, services, "token-a");
        Assert.Equal(StatusCodes.Status429TooManyRequests, refused.Response.StatusCode);
        var retryAfter = int.Parse(refused.Response.Headers.RetryAfter.ToString());
        Assert.InRange(retryAfter, 1, 60);
        Assert.Contains(ApiTokenRateLimiter.RateLimitedError, Body(refused));

        for (var i = 0; i < 10; i++)
            Assert.Equal(StatusCodes.Status200OK, (await Send(pipeline, services, "owner")).Response.StatusCode);
    }

    /// <summary>[R] The budget is the token's, not its owner's: a second token of the same owner is not held back.</summary>
    [Fact]
    public async Task TestEachTokenHasItsOwnBudget()
    {
        var (pipeline, services) = Pipeline();

        for (var i = 0; i < 2; i++) await Send(pipeline, services, "token-a");
        Assert.Equal(StatusCodes.Status429TooManyRequests, (await Send(pipeline, services, "token-a")).Response.StatusCode);

        Assert.Equal(StatusCodes.Status200OK, (await Send(pipeline, services, "token-b")).Response.StatusCode);
    }

    /// <summary>[R] A token without its own value gets the policy's default, 120 a minute.</summary>
    [Fact]
    public async Task TestATokenWithoutItsOwnLimitGetsTheDefault()
    {
        var (pipeline, services) = Pipeline();

        for (var i = 0; i < ApiTokenPolicy.Default.DefaultRateLimitPerMinute; i++)
            Assert.Equal(StatusCodes.Status200OK, (await Send(pipeline, services, "default-token")).Response.StatusCode);

        Assert.Equal(StatusCodes.Status429TooManyRequests,
            (await Send(pipeline, services, "default-token")).Response.StatusCode);
    }

    /// <summary>[R] A limit below one is read as one, never as "no limit".</summary>
    [Fact]
    public async Task TestALimitBelowOneIsReadAsOne()
    {
        var (pipeline, services) = Pipeline();

        Assert.Equal(StatusCodes.Status200OK, (await Send(pipeline, services, "zero-token")).Response.StatusCode);
        Assert.Equal(StatusCodes.Status429TooManyRequests, (await Send(pipeline, services, "zero-token")).Response.StatusCode);
    }
}
