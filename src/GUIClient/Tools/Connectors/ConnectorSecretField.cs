using System;
using System.ComponentModel;
using System.Globalization;
using Model.Integrations;
using Model.Secrets;

namespace GUIClient.Tools.Connectors;

/// <summary>What a save does to one secret field. At most one, as the host requires (S2 §2.4).</summary>
public enum ConnectorSecretAction
{
    Keep,
    Replace,
    Reference,
    Clear
}

/// <summary>
/// One secret field of a connector connection, write-only (S2 §2.4, decision D10; T30). The screen learns only whether
/// a value is set and, for a vault-backed one, its reference — a reference names a secret, it is not one. A typed value
/// lives in <see cref="EnteredValue"/>, the masked input's binding target, and nowhere else: no caption, status, error,
/// <see cref="ToString"/> or log line built here contains it (<c>ConnectorSecretFieldTest</c> names that claim).
/// </summary>
public sealed class ConnectorSecretField : INotifyPropertyChanged
{
    /// <summary>The host's own bound on a secret (<c>ConnectorDeclaration.MaxSecretLength</c>).</summary>
    public const int MaxSecretLength = 4096;

    public event PropertyChangedEventHandler? PropertyChanged;

    private readonly Func<string, string> _localize;
    private string _enteredValue = string.Empty;
    private string? _error;
    private bool _vaultAvailable;

    public ConnectorSecretField(string key, ConnectorFieldView? spec, ConnectorSecretState? stored, CultureInfo culture,
        Func<string, string> localize)
    {
        Key = key;
        Spec = spec;
        _localize = localize;
        Label = spec is null ? key : ConnectorText.Label(spec, culture);
        Help = spec is null ? null : ConnectorText.Help(spec, culture);
        IsSet = stored?.IsSet ?? false;
        StoredReference = IsSet ? SecretReference.StoredReferenceOrNull(stored?.VaultReference) : null;
    }

    public string Key { get; }

    /// <summary>Null when the connector's declaration is unusable and only a stored secret can be rotated or cleared.</summary>
    public ConnectorFieldView? Spec { get; }

    public string Label { get; }

    public string? Help { get; }

    public bool HasHelp => !string.IsNullOrWhiteSpace(Help);

    public bool IsRequired => Spec?.Required ?? false;

    public int MaxLength => Math.Clamp(Spec?.MaxLength ?? MaxSecretLength, 1, MaxSecretLength);

    /// <summary>Whether the server holds a value for this field. The value itself never reaches the client.</summary>
    public bool IsSet { get; }

    /// <summary>The vault reference the server holds, or null for a typed (encrypted) value or none.</summary>
    public string? StoredReference { get; }

    public ConnectorSecretAction Action { get; private set; } = ConnectorSecretAction.Keep;

    public string? PendingReference { get; private set; }

    private string? PendingDisplay { get; set; }

    /// <summary>Whether this installation has a usable vault; false hides the picker.</summary>
    public bool VaultAvailable
    {
        get => _vaultAvailable;
        set
        {
            if (_vaultAvailable == value) return;
            _vaultAvailable = value;
            RaiseAll();
        }
    }

    /// <summary>
    /// The masked input's binding target, and the only property that holds a typed value. Starts blank and is never
    /// filled from the server: blank means keep.
    /// </summary>
    public string EnteredValue
    {
        get => _enteredValue;
        set
        {
            var incoming = value ?? string.Empty;
            if (!AcceptsTypedValue || string.Equals(_enteredValue, incoming, StringComparison.Ordinal)) return;
            _enteredValue = incoming;
            Action = incoming.Length == 0 ? ConnectorSecretAction.Keep : ConnectorSecretAction.Replace;
            _error = null;
            RaiseAll();
        }
    }

    /// <summary>The input is usable unless a vault secret was picked or a clear was asked for.</summary>
    public bool AcceptsTypedValue => Action is ConnectorSecretAction.Keep or ConnectorSecretAction.Replace;

    public bool ShowPicker => VaultAvailable && Action != ConnectorSecretAction.Clear;

    public bool CanClear => IsSet && Action != ConnectorSecretAction.Clear;

    public bool CanRevert => Action != ConnectorSecretAction.Keep;

    public bool HasPendingChange => Action != ConnectorSecretAction.Keep;

    /// <summary>Set / not set, and what the next save will do — never the value.</summary>
    public string StatusText => Action switch
    {
        ConnectorSecretAction.Replace => _localize(ConnectorTexts.SecretWillReplace),
        ConnectorSecretAction.Clear => _localize(ConnectorTexts.SecretWillClear),
        ConnectorSecretAction.Reference => Format(ConnectorTexts.SecretWillUseVault,
            PendingDisplay ?? VaultLabel(PendingReference)),
        _ when !IsSet => _localize(ConnectorTexts.SecretNotSet),
        _ when StoredReference is not null => Format(ConnectorTexts.SecretSetFromVault, VaultLabel(StoredReference)),
        _ => _localize(ConnectorTexts.SecretSet)
    };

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

    /// <summary>Records a secret chosen in the vault picker; it replaces anything typed.</summary>
    public void Bind(string reference, string? display)
    {
        if (string.IsNullOrWhiteSpace(reference) || !SecretReference.IsReference(reference.Trim()))
            throw new ArgumentException("A vault reference is required.", nameof(reference));

        _enteredValue = string.Empty;
        PendingReference = reference.Trim();
        PendingDisplay = string.IsNullOrWhiteSpace(display) ? null : display;
        Action = ConnectorSecretAction.Reference;
        _error = null;
        RaiseAll();
    }

    /// <summary>Asks the save to delete the stored value. Only meaningful when one is set.</summary>
    public void MarkClear()
    {
        if (!IsSet) return;
        _enteredValue = string.Empty;
        PendingReference = null;
        PendingDisplay = null;
        Action = ConnectorSecretAction.Clear;
        _error = null;
        RaiseAll();
    }

    /// <summary>Back to "keep what is stored", forgetting anything typed or picked.</summary>
    public void Revert()
    {
        _enteredValue = string.Empty;
        PendingReference = null;
        PendingDisplay = null;
        Action = ConnectorSecretAction.Keep;
        _error = null;
        RaiseAll();
    }

    /// <summary>
    /// Whether the change may be sent. <paramref name="isNew"/> makes a required field mandatory;
    /// <paramref name="mustReenter"/> (a <c>BindsSecrets</c> field changed) makes a stored value no longer kept by a blank.
    /// </summary>
    public bool Validate(bool isNew, bool mustReenter)
    {
        Error = Problem(isNew, mustReenter);
        return Error is null;
    }

    private string? Problem(bool isNew, bool mustReenter)
    {
        switch (Action)
        {
            case ConnectorSecretAction.Keep when isNew && IsRequired:
                return Format(ConnectorTexts.SecretRequired, Label);
            case ConnectorSecretAction.Keep when mustReenter && IsSet:
                return Format(ConnectorTexts.SecretReenter, Label);
            case ConnectorSecretAction.Replace:
                var value = _enteredValue;
                if (value.Length != value.Trim().Length) return Format(ConnectorTexts.SecretWhitespace, Label);
                if (SecretReference.IsReference(value) || value.StartsWith("enc:", StringComparison.Ordinal))
                    return Format(ConnectorTexts.SecretLooksStored, Label);
                return ConnectorSettingField.TextProblem(value, Spec?.Format, MaxLength, Label, _localize);
            default:
                return null;
        }
    }

    /// <summary>The change to send, or null to keep the stored value.</summary>
    public ConnectorSecretInput? ToInput() => Action switch
    {
        ConnectorSecretAction.Replace => new ConnectorSecretInput { Value = _enteredValue },
        ConnectorSecretAction.Reference => new ConnectorSecretInput { VaultReference = PendingReference },
        ConnectorSecretAction.Clear => new ConnectorSecretInput { Clear = true },
        _ => null
    };

    /// <summary>The field and what a save does to it; never the value, because an object can reach a log by accident.</summary>
    public override string ToString() => $"{Key}: {Action}";

    private string VaultLabel(string? reference) =>
        SecretReference.TryParse(reference, out var parsed)
            ? "#" + parsed.ConnectionId.ToString(CultureInfo.InvariantCulture) + ": " + parsed.DisplayKey
            : _localize(ConnectorTexts.SecretVaultUnreadable);

    private string Format(string key, params object[] values) => ConnectorSettingField.Format(_localize, key, values);

    private void RaiseAll()
    {
        foreach (var name in (string[])
                 [
                     nameof(EnteredValue), nameof(Action), nameof(PendingReference), nameof(VaultAvailable),
                     nameof(AcceptsTypedValue), nameof(ShowPicker), nameof(CanClear), nameof(CanRevert),
                     nameof(HasPendingChange), nameof(StatusText), nameof(Error), nameof(HasError)
                 ])
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
