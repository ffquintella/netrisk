using System;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using Model.Rest;

namespace GUIClient.Tools;

/// <summary>Result of the device registration check the login window runs on open.</summary>
public sealed record LoginRegistrationOutcome(bool NewlyRegistered, string? RequestId, bool IsAccepted);

/// <summary>
/// IRegistrationService makes blocking HTTP calls; on the UI thread they froze the login window for ~75 s
/// against an unreachable server. RunAsync runs the whole check on a pool thread.
/// </summary>
public static class LoginRegistrationCheck
{
    public static Task<LoginRegistrationOutcome> RunAsync(IRegistrationService registration, string deviceId) =>
        Task.Run(() =>
        {
            var newlyRegistered = false;
            string? requestId = null;

            if (!registration.IsRegistered)
            {
                var result = registration.Register(deviceId);
                if (result.Result == RequestResult.Success)
                {
                    newlyRegistered = true;
                    requestId = result.RequestID;
                }
            }

            var accepted = registration.IsAccepted || registration.CheckAcceptance(deviceId);
            return new LoginRegistrationOutcome(newlyRegistered, requestId, accepted);
        });
}
