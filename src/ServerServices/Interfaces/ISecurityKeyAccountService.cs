using DAL.Entities;
using Model.Authentication.SecurityKeys;
using Model.Authentication.WebAuthn;
using Model.Users;
using ServerServices.Security;

namespace ServerServices.Interfaces;

/// <summary>The session that asked for a ticket: revoked by its jti when its account's key is confirmed (S60).</summary>
public sealed record RequesterSession(string Jti, DateTime ExpiresAtUtc);

/// <summary>What confirming a key did to its account.</summary>
/// <param name="Switched">The account was <c>Password</c> and now signs in with a key: its password is destroyed.</param>
/// <param name="FlagCleared">The account had to enrol; the requirement is gone.</param>
public sealed record SecurityKeyConfirmation(int UserId, int CredentialRowId, bool Switched, bool FlagCleared);

/// <summary>
/// The operations that change an account's security-key sign-in state (S60). Each writes its <c>security_key_events</c>
/// rows in the same save as the change. A federated account's identity provider owns its credential (D9 as revised by
/// T495): its key is the second factor its SAML sign-in asks for, so the flag, confirming, revoking and removing a key
/// apply to it, while the return to a password, enrolment codes and the console reset are a <c>RuleBrokenException</c>
/// named <see cref="FederatedAccountRule"/> (a 422).
/// </summary>
public interface ISecurityKeyAccountService
{
    /// <summary>The rule name of the 422 for an operation a federated (<c>Type = "saml"</c>) account cannot take (D9, T495).</summary>
    public const string FederatedAccountRule = "security_key_federated_account";

    /// <summary>The rule name of the 422 for an administrator flagging their own account.</summary>
    public const string OwnAccountRule = "security_key_enrolment_own_account";

    /// <summary>The rule name of the 422 for removing the last confirmed key of a key account.</summary>
    public const string LastKeyRule = "security_key_last_key";

    /// <summary>The rule name of the 422 for returning an administrator to a password while the hardware policy is on.</summary>
    public const string AdministratorPolicyRule = "security_key_administrator_policy";

    /// <summary>
    /// Sets or clears <c>user.security_key_enrolment_required</c> (T438). Throws <c>DataNotFoundException</c> for an unknown
    /// user, and <c>RuleBrokenException</c> for a federated account or for an actor setting the flag on their own account.
    /// Writes nothing, and no event, when the flag already holds the value.
    /// </summary>
    Task<SecurityKeySignInState> SetEnrolmentRequiredAsync(int userId, bool required, SecurityKeyActor actor,
        string? clientAddress, CancellationToken cancellationToken = default);

    /// <summary>
    /// Confirms a pending key after its confirmation assertion (T434). The first key of a <c>Password</c> account switches
    /// it in one save: method, password destroyed, flag cleared, <c>last_password_change_date</c>, events. Then the
    /// requester's own session and any enrolment-code session are revoked, and the user is e-mailed.
    /// </summary>
    Task<SecurityKeyConfirmation> ConfirmKeyAsync(int credentialRowId, SecurityKeyActor requester,
        RequesterSession? requesterSession, string? clientAddress, CancellationToken cancellationToken = default);

    /// <summary>Renames one of the caller's own keys. Another account's key is not found.</summary>
    Task<WebAuthnCredentialView> RenameOwnKeyAsync(int userId, int credentialRowId, string? name, SecurityKeyActor actor,
        string? clientAddress, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes one of the caller's own keys: a pending key is deleted, a confirmed one revoked (the row is kept). Refused
    /// for the last confirmed key of a key account. Sets <c>last_password_change_date</c>.
    /// </summary>
    Task RemoveOwnKeyAsync(int userId, int credentialRowId, SecurityKeyActor actor, string? clientAddress,
        CancellationToken cancellationToken = default);

    /// <summary>An administrator revokes a user's key (T437): the row is kept, sessions end, the user is told.</summary>
    Task<WebAuthnCredentialView> RevokeKeyAsync(int credentialRowId, SecurityKeyActor actor, string? clientAddress,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns a key account to a password (T437): every key revoked, method <c>Password</c>, the flag cleared, sessions
    /// ended, and a password-reset link e-mailed. Refused for an administrator while the hardware policy is on.
    /// </summary>
    Task<SecurityKeySignInState> ReturnToPasswordAsync(int userId, SecurityKeyActor actor, string? clientAddress,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Issues an enrolment code (T437): 20 base32 characters, stored only as SHA-256 in a <c>links</c> row of
    /// <see cref="SecurityKeyEnrolmentCodes.LinkType"/>, replacing any earlier one, and sets the enrolment flag.
    /// </summary>
    Task<SecurityKeyEnrolmentCodeIssued> IssueEnrolmentCodeAsync(int userId, SecurityKeyActor actor, string? clientAddress,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// The console break-glass <c>user resetSignIn</c> (T443), in one save: every unrevoked key revoked, the account's
    /// sessions ended, an enrolment code issued as <see cref="IssueEnrolmentCodeAsync"/> issues one, and a
    /// <c>ConsoleReset</c> event. The sign-in method is left as it is. Federated accounts are refused (422).
    /// </summary>
    Task<SecurityKeyEnrolmentCodeIssued> ResetSignInAsync(int userId, SecurityKeyActor actor, string? clientAddress,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Consumes a code for <paramref name="userId"/> if it is valid: fixed-time comparison, single use, expiry. Writes the
    /// redeemed or refused event. Throttling and the uniform answer are the caller's (<c>KeySignInService</c>).
    /// </summary>
    Task<bool> ConsumeEnrolmentCodeAsync(User user, string? code, string? clientAddress,
        CancellationToken cancellationToken = default);

    /// <summary>Remembers the session an enrolment code opened, so confirming the key revokes it by its jti.</summary>
    void RecordEnrolmentCodeSession(int userId, RequesterSession session);
}
