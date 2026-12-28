using System;
using System.Threading;
using System.Threading.Tasks;

namespace GUIClient.Tools.SecurityKeys;

/// <summary>
/// The desktop's half of a step-up (T620): one of the signed-in account's registered keys answers a challenge the server
/// issued for one action. It holds to the rules of the native sign-in (T446): nothing is asked over a connection or for a
/// relying party this client cannot vouch for. The server decides whether the answer counts.
/// </summary>
public static class NativeSecurityKeyStepUp
{
    /// <returns>The assertion JSON with <see cref="NativeCeremonyOutcome.Succeeded"/>; null with any other outcome.</returns>
    public static async Task<(string? Json, NativeCeremonyResult Result)> AnswerAsync(ISecurityKeyAuthenticator authenticator,
        string? optionsJson, string? serverUrl, bool allowsInvalidCertificate, ISecurityKeyPrompts prompts,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(authenticator);
        ArgumentNullException.ThrowIfNull(prompts);

        if (allowsInvalidCertificate) return (null, NativeCeremonyResult.Of(NativeCeremonyOutcome.InsecureConnection));

        var origin = NativeClientOrigin.For(serverUrl);
        if (origin == null) return (null, NativeCeremonyResult.Of(NativeCeremonyOutcome.WrongServer));

        WebAuthnAssertionOptions options;
        try
        {
            options = WebAuthnMessages.ParseAssertionOptions(optionsJson ?? string.Empty);
        }
        catch (FormatException)
        {
            return (null, NativeCeremonyResult.Of(NativeCeremonyOutcome.Failed));
        }

        prompts.StageChanged(SecurityKeyCeremonyStage.Proof);
        var (json, refusal) = await NativeSecurityKeySignIn.AnswerAssertionAsync(authenticator, options, serverUrl, origin,
            prompts, cancellationToken);
        return json == null
            ? (null, refusal ?? NativeCeremonyResult.Of(NativeCeremonyOutcome.Failed))
            : (json, NativeCeremonyResult.Of(NativeCeremonyOutcome.Succeeded));
    }
}
