using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Contracts.Connectors;
using Contracts.Ui;
using Model.Integrations;
using Model.Secrets;

namespace ServerServices.Integrations.Connectors;

/// <summary>A connector's connection editor as the host accepts it, or the reason it is unusable (S2 §2.4).</summary>
public sealed record ConnectorEditor(IReadOnlyList<PluginFieldSpec> Fields, string? Problem)
{
    public bool IsValid => Problem is null;

    public static ConnectorEditor Invalid(string problem) => new([], problem);

    public PluginFieldSpec? Field(string key) => Fields.FirstOrDefault(f => string.Equals(f.Key, key, StringComparison.Ordinal));

    public IEnumerable<PluginFieldSpec> Settings => Fields.Where(f => f.Kind != PluginFieldKind.Secret);

    public IEnumerable<PluginFieldSpec> Secrets => Fields.Where(f => f.Kind == PluginFieldKind.Secret);
}

/// <summary>
/// The host's side of a connector declaration (connector spec S2 §2.4, S6 §3; T34): the invalid-declaration rules, and the
/// first check on every create and update — undeclared keys, kind, range, format, length, required and read-only — before
/// the plugin's own <c>Validate</c>. Pure, so every rule is tested without a database or a plugin on disk. The declaration
/// is an affordance, never a boundary: every bound here is the host's, whatever the plugin asked for.
/// </summary>
public static partial class ConnectorDeclaration
{
    public const int MaxFields = 64;
    public const int MaxSettingLength = 1024;
    public const int MaxSecretLength = 4096;
    public const int MaxReferenceLength = 2048;
    public const int MaxSettingsBytes = 16_384;
    public const int MaxTranslations = 8;
    public const int MaxMessageLength = 500;

    // --- the declaration -------------------------------------------------------------------------------------------------

    /// <summary>The plugin's editor; a <c>DescribeConnection</c> that throws is an invalid declaration, not a crash.</summary>
    public static ConnectorEditor Describe(INetriskIntegrationConnectorPlugin plugin)
    {
        IReadOnlyList<PluginFieldSpec>? fields;
        try
        {
            fields = plugin.DescribeConnection();
        }
        catch (Exception ex)
        {
            return ConnectorEditor.Invalid($"describing its connection editor threw {ex.GetType().Name}");
        }

        var problem = Problem(fields);
        return problem is null ? new ConnectorEditor(fields!.ToList(), null) : ConnectorEditor.Invalid(problem);
    }

    /// <summary>Why the declaration is invalid, or null. Structural faults reject it whole: there is no "before" to fall back to.</summary>
    public static string? Problem(IReadOnlyList<PluginFieldSpec>? fields)
    {
        if (fields is null) return "it declares no connection editor";
        if (fields.Count > MaxFields) return $"it declares {fields.Count} fields and the limit is {MaxFields}";

        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var spec in fields)
        {
            if (spec is null) return "one of its fields is null";

            var key = spec.Key ?? string.Empty;
            if (!SecretReference.OptionKeyPattern.IsMatch(key))
                return $"'{Clip(key, 40)}' is not a usable field key: lower-case, a letter or digit first, then letters, " +
                       "digits, '_', '.' or '-', at most 32 characters";
            if (!keys.Add(key)) return $"it declares the field key '{key}' twice";
            if (!Enum.IsDefined(spec.Kind)) return $"field '{key}' asks for a control kind this host cannot render";
            if (spec.Kind == PluginFieldKind.Choice) return $"field '{key}' is a Choice, which a connector may not declare";
            if (!Enum.IsDefined(spec.Format)) return $"field '{key}' asks for a validation format this host does not know";
            if (string.IsNullOrWhiteSpace(spec.Label)) return $"field '{key}' has no label";
            if (spec.MaxLength < 1) return $"field '{key}' has a maximum length below 1";

            if ((spec.Minimum is not null || spec.Maximum is not null) && spec.Kind != PluginFieldKind.Number)
                return $"field '{key}' declares a range but is not a number";
            if (spec.Minimum > spec.Maximum) return $"field '{key}' has a minimum above its maximum";

            if (spec.Kind == PluginFieldKind.Secret)
            {
                if (spec.ReadOnly || spec.BindsSecrets || spec.DefaultValue is not null)
                    return $"secret field '{key}' may not be read-only, bind secrets or carry a default value";
                continue;
            }

            if (spec.ReadOnly && spec.DefaultValue is null) return $"read-only field '{key}' has no default value";
            if (spec.DefaultValue is not null && ValueProblem(spec, spec.DefaultValue, out _) is not null)
                return $"the default value of field '{key}' breaks the field's own rules";
        }

        return null;
    }

    // --- settings ----------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The settings to store (S6 §3): the declared non-secret fields only, normalised, sorted (ordinal) and bounded in UTF-8
    /// bytes. An absent key takes its default; a <c>ReadOnly</c> one accepts nothing but its default.
    /// </summary>
    public static SortedDictionary<string, string> NormalizeSettings(ConnectorEditor editor,
        IReadOnlyDictionary<string, string?> input)
    {
        if (input.Count > MaxFields)
            throw ConnectorConnectionException.BadRequest(ConnectorErrors.InvalidParameter,
                $"At most {MaxFields} settings may be sent.");

        foreach (var key in input.Keys)
        {
            var field = editor.Field(key);
            if (field is null)
                throw ConnectorConnectionException.BadRequest(ConnectorErrors.FieldNotDeclared,
                    $"'{Clip(key, 40)}' is not a field of this connector.", Clip(key, 40));
            if (field.Kind == PluginFieldKind.Secret)
                throw ConnectorConnectionException.BadRequest(ConnectorErrors.InvalidParameter,
                    $"'{key}' is a secret field; send it under secrets, never as a setting.", key);
        }

        var settings = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var field in editor.Settings)
        {
            var given = input.TryGetValue(field.Key, out var raw);
            string? value;

            if (field.ReadOnly)
            {
                if (given && !string.IsNullOrEmpty(raw) && !string.Equals(raw, field.DefaultValue, StringComparison.Ordinal))
                    throw ConnectorConnectionException.BadRequest(ConnectorErrors.FieldReadOnly,
                        $"'{field.Key}' is read-only and accepts only its fixed value.", field.Key);
                value = field.DefaultValue;
            }
            else
            {
                value = given ? raw : field.DefaultValue;
            }

            if (string.IsNullOrEmpty(value))
            {
                if (field.Required)
                    throw ConnectorConnectionException.BadRequest(ConnectorErrors.InvalidParameter,
                        $"'{field.Key}' is required.", field.Key);
                continue;
            }

            var problem = ValueProblem(field, value, out var normalized);
            if (problem is not null)
                throw ConnectorConnectionException.BadRequest(ConnectorErrors.InvalidParameter, $"'{field.Key}' {problem}",
                    field.Key);
            settings[field.Key] = normalized;
        }

        var bytes = Encoding.UTF8.GetByteCount(Serialize(settings));
        if (bytes > MaxSettingsBytes)
            throw ConnectorConnectionException.BadRequest(ConnectorErrors.InvalidParameter,
                $"The settings take {bytes} bytes and the limit is {MaxSettingsBytes}.");

        return settings;
    }

    /// <summary>What is wrong with <paramref name="value"/> for a non-secret field, or null with its normalised form.</summary>
    public static string? ValueProblem(PluginFieldSpec field, string value, out string normalized)
    {
        normalized = value;
        switch (field.Kind)
        {
            case PluginFieldKind.Toggle:
                if (!bool.TryParse(value, out var flag)) return "must be true or false.";
                normalized = flag ? "true" : "false";
                return null;

            case PluginFieldKind.Number:
                if (!long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) ||
                    number is < int.MinValue or > int.MaxValue)
                    return "must be a whole number.";
                if (number < field.Minimum || number > field.Maximum)
                    return $"must be between {field.Minimum?.ToString(CultureInfo.InvariantCulture) ?? "any"} and " +
                           $"{field.Maximum?.ToString(CultureInfo.InvariantCulture) ?? "any"}.";
                normalized = number.ToString(CultureInfo.InvariantCulture);
                return null;

            case PluginFieldKind.Text:
                return TextProblem(field, value, Math.Clamp(field.MaxLength, 1, MaxSettingLength));

            default:
                return "is not a field that holds a setting.";
        }
    }

    private static string? TextProblem(PluginFieldSpec? field, string value, int maxLength)
    {
        if (value.Length > maxLength) return $"is longer than the {maxLength} characters it accepts.";
        if (value.Any(char.IsControl)) return "may not contain control characters or line breaks.";

        return field?.Format switch
        {
            PluginFieldFormat.NoWhitespace when value.Any(char.IsWhiteSpace) => "may not contain spaces.",
            PluginFieldFormat.Identifier when !value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') =>
                "may contain only letters, digits, '-', '_' and '.'.",
            _ => null
        };
    }

    /// <summary>The stored text: keys sorted, no nulls, so equal settings are equal text (S6 §3).</summary>
    public static string Serialize(IReadOnlyDictionary<string, string> settings) =>
        JsonSerializer.Serialize(new SortedDictionary<string, string>(settings.ToDictionary(kv => kv.Key, kv => kv.Value),
            StringComparer.Ordinal));

    /// <summary>The stored settings, or null when the text is not a JSON object of strings (S6 §3: the connection stays editable).</summary>
    public static Dictionary<string, string>? ParseSettings(string? json)
    {
        try
        {
            var parsed = JsonSerializer.Deserialize<Dictionary<string, string?>>(json ?? "{}");
            return parsed?.Where(kv => kv.Value is not null)
                .ToDictionary(kv => kv.Key, kv => kv.Value!, StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // --- secrets -----------------------------------------------------------------------------------------------------------

    /// <summary>
    /// A secret field's change (S2 §2.4): a typed value and a reference are mutually exclusive, and so is either with a clear;
    /// whitespace around a value is refused, not trimmed; a reference is parsed before it is stored. <paramref name="field"/>
    /// is null when the declaration is unusable and only a stored secret is being rotated.
    /// </summary>
    public static void CheckSecretInput(string key, PluginFieldSpec? field, ConnectorSecretInput input)
    {
        var typed = !string.IsNullOrEmpty(input.Value);
        var reference = !string.IsNullOrWhiteSpace(input.VaultReference);

        if ((typed ? 1 : 0) + (reference ? 1 : 0) + (input.Clear ? 1 : 0) > 1)
            throw ConnectorConnectionException.BadRequest(ConnectorErrors.InvalidParameter,
                $"'{key}' takes a typed value, a vault reference or a clear — one of them.", key);

        if (reference)
        {
            var text = input.VaultReference!.Trim();
            if (text.Length > MaxReferenceLength || !SecretReference.TryParse(text, out _))
                throw ConnectorConnectionException.BadRequest(ConnectorErrors.VaultReferenceInvalid,
                    $"The vault reference of '{key}' is not a vault:v1 or vault:v2 reference.", key);
            return;
        }

        if (!typed) return;

        var value = input.Value!;
        if (value.Length != value.Trim().Length)
            throw ConnectorConnectionException.BadRequest(ConnectorErrors.InvalidParameter,
                $"'{key}' has leading or trailing whitespace, which is refused rather than trimmed.", key);

        // A typed value that reads as a stored form would be stored verbatim by the protector, not encrypted.
        if (SecretReference.IsReference(value) || value.StartsWith("enc:", StringComparison.Ordinal))
            throw ConnectorConnectionException.BadRequest(ConnectorErrors.InvalidParameter,
                $"'{key}' looks like a stored value; send a vault reference as vaultReference.", key);

        var max = field is null ? MaxSecretLength : Math.Clamp(field.MaxLength, 1, MaxSecretLength);
        var problem = TextProblem(field, value, max);
        if (problem is not null)
            throw ConnectorConnectionException.BadRequest(ConnectorErrors.InvalidParameter, $"'{key}' {problem}", key);
    }

    // --- the plugin's own check ------------------------------------------------------------------------------------------

    /// <summary>A plugin's error code as the API returns it: lower-case, else a generic one.</summary>
    public static string ErrorCode(string? code) =>
        code is not null && CodePattern().IsMatch(code) ? code : ConnectorErrors.ValidationFailed;

    /// <summary>
    /// The plugin's message for <paramref name="message"/> in <c>en-US</c> with its values, else the key, through the
    /// host-bounded string table (T28); sanitised and clipped, because it is third-party text on its way to an operator.
    /// </summary>
    public static string Text(INetriskIntegrationConnectorPlugin plugin, ConnectorMessage? message,
        Serilog.ILogger? logger = null)
    {
        if (message?.Key is null) return "The connector refused the connection.";

        return Clip(ConnectorStrings.Load(plugin, logger)
            .Resolve(message.Key, message.Values, CultureInfo.GetCultureInfo(ConnectorStringTable.FallbackCulture)),
            MaxMessageLength);
    }

    [GeneratedRegex("^[a-z][a-z0-9_]{0,63}$")]
    private static partial Regex CodePattern();

    /// <summary>Control characters removed and the text bounded, the cut marked.</summary>
    public static string Clip(string? text, int max)
    {
        var cleaned = new string((text ?? string.Empty).Where(c => !char.IsControl(c)).ToArray()).Trim();
        return cleaned.Length <= max ? cleaned : cleaned[..(max - 1)] + "…";
    }
}
