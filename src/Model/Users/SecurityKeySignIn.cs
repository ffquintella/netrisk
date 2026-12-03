using DAL.Enums;

namespace Model.Users;

/// <summary>The body of <c>PUT /Users/{id}/security-key/enrolment-required</c> (S60, T438).</summary>
public class SecurityKeyEnrolmentRequiredRequest
{
    public bool Required { get; set; }
}

/// <summary>An account's sign-in state as the administrator's routes answer it (S60, "Account states").</summary>
public class SecurityKeySignInState
{
    public int UserId { get; set; }

    public SignInMethod SignInMethod { get; set; }

    /// <summary>The stored flag. Whether the account must enrol also depends on the hardware policy and its keys.</summary>
    public bool EnrolmentRequired { get; set; }

    /// <summary>Whether this request changed the flag; false when it already held the requested value.</summary>
    public bool Changed { get; set; }
}
