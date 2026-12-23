using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using SharedServices.DataPolicy;
using Tools.Security;

namespace ServerServices.Systemic;

/// <summary>
/// A <c>/Systemic/v1</c> request body read against an explicit field list (S77 D6): anything else is a 400
/// <c>unknown_field</c> naming it, so no field reaches a record unless the route lists it (no mass assignment). Names
/// match without regard to case, as model binding does; a name given twice is refused rather than one silently winning.
/// </summary>
public sealed class SystemicBody
{
    private readonly Dictionary<string, JsonElement> _fields;

    private SystemicBody(Dictionary<string, JsonElement> fields) => _fields = fields;

    public static SystemicBody Parse(JsonElement body, IReadOnlyCollection<string> allowed)
    {
        if (body.ValueKind != JsonValueKind.Object)
            throw SystemicRequestException.InvalidBody("The body must be a JSON object. Nothing was written.");

        var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var member in body.EnumerateObject())
        {
            var name = allowed.FirstOrDefault(a => string.Equals(a, member.Name, StringComparison.OrdinalIgnoreCase))
                       ?? throw SystemicRequestException.UnknownField(member.Name);
            if (!fields.TryAdd(name, member.Value))
                throw SystemicRequestException.InvalidBody($"The field '{name}' is given twice. Nothing was written.");
        }

        return new SystemicBody(fields);
    }

    public bool Has(string name) => _fields.ContainsKey(name);

    /// <summary>The raw value of a field, for a reader whose shape no other method here describes (the batch envelope, T691).</summary>
    public bool TryGetElement(string name, out JsonElement element) => _fields.TryGetValue(name, out element);

    public IReadOnlyCollection<string> Names => _fields.Keys;

    /// <summary>
    /// Text to store, or null when absent. Trimmed; refused (never cut) over <paramref name="maxLength"/>, with control
    /// or formatting characters other than line breaks and tabs, or when it reads like a credential — the agent edit
    /// rule (<c>AgentEditArgs.Text</c>), since what reads like one would be withheld from every reader afterwards.
    /// <paramref name="singleLine"/> (T690) refuses line breaks and tabs inside the value as well.
    /// </summary>
    public string? Text(string name, int maxLength, bool required = false, bool allowEmpty = false, bool singleLine = false)
    {
        if (!_fields.TryGetValue(name, out var element))
        {
            if (required) throw SystemicRequestException.InvalidField(name, "is required");
            return null;
        }

        if (element.ValueKind != JsonValueKind.String)
            throw SystemicRequestException.InvalidField(name, "must be a string");

        var text = element.GetString()!.Trim();
        if (text.Length == 0 && (required || !allowEmpty)) throw SystemicRequestException.InvalidField(name, "must not be empty");
        if (text.Length > maxLength) throw SystemicRequestException.InvalidField(name, $"must be at most {maxLength} characters");
        if (singleLine && text.Any(c => c is '\n' or '\r' or '\t'))
            throw SystemicRequestException.InvalidField(name, "must be a single line, without line breaks or tabs");
        if (text.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')) ||
            text.Any(c => CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.Format or UnicodeCategory.LineSeparator
                or UnicodeCategory.ParagraphSeparator or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned))
            throw SystemicRequestException.InvalidField(name, "contains control or formatting characters");
        if (EntityPropertyPolicy.LooksLikeSecretValue(text))
            throw SystemicRequestException.InvalidField(name, "reads like a credential, which this API never stores");
        return text;
    }

    /// <summary>
    /// A URL to store (T692, S82 D3), or null when absent: first every rule of <see cref="Text"/> on one line (so a value
    /// that reads like a credential, a query's <c>token=…</c> included, is refused), then, unless empty, an absolute
    /// <c>http</c>/<c>https</c> URL with no white space or control character (<see cref="ExternalUrlPolicy.TryParseOpenable"/>)
    /// that names no user or password. Stored as sent (trimmed), never normalised; the value is never echoed in a refusal.
    /// </summary>
    public string? Url(string name, int maxLength, bool allowEmpty)
    {
        var text = Text(name, maxLength, allowEmpty: allowEmpty, singleLine: true);
        if (string.IsNullOrEmpty(text)) return text;
        if (!ExternalUrlPolicy.TryParseOpenable(text, out var url))
            throw SystemicRequestException.InvalidField(name, "must be an absolute http or https URL without spaces");
        if (!string.IsNullOrEmpty(url!.UserInfo))
            throw SystemicRequestException.InvalidField(name, "must not name a user or a password");
        return text;
    }

    /// <summary>
    /// A string exactly as sent — not trimmed, not screened — or null when absent or JSON null; anything else is 400
    /// <c>invalid_field</c>. For identifiers, which their own rule validates (<see cref="SystemicExternalIdentity"/>).
    /// </summary>
    public string? Exact(string name)
    {
        if (!_fields.TryGetValue(name, out var element) || element.ValueKind == JsonValueKind.Null) return null;
        if (element.ValueKind != JsonValueKind.String) throw SystemicRequestException.InvalidField(name, "must be a string");
        return element.GetString();
    }

    /// <summary>A whole number from <paramref name="min"/> to <paramref name="max"/>, null when absent or JSON null.</summary>
    public int? Int(string name, int min, int max)
    {
        if (!_fields.TryGetValue(name, out var element) || element.ValueKind == JsonValueKind.Null) return null;
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out var value))
            throw SystemicRequestException.InvalidField(name, "must be a whole number");
        if (value < min || value > max)
            throw SystemicRequestException.InvalidField(name, $"must be from {min} to {max}");
        return value;
    }

    /// <summary>
    /// A flag, null when absent: JSON <c>true</c> or <c>false</c> only. No coercion (T684, S82 D3): a string — even
    /// <c>"true"</c> — a number or JSON null is 400 <c>invalid_field</c>.
    /// </summary>
    public bool? Boolean(string name)
    {
        if (!_fields.TryGetValue(name, out var element)) return null;
        return element.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw SystemicRequestException.InvalidField(name, "must be true or false (a JSON boolean, not a string)")
        };
    }

    /// <summary>
    /// A required array of 1 to <paramref name="maxCount"/> entity ids, each a whole number from 1 (T686, T687), counted as
    /// sent; an id given twice is kept once, in the order first given. Anything else is 400 <c>invalid_field</c>.
    /// </summary>
    public IReadOnlyList<int> Ids(string name, int maxCount)
    {
        if (!_fields.TryGetValue(name, out var element)) throw SystemicRequestException.InvalidField(name, "is required");
        if (element.ValueKind != JsonValueKind.Array)
            throw SystemicRequestException.InvalidField(name, $"must be an array of 1 to {maxCount} ids");
        var count = element.GetArrayLength();
        if (count < 1 || count > maxCount)
            throw SystemicRequestException.InvalidField(name, $"must hold 1 to {maxCount} ids");
        var ids = new List<int>(count);
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt32(out var id) || id < 1)
                throw SystemicRequestException.InvalidField(name, "must hold whole numbers from 1");
            if (!ids.Contains(id)) ids.Add(id);
        }
        return ids;
    }

    /// <summary>
    /// An array of at most <paramref name="maxCount"/> strings, exactly as sent and counted as sent (T689), or null when the
    /// field is absent. JSON null, any other shape, more items or an item that is not a string is 400 <c>invalid_field</c>;
    /// the caller validates each string by its own rule.
    /// </summary>
    public IReadOnlyList<string>? Strings(string name, int maxCount, string shape)
    {
        if (!_fields.TryGetValue(name, out var element)) return null;
        if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() > maxCount ||
            element.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String))
            throw SystemicRequestException.InvalidField(name, shape);
        return element.EnumerateArray().Select(item => item.GetString()!).ToList();
    }

    /// <summary>True when the field is present and explicitly JSON null.</summary>
    public bool IsNull(string name) => _fields.TryGetValue(name, out var element) && element.ValueKind == JsonValueKind.Null;
}
