namespace Model.Findings;

/// <summary>
/// What the on-behalf rule (T583, S77 G3) says about issuing an API token that acts as another user. The issuer is the
/// caller; the owner is the user the token acts as. Issuing for oneself is always <see cref="Allowed"/>.
/// </summary>
public enum ApiTokenOnBehalfDecision
{
    Allowed = 0,

    /// <summary>The owner does not exist or is disabled. One answer for both, so the refusal says nothing more.</summary>
    OwnerUnavailable = 1,

    /// <summary>The owner is an administrator and the issuer is not.</summary>
    OwnerIsAdministrator = 2,

    /// <summary>The owner holds a permission key the issuer does not.</summary>
    OwnerHoldsPermissionIssuerLacks = 3,

    /// <summary>The owner's entity scope reaches an entity the issuer's does not (global, or an assignment outside it).</summary>
    OwnerScopeWiderThanIssuer = 4
}
