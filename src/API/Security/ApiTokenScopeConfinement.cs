using System.Collections.Concurrent;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace API.Security;

/// <summary>
/// T585 (S77 D4, G1, NR-2026-038): an API token reaches only the actions that declare, through
/// <see cref="RequireApiScopeAttribute"/>, a scope it holds. Part of every policy the API builds, beside
/// <see cref="PluginsSyncTokenConfinementRequirement"/>; grants nothing. Proven by <c>ApiTokenScopeConfinementTest</c>.
/// </summary>
public sealed class ApiTokenScopeConfinementRequirement
    : AuthorizationHandler<ApiTokenScopeConfinementRequirement>, IAuthorizationRequirement
{
    public static readonly ApiTokenScopeConfinementRequirement Instance = new();

    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context,
        ApiTokenScopeConfinementRequirement requirement)
    {
        var user = context.User;
        if (!ApiTokenScopeConfinement.IsToken(user))
        {
            context.Succeed(requirement);
            return Task.CompletedTask;
        }

        var tokenId = user.FindFirst(ApiTokenAuthenticationHandler.TokenIdClaimType)?.Value ?? "(unknown)";

        // Endpoint routing passes the HttpContext as the resource. Without one there is no action to read the declared
        // scopes from, so every token is refused, an observed one too (fail closed, the T406 rule).
        if (context.Resource is not HttpContext http)
        {
            Serilog.Log.Warning("Refused an authorization check without a request to API token {TokenId}", tokenId);
            context.Fail(new AuthorizationFailureReason(this, ApiTokenScopeConfinement.RefusalReason));
            return Task.CompletedTask;
        }

        var endpoint = http.GetEndpoint();
        if (ApiTokenScopeConfinement.Declares(endpoint, user))
        {
            context.Succeed(requirement);
            return Task.CompletedTask;
        }

        var route = ApiTokenScopeConfinement.RouteOf(endpoint);
        if (ApiTokenScopeConfinement.IsObserved(user))
        {
            // Observe (Q1): allowed, and one Warning per token and route per hour says what enforcement would break. An
            // action with a bare [RequireApiScope] is refused by that filter anyway, so it is not reported.
            if (ApiTokenScopeConfinement.DeclaresNothing(endpoint) &&
                ApiTokenScopeConfinement.ShouldLogObservation(tokenId, route, DateTime.UtcNow))
                Serilog.Log.Warning(
                    "Legacy API token {TokenId} used {Method} {Route}, which declares no scope; it would be refused under api_tokens_scope_confinement=enforce",
                    tokenId, http.Request.Method, route);

            context.Succeed(requirement);
            return Task.CompletedTask;
        }

        // The token's database id is its documented public identifier; the token itself is never logged.
        Serilog.Log.Warning("Refused {Method} {Route} to API token {TokenId}: the action declares none of its scopes",
            http.Request.Method, route, tokenId);
        context.Fail(new AuthorizationFailureReason(this, ApiTokenScopeConfinement.RefusalReason));
        return Task.CompletedTask;
    }
}

/// <summary>The decision itself, pure over the principal and the endpoint, so it is tested directly.</summary>
public static class ApiTokenScopeConfinement
{
    public const string RefusalReason =
        "An API token reaches only the actions that declare one of its scopes.";

    /// <summary>One Warning per token and route per this long, in observe mode.</summary>
    public static readonly TimeSpan ObservationLogInterval = TimeSpan.FromHours(1);

    /// <summary>Past this many (token, route) pairs the observation log memory is cleared rather than left to grow.</summary>
    private const int MaxObservedPairs = 10_000;

    private static readonly ConcurrentDictionary<(string TokenId, string Route), DateTime> LastObservationLogged = new();

    private static IEnumerable<ClaimsIdentity> TokenIdentities(ClaimsPrincipal? user) =>
        user?.Identities.Where(i => i.AuthenticationType == ApiTokenAuthenticationHandler.SchemeName) ?? [];

    /// <summary>Whether the caller authenticated with an API token. A person is never confined, whatever claims they carry.</summary>
    public static bool IsToken(ClaimsPrincipal? user) => TokenIdentities(user).Any();

    /// <summary>
    /// Whether the token is only observed: a legacy token under <c>api_tokens_scope_confinement=observe</c>, as the handler
    /// states it. Anything else — enforce, a value this build does not know, no claim at all — is enforced (fail closed).
    /// </summary>
    public static bool IsObserved(ClaimsPrincipal user)
    {
        var stated = TokenIdentities(user)
            .SelectMany(i => i.FindAll(ApiTokenAuthenticationHandler.ConfinementClaimType))
            .Select(c => c.Value)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        return stated.Count == 1 && string.Equals(stated[0], ApiTokenAuthenticationHandler.ConfinementObserved,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// Whether the endpoint declares a scope the token holds: at least one <see cref="RequireApiScopeAttribute"/>, on the
    /// action or its controller, and every one of them names one of the token's scopes (each runs as its own filter).
    /// </summary>
    public static bool Declares(Endpoint? endpoint, ClaimsPrincipal user)
    {
        var declared = endpoint?.Metadata.GetOrderedMetadata<RequireApiScopeAttribute>();
        if (declared is not { Count: > 0 }) return false;

        var granted = TokenIdentities(user)
            .SelectMany(i => i.FindAll(ApiTokenAuthenticationHandler.ScopeClaimType))
            .Select(c => c.Value)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return declared.All(a => a.Scopes.Any(granted.Contains));
    }

    /// <summary>Whether the endpoint carries no <see cref="RequireApiScopeAttribute"/> at all.</summary>
    public static bool DeclaresNothing(Endpoint? endpoint) =>
        endpoint?.Metadata.GetOrderedMetadata<RequireApiScopeAttribute>() is not { Count: > 0 };

    /// <summary>The route template, never the path: a path carries ids, which would make every request its own route.</summary>
    public static string RouteOf(Endpoint? endpoint) =>
        (endpoint as RouteEndpoint)?.RoutePattern.RawText ?? endpoint?.DisplayName ?? "(no endpoint)";

    /// <summary>True for the first observation of a (token, route) pair, and again once an hour has passed since the last.</summary>
    public static bool ShouldLogObservation(string tokenId, string route, DateTime nowUtc)
    {
        if (LastObservationLogged.Count >= MaxObservedPairs) LastObservationLogged.Clear();

        var key = (tokenId, route);
        while (true)
        {
            if (!LastObservationLogged.TryGetValue(key, out var last))
            {
                if (LastObservationLogged.TryAdd(key, nowUtc)) return true;
                continue;
            }

            if (nowUtc - last < ObservationLogInterval) return false;
            if (LastObservationLogged.TryUpdate(key, nowUtc, last)) return true;
        }
    }
}
