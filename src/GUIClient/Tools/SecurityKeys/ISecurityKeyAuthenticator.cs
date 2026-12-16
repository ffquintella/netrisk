using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace GUIClient.Tools.SecurityKeys;

/// <summary>
/// A FIDO2 authenticator spoken to directly (CTAP2 over USB HID, T446). The desktop builds clientDataJSON itself, so this
/// layer only ever sees its hash: what the key signs is decided by <see cref="NativeSecurityKeySignIn"/> and
/// <see cref="NativeSecurityKeyEnrolment"/>, which are tested against a fake of this interface.
/// </summary>
public interface ISecurityKeyAuthenticator
{
    /// <summary>
    /// One assertion, with the key's PIN verified first (user verification is required, S60 D2). Throws
    /// <see cref="SecurityKeyException"/> for every key-side failure, <see cref="SecurityKeyFailure.Cancelled"/> included.
    /// </summary>
    Task<SecurityKeyAssertion> GetAssertionAsync(SecurityKeyAssertionRequest request, ISecurityKeyPrompts prompts,
        CancellationToken cancellationToken);

    /// <summary>A new discoverable credential, with the key's PIN verified first. Throws <see cref="SecurityKeyException"/>.</summary>
    Task<SecurityKeyAttestation> MakeCredentialAsync(SecurityKeyCredentialRequest request, ISecurityKeyPrompts prompts,
        CancellationToken cancellationToken);
}

/// <summary>What the dialog is asked for while a ceremony runs. Called from the ceremony's thread, never the UI's.</summary>
public interface ISecurityKeyPrompts
{
    /// <summary>Which ceremony runs now: the dialog names it (sign in, prove it is you, register, confirm).</summary>
    void StageChanged(SecurityKeyCeremonyStage stage);

    /// <summary>The key's PIN, typed in the dialog. Null cancels the ceremony. The PIN is never stored or logged.</summary>
    Task<string?> RequestPinAsync(SecurityKeyPinRequest request, CancellationToken cancellationToken);

    /// <summary>The key waits for a touch.</summary>
    void TouchRequested();

    /// <summary>The key was touched, or the wait ended.</summary>
    void TouchCompleted();

    /// <summary>Between the requester's own key and the new one: true once the user swapped keys, false to cancel.</summary>
    Task<bool> ConfirmKeySwapAsync(CancellationToken cancellationToken);
}

public enum SecurityKeyCeremonyStage
{
    SignIn,

    /// <summary>The requester's own key proves who asks for the ticket (S60 proof table, key requesters).</summary>
    Proof,
    Register,

    /// <summary>The new key answers one assertion before it may sign in (S60 D7).</summary>
    Confirm
}

/// <param name="RetriesRemaining">What the key reports before it blocks its PIN; null when it does not say.</param>
/// <param name="IsRetry">The previous PIN was wrong.</param>
public sealed record SecurityKeyPinRequest(int? RetriesRemaining, bool IsRetry);

/// <param name="RpId">The relying-party id, already checked against the server address.</param>
/// <param name="ClientDataHash">SHA-256 of the clientDataJSON the desktop built.</param>
/// <param name="AllowCredentialIds">Empty for the usernameless sign-in (S60 D1).</param>
public sealed record SecurityKeyAssertionRequest(string RpId, byte[] ClientDataHash,
    IReadOnlyList<byte[]> AllowCredentialIds);

public sealed record SecurityKeyAssertion(byte[] CredentialId, byte[] AuthenticatorData, byte[] Signature,
    byte[]? UserHandle);

public sealed record SecurityKeyCredentialRequest(
    string RpId,
    string RpName,
    byte[] UserId,
    string UserName,
    string UserDisplayName,
    byte[] ClientDataHash,
    IReadOnlyList<int> Algorithms,
    IReadOnlyList<byte[]> ExcludeCredentialIds);

/// <param name="EncodedAttestationStatement">The attestation statement exactly as the key encoded it (CBOR).</param>
public sealed record SecurityKeyAttestation(byte[] CredentialId, string Format, byte[] AuthenticatorData,
    byte[] EncodedAttestationStatement);

/// <summary>Why a key-side step failed. Each has its own message, in all three resource files.</summary>
public enum SecurityKeyFailure
{
    NoKey,
    MoreThanOneKey,

    /// <summary>Windows: raw FIDO HID access needs an elevated process (Windows 10 1903 and later).</summary>
    ElevationRequired,
    PinNotSet,
    PinInvalid,

    /// <summary>The FIDO application's PIN retries are exhausted: only a reset, which erases its credentials, unblocks it.</summary>
    PinBlocked,

    /// <summary>Three wrong PINs in a row: the key must be removed and inserted again.</summary>
    PinAuthBlocked,
    Timeout,
    Cancelled,
    NoCredentials,
    AlreadyRegistered,
    NotUserVerified,
    Unsupported,
    DeviceError
}

/// <summary>A key-side failure. The message is for the log; the user sees the <see cref="Failure"/>'s own text.</summary>
public sealed class SecurityKeyException(SecurityKeyFailure failure, string? detail = null, Exception? inner = null)
    : Exception(detail ?? failure.ToString(), inner)
{
    public SecurityKeyFailure Failure { get; } = failure;
}
