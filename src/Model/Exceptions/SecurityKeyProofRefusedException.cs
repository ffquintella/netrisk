namespace Model.Exceptions;

/// <summary>
/// The proof an enrolment ticket needs (S60 table: the current password, an enrolment code) was missing or wrong. One
/// message for every cause, answered as a 403: the session stays valid, the ticket is simply not issued.
/// </summary>
public class SecurityKeyProofRefusedException() : Exception(UniformMessage)
{
    public const string UniformMessage = "The proof for registering a security key was not accepted.";

    public const string Rule = "security_key_proof_refused";
}
