using System;
using System.Linq;

namespace Model.Findings;

/// <summary>
/// What an API token's principal carries that a tier below the API reads (T591, S77): the scheme name the token handler
/// authenticates under, the claim with the token's public key id, and the audit actor of a write the token makes,
/// <c>"&lt;login&gt; via api token &lt;keyId&gt;"</c>.
/// </summary>
public static class ApiTokenClaims
{
    /// <summary>The authentication scheme, and so the identity's <c>AuthenticationType</c>, of a token request.</summary>
    public const string SchemeName = "ApiToken";

    /// <summary>Claim type carrying the authenticating token's public key id (never its secret).</summary>
    public const string KeyIdClaimType = "api_token_key_id";

    /// <summary>The longest key id kept; the service issues 16 hexadecimal characters and the column holds 64.</summary>
    public const int MaxKeyIdLength = 64;

    /// <summary>The key id when <paramref name="value"/> looks like one the service issues (lowercase hexadecimal), else null.</summary>
    public static string? ParseKeyId(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > MaxKeyIdLength) return null;
        return value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f') ? value : null;
    }

    /// <summary>
    /// The audit actor of a write made with a token: <c>"&lt;login&gt; via api token &lt;keyId&gt;"</c>, at most
    /// <paramref name="maxLength"/> characters. The login is always kept whole (cut only if it alone exceeds the column);
    /// the annotation is what gets shortened. Without a valid key id, the login.
    /// </summary>
    public static string Actor(string login, string? keyId, int maxLength = 64)
    {
        ArgumentNullException.ThrowIfNull(login);
        if (login.Length >= maxLength) return login[..maxLength];
        if (ParseKeyId(keyId) is not { } key) return login;

        var actor = login + " via api token " + key;
        return actor.Length <= maxLength ? actor : actor[..maxLength];
    }
}
