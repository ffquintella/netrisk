using System.Globalization;
using System.Linq;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Threading.Tasks;
using DAL.Context;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Model.Entities;
using Model.Findings;
using ServerServices.Findings;
using ServerServices.Interfaces;
using ServerServices.Security;
using ServerServices.Services;
using ILogger = Serilog.ILogger;

namespace API.Security;

/// <summary>
/// Authenticates <c>Authorization: Bearer nrk_…</c> — the non-interactive CI token scheme
/// (Track 3 milestone 3.5.1).
///
/// A separate scheme from JWT rather than a branch inside it: a CI token carries scope claims and no
/// password-derived identity, and mixing the two authentication models in one handler is how a
/// scope check ends up being skipped for one of them.
/// </summary>
public class ApiTokenAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    /// <summary>The scheme name; also what <see cref="API.AuthenticationBootstrapper"/> forwards to, and what the trail reads.</summary>
    public const string SchemeName = ApiTokenClaims.SchemeName;

    /// <summary>Claim type carrying one granted scope. One claim per scope.</summary>
    public const string ScopeClaimType = "api_scope";

    /// <summary>Claim type carrying the authenticating token's id, for auditing and rate limiting.</summary>
    public const string TokenIdClaimType = "api_token_id";

    /// <summary>Claim type saying whether the token is <see cref="DelegatedKind"/> or <see cref="LegacyKind"/> (S77 D3).</summary>
    public const string KindClaimType = "api_token_kind";

    /// <summary>A token that carries only the permissions it was delegated, intersected with its owner's.</summary>
    public const string DelegatedKind = "delegated";

    /// <summary>A token issued before delegation existed, or without it: it carries every permission of its owner.</summary>
    public const string LegacyKind = "legacy";

    /// <summary>
    /// Claim type carrying how the token is confined to the actions that declare one of its scopes (S77 D4):
    /// <see cref="ConfinementEnforced"/> or <see cref="ConfinementObserved"/>. Read by
    /// <see cref="ApiTokenScopeConfinementRequirement"/>, which enforces on anything but the observed value.
    /// </summary>
    public const string ConfinementClaimType = "api_token_confinement";

    public const string ConfinementEnforced = "enforce";
    public const string ConfinementObserved = "observe";

    /// <summary>Claim type carrying the token's requests-per-minute limit, read by <see cref="ApiTokenRateLimitMiddleware"/>.</summary>
    public const string RateLimitClaimType = "api_token_rate_limit";

    private readonly IApiTokensService _tokensService;
    private readonly IUsersService _usersService;
    private readonly IPrincipalResolver _principals;
    private readonly IDalService _dal;
    private readonly IApiTokenPolicySettings _policy;
    private readonly ILogger _log;

    public ApiTokenAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        IApiTokensService tokensService,
        IUsersService usersService,
        IPrincipalResolver principals,
        IDalService dal,
        IApiTokenPolicySettings policy,
        ILogger serilogLogger) : base(options, logger, encoder)
    {
        _tokensService = tokensService;
        _usersService = usersService;
        _principals = principals;
        _dal = dal;
        _policy = policy;
        _log = serilogLogger;
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var endpoint = Context.GetEndpoint();
        if (endpoint?.Metadata?.GetMetadata<IAllowAnonymous>() != null) return AuthenticateResult.NoResult();

        var authHeader = Request.Headers["Authorization"].ToString();
        if (string.IsNullOrEmpty(authHeader)) return AuthenticateResult.Fail("No Authorization header");

        if (!authHeader.StartsWith("bearer ", System.StringComparison.OrdinalIgnoreCase))
            return AuthenticateResult.Fail("Not a bearer token");

        var presented = authHeader.Substring("Bearer ".Length).Trim();

        // NoResult, not Fail: this is how the scheme says "not mine", which lets the JWT handler
        // take an ordinary user bearer token without either handler having to know about the other.
        if (!presented.StartsWith(DAL.Entities.ApiToken.SecretPrefix, System.StringComparison.Ordinal))
            return AuthenticateResult.NoResult();

        var token = await _tokensService.AuthenticateAsync(presented);
        if (token == null)
        {
            // Deliberately uninformative to the caller: revoked, expired, unknown and wrong-secret
            // are all one answer. The log is where the distinction lives.
            _log.Warning("API token authentication failed for a token presented from {Ip}",
                Request.HttpContext.Connection.RemoteIpAddress?.ToString());
            return AuthenticateResult.Fail("Invalid API token");
        }

        // T596: outside its allowed networks the token is refused before anything else reads it, with the answer any
        // invalid token gets, and the refusal is not a use (no TouchAsync). The address is the one last_used_ip records.
        if (!NetworkAllows(token, Request.HttpContext.Connection.RemoteIpAddress))
            return AuthenticateResult.Fail("Invalid API token");

        var user = await _usersService.GetUserByIdAsync(token.UserId);
        if (user == null)
        {
            _log.Error("API token {KeyId} acts as user {User}, who no longer exists", token.KeyId, token.UserId);
            return AuthenticateResult.Fail("Invalid API token");
        }

        if (user.Enabled != true || user.Lockout == 1)
        {
            // Deprovisioning and lockout terminate every authentication path, including previously
            // issued non-interactive credentials.
            _log.Warning("API token {KeyId} refused: the user it acts as is disabled or locked out", token.KeyId);
            return AuthenticateResult.Fail("Invalid API token");
        }

        var principal = await _principals.ResolveAsync(user);

        // The binding narrows the owner's scope and never replaces it (T583, S77 G4, G5), checked at every request because
        // the owner's assignments change: a binding outside them, or to an entity that was deleted, refuses the token.
        // Legacy tokens included (Q2). Pinned by ApiTokenAuthenticationHandlerTest.TestABindingOutsideTheOwnersScopeIsRefused
        // and TestABoundTokenWhoseEntityIsGoneIsRefused.
        if (token.IsEntityBound || token.EntityId != null)
        {
            if (token.EntityId is not { } bindingId)
            {
                _log.Warning("API token {KeyId} refused: the entity it was bound to was deleted", token.KeyId);
                return AuthenticateResult.Fail("Invalid API token");
            }

            if (!OwnerScopeAllows(user, principal, bindingId))
            {
                _log.Warning("API token {KeyId} refused: it is bound to entity {Entity}, outside the scope of the user it acts as",
                    token.KeyId, bindingId);
                return AuthenticateResult.Fail("Invalid API token");
            }
        }

        var policy = await _policy.GetAsync(Context.RequestAborted);
        var claims = BuildClaims(token, user, principal, policy);

        // Not awaited: recording the use is a nicety, and making a valid request wait on an extra
        // write (or fail with it) would be the wrong trade. Written at most once a minute (T586).
        _ = _tokensService.TouchAsync(token.Id, System.DateTime.UtcNow,
            Request.HttpContext.Connection.RemoteIpAddress?.ToString());

        var identity = new ClaimsIdentity(claims, SchemeName);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }

    /// <summary>
    /// Whether <paramref name="remote"/> is inside the token's allowed networks (T596). No list: always. A stored list
    /// that does not parse: never (fail closed). A refusal logs the token, its key id and the address, never the list or
    /// the secret, once per token and hour (<see cref="ApiTokenNetworkRefusals"/>).
    /// </summary>
    private bool NetworkAllows(DAL.Entities.ApiToken token, System.Net.IPAddress? remote)
    {
        if (string.IsNullOrEmpty(token.AllowedNetworks)) return true;

        if (!ApiTokenNetworks.TryReadStored(token.AllowedNetworks, out var networks))
        {
            if (ApiTokenNetworkRefusals.ShouldLog(token.Id, System.DateTime.UtcNow))
                _log.Error("API token {KeyId} (id {TokenId}) refused: its stored allowed networks do not parse; set them " +
                           "again through PUT /ApiTokens/<id>/allowed-networks", token.KeyId, token.Id);
            return false;
        }

        if (ApiTokenNetworks.Allows(networks, remote)) return true;

        // A valid secret from outside the list: either the client moved or the token leaked. Which, the owner can tell.
        if (ApiTokenNetworkRefusals.ShouldLog(token.Id, System.DateTime.UtcNow))
            _log.Warning("API token {KeyId} (id {TokenId}) refused: presented from {Ip}, outside its allowed networks",
                token.KeyId, token.Id, remote?.ToString() ?? "(unknown)");
        return false;
    }

    /// <summary>Whether the owner's current scope covers <paramref name="entityId"/>: global, or an assignment's subtree.</summary>
    private bool OwnerScopeAllows(DAL.Entities.User user, PrincipalSnapshot principal, int entityId) =>
        EntityScopeClaims.GrantsGlobalScope(user.Admin, principal.PermissionKeys) ||
        _dal.GetEntityTree().ScopeFor(principal.EntityIds).Allows(entityId);

    private List<Claim> BuildClaims(DAL.Entities.ApiToken token, DAL.Entities.User user, PrincipalSnapshot principal,
        ApiTokenPolicy policy)
    {
        var delegated = !token.InheritsUserPermissions;

        // The name claim is the login, as on the Basic and JWT paths, because that is what every
        // downstream reader resolves it as (ApiBaseController.GetUser via UserHelper.GetUserName,
        // ValidUserRequirementHandler on every policy). It used to be the display name, so a token
        // only worked when the two matched, and a token whose owner's display name was someone
        // else's login acted as that someone else. Pinned by ApiTokenAuthenticationHandlerTest.
        var claims = new List<Claim>
        {
            new(ClaimTypes.Name, user.Login),
            new(ClaimTypes.Sid, user.Value.ToString()),
            new(TokenIdClaimType, token.Id.ToString()),
            // T591: what the trail records a write under, "<login> via api token <keyId>" (ApiTokenClaims.Actor).
            new(ApiTokenClaims.KeyIdClaimType, token.KeyId),
            new(KindClaimType, delegated ? DelegatedKind : LegacyKind),
            // D4: a delegated token is always confined; a legacy one as the setting says (observe by default, Q1).
            new(ConfinementClaimType,
                delegated || policy.ScopeConfinement == ApiTokenScopeConfinementMode.Enforce
                    ? ConfinementEnforced
                    : ConfinementObserved),
            new(RateLimitClaimType, System.Math.Clamp(token.RateLimitPerMinute ?? policy.DefaultRateLimitPerMinute, 1,
                ApiTokenPolicy.MaxRateLimitPerMinute).ToString(CultureInfo.InvariantCulture))
        };

        foreach (var scope in ApiTokenScopes.Parse(token.Scopes))
            claims.Add(new Claim(ScopeClaimType, scope));

        // A legacy token inherits every permission of the user it acts as; a delegated one only the keys it was delegated
        // that the user holds now (T584, S77 D3), so a demotion narrows it at once and a promotion never widens it. Either
        // way its scopes then narrow that down further — the two are an AND, not an OR. Read live, through the principal
        // cache.
        var ownerKeys = principal.PermissionKeys.Where(p => !string.IsNullOrEmpty(p)).ToList();
        var delegatedKeys = token.Permissions.Select(p => p.Permission?.Key).OfType<string>()
            .ToHashSet(System.StringComparer.Ordinal);
        foreach (var permission in delegated ? ownerKeys.Where(delegatedKeys.Contains) : ownerKeys)
            claims.Add(new Claim("Permission", permission));

        // No role claim of any kind (T582, S77 G2; D3 rule 5). Role names are policies of their own: the seeded role is
        // named Administrator, which RequireAdminOnly accepts, so carrying it made a token of that role's members an
        // administrator. Every role-name policy also admits a permission key, which the claims above carry.
        // Pinned through the pipeline by ApiTokenAdminOnlyRefusalTest.

        // Admin is deliberately NOT granted through a token, even when the user it acts as is one.
        // A CI runner holding a credential that bypasses every permission check is the outcome
        // scoped tokens exist to prevent; an admin who needs that can still use their own login.
        if (user.Admin)
            _log.Debug("API token {KeyId} acts as an administrator; the Admin role is not granted to tokens",
                token.KeyId);

        // A binding, checked above to lie inside the owner's scope, narrows the token to that entity and its subtree.
        if (token.EntityId != null)
        {
            claims.Add(new Claim(EntityScopeClaims.EntityIdClaim, token.EntityId.Value.ToString(CultureInfo.InvariantCulture)));
        }
        else if (!delegated)
        {
            // An unbound legacy token carries its user's scope: scope=global for an administrator or a holder of
            // global_scope (T410, S58), never for a token bound to an entity above, and never the Admin role.
            claims.AddRange(EntityScopeClaims.ForUser(user.Admin, ownerKeys, principal.EntityIds));
        }
        else
        {
            // An unbound delegated token is unrestricted only when global_scope was delegated and the owner grants global
            // scope now (D3 rule 4); otherwise it carries the owner's assignments.
            claims.AddRange(EntityScopeClaims.For(
                delegatedKeys.Contains(GlobalScopePermission.PermissionKey) &&
                EntityScopeClaims.GrantsGlobalScope(user.Admin, ownerKeys),
                principal.EntityIds));
        }

        return claims;
    }
}
