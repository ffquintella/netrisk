namespace DAL.Enums;

/// <summary>
/// How an account signs in (S60, "Account states") — <c>user.sign_in_method</c>. Values are stored and only ever appended.
/// </summary>
public enum SignInMethod
{
    /// <summary>The password, over HTTP Basic or the risk portal form. Every account until it confirms a security key.</summary>
    Password = 0,

    /// <summary>A FIDO2 security key replaced the password: every path that accepts a password refuses it (T435).</summary>
    SecurityKey = 1
}

/// <summary>
/// What a <c>security_key_events</c> row records (S60, "Schema"). Insert-only, like <c>permission_grant_events</c>; values
/// are stored and only ever appended.
/// </summary>
public enum SecurityKeyEventType
{
    /// <summary>A key was registered and is pending until it answers one assertion (D7).</summary>
    KeyRegistered = 1,

    /// <summary>A pending key answered its assertion and can now sign in.</summary>
    KeyConfirmed = 2,

    /// <summary>An administrator registered a key on another user's account.</summary>
    KeyRegisteredOnBehalf = 3,

    KeyRenamed = 4,

    /// <summary>A key was revoked by an administrator or removed by its owner; the credential row is kept.</summary>
    KeyRevoked = 5,

    SignInSucceeded = 6,

    /// <summary>A key sign-in was refused; the cause is in <c>detail</c>, never on the page (S60, "Failures").</summary>
    SignInRefused = 7,

    /// <summary>A signature counter that did not advance (threat case 15).</summary>
    PossibleClone = 8,

    /// <summary>The account moved between <see cref="SignInMethod.Password"/> and <see cref="SignInMethod.SecurityKey"/>.</summary>
    MethodChanged = 9,

    /// <summary><c>user.security_key_enrolment_required</c> was set (T438).</summary>
    EnrolmentRequiredSet = 10,

    /// <summary><c>user.security_key_enrolment_required</c> was cleared (T438).</summary>
    EnrolmentRequiredCleared = 11,

    EnrolmentCodeIssued = 12,
    EnrolmentCodeRedeemed = 13,
    EnrolmentCodeRefused = 14,

    /// <summary>The console break-glass operation <c>user resetSignIn</c> (T443).</summary>
    ConsoleReset = 15,

    /// <summary>A fresh assertion authorised one action, named in <c>detail</c> (T620: approving a plugin).</summary>
    StepUpAccepted = 16,

    /// <summary>A step-up proof was refused; the cause is in <c>detail</c>, never in the answer.</summary>
    StepUpRefused = 17
}
