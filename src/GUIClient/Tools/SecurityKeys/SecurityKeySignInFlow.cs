using System;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using Model.Authentication.SecurityKeys;

namespace GUIClient.Tools.SecurityKeys;

public enum KeySignInOutcome
{
    Succeeded,
    StartFailed,
    BrowserFailed,
    TimedOut,
    Cancelled,
    Refused,
    Failed
}

/// <summary>
/// One attempt at the desktop key sign-in (S60 "Sign-in", T439): a fresh PKCE verifier and state, a loopback listener,
/// the ceremony in the browser, one callback, and the code exchanged for a session. Avalonia-free, so
/// <c>GUIClient.Tests</c> drives it against a real loopback socket. With <paramref name="secondFactorTicket"/> (T495) it
/// is the key a SAML sign-in asked for: the same flow, started for the SAML-authenticated account only.
/// </summary>
public sealed class SecurityKeySignInFlow(
    IAuthenticationService authentication, Func<string, bool> openBrowser, CallbackPages pages,
    string? secondFactorTicket = null)
{
    /// <summary>The longest the desktop waits for the browser, whatever the server allows.</summary>
    public static readonly TimeSpan MaxWait = TimeSpan.FromMinutes(5);

    /// <summary>Raised with the redirect URI once the listener is up; tests use it to play the browser.</summary>
    public event Action<string>? Listening;

    public async Task<KeySignInOutcome> RunAsync(CancellationToken cancellationToken)
    {
        var verifier = KeySignInPkce.CreateVerifier();
        var state = global::Tools.RandomGenerator.RandomToken();

        using var listener = LoopbackCallbackListener.Start(state, pages);
        Listening?.Invoke(listener.RedirectUri);

        KeySignInStartResponse? started;
        try
        {
            started = secondFactorTicket == null
                ? await authentication.StartSecurityKeySignInAsync(KeySignInPkce.ChallengeFor(verifier),
                    listener.RedirectUri, cancellationToken)
                : await authentication.StartSecurityKeySecondFactorAsync(KeySignInPkce.ChallengeFor(verifier),
                    listener.RedirectUri, secondFactorTicket, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return KeySignInOutcome.Cancelled;
        }

        if (started == null) return KeySignInOutcome.StartFailed;
        if (!openBrowser(started.CeremonyUrl)) return KeySignInOutcome.BrowserFailed;

        var wait = started.ExpiresInSeconds > 0 && TimeSpan.FromSeconds(started.ExpiresInSeconds) < MaxWait
            ? TimeSpan.FromSeconds(started.ExpiresInSeconds)
            : MaxWait;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(wait);

        string code;
        try
        {
            code = await listener.WaitForCodeAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            return cancellationToken.IsCancellationRequested ? KeySignInOutcome.Cancelled : KeySignInOutcome.TimedOut;
        }

        var exchanged = await authentication.CompleteSecurityKeySignInAsync(code, verifier, listener.RedirectUri,
            CancellationToken.None);
        return exchanged switch
        {
            0 => KeySignInOutcome.Succeeded,
            1 => KeySignInOutcome.Refused,
            _ => KeySignInOutcome.Failed
        };
    }
}
