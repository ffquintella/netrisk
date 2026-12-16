using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using Model.Authentication.SecurityKeys;
using Model.Exceptions;

namespace GUIClient.Tools.SecurityKeys;

/// <summary>
/// Registers a key with no browser (T446): the native ticket's stages, each answered by the key here. A key requester first
/// proves it with their own key, then swaps to the new one; the new key registers, then answers one confirmation
/// assertion (S60 D7). The server decides every rule; this only runs the ceremonies it names, for this client's origin.
/// </summary>
public sealed class NativeSecurityKeyEnrolment(
    ISecurityKeysService keys,
    ISecurityKeyAuthenticator authenticator,
    string? serverUrl,
    bool allowsInvalidCertificate)
{
    /// <summary>Proof, register, confirm and the end: a server that names more steps is not followed.</summary>
    private const int MaxSteps = 5;

    /// <param name="ticket">A native ticket from <c>RequestEnrolmentTicketAsync</c>. Never logged.</param>
    /// <param name="keyName">The name the new key is stored under; null lets the server name it.</param>
    public async Task<NativeCeremonyResult> RunAsync(string ticket, string? keyName, ISecurityKeyPrompts prompts,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ticket);
        ArgumentNullException.ThrowIfNull(prompts);

        if (allowsInvalidCertificate) return NativeCeremonyResult.Of(NativeCeremonyOutcome.InsecureConnection);

        var origin = NativeClientOrigin.For(serverUrl);
        if (origin == null) return NativeCeremonyResult.Of(NativeCeremonyOutcome.WrongServer);

        string? response = null;
        var provedWithOwnKey = false;

        for (var step = 0; step < MaxSteps; step++)
        {
            SecurityKeyTicketStep current;
            try
            {
                current = await keys.AdvanceEnrolmentTicketAsync(new EnrolmentTicketAdvanceRequest
                {
                    Ticket = ticket, Response = response, Name = keyName
                });
            }
            catch (Exception ex) when (ex is InvalidHttpRequestException or RestComunicationException
                                           or HttpRequestException)
            {
                return NativeCeremonyResult.Of(NativeCeremonyOutcome.Failed);
            }

            (string? Response, NativeCeremonyResult? Ended) answered;
            switch (current.Stage)
            {
                case "proof":
                    answered = await AssertAsync(SecurityKeyCeremonyStage.Proof, current, origin, prompts, cancellationToken);
                    provedWithOwnKey = true;
                    break;
                case "register":
                    answered = await RegisterAsync(current, origin, provedWithOwnKey, prompts, cancellationToken);
                    provedWithOwnKey = false;
                    break;
                case "confirm":
                    answered = await AssertAsync(SecurityKeyCeremonyStage.Confirm, current, origin, prompts,
                        cancellationToken);
                    break;
                case "done":
                    return new NativeCeremonyResult(NativeCeremonyOutcome.Succeeded, Switched: current.Switched,
                        OnBehalf: current.OnBehalf);
                default:
                    // "failed", or a stage this client does not know: the server ended the ticket.
                    return new NativeCeremonyResult(NativeCeremonyOutcome.Refused, ServerFailure: current.Failure);
            }

            if (answered.Ended != null) return answered.Ended;
            response = answered.Response;
        }

        return NativeCeremonyResult.Of(NativeCeremonyOutcome.Failed);
    }

    private async Task<(string? Response, NativeCeremonyResult? Ended)> AssertAsync(SecurityKeyCeremonyStage stage,
        SecurityKeyTicketStep step, string origin, ISecurityKeyPrompts prompts, CancellationToken cancellationToken)
    {
        WebAuthnAssertionOptions options;
        try
        {
            options = WebAuthnMessages.ParseAssertionOptions(step.OptionsJson ?? string.Empty);
        }
        catch (FormatException)
        {
            return (null, NativeCeremonyResult.Of(NativeCeremonyOutcome.Failed));
        }

        prompts.StageChanged(stage);
        var (json, result) = await NativeSecurityKeySignIn.AnswerAssertionAsync(authenticator, options, serverUrl, origin,
            prompts, cancellationToken);
        return (json, result);
    }

    private async Task<(string? Response, NativeCeremonyResult? Ended)> RegisterAsync(SecurityKeyTicketStep step,
        string origin, bool provedWithOwnKey, ISecurityKeyPrompts prompts, CancellationToken cancellationToken)
    {
        WebAuthnCreationOptions options;
        try
        {
            options = WebAuthnMessages.ParseCreationOptions(step.OptionsJson ?? string.Empty);
        }
        catch (FormatException)
        {
            return (null, NativeCeremonyResult.Of(NativeCeremonyOutcome.Failed));
        }

        if (!NativeClientOrigin.IsRelyingPartyIdAllowed(options.RelyingPartyId, serverUrl))
            return (null, NativeCeremonyResult.Of(NativeCeremonyOutcome.WrongServer));

        // The key that proved the requester is still plugged in; the new one replaces it before it is asked anything.
        try
        {
            if (provedWithOwnKey && !await prompts.ConfirmKeySwapAsync(cancellationToken))
                return (null, NativeCeremonyResult.Of(NativeCeremonyOutcome.Cancelled));
        }
        catch (OperationCanceledException)
        {
            return (null, NativeCeremonyResult.Of(NativeCeremonyOutcome.Cancelled));
        }

        prompts.StageChanged(SecurityKeyCeremonyStage.Register);
        var clientData = NativeClientOrigin.ClientData("webauthn.create", options.Challenge, origin);

        SecurityKeyAttestation attestation;
        try
        {
            attestation = await authenticator.MakeCredentialAsync(new SecurityKeyCredentialRequest(options.RelyingPartyId,
                options.RelyingPartyName, options.UserId, options.UserName, options.UserDisplayName,
                NativeClientOrigin.Hash(clientData), options.Algorithms, options.ExcludeCredentials), prompts,
                cancellationToken);
        }
        catch (SecurityKeyException ex)
        {
            return (null, NativeCeremonyResult.Key(ex.Failure));
        }
        catch (OperationCanceledException)
        {
            return (null, NativeCeremonyResult.Of(NativeCeremonyOutcome.Cancelled));
        }

        if (!NativeClientOrigin.AuthenticatorDataNames(attestation.AuthenticatorData, options.RelyingPartyId))
            return (null, NativeCeremonyResult.Key(SecurityKeyFailure.DeviceError));

        if (!NativeClientOrigin.IsUserVerified(attestation.AuthenticatorData))
            return (null, NativeCeremonyResult.Key(SecurityKeyFailure.NotUserVerified));

        return (WebAuthnMessages.AttestationJson(attestation, clientData), null);
    }
}
