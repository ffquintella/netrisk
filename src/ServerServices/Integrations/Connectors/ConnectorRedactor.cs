using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ServerServices.Integrations.Connectors;

/// <summary>
/// The redaction set of one connector run (connector spec S2 §4, S5 SEC-9): every secret of the connection, whether the
/// plugin asked for it or not, in each form the host can derive from the raw value — as is, JSON-escaped, URL-encoded
/// and Base64 (standard and URL-safe). Callers redact <b>before</b> they clip, so a cut never leaves part of a secret.
/// A string built from two secrets is caught only through its halves; the plugin redacts derived strings itself.
/// </summary>
public sealed partial class ConnectorRedactor
{
    public const string Marker = "[redacted]";

    private readonly object _gate = new();
    private string[] _forms = [];
    private int _shortest = int.MaxValue;

    /// <summary>Adds <paramref name="secret"/> and its derived forms. Safe to call while other threads redact.</summary>
    public void Add(string? secret)
    {
        if (string.IsNullOrEmpty(secret)) return;

        lock (_gate)
        {
            var set = new HashSet<string>(_forms, StringComparer.Ordinal);
            foreach (var form in FormsOf(secret).Where(f => f.Length > 0)) set.Add(form);

            // Longest first, so a form that contains a shorter one is replaced whole.
            var forms = set.OrderByDescending(f => f.Length).ThenBy(f => f, StringComparer.Ordinal).ToArray();
            _shortest = forms.Min(f => f.Length);
            _forms = forms;
        }
    }

    /// <summary>True while no secret is known.</summary>
    public bool IsEmpty => Volatile.Read(ref _forms).Length == 0;

    /// <summary><paramref name="text"/> with every form of every secret replaced by <see cref="Marker"/>.</summary>
    public string? Redact(string? text)
    {
        var forms = Volatile.Read(ref _forms);
        if (string.IsNullOrEmpty(text) || forms.Length == 0 || text.Length < Volatile.Read(ref _shortest)) return text;

        foreach (var form in forms)
            if (text.Contains(form, StringComparison.Ordinal))
                text = text.Replace(form, Marker, StringComparison.Ordinal);
        return text;
    }

    /// <summary>Whether <paramref name="text"/> carries any form of any secret (a cursor that does is refused, not redacted).</summary>
    public bool ContainsSecret(string? text)
    {
        var forms = Volatile.Read(ref _forms);
        return !string.IsNullOrEmpty(text) && forms.Any(form => text.Contains(form, StringComparison.Ordinal));
    }

    /// <summary>
    /// The forms S2 §4 names (Base64 over the UTF-8 bytes), each also quoted once more the way a log renderer (Serilog:
    /// quotes only) or a JSON writer (quotes and backslashes) writes a string, so an escaped secret is still found there.
    /// </summary>
    public static IEnumerable<string> FormsOf(string secret)
    {
        foreach (var form in BaseForms(secret))
        {
            yield return form;
            yield return form.Replace("\"", "\\\"");
            yield return form.Replace("\\", "\\\\").Replace("\"", "\\\"");
        }
    }

    private static IEnumerable<string> BaseForms(string secret)
    {
        yield return secret;
        yield return JsonEncodedText.Encode(secret).Value;
        yield return JsonEncodedText.Encode(secret, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).Value;

        var escaped = Uri.EscapeDataString(secret);
        yield return escaped;
        yield return LowerHex(escaped);
        var form = WebUtility.UrlEncode(secret);
        yield return form;
        yield return LowerHex(form);

        var base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(secret));
        var urlSafe = base64.Replace('+', '-').Replace('/', '_');
        yield return base64;
        yield return base64.TrimEnd('=');
        yield return urlSafe;
        yield return urlSafe.TrimEnd('=');
    }

    private static string LowerHex(string encoded) => PercentEscape().Replace(encoded, m => m.Value.ToLowerInvariant());

    [GeneratedRegex("%[0-9A-F]{2}")]
    private static partial Regex PercentEscape();
}
