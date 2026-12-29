using System;
using Model.Findings;

namespace Model.Exceptions;

/// <summary>
/// An API token was not issued because a rule refused it: the on-behalf rule (T583, S77 G3), the entity binding (T583,
/// S77 G4) or the delegation (T584, S77 D3). Carries a stable <see cref="Error"/> and the HTTP status the API answers
/// with. The three on-behalf "more privileged" reasons share one code and one message, so the answer does not say which
/// permission or entity the owner holds beyond the issuer.
/// </summary>
public class ApiTokenIssuanceRefusedException : Exception
{
    /// <summary>The owner does not exist or is disabled: 400.</summary>
    public const string OwnerUnavailableError = "owner_unavailable";

    /// <summary>The owner is an administrator, or holds a permission or entity scope the issuer does not: 403.</summary>
    public const string OwnerMorePrivilegedError = "owner_more_privileged";

    /// <summary>
    /// The entity the token would be bound to lies outside the issuer's or the owner's scope: 403, decided before the
    /// entity's existence is looked at, so a missing id and a foreign one get the same answer (the T282 rule).
    /// </summary>
    public const string EntityOutsideScopeError = "entity_outside_scope";

    /// <summary>A delegated permission is not one both the issuer and the owner hold: 403.</summary>
    public const string PermissionNotDelegableError = "permission_not_delegable";

    /// <summary>A delegated permission is one no chosen scope requires or allows (S77 D3 rule 2, T587): 400.</summary>
    public const string PermissionNotUsedByScopeError = "permission_not_used_by_scope";

    /// <summary>A chosen scope requires a permission the request does not delegate (S77 D3 rule 3, T587): 400.</summary>
    public const string ScopeNeedsPermissionError = "scope_needs_permission";

    /// <summary>Self-service: the owner already has the policy's maximum of usable tokens (S77 D7, T590): 409.</summary>
    public const string TooManyTokensError = "too_many_tokens";

    /// <summary>Self-service: the name is already one of the owner's usable tokens' (S77 D7, T590): 409.</summary>
    public const string NameInUseError = "name_in_use";

    /// <summary>Rotation of a token that is revoked, bound to a deleted entity or already rotated (T590): 409.</summary>
    public const string TokenNotRotatableError = "token_not_rotatable";

    /// <summary>Rotation of the token the API provisions and rotates itself, the plugin-sync token (T590): 409.</summary>
    public const string SystemTokenError = "system_token";

    /// <summary>
    /// A person's request (own or on behalf) names a scope the catalogue does not offer at issuance — the system-provisioned
    /// <c>plugins:sync</c>, or <c>risks:read</c>, which no action declares (T587, S77 D2): 400.
    /// </summary>
    public const string ScopeNotIssuableError = "scope_not_issuable";

    /// <summary>
    /// A request names a scope without one it needs — <c>entities:move</c> without <c>entities:write</c>, whose writes it
    /// only widens (T719, S82 D10): 400.
    /// </summary>
    public const string ScopeNeedsScopeError = "scope_needs_scope";

    /// <summary>
    /// A request delegates <c>global_scope</c> to a token bound to an entity (S77 D3 rule 4): the binding is the token's
    /// whole reach, so the two contradict each other: 400.
    /// </summary>
    public const string GlobalScopeWithBindingError = "global_scope_with_binding";

    /// <summary>
    /// The owner, through self-service, asked for allowed networks that accept an address the token's current list
    /// refuses, or for no list at all (T596): only a <c>configuration</c> holder widens a token's networks: 403.
    /// </summary>
    public const string AllowedNetworksWidenedError = "allowed_networks_widened";

    /// <summary>A change to a revoked token, which no request can use again (T596): 409.</summary>
    public const string TokenRevokedError = "token_revoked";

    public const string EntityOutsideScopeMessage =
        "The token can be bound only to an entity inside both your entity scope and that of the user it acts as.";

    public ApiTokenIssuanceRefusedException(ApiTokenOnBehalfDecision decision) : base(MessageFor(decision))
    {
        Decision = decision;
        Error = decision == ApiTokenOnBehalfDecision.OwnerUnavailable ? OwnerUnavailableError : OwnerMorePrivilegedError;
        StatusCode = decision == ApiTokenOnBehalfDecision.OwnerUnavailable ? 400 : 403;
    }

    /// <summary>A refusal by a rule other than the on-behalf one; <see cref="Decision"/> is then null.</summary>
    public ApiTokenIssuanceRefusedException(string error, int statusCode, string message) : base(message)
    {
        Error = error;
        StatusCode = statusCode;
    }

    /// <summary>The on-behalf decision, when that rule refused; null for the other rules.</summary>
    public ApiTokenOnBehalfDecision? Decision { get; }

    public string Error { get; }

    public int StatusCode { get; }

    public static ApiTokenIssuanceRefusedException EntityOutsideScope() =>
        new(EntityOutsideScopeError, 403, EntityOutsideScopeMessage);

    private static string MessageFor(ApiTokenOnBehalfDecision decision) =>
        decision == ApiTokenOnBehalfDecision.OwnerUnavailable
            ? "The user the token would act as does not exist or is disabled."
            : "A token may act as another user only when that user is not an administrator and holds no permission " +
              "or entity scope you do not hold.";
}
