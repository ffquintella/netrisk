using System;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using Model.Integrations;

namespace GUIClient.Tools.Connectors;

/// <summary>
/// One non-secret field of a connector's connection editor while an operator fills it in (S2 §2.4; T30): text, number
/// or toggle. Plain <see cref="INotifyPropertyChanged"/> and no Avalonia, so <c>GUIClient.Tests</c> compiles it. The
/// rules mirror the host's <c>ConnectorDeclaration</c>; the server's copy is the one that decides.
/// </summary>
public sealed class ConnectorSettingField : INotifyPropertyChanged
{
    public const string TextKind = "text";
    public const string NumberKind = "number";
    public const string ToggleKind = "toggle";

    /// <summary>The host's own bound on a setting value (<c>ConnectorDeclaration.MaxSettingLength</c>).</summary>
    public const int MaxSettingLength = 1024;

    public event PropertyChangedEventHandler? PropertyChanged;

    private string _value;
    private string? _error;

    public ConnectorSettingField(ConnectorFieldView spec, string? loaded, CultureInfo culture)
    {
        Spec = spec;
        Label = ConnectorText.Label(spec, culture);
        Help = ConnectorText.Help(spec, culture);
        LoadedValue = spec.ReadOnly ? spec.DefaultValue ?? string.Empty : loaded ?? string.Empty;
        _value = LoadedValue;
    }

    public ConnectorFieldView Spec { get; }

    public string Key => Spec.Key;

    public string Label { get; }

    public string? Help { get; }

    public bool HasHelp => !string.IsNullOrWhiteSpace(Help);

    public bool IsRequired => Spec.Required;

    /// <summary>A fixed value the operator sees and cannot change; the host accepts nothing else (S2 §2.4).</summary>
    public bool IsReadOnly => Spec.ReadOnly;

    public bool IsEditable => !Spec.ReadOnly;

    /// <summary>Changing this field decides where credentials are sent, so every stored secret must be entered again.</summary>
    public bool BindsSecrets => Spec.BindsSecrets;

    public bool IsText => Is(TextKind);

    public bool IsNumber => Is(NumberKind);

    public bool IsToggle => Is(ToggleKind);

    public int MaxLength => Math.Clamp(Spec.MaxLength, 1, MaxSettingLength);

    /// <summary>The spinner's bounds: the declared range, else the range an <c>int</c> setting can hold.</summary>
    public decimal NumberMinimum => Spec.Minimum ?? int.MinValue;

    public decimal NumberMaximum => Spec.Maximum ?? int.MaxValue;

    /// <summary>The value the connection was loaded with (the default on a new one), for change detection.</summary>
    public string LoadedValue { get; }

    /// <summary>Every kind funnels through this string, because settings are stored string → string (S6 §3).</summary>
    public string Value
    {
        get => _value;
        set
        {
            if (IsReadOnly) return;
            var incoming = value ?? string.Empty;
            if (string.Equals(_value, incoming, StringComparison.Ordinal)) return;
            _value = incoming;
            _error = null;
            RaiseAll();
        }
    }

    public bool BoolValue
    {
        get => bool.TryParse(_value, out var parsed) && parsed;
        set => Value = value ? "true" : "false";
    }

    /// <summary>Null when blank; invariant text, because the value is stored as text.</summary>
    public decimal? NumberValue
    {
        get => long.TryParse(_value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
        set => Value = value is null ? string.Empty : decimal.Truncate(value.Value).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>What is sent: text trimmed, the other kinds as held.</summary>
    public string Normalized => IsText ? _value.Trim() : _value;

    public bool IsChanged => !string.Equals(Normalized, LoadedValue.Trim(), StringComparison.Ordinal);

    public string? Error
    {
        get => _error;
        private set
        {
            if (string.Equals(_error, value, StringComparison.Ordinal)) return;
            _error = value;
            RaiseAll();
        }
    }

    public bool HasError => !string.IsNullOrEmpty(_error);

    /// <summary>Whether the value may be committed, recording the complaint (never the value) when it may not.</summary>
    public bool Validate(Func<string, string> localize)
    {
        Error = Problem(localize);
        return Error is null;
    }

    private string? Problem(Func<string, string> localize)
    {
        if (IsReadOnly) return null;

        var value = Normalized;
        if (value.Length == 0) return IsRequired ? Says(localize, ConnectorTexts.FieldRequired) : null;

        if (IsToggle) return bool.TryParse(value, out _) ? null : Says(localize, ConnectorTexts.FieldNotBoolean);

        if (IsNumber)
        {
            if (!long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) ||
                number is < int.MinValue or > int.MaxValue)
                return Says(localize, ConnectorTexts.FieldNotNumber);
            if (Spec.Minimum is { } min && number < min) return Says(localize, ConnectorTexts.FieldBelowMinimum, min);
            if (Spec.Maximum is { } max && number > max) return Says(localize, ConnectorTexts.FieldAboveMaximum, max);
            return null;
        }

        return TextProblem(value, Spec.Format, MaxLength, Label, localize);
    }

    /// <summary>The host's text rules (length, control characters, format), shared with the secret field.</summary>
    internal static string? TextProblem(string value, string? format, int maxLength, string label,
        Func<string, string> localize)
    {
        if (value.Length > maxLength) return Format(localize, ConnectorTexts.FieldTooLong, label, maxLength);
        if (value.Any(char.IsControl)) return Format(localize, ConnectorTexts.FieldControlChars, label);

        return format switch
        {
            "NoWhitespace" when value.Any(char.IsWhiteSpace) => Format(localize, ConnectorTexts.FieldNoSpaces, label),
            "Identifier" when !value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') =>
                Format(localize, ConnectorTexts.FieldIdentifier, label),
            _ => null
        };
    }

    private string Says(Func<string, string> localize, string key, params object[] values) =>
        Format(localize, key, [Label, ..values]);

    internal static string Format(Func<string, string> localize, string key, params object[] values) =>
        string.Format(CultureInfo.CurrentCulture, localize(key), values);

    private bool Is(string kind) => string.Equals(Spec.Kind, kind, StringComparison.OrdinalIgnoreCase);

    private void RaiseAll()
    {
        foreach (var name in (string[])
                 [nameof(Value), nameof(BoolValue), nameof(NumberValue), nameof(Normalized), nameof(IsChanged),
                     nameof(Error), nameof(HasError)])
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
