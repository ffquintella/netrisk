namespace DAL.Enums;

/// <summary>
/// Why an API token was revoked (S77 D7), stored as <c>api_tokens.revocation_reason</c> (int, explicit conversion).
/// Null on a token revoked before database version 139, and on every usable token.
/// </summary>
public enum ApiTokenRevocationReason
{
    /// <summary>A person revoked it.</summary>
    Manual = 1,

    /// <summary>
    /// A rotation replaced it with no overlap (<c>api_tokens_rotation_overlap_hours</c> = 0), so it was revoked at once
    /// (T590). With an overlap the old token is not revoked: it expires at the overlap's end, its successor's
    /// <c>replaces_token_id</c> naming it.
    /// </summary>
    Rotated = 2,

    /// <summary>The user it acts as was removed or deprovisioned.</summary>
    OwnerRemoved = 3,

    /// <summary>A token policy revoked it.</summary>
    Policy = 4
}
