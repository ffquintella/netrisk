using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http;
using Model.Findings;

namespace API.Security;

/// <summary>
/// T586 (S77 G6): each API token's own requests-per-minute budget, partitioned by token id and limit, so one pipeline
/// cannot spend its owner's or another token's. In memory and per process, like the API's other limiters.
/// </summary>
public sealed class ApiTokenRateLimiter : IDisposable
{
    public const string RateLimitedError = "rate_limited";

    public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    // The limit is part of the key, so a token whose limit changes starts a fresh window rather than keeping the old one.
    private readonly PartitionedRateLimiter<(int TokenId, int Limit)> _limiter =
        PartitionedRateLimiter.Create<(int TokenId, int Limit), (int TokenId, int Limit)>(key =>
            RateLimitPartition.GetFixedWindowLimiter(key, k => new FixedWindowRateLimiterOptions
            {
                PermitLimit = k.Limit, Window = Window, QueueLimit = 0, AutoReplenishment = true
            }));

    /// <summary>Takes one request from the token's budget; false, with how long to wait, when it is spent.</summary>
    public bool TryAcquire(int tokenId, int limitPerMinute, out TimeSpan retryAfter)
    {
        var limit = Math.Clamp(limitPerMinute, 1, ApiTokenPolicy.MaxRateLimitPerMinute);
        using var lease = _limiter.AttemptAcquire((tokenId, limit));

        retryAfter = TimeSpan.Zero;
        if (lease.IsAcquired) return true;

        retryAfter = lease.TryGetMetadata(MetadataName.RetryAfter, out var wait) ? wait : Window;
        return false;
    }

    public void Dispose() => _limiter.Dispose();
}

/// <summary>
/// T586 (S77 G6): applies <see cref="ApiTokenRateLimiter"/> to requests authenticated by an API token, after
/// authentication and before authorization (<c>Program.cs</c>). Over the limit: 429 with <c>Retry-After</c> and
/// <c>{ error, message }</c>. People are untouched. Proven by <c>ApiTokenRateLimitTest</c>.
/// </summary>
public sealed class ApiTokenRateLimitMiddleware(RequestDelegate next, ApiTokenRateLimiter limiter)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var token = context.User.Identities.FirstOrDefault(i =>
            i.AuthenticationType == ApiTokenAuthenticationHandler.SchemeName);

        if (token is null ||
            !int.TryParse(token.FindFirst(ApiTokenAuthenticationHandler.TokenIdClaimType)?.Value, NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var tokenId))
        {
            await next(context);
            return;
        }

        // The handler always states the limit; a missing or unreadable one gets the default, never "no limit".
        var limit = int.TryParse(token.FindFirst(ApiTokenAuthenticationHandler.RateLimitClaimType)?.Value,
            NumberStyles.Integer, CultureInfo.InvariantCulture, out var stated)
            ? stated
            : ApiTokenPolicy.Default.DefaultRateLimitPerMinute;

        if (limiter.TryAcquire(tokenId, limit, out var retryAfter))
        {
            await next(context);
            return;
        }

        var seconds = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));
        Serilog.Log.Debug("API token {TokenId} is over its rate limit of {Limit} a minute", tokenId, limit);

        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        await context.Response.WriteAsJsonAsync(new
        {
            error = ApiTokenRateLimiter.RateLimitedError,
            message = $"This API token is over its limit of {Math.Clamp(limit, 1, ApiTokenPolicy.MaxRateLimitPerMinute)} requests a minute; retry in {seconds} seconds."
        });
    }
}
