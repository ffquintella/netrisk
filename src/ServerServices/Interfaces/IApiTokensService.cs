using DAL.Context;
using DAL.Entities;
using DAL.Enums;
using Model.Findings;
using ServerServices.Findings;

namespace ServerServices.Interfaces;

/// <summary>
/// Issue, authenticate, list and revoke scoped CI API tokens (Track 3 milestone 3.5.1).
/// </summary>
public interface IApiTokensService
{
    /// <summary>
    /// Issues a token. The returned <see cref="IssuedApiToken.Secret"/> is the only time the secret
    /// exists outside the caller's hands — only its hash is stored.
    /// </summary>
    Task<IssuedApiToken> IssueAsync(string name, string scopes, int actsAsUserId, int? createdByUserId,
        DateTime? expiresAt = null, int? entityId = null, int? rateLimitPerMinute = null);

    /// <summary>
    /// As <see cref="IssueAsync(string, string, int, int?, DateTime?, int?, int?)"/>, writing through
    /// <paramref name="db"/> so the token row joins the caller's transaction (S57, T402).
    /// </summary>
    /// <param name="delegatedPermissions">Null: a <i>legacy</i> token, carrying every key of its owner — the system path
    /// only (the plugin-sync provisioner); a person's request goes through <see cref="IssueRequestedAsync"/>. Otherwise a
    /// <i>delegated</i> one (T584, S77 D3), carrying on every request the keys listed here its owner still holds.</param>
    Task<IssuedApiToken> IssueAsync(AuditableContext db, string name, string scopes, int actsAsUserId,
        int? createdByUserId, DateTime? expiresAt, int? entityId, int? rateLimitPerMinute,
        IReadOnlyCollection<string>? delegatedPermissions = null);

    /// <summary>
    /// Issues a token a person asked for (the administration endpoint): as the issuer, or as another user only as
    /// <c>ApiTokenOnBehalfPolicy</c> allows (T583, G3). A binding lies inside the issuer's and the owner's scope, checked
    /// before existence (G4); <paramref name="permissions"/> delegate keys both hold (T584) that the scopes use and that
    /// include every key they require (T587); without them the token is delegated its scopes' required keys, never a
    /// legacy one. Refusals throw <see cref="Model.Exceptions.ApiTokenIssuanceRefusedException"/> before anything is written.
    /// </summary>
    Task<IssuedApiToken> IssueRequestedAsync(int issuerUserId, int? actsAsUserId, string name, string scopes,
        DateTime? expiresAt = null, int? entityId = null, int? rateLimitPerMinute = null,
        IReadOnlyCollection<string>? permissions = null,
        // T596: the networks the token is accepted from (ApiTokenNetworks); none is no restriction, a bad entry is 400.
        IReadOnlyCollection<string?>? allowedNetworks = null);

    /// <summary>
    /// Resolves a presented <c>nrk_…</c> token to its record, or null when it is malformed, unknown,
    /// revoked, or expired. Never says which — a caller holding a bad token learns only that it does
    /// not work.
    /// </summary>
    Task<ApiToken?> AuthenticateAsync(string presentedToken);

    /// <summary>
    /// Records that a token was used, and from which address. Best-effort and deliberately not awaited on the auth
    /// path: a write failure here must never fail an otherwise valid request. Writes at most once a minute per token,
    /// and the write produces no audit row (T586, S77 G7).
    /// </summary>
    Task TouchAsync(int tokenId, DateTime whenUtc, string? address = null);

    /// <summary>Tokens, newest first. Never includes a secret, because none is stored.</summary>
    Task<List<ApiToken>> GetTokensAsync(bool includeRevoked = false);

    Task<ApiToken> GetTokenAsync(int id);

    /// <summary>Revokes a token, immediately and irreversibly, by hand.</summary>
    Task<ApiToken> RevokeAsync(int id, int? revokedByUserId);

    /// <summary>
    /// Revokes a token at once and for good, recording <paramref name="reason"/> (S77 D7). With <paramref name="ownerId"/>,
    /// a token acting as anybody else is not found (T590). A revoker other than the owner is told to the owner (T591).
    /// </summary>
    Task<ApiToken> RevokeAsync(int id, int? revokedByUserId, ApiTokenRevocationReason reason, int? ownerId = null);

    /// <summary>
    /// Issues a token a user asks for as themselves (<c>/ApiTokens/mine</c>, S77 D7, T590): no per-token rate limit, at
    /// most the policy's number of usable tokens (409 <c>too_many_tokens</c>), a name none of them has (409 <c>name_in_use</c>).
    /// </summary>
    Task<IssuedApiToken> IssueOwnAsync(int userId, string name, string scopes, DateTime? expiresAt = null,
        int? entityId = null, IReadOnlyCollection<string>? permissions = null,
        IReadOnlyCollection<string?>? allowedNetworks = null);

    /// <summary>
    /// Replaces a token's allowed networks (T596); <c>[]</c> clears them, null is refused (400). Without
    /// <paramref name="ownerId"/> (a <c>configuration</c> holder) any list, but widening a token of a more privileged owner
    /// is refused as issuing for them is; with it (self-service) another's token is not found and the list may only narrow
    /// (403 <c>allowed_networks_widened</c>). A revoked token is 409 <c>token_revoked</c>, the plugin-sync token 409
    /// <c>system_token</c>. Audited by the context; an owner who did not act is told in-app.
    /// </summary>
    Task<ApiTokenRecord> SetAllowedNetworksAsync(int id, int actorUserId, IReadOnlyCollection<string?>? allowedNetworks,
        int? ownerId = null);

    /// <summary>The tokens <paramref name="filter"/> selects, newest first, with their state and delegation (T590).</summary>
    Task<List<ApiTokenRecord>> ListAsync(ApiTokenListFilter filter);

    /// <summary>One token with what it carries now (T590); with <paramref name="ownerId"/>, another's is not found.</summary>
    Task<ApiTokenRecord> GetRecordAsync(int id, int? ownerId = null);

    /// <summary>
    /// Rotates a token (S77 D7, T590): a linked, delegated copy with a fresh expiry, issuance's rules checked again with
    /// <paramref name="actorUserId"/> as issuer; the old one ends with the policy's overlap. With <paramref name="ownerId"/>,
    /// another's is not found. The new secret is in the result, once; an owner who did not act is told (T591).
    /// </summary>
    Task<IssuedApiToken> RotateAsync(int id, int actorUserId, int? ownerId = null);

    /// <summary>What the issuer may delegate to a token acting as the owner (themselves when null), refused as issuing would be.</summary>
    Task<ApiTokenDelegable> GetDelegableAsync(int issuerUserId, int? ownerUserId = null);
}
