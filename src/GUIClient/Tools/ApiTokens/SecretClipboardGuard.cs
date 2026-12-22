using System;
using System.Security.Cryptography;
using System.Text;

namespace GUIClient.Tools.ApiTokens;

/// <summary>
/// Clears the clipboard 60 seconds after a copy only if it still holds the token (T592, S77 "Secret dialog"). It keeps a
/// keyed fingerprint (HMAC-SHA256 under a per-instance random key), never the secret, so the dialog may drop the secret
/// while the timer runs; compared in constant time. Best effort: a clipboard manager may already hold a copy (S77 residual).
/// </summary>
public sealed class SecretClipboardGuard
{
    public static readonly TimeSpan ClearAfter = TimeSpan.FromSeconds(60);

    // An unkeyed hash would be a verifier for guesses; this key dies with the guard.
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);
    private byte[]? _fingerprint;

    /// <summary>Notes that <paramref name="secret"/> was put on the clipboard. Keeps its keyed fingerprint, not the text.</summary>
    public void Remember(string secret)
    {
        ArgumentException.ThrowIfNullOrEmpty(secret);
        Forget();
        _fingerprint = Fingerprint(secret);
    }

    /// <summary>Whether <paramref name="clipboardText"/> is the secret last remembered.</summary>
    public bool StillHolds(string? clipboardText)
    {
        var expected = _fingerprint;
        if (expected == null || string.IsNullOrEmpty(clipboardText)) return false;

        var actual = Fingerprint(clipboardText);
        try
        {
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(actual);
        }
    }

    /// <summary>Drops the fingerprint: after this nothing is cleared.</summary>
    public void Forget()
    {
        if (_fingerprint != null) CryptographicOperations.ZeroMemory(_fingerprint);
        _fingerprint = null;
    }

    private byte[] Fingerprint(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        try
        {
            return HMACSHA256.HashData(_key, bytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }
}
