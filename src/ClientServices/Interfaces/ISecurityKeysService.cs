using Model.Authentication.SecurityKeys;
using Model.Authentication.WebAuthn;
using Model.Users;

namespace ClientServices.Interfaces;

/// <summary>
/// Security keys as the desktop manages them (S60, T440). Refusals are raised, never returned empty: a 422 is a
/// <c>RuleBrokenException</c>, a refused proof a <c>SecurityKeyProofRefusedException</c>, any other refusal an
/// <c>InvalidHttpRequestException</c> with its status, an unreachable server or a 5xx a <c>RestComunicationException</c>.
/// </summary>
public interface ISecurityKeysService
{
    /// <summary><c>GET /WebAuthn/credentials</c>: the caller's own keys, pending ones included.</summary>
    Task<List<WebAuthnCredentialView>> GetMyKeysAsync(bool includeRevoked = false);

    /// <summary><c>GET /WebAuthn/credentials/user/{id}</c>: another user's keys (administrators).</summary>
    Task<List<WebAuthnCredentialView>> GetUserKeysAsync(int userId, bool includeRevoked = false);

    /// <summary><c>GET /WebAuthn/status</c>.</summary>
    Task<HardwareFactorStatus> GetMyStatusAsync();

    /// <summary><c>GET /WebAuthn/status/{userId}</c> (administrators).</summary>
    Task<HardwareFactorStatus> GetUserStatusAsync(int userId);

    /// <summary>
    /// <c>POST /WebAuthn/enrolment-tickets</c>: the registration page to open in the system browser. The ticket is in
    /// the URL fragment, so the caller neither logs nor keeps the URL.
    /// </summary>
    Task<EnrolmentTicketResponse> RequestEnrolmentTicketAsync(EnrolmentTicketRequest request);

    /// <summary><c>PUT /WebAuthn/credentials/{id}/name</c>: renames one of the caller's own keys.</summary>
    Task<WebAuthnCredentialView> RenameMyKeyAsync(int credentialId, string name);

    /// <summary><c>DELETE /WebAuthn/credentials/{id}</c>: removes one of the caller's own keys.</summary>
    Task RemoveMyKeyAsync(int credentialId);

    /// <summary><c>POST /WebAuthn/credentials/{id}/revoke</c> (administrators).</summary>
    Task<WebAuthnCredentialView> RevokeKeyAsync(int credentialId);

    /// <summary><c>PUT /Users/{id}/security-key/enrolment-required</c> (administrators).</summary>
    Task<SecurityKeySignInState> SetEnrolmentRequiredAsync(int userId, bool required);

    /// <summary><c>POST /Users/{id}/security-key/return-to-password</c> (administrators).</summary>
    Task<SecurityKeySignInState> ReturnToPasswordAsync(int userId);

    /// <summary>
    /// <c>POST /Users/{id}/security-key/enrolment-code</c> (administrators): the code in clear, exactly once. The caller
    /// shows it and forgets it; it is never logged, cached or persisted on this side.
    /// </summary>
    Task<SecurityKeyEnrolmentCodeIssued> IssueEnrolmentCodeAsync(int userId);
}
