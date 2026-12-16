using System;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GUIClient.Tools.SecurityKeys;

/// <summary>
/// What a browser enforces and the desktop now has to (T446): the origin written into clientDataJSON is the one this client
/// connects to, never one a server names, and the relying-party id must be that host or a parent domain of it. A server
/// the desktop is pointed at cannot have the key sign for another site's relying party, which is what stops a relay.
/// </summary>
public static class NativeClientOrigin
{
    /// <summary>
    /// The origin as a browser serializes it: lower-case scheme and ASCII host, the port only when not the default. Null
    /// for anything but https, or http to a loopback host (a browser allows WebAuthn there too, for development).
    /// </summary>
    public static string? For(string? serverUrl)
    {
        if (!Uri.TryCreate(serverUrl, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host)) return null;

        var secure = uri.Scheme == Uri.UriSchemeHttps;
        if (!secure && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)) return null;

        var host = uri.HostNameType == UriHostNameType.IPv6 ? uri.Host : uri.IdnHost;
        return uri.IsDefaultPort ? $"{uri.Scheme}://{host}" : $"{uri.Scheme}://{host}:{uri.Port}";
    }

    /// <summary>The ASCII host the client connects to; null for an unusable address.</summary>
    public static string? HostOf(string? serverUrl) =>
        Uri.TryCreate(serverUrl, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host)
            ? (uri.HostNameType == UriHostNameType.IPv6 ? uri.Host : uri.IdnHost).ToLowerInvariant()
            : null;

    /// <summary>
    /// The WebAuthn rule for an id the server asks for: the host itself, or a domain the host is under. An IP address only
    /// matches itself. No public-suffix list is needed for the relay case: a server can only name a parent of the host the
    /// client was configured with, and a credential registered under another site's id is never reachable from here.
    /// </summary>
    public static bool IsRelyingPartyIdAllowed(string? relyingPartyId, string? serverUrl)
    {
        var host = HostOf(serverUrl);
        if (host == null || string.IsNullOrWhiteSpace(relyingPartyId)) return false;

        var id = relyingPartyId.Trim().ToLowerInvariant();
        if (id.StartsWith('.') || id.EndsWith('.') || id.Contains(':') && !IPAddress.TryParse(id.Trim('[', ']'), out _)
            || id.Contains('/'))
            return false;

        if (string.Equals(id, host, StringComparison.Ordinal)) return true;

        // An IP address has no parent domain, and a single label (localhost, com) is no domain to share.
        if (IPAddress.TryParse(host.Trim('[', ']'), out _) || !id.Contains('.')) return false;
        return host.EndsWith("." + id, StringComparison.Ordinal);
    }

    /// <summary>
    /// The clientDataJSON a browser would build: type, the challenge as the server sent it (re-encoded unpadded), this
    /// client's origin, and <c>crossOrigin: false</c> because no frame is involved.
    /// </summary>
    public static byte[] ClientData(string type, string challenge, string origin) =>
        JsonSerializer.SerializeToUtf8Bytes(new ClientDataDocument(type, WebAuthnEncoding.Base64Url(
            WebAuthnEncoding.FromBase64Url(challenge)), origin, false));

    public static byte[] Hash(byte[] clientData) => SHA256.HashData(clientData);

    /// <summary>The authenticator data names the relying party by its hash: it must be the one the client asked for.</summary>
    public static bool AuthenticatorDataNames(byte[] authenticatorData, string relyingPartyId) =>
        authenticatorData.Length >= 37
        && CryptographicOperations.FixedTimeEquals(authenticatorData.AsSpan(0, 32),
            SHA256.HashData(Encoding.UTF8.GetBytes(relyingPartyId)));

    /// <summary>The UV flag (bit 2) of the authenticator data's flags byte.</summary>
    public static bool IsUserVerified(byte[] authenticatorData) =>
        authenticatorData.Length >= 37 && (authenticatorData[32] & 0x04) != 0;

    private sealed record ClientDataDocument(
        [property: System.Text.Json.Serialization.JsonPropertyName("type")] string Type,
        [property: System.Text.Json.Serialization.JsonPropertyName("challenge")] string Challenge,
        [property: System.Text.Json.Serialization.JsonPropertyName("origin")] string Origin,
        [property: System.Text.Json.Serialization.JsonPropertyName("crossOrigin")] bool CrossOrigin);
}

/// <summary>The base64url WebAuthn uses everywhere: no padding, <c>-</c> and <c>_</c>.</summary>
public static class WebAuthnEncoding
{
    public static string Base64Url(ReadOnlySpan<byte> bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>Throws <see cref="FormatException"/> for anything that is not base64url.</summary>
    public static byte[] FromBase64Url(string value)
    {
        var padded = value.Trim().Replace('-', '+').Replace('_', '/');
        padded += new string('=', (4 - padded.Length % 4) % 4);
        return Convert.FromBase64String(padded);
    }
}
