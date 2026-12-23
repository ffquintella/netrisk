using DAL.Enums;

namespace DAL.Entities;

/// <summary>
/// A non-interactive, scoped, revocable credential for CI pipelines (Track 3 milestone 3.5.1).
///
/// The secret itself is never stored — only <see cref="SecretHash"/>. A leaked database dump
/// therefore does not hand over working tokens, and there is no code path that can display a token
/// again after issue, which is deliberate: "show me the token again" is the feature that turns a
/// write-only secret into a readable one.
/// </summary>
public class ApiToken
{
    /// <summary>
    /// The <c>nrk_</c> prefix plus this key id is the public half of the token, stored in clear so
    /// a presented token can be looked up in one indexed read rather than by hashing against every
    /// row. It is also what makes a leaked token grep-able by secret scanners.
    /// </summary>
    public const string SecretPrefix = "nrk_";

    public int Id { get; set; }

    /// <summary>Human label — "github-actions-webapp". Not a secret.</summary>
    public string Name { get; set; } = null!;

    /// <summary>
    /// The public key id embedded in the presented token. Unique, random, and safe to log.
    /// </summary>
    public string KeyId { get; set; } = null!;

    /// <summary>Hash of the secret half. Never the secret.</summary>
    public string SecretHash { get; set; } = null!;

    /// <summary>
    /// Granted scopes, comma-separated (<c>vulnerabilities:import,vulnerabilities:read</c>). A
    /// token with no scopes can do nothing, which is the correct default for a mis-created token.
    /// </summary>
    public string Scopes { get; set; } = string.Empty;

    /// <summary>Null means no expiry. Discouraged but permitted for long-lived pipeline identities.</summary>
    public DateTime? ExpiresAt { get; set; }

    /// <summary>
    /// Restricts the token to one entity's data (composes with Track 2.3). Null means the token
    /// inherits the creating user's own scope.
    /// </summary>
    public int? EntityId { get; set; }

    /// <summary>
    /// The user this token acts as. Everything the token does is attributed to them, so a token is
    /// never more privileged than a person who can be asked about it.
    /// </summary>
    public int UserId { get; set; }

    public DateTime CreatedAt { get; set; }

    public int? CreatedById { get; set; }

    /// <summary>
    /// Updated opportunistically on use. Not part of authentication — an unwritable
    /// <c>last_used_at</c> must never fail a valid request — but it is what makes an unused token
    /// findable and revocable.
    /// </summary>
    public DateTime? LastUsedAt { get; set; }

    public DateTime? RevokedAt { get; set; }

    public int? RevokedById { get; set; }

    /// <summary>
    /// Requests per minute allowed for this token, or null for the system default. Per-token rather
    /// than per-user: one misconfigured pipeline should not exhaust a human's budget.
    /// </summary>
    public int? RateLimitPerMinute { get; set; }

    /// <summary>
    /// True for a <i>legacy</i> token, which carries every permission key of its owner, as every token did before
    /// database version 139; false for a <i>delegated</i> token, which carries only the keys in <see cref="Permissions"/>
    /// its owner still holds (S77 D3). The column defaults to 1 so the rows that exist become legacy; the service
    /// writes the value explicitly for every new token.
    /// </summary>
    public bool InheritsUserPermissions { get; set; } = true;

    /// <summary>
    /// Whether the token was issued bound to an entity (S77 G5). The foreign key on <see cref="EntityId"/> is
    /// <c>ON DELETE SET NULL</c>, so deleting the entity nulls the id; this flag is what makes that token stop working
    /// instead of silently carrying its owner's whole scope (<see cref="IsBindingLost"/>).
    /// </summary>
    public bool IsEntityBound { get; set; }

    /// <summary>The token a rotation replaced with this one (S77 D7), or null.</summary>
    public int? ReplacesTokenId { get; set; }

    /// <summary>Why the token was revoked; null while it is not, and on tokens revoked before version 139.</summary>
    public ApiTokenRevocationReason? RevocationReason { get; set; }

    /// <summary>
    /// The source address of the last use, written with <see cref="LastUsedAt"/> at most once a minute (S77 D7, T586).
    /// Up to 45 characters, the longest textual IPv6 form.
    /// </summary>
    public string? LastUsedIp { get; set; }

    /// <summary>
    /// The client networks the token is accepted from (T596, database version 142): canonical CIDR entries joined by
    /// commas, written only through <c>Model.Findings.ApiTokenNetworks</c>. Null is no restriction, as on every older token.
    /// </summary>
    public string? AllowedNetworks { get; set; }

    public virtual User? User { get; set; }

    public virtual User? CreatedBy { get; set; }

    public virtual User? RevokedBy { get; set; }

    public virtual Entity? Entity { get; set; }

    public virtual ApiToken? ReplacesToken { get; set; }

    /// <summary>The permission keys a delegated token may use. Empty, and ignored, for a legacy token.</summary>
    public virtual ICollection<ApiTokenPermission> Permissions { get; set; } = new List<ApiTokenPermission>();

    /// <summary>
    /// True when the token was issued bound to an entity that is gone: the foreign key nulled <see cref="EntityId"/> on
    /// the entity's deletion, and the token must stop working rather than carry its owner's whole scope (S77 G5).
    /// </summary>
    public bool IsBindingLost => IsEntityBound && EntityId == null;

    /// <summary>True when the token is neither revoked, nor past its expiry, nor bound to an entity that is gone.</summary>
    public bool IsUsable(DateTime nowUtc) =>
        RevokedAt == null && (ExpiresAt == null || ExpiresAt > nowUtc) && !IsBindingLost;
}
