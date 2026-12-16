using System;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using Model.Authentication.SecurityKeys;

namespace GUIClient.Tools.SecurityKeys;

public enum NativeCeremonyOutcome
{
    Succeeded,
    Cancelled,

    /// <summary>The server refused to start, or could not be reached.</summary>
    StartFailed,

    /// <summary>The server's relying party does not match the address this client connects to (T446 threat model).</summary>
    WrongServer,

    /// <summary>This installation accepts invalid TLS certificates, so the server's identity is not established.</summary>
    InsecureConnection,

    /// <summary>The key could not answer; <see cref="NativeCeremonyResult.KeyFailure"/> says why.</summary>
    KeyFailed,

    /// <summary>The server refused the answer (the uniform refusal; the cause is in its event log).</summary>
    Refused,
    Failed
}

/// <param name="KeyFailure">Set with <see cref="NativeCeremonyOutcome.KeyFailed"/>.</param>
/// <param name="ServerFailure">An enrolment the server ended: its lower-camel failure, when it gave one.</param>
/// <param name="Switched">An enrolment that switched the account to key sign-in (its sessions ended).</param>
public sealed record NativeCeremonyResult(
    NativeCeremonyOutcome Outcome,
    SecurityKeyFailure? KeyFailure = null,
    string? ServerFailure = null,
    bool Switched = false,
    bool OnBehalf = false)
{
    public static NativeCeremonyResult Of(NativeCeremonyOutcome outcome) => new(outcome);

    public static NativeCeremonyResult Key(SecurityKeyFailure failure) =>
        failure == SecurityKeyFailure.Cancelled
            ? new NativeCeremonyResult(NativeCeremonyOutcome.Cancelled)
            : new NativeCeremonyResult(NativeCeremonyOutcome.KeyFailed, failure);
}

/// <summary>
/// The desktop's key sign-in with no browser (T446): a fresh PKCE verifier, the options from the native route, the
/// clientDataJSON built for this client's own server origin, one assertion from the key, and the verifier and assertion
/// posted together. Avalonia-free, so <c>GUIClient.Tests</c> drives it with a fake authenticator.
/// </summary>
/// <param name="serverUrl">The address this client's REST calls go to (configuration <c>Server</c>).</param>
/// <param name="allowsInvalidCertificate">Whether this installation turned TLS validation off.</param>
public sealed class NativeSecurityKeySignIn(
    IAuthenticationService authentication,
    ISecurityKeyAuthenticator authenticator,
    string? serverUrl,
    bool allowsInvalidCertificate)
{
    /// <summary>With <paramref name="secondFactorTicket"/> (T495) it answers the key a SAML sign-in asked for.</summary>
    public async Task<NativeCeremonyResult> RunAsync(ISecurityKeyPrompts prompts, string? secondFactorTicket,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompts);

        // Without a verified TLS channel to the configured host nothing below means anything: whoever answers could relay
        // the real server's challenge, and the origin this client writes would still be the real one.
        if (allowsInvalidCertificate) return NativeCeremonyResult.Of(NativeCeremonyOutcome.InsecureConnection);

        var origin = NativeClientOrigin.For(serverUrl);
        if (origin == null) return NativeCeremonyResult.Of(NativeCeremonyOutcome.WrongServer);

        prompts.StageChanged(SecurityKeyCeremonyStage.SignIn);

        var verifier = KeySignInPkce.CreateVerifier();
        NativeKeySignInStartResponse? started;
        try
        {
            started = await authentication.StartNativeSecurityKeySignInAsync(KeySignInPkce.ChallengeFor(verifier),
                secondFactorTicket, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return NativeCeremonyResult.Of(NativeCeremonyOutcome.Cancelled);
        }

        if (started == null) return NativeCeremonyResult.Of(NativeCeremonyOutcome.StartFailed);

        WebAuthnAssertionOptions options;
        try
        {
            options = WebAuthnMessages.ParseAssertionOptions(started.OptionsJson);
        }
        catch (FormatException)
        {
            return NativeCeremonyResult.Of(NativeCeremonyOutcome.Failed);
        }

        var answered = await AnswerAssertionAsync(authenticator, options, serverUrl, origin, prompts, cancellationToken);
        if (answered.Json == null) return answered.Result!;

        var exchanged = await authentication.CompleteNativeSecurityKeySignInAsync(started.RequestId, answered.Json,
            verifier, CancellationToken.None);
        return NativeCeremonyResult.Of(exchanged switch
        {
            0 => NativeCeremonyOutcome.Succeeded,
            1 => NativeCeremonyOutcome.Refused,
            _ => NativeCeremonyOutcome.Failed
        });
    }

    /// <summary>
    /// Checks the relying party against this client's host, has the key sign this client's clientDataJSON, and checks
    /// that what came back names that relying party and was user-verified. The JSON on success, the result otherwise.
    /// </summary>
    internal static async Task<(string? Json, NativeCeremonyResult? Result)> AnswerAssertionAsync(
        ISecurityKeyAuthenticator authenticator, WebAuthnAssertionOptions options, string? serverUrl, string origin,
        ISecurityKeyPrompts prompts, CancellationToken cancellationToken)
    {
        // A browser defaults the id to the page's host; the desktop's page is its server address.
        var relyingPartyId = options.RelyingPartyId ?? NativeClientOrigin.HostOf(serverUrl);
        if (!NativeClientOrigin.IsRelyingPartyIdAllowed(relyingPartyId, serverUrl))
            return (null, NativeCeremonyResult.Of(NativeCeremonyOutcome.WrongServer));

        var clientData = NativeClientOrigin.ClientData("webauthn.get", options.Challenge, origin);

        SecurityKeyAssertion assertion;
        try
        {
            assertion = await authenticator.GetAssertionAsync(new SecurityKeyAssertionRequest(relyingPartyId!,
                NativeClientOrigin.Hash(clientData), options.AllowCredentials), prompts, cancellationToken);
        }
        catch (SecurityKeyException ex)
        {
            return (null, NativeCeremonyResult.Key(ex.Failure));
        }
        catch (OperationCanceledException)
        {
            return (null, NativeCeremonyResult.Of(NativeCeremonyOutcome.Cancelled));
        }

        if (!NativeClientOrigin.AuthenticatorDataNames(assertion.AuthenticatorData, relyingPartyId!))
            return (null, NativeCeremonyResult.Key(SecurityKeyFailure.DeviceError));

        // S60 D2: the server refuses it anyway; saying so here names the cause instead of a uniform refusal.
        if (!NativeClientOrigin.IsUserVerified(assertion.AuthenticatorData))
            return (null, NativeCeremonyResult.Key(SecurityKeyFailure.NotUserVerified));

        return (WebAuthnMessages.AssertionJson(assertion, clientData), null);
    }
}
