using System.Globalization;
using API.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Model.Findings;
using Model.Systemic;
using ServerServices.Security;
using ServerServices.Systemic;

namespace API.Controllers.Systemic;

/// <summary>
/// T589 (S77 D6 row 12): the calling token describes itself, so an integrator can see what it was granted without an
/// administrator. Any granted scope reaches it, except <c>risks:read</c> (declared nowhere until Q3) and
/// <c>plugins:sync</c> (confined to the sync routes, T406). A person gets 404: this route describes tokens only.
/// </summary>
[Route("Systemic/v1/Whoami")]
[Authorize(Policy = "RequireValidUser")]
public sealed class SystemicWhoamiController(ISystemicWhoamiService whoami) : SystemicControllerBase
{
    /// <summary>The scopes that reach this route: every scope a token can be issued with for the systemic API.</summary>
    public static readonly IReadOnlyList<string> Scopes =
    [
        ApiTokenScopes.EntitiesRead, ApiTokenScopes.EntitiesWrite, ApiTokenScopes.EntitiesLinks, ApiTokenScopes.EntitiesMove,
        ApiTokenScopes.HostsRead, ApiTokenScopes.HostsWrite, ApiTokenScopes.VulnerabilitiesRead,
        ApiTokenScopes.VulnerabilitiesImport, ApiTokenScopes.VulnerabilitiesWrite
    ];

    [HttpGet]
    [RequireApiScope(ApiTokenScopes.EntitiesRead, ApiTokenScopes.EntitiesWrite, ApiTokenScopes.EntitiesLinks,
        ApiTokenScopes.EntitiesMove, ApiTokenScopes.HostsRead, ApiTokenScopes.HostsWrite, ApiTokenScopes.VulnerabilitiesRead,
        ApiTokenScopes.VulnerabilitiesImport, ApiTokenScopes.VulnerabilitiesWrite)]
    public Task<IActionResult> Get() =>
        Answer(async () =>
        {
            var notToken = SystemicRequestException.NotFound("API token");
            if (User.Identity?.AuthenticationType != ApiTokenAuthenticationHandler.SchemeName ||
                !int.TryParse(User.FindFirst(ApiTokenAuthenticationHandler.TokenIdClaimType)?.Value, NumberStyles.None,
                    CultureInfo.InvariantCulture, out var tokenId))
                throw notToken;

            var claims = new SystemicTokenClaims(tokenId,
                User.FindFirst(ApiTokenAuthenticationHandler.KindClaimType)?.Value ?? ApiTokenAuthenticationHandler.LegacyKind,
                User.FindAll("Permission").Select(c => c.Value).Distinct(StringComparer.Ordinal).ToList(),
                EntityScopeClaims.IsUnrestricted(User),
                int.TryParse(User.FindFirst(ApiTokenAuthenticationHandler.RateLimitClaimType)?.Value, NumberStyles.None,
                    CultureInfo.InvariantCulture, out var limit) ? limit : 0);

            return Ok(await whoami.DescribeAsync(claims) ?? throw notToken);
        });
}
