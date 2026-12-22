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

    /// <summary>
    /// An upsert that found its item (S82 D1.5, Q4): as <see cref="Require"/>, except that the 428 carries the current tag,
    /// so the caller's next request succeeds without a read in between.
    /// </summary>
    public static void RequireOnFound(string? ifMatch, string current, string what)
    {
        var presented = ifMatch?.Trim();
        if (string.IsNullOrEmpty(presented) || presented == "*")
            throw new SystemicRequestException(428, "precondition_required",
                $"This external identity names an existing {what}: send its etag (in this answer) as If-Match to update it.",
                current);
        Require(presented, current);
    }

    /// <summary>
    /// <c>If-None-Match: *</c> makes an upsert create-only (S82 D1.5). Any other value, or one sent with <c>If-Match</c>,
    /// asks for something an upsert does not do, so it is refused rather than ignored.
    /// </summary>
    public static bool CreateOnly(string? ifMatch, string? ifNoneMatch)
    {
        var none = ifNoneMatch?.Trim();
        if (string.IsNullOrEmpty(none)) return false;
        if (none != "*")
            throw SystemicRequestException.InvalidParameter("If-None-Match", "accepts only *, which makes the request create-only");
        if (!string.IsNullOrWhiteSpace(ifMatch))
            throw SystemicRequestException.InvalidParameter("If-Match", "cannot be sent with If-None-Match: *");
        return true;
    }
}
