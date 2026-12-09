using System.Security.Cryptography;
using System.Text;

namespace Model.Authentication.SecurityKeys;

// The request and response bodies of the security-key sign-in (S60, M70). Part 3 (desktop, console, risk portal) calls
// these routes; the ceremony page's own bodies stay in the API, because only that page sends them.

/// <summary>
/// <c>POST /Authentication/key/signin</c> (anonymous): starts a usernameless key sign-in. No login is ever sent (D1).
/// </summary>
public class KeySignInStartRequest
{
    /// <summary>The PKCE S256 challenge: unpadded base64url of SHA-256 of the verifier. See <see cref="KeySignInPkce"/>.</summary>
    public string? CodeChallenge { get; set; }

    /// <summary>
    /// Where the page sends the browser with <c>?code=…</c>: <c>http://127.0.0.1:{port}/…</c>, or an exact entry of
    /// <c>app:allowedRedirectUris</c>. Anything else is a 400 before a ceremony starts.
    /// </summary>
    public string? RedirectUri { get; set; }

    /// <summary>
    /// T495: the ticket a SAML sign-in answered with (<see cref="FederatedSecondFactorChallenge"/>). With it the sign-in is
    /// no longer usernameless: only a key of the SAML-authenticated account is asked for and accepted, and the code goes
    /// only to the client registration that started the SAML sign-in. Single use: any presentation spends it.
    /// </summary>
    public string? SecondFactorTicket { get; set; }
}

/// <summary>
/// T495: what <c>GET /Authentication/AppSAMLToken</c> answers (202) instead of a session when the SAML-authenticated account
/// holds a security key. The identity provider's sign-in is the first factor; no session exists until the key answers a
/// ceremony started with <see cref="Ticket"/> through <c>POST /Authentication/key/signin</c>.
/// </summary>
public class FederatedSecondFactorChallenge
{
    /// <summary>The only method today: <c>securityKey</c>.</summary>
    public string Method { get; set; } = "securityKey";

    /// <summary>Single-use, short-lived, bound to the account and to the client registration. Never logged.</summary>
    public string Ticket { get; set; } = string.Empty;

    public int ExpiresInSeconds { get; set; }
}

/// <summary>The answer to <see cref="KeySignInStartRequest"/>: the client opens <see cref="CeremonyUrl"/> in the system browser.</summary>
public class KeySignInStartResponse
{
    public string RequestId { get; set; } = string.Empty;

    /// <summary>The ceremony page, with the request id in the URL fragment so it reaches no server log.</summary>
    public string CeremonyUrl { get; set; } = string.Empty;

    public int ExpiresInSeconds { get; set; }
}

/// <summary>
/// <c>POST /Authentication/key/token</c> (anonymous, approved <c>ClientId</c> header required): exchanges the code the
/// redirect delivered for a JWT. The redirect URI is sent again and compared exactly, which is what binds the code to it.
/// </summary>
public class KeySignInTokenRequest
{
    public string? Code { get; set; }

    public string? CodeVerifier { get; set; }

    /// <summary>The <see cref="KeySignInStartRequest.RedirectUri"/> the sign-in was started with, byte for byte.</summary>
    public string? RedirectUri { get; set; }
}

/// <summary>
/// <c>POST /Authentication/key/enrolment-code</c> (anonymous, approved <c>ClientId</c> header required): an enrolment code
/// an administrator issued, exchanged for a JWT that is enrolment-only.
/// </summary>
public class EnrolmentCodeSignInRequest
{
    public string? Login { get; set; }

    public string? Code { get; set; }
}

/// <summary>
/// <c>POST /WebAuthn/enrolment-tickets</c>: asks for the page that registers a key. Which proof is needed follows the
/// S60 table: a <c>Password</c> requester sends <see cref="CurrentPassword"/>, a <c>SecurityKey</c> requester answers an
/// assertion on the page, an account that must enrol sends nothing.
/// </summary>
public class EnrolmentTicketRequest
{
    /// <summary>The account the key will belong to. Null or the caller's own id: their own. Another id: administrators only.</summary>
    public int? UserId { get; set; }

    /// <summary>The requester's own current password, when the requester signs in with a password.</summary>
    public string? CurrentPassword { get; set; }

    /// <summary>
    /// A valid enrolment code for the requester's own account, needed in addition to the password when
    /// <c>authentication:securityKey:enrolmentProof = code</c>. Consumed when the ticket is issued.
    /// </summary>
    public string? EnrolmentCode { get; set; }
}

/// <summary>The ticket the registration page runs on: single-use, five minutes, carried in the URL fragment.</summary>
public class EnrolmentTicketResponse
{
    /// <summary>The ceremony page in registration mode, with the ticket in the fragment. Open it in the system browser.</summary>
    public string Url { get; set; } = string.Empty;

    public int ExpiresInSeconds { get; set; }
}

/// <summary><c>PUT /WebAuthn/credentials/{id}/name</c>: renames one of the caller's own keys.</summary>
public class SecurityKeyRenameRequest
{
    public string? Name { get; set; }
}

/// <summary>
/// <c>POST /Users/{id}/security-key/enrolment-code</c> (administrators): the code in clear, returned exactly once. Only its
/// SHA-256 is stored.
/// </summary>
public class SecurityKeyEnrolmentCodeIssued
{
    public int UserId { get; set; }

    /// <summary>20 base32 characters. Shown once to the administrator, who passes it to the user out of band.</summary>
    public string Code { get; set; } = string.Empty;

    public DateTime ExpiresAtUtc { get; set; }

    public int ValidForMinutes { get; set; }
}

/// <summary>
/// The PKCE (RFC 7636, S256) half the client owns: the verifier stays with the client, the challenge goes to
/// <c>POST /Authentication/key/signin</c>. The server computes <see cref="ChallengeFor"/> the same way at token exchange.
/// </summary>
public static class KeySignInPkce
{
    /// <summary>RFC 7636 §4.1 bounds.</summary>
    public const int MinVerifierLength = 43;

    public const int MaxVerifierLength = 128;

    /// <summary>Length of an S256 challenge: unpadded base64url of 32 bytes.</summary>
    public const int ChallengeLength = 43;

    /// <summary>A fresh verifier: 32 bytes of CSPRNG output, unpadded base64url (43 characters).</summary>
    public static string CreateVerifier() => Base64Url(RandomNumberGenerator.GetBytes(32));

    /// <summary>The S256 challenge for <paramref name="verifier"/>.</summary>
    public static string ChallengeFor(string verifier) =>
        Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    /// <summary>RFC 7636 §4.1: 43 to 128 characters of <c>[A-Za-z0-9-._~]</c>.</summary>
    public static bool IsWellFormedVerifier(string? verifier) =>
        verifier is { Length: >= MinVerifierLength and <= MaxVerifierLength } && verifier.All(IsUnreserved);

    /// <summary>A challenge has exactly the shape <see cref="ChallengeFor"/> produces.</summary>
    public static bool IsWellFormedChallenge(string? challenge) =>
        challenge is { Length: ChallengeLength } && challenge.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private static bool IsUnreserved(char c) => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_' or '~';

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
