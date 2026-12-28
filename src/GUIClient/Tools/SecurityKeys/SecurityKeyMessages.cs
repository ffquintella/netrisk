using System.Collections.Generic;
using System.Linq;

namespace GUIClient.Tools.SecurityKeys;

/// <summary>
/// The resource key the desktop shows for each ceremony state and outcome (T446). Keys only: the view model localizes
/// them, and <c>SecurityKeyMessagesTest</c> checks every one exists in all three resource files.
/// </summary>
public static class SecurityKeyMessages
{
    public static string ForStage(SecurityKeyCeremonyStage stage) => stage switch
    {
        SecurityKeyCeremonyStage.Proof => "SecurityKeyProofStageMSG",
        SecurityKeyCeremonyStage.Register => "SecurityKeyRegisterStageMSG",
        SecurityKeyCeremonyStage.Confirm => "SecurityKeyConfirmStageMSG",
        _ => "SecurityKeyInsertMSG"
    };

    public static string ForKeyFailure(SecurityKeyFailure failure) => failure switch
    {
        SecurityKeyFailure.NoKey => "SecurityKeyNoKeyMSG",
        SecurityKeyFailure.MoreThanOneKey => "SecurityKeyMoreThanOneMSG",
        SecurityKeyFailure.ElevationRequired => "SecurityKeyElevationRequiredMSG",
        SecurityKeyFailure.PinNotSet => "SecurityKeyPinNotSetMSG",
        SecurityKeyFailure.PinInvalid => "SecurityKeyPinInvalidMSG",
        SecurityKeyFailure.PinBlocked => "SecurityKeyPinBlockedMSG",
        SecurityKeyFailure.PinAuthBlocked => "SecurityKeyPinAuthBlockedMSG",
        SecurityKeyFailure.Timeout => "SecurityKeyTimeoutMSG",
        SecurityKeyFailure.NoCredentials => "SecurityKeyNoCredentialsMSG",
        SecurityKeyFailure.AlreadyRegistered => "SecurityKeyAlreadyRegisteredMSG",
        SecurityKeyFailure.NotUserVerified => "SecurityKeyNotVerifiedMSG",
        SecurityKeyFailure.Unsupported => "SecurityKeyUnsupportedMSG",
        _ => "SecurityKeyDeviceErrorMSG"
    };

    /// <summary>A registration the server ended: its lower-camel <c>SecurityKeyRegistrationFailure</c>, or none.</summary>
    public static string ForServerFailure(string? failure) => failure switch
    {
        "userNotVerified" => "SecurityKeyNotVerifiedMSG",
        "backupEligible" => "SecurityKeyBackupEligibleMSG",
        "duplicate" => "SecurityKeyAlreadyRegisteredMSG",
        "authenticatorNotAllowed" => "SecurityKeyModelNotAllowedMSG",
        "expired" => "SecurityKeyRegistrationExpiredMSG",
        _ => "SecurityKeyRegistrationRefusedMSG"
    };

    /// <summary>
    /// What a finished ceremony says; null when it says nothing (success, or the user cancelled). A refused or failed
    /// sign-in keeps the existing uniform sentences; the second factor of a SAML sign-in has its own.
    /// </summary>
    public static string? ForResult(NativeCeremonyResult result, bool enrolment = false, bool secondFactor = false) =>
        result.Outcome switch
        {
            NativeCeremonyOutcome.Succeeded or NativeCeremonyOutcome.Cancelled => null,
            NativeCeremonyOutcome.KeyFailed => ForKeyFailure(result.KeyFailure ?? SecurityKeyFailure.DeviceError),
            NativeCeremonyOutcome.WrongServer => "SecurityKeyWrongServerMSG",
            NativeCeremonyOutcome.InsecureConnection => "SecurityKeyInsecureConnectionMSG",
            NativeCeremonyOutcome.Refused when enrolment => ForServerFailure(result.ServerFailure),
            _ when enrolment => "SecurityKeyRegistrationRefusedMSG",
            _ when secondFactor => "SAMLSecondFactorFailedMSG",
            NativeCeremonyOutcome.StartFailed => "SecurityKeySignInStartFailedMSG",
            NativeCeremonyOutcome.Refused => "SecurityKeySignInRefusedMSG",
            _ => "SecurityKeySignInFailedMSG"
        };

    /// <summary>
    /// What a step-up that brought no answer says (T620); null when the user cancelled. Nothing here is a sign-in, so an
    /// outcome with no cause of its own gets its own sentence instead of the sign-in one.
    /// </summary>
    public static string? ForStepUp(NativeCeremonyResult result) => result.Outcome switch
    {
        NativeCeremonyOutcome.Succeeded or NativeCeremonyOutcome.Cancelled or NativeCeremonyOutcome.KeyFailed
            or NativeCeremonyOutcome.WrongServer or NativeCeremonyOutcome.InsecureConnection => ForResult(result),
        _ => "SecurityKeyStepUpFailedMSG"
    };

    /// <summary>The dialog's own strings, beside the stage and failure keys above.</summary>
    public static readonly string[] DialogKeys =
    [
        "SecurityKeyCeremonyTitle", "SecurityKeyEnterPinMSG", "SecurityKeyWrongPinMSG", "SecurityKeyTouchMSG",
        "SecurityKeySwapMSG", "SecurityKeyPin", "SecurityKeyRegisteredMSG", "SecurityKeyContinue",
        "SecurityKeySubmitPin", "Cancel"
    ];

    /// <summary>Every key this class can hand out, for the resource-completeness test.</summary>
    public static IReadOnlyCollection<string> AllKeys()
    {
        var results = new[]
            {
                NativeCeremonyOutcome.StartFailed, NativeCeremonyOutcome.Refused, NativeCeremonyOutcome.Failed,
                NativeCeremonyOutcome.WrongServer, NativeCeremonyOutcome.InsecureConnection
            }
            .SelectMany(o => new[]
            {
                ForResult(new NativeCeremonyResult(o)), ForResult(new NativeCeremonyResult(o), enrolment: true),
                ForResult(new NativeCeremonyResult(o), secondFactor: true)
            });

        return System.Enum.GetValues<SecurityKeyCeremonyStage>().Select(ForStage)
            .Concat(System.Enum.GetValues<SecurityKeyFailure>().Select(ForKeyFailure))
            .Concat(new[] { "userNotVerified", "backupEligible", "duplicate", "authenticatorNotAllowed", "expired", null }
                .Select(ForServerFailure))
            .Concat(results.OfType<string>())
            .Concat(System.Enum.GetValues<NativeCeremonyOutcome>().Select(o => ForStepUp(new NativeCeremonyResult(o)))
                .OfType<string>())
            .Concat(DialogKeys)
            .ToHashSet();
    }
}
