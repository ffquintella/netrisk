namespace ServerServices.Security;

/// <summary>
/// Where a key sign-in may deliver its code (S60 "Sign-in", threat case 1): <c>http://127.0.0.1:{port}/…</c>, the desktop's
/// loopback listener, or an exact entry of <c>app:allowedRedirectUris</c> (the risk portal). Stricter than the federated
/// sign-in's rule on purpose: no <c>localhost</c> (a name, resolvable elsewhere), no default port, no user info, no fragment.
/// </summary>
public static class KeySignInRedirectPolicy
{
    public const int MaxLength = 2048;

    public static bool IsAllowed(string? redirectUri, SecurityKeyPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);

        if (string.IsNullOrWhiteSpace(redirectUri) || redirectUri.Length > MaxLength) return false;
        if (redirectUri.Any(char.IsControl) || redirectUri.Contains(' ')) return false;
        if (!Uri.TryCreate(redirectUri, UriKind.Absolute, out var uri)) return false;

        // An exact, operator-listed URI: compared ordinally, as the token exchange compares it again.
        if (policy.AllowedRedirectUris.Any(listed => string.Equals(listed, redirectUri, StringComparison.Ordinal)))
            return uri.Fragment.Length == 0 && uri.UserInfo.Length == 0;

        return uri.Scheme == Uri.UriSchemeHttp
               && uri.HostNameType == UriHostNameType.IPv4
               && uri.Host == "127.0.0.1"
               && !uri.IsDefaultPort
               && redirectUri.StartsWith($"http://127.0.0.1:{uri.Port}/", StringComparison.Ordinal)
               && uri.UserInfo.Length == 0
               && uri.Fragment.Length == 0;
    }
}
