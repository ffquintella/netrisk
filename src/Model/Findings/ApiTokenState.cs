using System;
using System.Collections.Generic;

namespace Model.Findings;

/// <summary>
/// Where an API token stands, as the administration and self-service lists show and filter it (S77 D8, T590). One value
/// per token, the first that holds in this order: <see cref="Revoked"/>, <see cref="Expired"/>, <see cref="EntityDeleted"/>,
/// <see cref="OwnerDisabled"/>, <see cref="ExpiringSoon"/>, <see cref="Active"/>.
/// </summary>
public enum ApiTokenState
{
    /// <summary>Usable, and not expiring within <see cref="ApiTokenStates.ExpiringSoonDays"/> days.</summary>
    Active = 0,

    /// <summary>Usable, and expiring within <see cref="ApiTokenStates.ExpiringSoonDays"/> days.</summary>
    ExpiringSoon = 1,

    /// <summary>Past its expiry, a rotated token past its overlap included.</summary>
    Expired = 2,

    /// <summary>Revoked, by hand, by a rotation without overlap, or by a policy.</summary>
    Revoked = 3,

    /// <summary>Not revoked nor expired, but its owner is disabled or locked out, so the handler refuses it.</summary>
    OwnerDisabled = 4,

    /// <summary>Issued bound to an entity that was deleted (S77 G5): unusable, never unbound.</summary>
    EntityDeleted = 5
}

/// <summary>The pure rule behind <see cref="ApiTokenState"/>, shared by the server and, later, the desktop.</summary>
public static class ApiTokenStates
{
    /// <summary>A usable token expiring within this many days is <see cref="ApiTokenState.ExpiringSoon"/> (S77 D8, Q12).</summary>
    public const int ExpiringSoonDays = 14;

    /// <summary>The states in which a token authenticates.</summary>
    public static readonly IReadOnlySet<ApiTokenState> Usable =
        new HashSet<ApiTokenState> { ApiTokenState.Active, ApiTokenState.ExpiringSoon };

    /// <summary>The state of a token at <paramref name="nowUtc"/>.</summary>
    /// <param name="bindingLost">The token was issued bound and its entity is gone.</param>
    /// <param name="ownerUsable">The owner is enabled and not locked out.</param>
    public static ApiTokenState Of(DateTime nowUtc, DateTime? revokedAt, DateTime? expiresAt, bool bindingLost,
        bool ownerUsable)
    {
        if (revokedAt != null) return ApiTokenState.Revoked;
        if (expiresAt is { } expiry && expiry <= nowUtc) return ApiTokenState.Expired;
        if (bindingLost) return ApiTokenState.EntityDeleted;
        if (!ownerUsable) return ApiTokenState.OwnerDisabled;
        if (expiresAt is { } soon && soon <= nowUtc.AddDays(ExpiringSoonDays)) return ApiTokenState.ExpiringSoon;
        return ApiTokenState.Active;
    }
}
