namespace Model.Authentication.WebAuthn;

/// <summary>
/// One registered authenticator, as the account screen shows it (Track 4 milestone 4.3.3, S60 "Managing keys").
///
/// No public key and no credential id: neither is a secret, but neither is any use to a client
/// either, and a list endpoint that returns key material invites someone to start comparing it.
/// </summary>
public class WebAuthnCredentialView
{
    public int Id { get; set; }

    public int UserId { get; set; }

    public string Name { get; set; } = string.Empty;

    public string? AttestationFormat { get; set; }

    /// <summary>The authenticator model id. Only as trustworthy as the attestation that carried it (S60 policy table).</summary>
    public string? AaGuid { get; set; }

    public bool IsBackupEligible { get; set; }

    public bool IsBackedUp { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime? LastUsedAt { get; set; }

    public DateTime? RevokedAt { get; set; }

    /// <summary>When the key answered its confirmation assertion. Null: pending, and a pending key never signs in.</summary>
    public DateTime? ConfirmedAt { get; set; }

    /// <summary>True while the key has not answered its confirmation assertion.</summary>
    public bool IsPending => ConfirmedAt == null;

    /// <summary>Who registered the key, when it was not the account itself (an administrator, on behalf).</summary>
    public int? RegisteredById { get; set; }

    public string? RegisteredByName { get; set; }

    /// <summary>The transports the authenticator reported at registration (usb, nfc, …), comma-separated.</summary>
    public string? Transports { get; set; }
}

/// <summary>
/// The options a browser needs to run a ceremony, plus the handle NetRisk uses to find the pending
/// challenge again (Track 4 milestone 4.3.3).
///
/// <see cref="OptionsJson"/> is passed to the browser verbatim. Serializing it here rather than
/// re-modelling the WebAuthn option types means the ceremony cannot fail because NetRisk's copy of the
/// spec's JSON drifted from the library's.
/// </summary>
public class WebAuthnCeremonyOptions
{
    /// <summary>Opaque handle. The browser sends it back so the server can find the challenge.</summary>
    public string CeremonyId { get; set; } = string.Empty;

    /// <summary>The <c>PublicKeyCredentialCreationOptions</c> or <c>PublicKeyCredentialRequestOptions</c> JSON.</summary>
    public string OptionsJson { get; set; } = string.Empty;

    public int ExpiresInSeconds { get; set; }
}

/// <summary>Why a registration was refused. Recorded, and mapped to a sentence by the ceremony page.</summary>
public enum SecurityKeyRegistrationFailure
{
    None = 0,

    /// <summary>The ceremony expired, was already answered, or was never issued.</summary>
    Expired = 1,

    Malformed = 2,

    /// <summary>The response's user-verified flag was clear: the key has no PIN or did not ask for it (D2).</summary>
    UserNotVerified = 3,

    /// <summary>The credential is backup-eligible (a synced passkey) and <c>deviceBoundOnly</c> is on (D3).</summary>
    BackupEligible = 4,

    /// <summary>The authenticator model is not on <c>allowedAaguids</c>, or its attestation could not be verified.</summary>
    AuthenticatorNotAllowed = 5,

    /// <summary>This credential is already registered.</summary>
    Duplicate = 6,

    /// <summary>The library refused the response (origin, challenge, relying party, signature, …).</summary>
    VerificationFailed = 7
}

/// <summary>Result of completing a registration ceremony.</summary>
public class WebAuthnRegistrationResult
{
    public bool Success { get; init; }

    public string? Error { get; init; }

    public SecurityKeyRegistrationFailure Failure { get; init; }

    /// <summary>The stored credential, pending until its confirmation assertion succeeds.</summary>
    public WebAuthnCredentialView? Credential { get; init; }

    public static WebAuthnRegistrationResult Ok(WebAuthnCredentialView credential) =>
        new() { Success = true, Credential = credential };

    public static WebAuthnRegistrationResult Fail(string error,
        SecurityKeyRegistrationFailure failure = SecurityKeyRegistrationFailure.VerificationFailed) =>
        new() { Success = false, Error = error, Failure = failure };
}

/// <summary>Why an assertion was refused. Never shown to an anonymous caller: the key sign-in answers one sentence.</summary>
public enum SecurityKeyAssertionFailure
{
    None = 0,
    Expired = 1,
    Malformed = 2,

    /// <summary>No stored credential has this id.</summary>
    UnknownCredential = 3,

    /// <summary>The key has not answered its confirmation assertion.</summary>
    PendingCredential = 4,

    RevokedCredential = 5,

    /// <summary>The credential belongs to another account than the ceremony was issued for.</summary>
    WrongAccount = 6,

    /// <summary>The user-verified flag was clear.</summary>
    UserNotVerified = 7,

    /// <summary>The signature counter did not advance: the documented signal of a cloned key.</summary>
    PossibleClone = 8,

    VerificationFailed = 9
}

/// <summary>Result of completing an authentication ceremony.</summary>
public class WebAuthnAssertionResult
{
    public bool Success { get; init; }

    /// <summary>The account the credential belongs to, whenever the credential was found (success or not).</summary>
    public int? UserId { get; init; }

    /// <summary>The <c>webauthn_credentials.id</c> row, whenever the credential was found.</summary>
    public int? CredentialRowId { get; init; }

    public string? Error { get; init; }

    public SecurityKeyAssertionFailure Failure { get; init; }

    /// <summary>
    /// True when the authenticator's signature counter did not advance, which the spec names as the
    /// signal of a cloned credential. The assertion is refused, and this is what says why.
    /// </summary>
    public bool CounterRegression => Failure == SecurityKeyAssertionFailure.PossibleClone;

    public static WebAuthnAssertionResult Ok(int userId, int credentialRowId) =>
        new() { Success = true, UserId = userId, CredentialRowId = credentialRowId };

    public static WebAuthnAssertionResult Fail(string error, SecurityKeyAssertionFailure failure,
        int? userId = null, int? credentialRowId = null) =>
        new() { Success = false, Error = error, Failure = failure, UserId = userId, CredentialRowId = credentialRowId };
}

/// <summary>Whether an account must still enrol a security key, and why or why not (S60 "Account states").</summary>
public class HardwareFactorStatus
{
    public int UserId { get; set; }

    /// <summary>The account must enrol a key: the sign-in gate marks its sessions enrolment-only.</summary>
    public bool Required { get; set; }

    /// <summary>Confirmed, unrevoked keys: the only ones that can sign in.</summary>
    public int RegisteredAuthenticators { get; set; }

    /// <summary>Registered keys still waiting for their confirmation assertion.</summary>
    public int PendingAuthenticators { get; set; }

    /// <summary>True when the account has nothing left to enrol.</summary>
    public bool Satisfied { get; set; }

    /// <summary>What the account still has to do, in words the UI can show unchanged.</summary>
    public string? Guidance { get; set; }
}
