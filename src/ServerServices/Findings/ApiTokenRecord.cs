using DAL.Entities;
using Model.Findings;

namespace ServerServices.Findings;

/// <summary>Which tokens a list returns (S77 D8, T590). Every filter narrows; none widens.</summary>
public sealed class ApiTokenListFilter
{
    /// <summary>Only the tokens acting as this user — the administration's owner filter, and always the caller for <c>/mine</c>.</summary>
    public int? OwnerId { get; init; }

    /// <summary>Only tokens in this state. Given, it decides alone: <see cref="IncludeRevoked"/> is then not read.</summary>
    public ApiTokenState? State { get; init; }

    /// <summary>Without <see cref="State"/>, whether revoked tokens are listed too (they are not by default, as before).</summary>
    public bool IncludeRevoked { get; init; }
}

/// <summary>
/// A token as the lists show it (S77 D8, T590): the row, with its owner, issuer and bound entity loaded, its state, the
/// keys it was delegated, those it carries now and those that are dormant because its owner no longer holds them, and
/// the token a rotation replaced it with. Never a secret, which is not stored; the row's hash stays on the server.
/// </summary>
public sealed class ApiTokenRecord
{
    public required ApiToken Token { get; init; }

    public required ApiTokenState State { get; init; }

    /// <summary>The keys a delegated token was given; empty for a legacy token.</summary>
    public IReadOnlyList<string> DelegatedPermissions { get; init; } = [];

    /// <summary>
    /// The keys the token carries now: for a delegated token those delegated keys its owner holds (<c>global_scope</c>
    /// when delegated and the owner grants global scope), for a legacy one every key of its owner.
    /// </summary>
    public IReadOnlyList<string> EffectivePermissions { get; init; } = [];

    /// <summary>Delegated keys the owner no longer holds: kept on the token, carried again if the owner regains them.</summary>
    public IReadOnlyList<string> DormantPermissions { get; init; } = [];

    public int? ReplacedByTokenId { get; init; }

    /// <summary>The bound entity's name, when it has one the property policy lets through.</summary>
    public string? EntityName { get; init; }
}
