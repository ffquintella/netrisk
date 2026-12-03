using Model.Authentication.WebAuthn;
using ServerServices.Security;

namespace ServerServices.Interfaces;

/// <summary>Why an assertion ceremony was started; each purpose accepts a different set of credentials.</summary>
public enum SecurityKeyAssertionPurpose
{
    /// <summary>The usernameless key sign-in: any confirmed, unrevoked key; the credential names the account.</summary>
    SignIn = 1,

    /// <summary>The confirmation of one pending key, inside its ticket. Mints nothing.</summary>
    Confirm = 2,

    /// <summary>A requester's proof of presence before a ticket proceeds: one of their own confirmed keys.</summary>
    Proof = 3
}

/// <summary>
/// The FIDO2/WebAuthn ceremonies (Track 4 milestone 4.3.3, reworked for S60). Every ceremony requires user verification.
/// A registration stores the key pending; only a confirmation assertion makes it usable, and only for sign-in.
/// The ceremony page is the API's own (S60 T433): the desktop opens it in the system browser.
/// </summary>
public interface IWebAuthnService
{
    /// <summary>A user's authenticators, newest first, pending ones included. Revoked ones only on request.</summary>
    Task<List<WebAuthnCredentialView>> GetCredentialsAsync(int userId, bool includeRevoked = false);

    /// <summary>
    /// Starts a registration for <paramref name="userId"/>: user verification and a discoverable credential required, a
    /// cross-platform authenticator asked for, and only the account's confirmed keys excluded.
    /// </summary>
    Task<WebAuthnCeremonyOptions> BeginRegistrationAsync(int userId, SecurityKeyActor registeredBy,
        string? authenticatorName = null);

    /// <summary>Verifies the attestation against the policy and stores the key pending, with its registration event.</summary>
    /// <param name="authenticatorName">A name typed on the page; overrides the one given at the start, when present.</param>
    Task<WebAuthnRegistrationResult> CompleteRegistrationAsync(string ceremonyId, string attestationJson,
        string? clientAddress = null, string? authenticatorName = null);

    /// <summary>A usernameless sign-in assertion: an empty <c>allowCredentials</c> list.</summary>
    Task<WebAuthnCeremonyOptions> BeginSignInAssertionAsync();

    /// <summary>The assertion that confirms one pending key.</summary>
    Task<WebAuthnCeremonyOptions> BeginConfirmationAssertionAsync(int credentialRowId);

    /// <summary>An assertion from one of <paramref name="userId"/>'s confirmed keys, as proof before a ticket proceeds.</summary>
    Task<WebAuthnCeremonyOptions> BeginProofAssertionAsync(int userId);

    /// <summary>Drops a pending usernameless sign-in ceremony that was replaced. Any other ceremony is left alone.</summary>
    void CancelSignInCeremony(string? ceremonyId);

    /// <summary>
    /// Verifies an assertion for the purpose its ceremony was started with. A counter that does not advance is refused and
    /// written as a <c>PossibleClone</c> event, whether Fido2 or NetRisk noticed it first.
    /// </summary>
    Task<WebAuthnAssertionResult> CompleteAssertionAsync(string ceremonyId, string assertionJson,
        string? clientAddress = null);

    /// <summary>Deletes a key that never confirmed, so the same key can be registered again. False if it is not pending.</summary>
    Task<bool> DeletePendingAsync(int credentialRowId);

    /// <summary>Whether the account must still enrol a key (the sign-in gate's rule) and what it has.</summary>
    Task<HardwareFactorStatus> GetHardwareFactorStatusAsync(int userId);
}
