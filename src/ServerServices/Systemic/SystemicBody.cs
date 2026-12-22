using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using SharedServices.DataPolicy;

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

    public IReadOnlyCollection<string> Names => _fields.Keys;

    /// <summary>
    /// Text to store, or null when absent. Trimmed; refused (never cut) over <paramref name="maxLength"/>, with control
    /// or formatting characters other than line breaks and tabs, or when it reads like a credential — the agent edit
    /// rule (<c>AgentEditArgs.Text</c>), since what reads like one would be withheld from every reader afterwards.
    /// </summary>
    public string? Text(string name, int maxLength, bool required = false, bool allowEmpty = false)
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
        if (text.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')) ||
            text.Any(c => CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.Format or UnicodeCategory.LineSeparator
                or UnicodeCategory.ParagraphSeparator or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned))
            throw SystemicRequestException.InvalidField(name, "contains control or formatting characters");
        if (EntityPropertyPolicy.LooksLikeSecretValue(text))
            throw SystemicRequestException.InvalidField(name, "reads like a credential, which this API never stores");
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

    /// <summary>True when the field is present and explicitly JSON null.</summary>
    public bool IsNull(string name) => _fields.TryGetValue(name, out var element) && element.ValueKind == JsonValueKind.Null;
}
