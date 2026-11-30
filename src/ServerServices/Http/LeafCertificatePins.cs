using System.Security.Cryptography;

namespace ServerServices.Http;

/// <summary>
/// One or two SHA-256 pins of a server's DER leaf certificate, current and next (S57 decision 3, T397). Only a parsed
/// value can be put on a request, so a malformed setting is rejected where it is read, at start-up, never at first use.
/// </summary>
public sealed class LeafCertificatePins
{
    public const int MaxPins = 2;

    private const int Sha256Bytes = 32;

    private readonly byte[][] _pins;

    private LeafCertificatePins(byte[][] pins) => _pins = pins;

    /// <summary>The pins as fingerprints (<see cref="Format"/>), for logs. Not secret.</summary>
    public IReadOnlyList<string> Fingerprints => _pins.Select(Format).ToList();

    /// <summary>
    /// Parses one or two comma-separated SHA-256 values of 64 hex characters, colons, case and surrounding spaces
    /// ignored. Anything else (empty, an empty element, a wrong length, a non-hex character, a third value) is an error:
    /// the caller turns the feature off, and never falls back to trust-store validation (S57).
    /// </summary>
    public static bool TryParse(string? configured, out LeafCertificatePins? pins, out string? error)
    {
        pins = null;

        if (string.IsNullOrWhiteSpace(configured))
        {
            error = "No certificate pin is given.";
            return false;
        }

        var elements = configured.Split(',');
        if (elements.Length > MaxPins)
        {
            error = $"At most two certificate pins (current and next) are accepted; {elements.Length} were given.";
            return false;
        }

        var parsed = new List<byte[]>();
        for (var i = 0; i < elements.Length; i++)
        {
            var hex = elements[i].Trim().Replace(":", string.Empty, StringComparison.Ordinal);
            if (hex.Length != Sha256Bytes * 2 || !hex.All(char.IsAsciiHexDigit))
            {
                error = $"Certificate pin {i + 1} is not a SHA-256 value of 64 hex characters.";
                return false;
            }

            var bytes = Convert.FromHexString(hex);
            if (!parsed.Any(p => p.AsSpan().SequenceEqual(bytes))) parsed.Add(bytes);
        }

        pins = new LeafCertificatePins(parsed.ToArray());
        error = null;
        return true;
    }

    /// <summary>
    /// Whether <paramref name="presentedSha256"/> equals any pin. Every pin is compared in fixed time, with no early
    /// exit, so the time taken says nothing about which pin or how many bytes matched.
    /// </summary>
    public bool Matches(ReadOnlySpan<byte> presentedSha256)
    {
        var match = false;

        foreach (var pin in _pins)
            match |= CryptographicOperations.FixedTimeEquals(pin, presentedSha256);

        return match;
    }

    /// <summary>Colon-separated uppercase hex, as <c>openssl x509 -noout -fingerprint -sha256</c> prints it.</summary>
    public static string Format(byte[] sha256) => BitConverter.ToString(sha256).Replace('-', ':');

    public override string ToString() => string.Join(", ", Fingerprints);
}
