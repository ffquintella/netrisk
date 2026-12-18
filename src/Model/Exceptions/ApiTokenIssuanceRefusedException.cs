using System;
using Model.Findings;

namespace Model.Exceptions;

/// <summary>
/// An API token was not issued because the on-behalf rule refused its owner (T583, S77 G3). Carries a stable
/// <see cref="Error"/> and the HTTP status the API answers with. The three "more privileged" reasons share one code and
/// one message, so the answer does not say which permission or entity the owner holds beyond the issuer.
/// </summary>
public class ApiTokenIssuanceRefusedException(ApiTokenOnBehalfDecision decision) : Exception(MessageFor(decision))
{
    /// <summary>The owner does not exist or is disabled: 400.</summary>
    public const string OwnerUnavailableError = "owner_unavailable";

    /// <summary>The owner is an administrator, or holds a permission or entity scope the issuer does not: 403.</summary>
    public const string OwnerMorePrivilegedError = "owner_more_privileged";

    public ApiTokenOnBehalfDecision Decision { get; } = decision;

    public string Error => Decision == ApiTokenOnBehalfDecision.OwnerUnavailable
        ? OwnerUnavailableError
        : OwnerMorePrivilegedError;

    public int StatusCode => Decision == ApiTokenOnBehalfDecision.OwnerUnavailable ? 400 : 403;

    private static string MessageFor(ApiTokenOnBehalfDecision decision) =>
        decision == ApiTokenOnBehalfDecision.OwnerUnavailable
            ? "The user the token would act as does not exist or is disabled."
            : "A token may act as another user only when that user is not an administrator and holds no permission " +
              "or entity scope you do not hold.";
}
