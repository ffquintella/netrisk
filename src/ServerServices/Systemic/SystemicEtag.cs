using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ServerServices.Systemic;

/// <summary>
/// The <c>/Systemic/v1</c> entity tag (S77 D6): SHA-256 over exactly the fields a read exposes, quoted base64url. A
/// withheld value is not hashed, so the tag says nothing about it; a write's <c>If-Match</c> must carry it exactly.
/// </summary>
public static class SystemicEtag
{
    public static string Compute(params object?[] exposed)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(exposed);
        var hash = SHA256.HashData(json);
        return "\"" + Convert.ToBase64String(hash).TrimEnd('=').Replace('+', '-').Replace('/', '_') + "\"";
    }

    /// <summary>
    /// Refuses a write whose <c>If-Match</c> is absent or <c>*</c> (428) or names another version (412, carrying the
    /// current tag). A tag is not a secret, so an ordinal comparison is enough.
    /// </summary>
    public static void Require(string? ifMatch, string current)
    {
        var presented = ifMatch?.Trim();
        if (string.IsNullOrEmpty(presented) || presented == "*") throw SystemicRequestException.PreconditionRequired();
        if (!string.Equals(presented, current, StringComparison.Ordinal))
            throw SystemicRequestException.PreconditionFailed(current);
    }
}
