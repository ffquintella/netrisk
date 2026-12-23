using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using DAL.Enums;
using Model.Findings;

namespace ClientServices.Interfaces;

/// <summary>
/// Whose API tokens a call is about (S77 D8, T592): the caller's own, under <c>/ApiTokens/mine</c> and the
/// <c>api_tokens_own</c> permission, or everyone's, under <c>/ApiTokens</c> and the <c>configuration</c> permission.
/// The desktop's one token list runs in either mode (IX-5 "one job, one UI").
/// </summary>
public enum ApiTokenListMode
{
    Own = 0,
    All = 1
}

/// <summary>
/// The desktop's API-token surface (S77 D8, T592): list, read the scope catalogue and what may be delegated, issue,
/// rotate and revoke, in either <see cref="ApiTokenListMode"/>. A refusal is raised with the server's own sentence as
/// the message, its <c>error</c> code and its status, so a dialog can keep its input and say why. Nothing here logs a
/// request or response body: an issue or a rotation answers with a secret.
/// </summary>
public interface IApiTokenService
{
    /// <summary>The tokens of <paramref name="mode"/>, newest first; the owner filter is ignored in Own mode.</summary>
    Task<List<ApiTokenSummary>> ListAsync(ApiTokenListMode mode, ApiTokenListQuery? query = null);

    /// <summary>The scopes a person may choose from (D2): every scope but the system-provisioned sync one.</summary>
    Task<List<ApiTokenScopeDefinition>> GetScopeCatalogAsync(ApiTokenListMode mode);

    /// <summary>
    /// What the caller may delegate to a token acting as <paramref name="ownerId"/> (themselves when null, and always in
    /// Own mode), and the lifetime policy the issue dialog enforces.
    /// </summary>
    Task<ApiTokenDelegable> GetDelegableAsync(ApiTokenListMode mode, int? ownerId = null);

    /// <summary>Issues a token. The secret in the answer is the only copy that will ever exist.</summary>
    Task<IssuedApiToken> IssueAsync(ApiTokenListMode mode, ApiTokenIssueRequest request);

    /// <summary>Rotates a token: the new secret, once, and when the old one stops working.</summary>
    Task<IssuedApiToken> RotateAsync(ApiTokenListMode mode, int id);

    /// <summary>Revokes a token at once and for good.</summary>
    Task<ApiTokenSummary> RevokeAsync(ApiTokenListMode mode, int id);

    /// <summary>
    /// Replaces the client networks a token is accepted from (T596). In Own mode the server takes only a list inside
    /// the current one; an empty list lifts the restriction, and only All mode may send it for a restricted token.
    /// </summary>
    Task<ApiTokenSummary> SetAllowedNetworksAsync(ApiTokenListMode mode, int id, IReadOnlyList<string> allowedNetworks);

    /// <summary>The flat scope names <c>GET /ApiTokens/scopes</c> still serves for older desktops.</summary>
    Task<List<string>> GetScopesAsync();
}

/// <summary>The list filters (S77 D8): an owner (All mode only), a state, and whether revoked tokens are included.</summary>
public sealed class ApiTokenListQuery
{
    public int? OwnerId { get; init; }

    /// <summary>Given, the server decides from it alone whether revoked tokens are in.</summary>
    public ApiTokenState? State { get; init; }

    public bool IncludeRevoked { get; init; }
}

/// <summary>
/// A token the issue dialog asks for. <see cref="ActsAsUserId"/> is sent in All mode only: the self-service route
/// refuses a body that names it, even as null.
/// </summary>
public sealed class ApiTokenIssueRequest
{
    public string Name { get; init; } = string.Empty;

    public IReadOnlyList<string> Scopes { get; init; } = [];

    public DateTime? ExpiresAt { get; init; }

    public int? EntityId { get; init; }

    /// <summary>The permission keys delegated (D3); null lets the server give the scopes' required set.</summary>
    public IReadOnlyList<string>? Permissions { get; init; }

    public int? ActsAsUserId { get; init; }

    /// <summary>T596: the client networks the token will be accepted from; null or empty issues it unrestricted.</summary>
    public IReadOnlyList<string>? AllowedNetworks { get; init; }
}

/// <summary>
/// A token as listed (S77 D8). Carries no secret, because none is stored. The fields after <see cref="IsUsable"/> are
/// T590's additions; an older API leaves them at their defaults, and <see cref="State"/> is then null.
/// </summary>
public class ApiTokenSummary
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string KeyId { get; set; } = string.Empty;

    public string[] Scopes { get; set; } = [];

    public DateTime CreatedAt { get; set; }

    public DateTime? ExpiresAt { get; set; }

    public DateTime? LastUsedAt { get; set; }

    public DateTime? RevokedAt { get; set; }

    public int? EntityId { get; set; }

    public string? UserName { get; set; }

    public bool IsUsable { get; set; }

    public int UserId { get; set; }

    public string? UserLogin { get; set; }

    public int? CreatedById { get; set; }

    public string? CreatedByLogin { get; set; }

    public int? RateLimitPerMinute { get; set; }

    /// <summary>Set by a revocation of the plugin-sync token (S57 Q1).</summary>
    public string? Note { get; set; }

    /// <summary>A legacy token: it carries every permission of its owner.</summary>
    public bool InheritsUserPermissions { get; set; }

    public string[] DelegatedPermissions { get; set; } = [];

    public string[]? EffectivePermissions { get; set; }

    /// <summary>Delegated keys the owner no longer holds, so not in effect.</summary>
    public string[]? DormantPermissions { get; set; }

    public string? EntityName { get; set; }

    public bool IsEntityBound { get; set; }

    public ApiTokenState? State { get; set; }

    public int? ReplacesTokenId { get; set; }

    public int? ReplacedByTokenId { get; set; }

    public ApiTokenRevocationReason? RevocationReason { get; set; }

    public string? LastUsedIp { get; set; }

    /// <summary>T596: the client networks the token is accepted from, canonical; empty means from anywhere.</summary>
    public string[] AllowedNetworks { get; set; } = [];
}
