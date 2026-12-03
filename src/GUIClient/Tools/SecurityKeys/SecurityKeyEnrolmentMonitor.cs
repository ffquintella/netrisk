using System;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using Model.Exceptions;

namespace GUIClient.Tools.SecurityKeys;

public enum EnrolmentWatchOutcome
{
    /// <summary>The session is gone: confirming a key revokes it (S60), so the user signs in again with the key.</summary>
    SessionEnded,

    /// <summary>The session lives and no longer has to enrol (an administrator cleared the flag).</summary>
    Released
}

/// <summary>
/// Watches an enrolment-only session after the ticket was opened (S60 "Forced at next sign-in", T440). It asks for the
/// caller's own key list, one of the routes that session may reach: a 401 means the key was confirmed and the session
/// revoked; a live session whose account no longer must enrol is released. Anything else is transient and retried.
/// </summary>
public sealed class SecurityKeyEnrolmentMonitor(
    IAuthenticationService authentication,
    ISecurityKeysService keys,
    Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(3);

    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;

    public async Task<EnrolmentWatchOutcome> WaitAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            await _delay(Interval, cancellationToken);
            var outcome = await CheckOnceAsync();
            if (outcome != null) return outcome.Value;
        }
    }

    /// <summary>One look: the outcome, or null to keep waiting.</summary>
    public async Task<EnrolmentWatchOutcome?> CheckOnceAsync()
    {
        if (!authentication.IsAuthenticated) return EnrolmentWatchOutcome.SessionEnded;

        try
        {
            await keys.GetMyKeysAsync();
        }
        catch (InvalidHttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
        {
            return EnrolmentWatchOutcome.SessionEnded;
        }
        catch (Exception ex) when (ex is InvalidHttpRequestException or RestComunicationException)
        {
            return null;
        }

        if (await authentication.GetAuthenticatedUserInfoAsync() == 0
            && authentication.AuthenticatedUserInfo is { MustEnrolSecurityKey: false })
            return EnrolmentWatchOutcome.Released;

        return null;
    }
}
