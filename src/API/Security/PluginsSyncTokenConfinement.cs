using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Model.Findings;

namespace API.Security;

/// <summary>
/// T406 (S57): an API token whose only scope is <c>plugins:sync</c> reaches the actions that declare
/// <c>[RequireApiScope(ApiTokenScopes.PluginsSync)]</c> and nothing else. Part of every policy the API builds
/// (<see cref="PermissionPolicyProvider"/>, <see cref="DefaultPolicyProvider"/>), like
/// <see cref="ThirdLineReadOnlyRequirement"/>, so an action that needs only a valid user refuses the token too. It grants
/// nothing: the policy's own requirements still decide. Self-handling, so there is no handler registration to forget.
/// </summary>
public sealed class PluginsSyncTokenConfinementRequirement
    : AuthorizationHandler<PluginsSyncTokenConfinementRequirement>, IAuthorizationRequirement
{
    public static readonly PluginsSyncTokenConfinementRequirement Instance = new();

    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context,
        PluginsSyncTokenConfinementRequirement requirement)
    {
        if (!PluginsSyncTokenConfinement.IsConfined(context.User))
        {
            context.Succeed(requirement);
            return Task.CompletedTask;
        }

        // Endpoint routing passes the HttpContext as the resource. Without one there is no action to read the declared
        // scope from, so the token is refused (fail closed).
        if (context.Resource is HttpContext http && PluginsSyncTokenConfinement.Permits(http.GetEndpoint()))
        {
            context.Succeed(requirement);
            return Task.CompletedTask;
        }

        // The token's database id is its documented public identifier; the token itself is never logged.
        var request = (context.Resource as HttpContext)?.Request;
        Serilog.Log.Warning("Refused {Method} {Path} to API token {TokenId}: a plugins:sync-only token reaches only the plugin sync endpoints",
            request?.Method ?? "(no request)", request?.Path.Value ?? string.Empty,
            context.User.FindFirst(ApiTokenAuthenticationHandler.TokenIdClaimType)?.Value ?? "(unknown)");

        context.Fail(new AuthorizationFailureReason(this, PluginsSyncTokenConfinement.RefusalReason));
        return Task.CompletedTask;
    }
}

/// <summary>The decision itself, pure over the principal and the endpoint, so it is tested directly.</summary>
public static class PluginsSyncTokenConfinement
{
    public const string RefusalReason =
        "An API token whose only scope is plugins:sync reaches only the actions that declare that scope.";

    /// <summary>
    /// Whether the caller authenticated with an API token whose only granted scope is <c>plugins:sync</c>. A person is
    /// never confined, whatever claims they carry, and neither is a token holding any other scope (S57 records that gap
    /// in CI tokens as a separate finding).
    /// </summary>
    public static bool IsConfined(ClaimsPrincipal? user)
    {
        var tokenIdentities = user?.Identities
            .Where(i => i.AuthenticationType == ApiTokenAuthenticationHandler.SchemeName)
            .ToList();
        if (tokenIdentities is not { Count: > 0 }) return false;

        var scopes = tokenIdentities
            .SelectMany(i => i.FindAll(ApiTokenAuthenticationHandler.ScopeClaimType))
            .Select(c => c.Value)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return scopes.Count == 1 && string.Equals(scopes[0], ApiTokenScopes.PluginsSync, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Whether the endpoint declares the sync scope: at least one <see cref="RequireApiScopeAttribute"/>, on the action or
    /// its controller, and every one of them names <c>plugins:sync</c> (each runs as its own filter, so one that did not
    /// would refuse the token anyway).
    /// </summary>
    public static bool Permits(Endpoint? endpoint)
    {
        var declared = endpoint?.Metadata.GetOrderedMetadata<RequireApiScopeAttribute>();

        return declared is { Count: > 0 } &&
               declared.All(a => a.Scopes.Contains(ApiTokenScopes.PluginsSync, StringComparer.OrdinalIgnoreCase));
    }
}
