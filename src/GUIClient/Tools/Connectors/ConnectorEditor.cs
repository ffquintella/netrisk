using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using Model.Integrations;

namespace GUIClient.Tools.Connectors;

/// <summary>
/// The connection editor of one plugin-hosted connector, driven by the fields its kind declares (S2 §2.4; T30): the
/// decisions the screen makes before it calls <c>/Connectors</c> — which fields render, what blocks a save (ranges,
/// formats, <c>BindsSecrets</c> re-entry), what is sent, and when Test and Sync are allowed. No Avalonia and no
/// ReactiveUI, so <c>GUIClient.Tests</c> drives it; <c>ConnectorsViewModel</c> only wires it to commands and dialogs.
/// </summary>
public sealed class ConnectorEditor : INotifyPropertyChanged
{
    public const string SecretKind = "secret";
    public const string PluginEngine = "plugin";

    public const string BuiltinEngine = "builtin";
    public const int MaxNameLength = 120;
    public const int MinIntervalHours = 1;
    public const int MaxIntervalHours = 168;

    public event PropertyChangedEventHandler? PropertyChanged;

    private readonly Func<string, string> _localize;
    private readonly string _loadedName;
    private readonly bool _loadedEnabled;
    private readonly int _loadedInterval;
    private readonly int? _loadedEntityId;
    private string _name;
    private bool _enabled;
    private int _syncIntervalHours;
    private int? _entityId;
    private string? _errors;

    private ConnectorEditor(ConnectorKindView? kind, ConnectorConnectionView? connection, CultureInfo culture,
        Func<string, string> localize)
    {
        _localize = localize;
        KindView = kind;
        Connection = connection;
        Kind = connection?.Kind ?? kind?.Kind ?? string.Empty;
        KindCaption = Caption(kind, Kind);
        CanEditSettings = IsUsable(kind);
        IsEngineActive = kind is null || string.Equals(kind.Engine, PluginEngine, StringComparison.OrdinalIgnoreCase);
        Problem = ProblemText(kind, localize);

        _loadedName = _name = connection?.Name ?? string.Empty;
        _loadedEnabled = _enabled = connection?.Enabled ?? true;
        _loadedInterval = _syncIntervalHours =
            connection?.SyncIntervalHours ?? Math.Clamp(kind?.DefaultIntervalHours ?? 24, MinIntervalHours, MaxIntervalHours);
        _loadedEntityId = _entityId = connection?.EntityId;

        var fields = CanEditSettings ? kind!.Fields : [];
        var stored = connection?.Settings ?? new Dictionary<string, string>();
        Settings = fields
            .Where(f => !IsSecret(f))
            .Select(f => new ConnectorSettingField(f, connection is null ? f.DefaultValue : stored.GetValueOrDefault(f.Key),
                culture))
            .ToList();

        var states = (connection?.Secrets ?? []).ToDictionary(s => s.FieldKey, StringComparer.Ordinal);
        Secrets = CanEditSettings
            ? fields.Where(IsSecret)
                .Select(f => new ConnectorSecretField(f.Key, f, states.GetValueOrDefault(f.Key), culture, localize))
                .ToList()
            : states.Values.Select(s => new ConnectorSecretField(s.FieldKey, null, s, culture, localize)).ToList();

        foreach (var field in Settings) field.PropertyChanged += OnFieldChanged;
        foreach (var field in Secrets) field.PropertyChanged += OnFieldChanged;
    }

    /// <summary>A blank connection of <paramref name="kind"/>, pre-filled with the declared defaults.</summary>
    public static ConnectorEditor ForNew(ConnectorKindView kind, CultureInfo culture, Func<string, string> localize) =>
        new(kind ?? throw new ArgumentNullException(nameof(kind)), null, culture, localize);

    /// <summary>A stored connection; <paramref name="kind"/> is null when its plugin is not installed any more.</summary>
    public static ConnectorEditor ForExisting(ConnectorKindView? kind, ConnectorConnectionView connection,
        CultureInfo culture, Func<string, string> localize) =>
        new(kind, connection ?? throw new ArgumentNullException(nameof(connection)), culture, localize);

    /// <summary>Whether a new connection of this kind can be created: installed, enabled, valid and run by the plugin.</summary>
    public static bool IsCreatable(ConnectorKindView kind) =>
        IsUsable(kind) && string.Equals(kind.Engine, PluginEngine, StringComparison.OrdinalIgnoreCase);

    /// <summary>A kind's name for a list: the plugin's display name, else its kind, else the plugin name.</summary>
    public static string Caption(ConnectorKindView? kind, string fallback) =>
        new[] { kind?.DisplayName, kind?.Kind, kind?.PluginName, fallback }.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s))
        ?? string.Empty;

    public ConnectorKindView? KindView { get; }

    public ConnectorConnectionView? Connection { get; }

    public bool IsNew => Connection is null;

    public string Kind { get; }

    public string KindCaption { get; }

    /// <summary>Whether the declaration is usable; without it only secrets, the flag, the name and deletion can change.</summary>
    public bool CanEditSettings { get; }

    /// <summary>Whether the generic engine owns this kind; otherwise the server refuses every write, test and sync.</summary>
    public bool IsEngineActive { get; }

    /// <summary>Why the editor is limited, localized, or null.</summary>
    public string? Problem { get; }

    public bool HasProblem => !string.IsNullOrEmpty(Problem);

    public IReadOnlyList<ConnectorSettingField> Settings { get; }

    public IReadOnlyList<ConnectorSecretField> Secrets { get; }

    public bool HasSettings => Settings.Count > 0;

    public bool HasSecrets => Secrets.Count > 0;

    public string Name
    {
        get => _name;
        set => Set(ref _name, value ?? string.Empty, nameof(Name));
    }

    public bool Enabled
    {
        get => _enabled;
        set => Set(ref _enabled, value, nameof(Enabled));
    }

    public int SyncIntervalHours
    {
        get => _syncIntervalHours;
        set => Set(ref _syncIntervalHours, value, nameof(SyncIntervalHours));
    }

    public int? EntityId
    {
        get => _entityId;
        set => Set(ref _entityId, value, nameof(EntityId));
    }

    /// <summary>S2 §2.4 rule 1: a field that decides where credentials go has changed on a stored connection.</summary>
    public bool RequiresSecretReentry => !IsNew && Settings.Any(f => f.BindsSecrets && f.IsChanged);

    public bool IsDirty =>
        IsNew || !string.Equals(_name.Trim(), _loadedName, StringComparison.Ordinal) || _enabled != _loadedEnabled ||
        _syncIntervalHours != _loadedInterval || _entityId != _loadedEntityId || Settings.Any(f => f.IsChanged) ||
        Secrets.Any(s => s.HasPendingChange);

    public bool CanSave => IsEngineActive && (IsNew ? CanEditSettings : IsDirty);

    /// <summary>The probe runs only against the stored connection, so an unsaved edit must be saved first (S2 §2.4 rule 2).</summary>
    public bool CanTest => !IsNew && !IsDirty && IsEngineActive;

    /// <summary>A sync is queued for the stored connection, which must be enabled.</summary>
    public bool CanSync => CanTest && _loadedEnabled;

    public bool CanDelete => !IsNew;

    /// <summary>The problems <see cref="Validate"/> found, one per line, or null.</summary>
    public string? Errors
    {
        get => _errors;
        private set
        {
            if (string.Equals(_errors, value, StringComparison.Ordinal)) return;
            _errors = value;
            Raise(nameof(Errors), nameof(HasErrors));
        }
    }

    public bool HasErrors => !string.IsNullOrEmpty(_errors);

    public bool Validate()
    {
        var problems = new List<string>();

        var name = _name.Trim();
        if (name.Length == 0 || name.Length > MaxNameLength || name.Any(char.IsControl))
            problems.Add(_localize(ConnectorTexts.NameInvalid));
        if (_syncIntervalHours is < MinIntervalHours or > MaxIntervalHours)
            problems.Add(_localize(ConnectorTexts.IntervalInvalid));

        foreach (var field in Settings)
            if (!field.Validate(_localize))
                problems.Add(field.Error!);

        var reenter = RequiresSecretReentry;
        foreach (var secret in Secrets)
            if (!secret.Validate(IsNew, reenter))
                problems.Add(secret.Error!);

        Errors = problems.Count == 0 ? null : string.Join(Environment.NewLine, problems);
        return problems.Count == 0;
    }

    /// <summary>
    /// The request a save sends. Settings go whole when the declaration is usable and as null (keep) when it is not; a
    /// read-only field is left out, so the host applies its fixed value. Only secrets with a pending change are sent.
    /// </summary>
    public ConnectorConnectionUpsert BuildUpsert()
    {
        var secrets = Secrets
            .Select(s => (s.Key, Input: s.ToInput()))
            .Where(s => s.Input is not null)
            .ToDictionary(s => s.Key, s => s.Input!, StringComparer.Ordinal);

        return new ConnectorConnectionUpsert
        {
            Kind = Kind,
            Name = _name.Trim(),
            EntityId = _entityId,
            Enabled = _enabled,
            SyncIntervalHours = _syncIntervalHours,
            Settings = CanEditSettings
                ? Settings.Where(f => !f.IsReadOnly)
                    .ToDictionary(f => f.Key, f => (string?)f.Normalized, StringComparer.Ordinal)
                : null,
            Secrets = secrets.Count == 0 ? null : secrets
        };
    }

    public ConnectorSecretField? Secret(string key) =>
        Secrets.FirstOrDefault(s => string.Equals(s.Key, key, StringComparison.Ordinal));

    /// <summary>Shows or hides every secret field's vault picker.</summary>
    public void SetVaultAvailable(bool available)
    {
        foreach (var secret in Secrets) secret.VaultAvailable = available;
    }

    internal static bool IsUsable(ConnectorKindView? kind) =>
        kind is { Enabled: true, Refusal: null, DeclarationProblem: null } && !string.IsNullOrWhiteSpace(kind.Kind) &&
        UnrenderableField(kind) is null;

    /// <summary>A field of a kind this screen cannot render (a <c>Choice</c> is forbidden to connectors), or null.</summary>
    private static string? UnrenderableField(ConnectorKindView? kind) =>
        kind?.Fields?.FirstOrDefault(f => !RenderableKinds.Contains(f.Kind, StringComparer.OrdinalIgnoreCase))?.Key;

    private static readonly string[] RenderableKinds =
        [ConnectorSettingField.TextKind, ConnectorSettingField.NumberKind, ConnectorSettingField.ToggleKind, SecretKind];

    private static bool IsSecret(ConnectorFieldView field) =>
        string.Equals(field.Kind, SecretKind, StringComparison.OrdinalIgnoreCase);

    private static string? ProblemText(ConnectorKindView? kind, Func<string, string> localize)
    {
        string Format(string key, string? detail) => ConnectorSettingField.Format(localize, key, detail ?? string.Empty);

        var lines = new List<string>();
        if (kind is null) lines.Add(localize(ConnectorTexts.KindMissing));
        else if (kind.Refusal is not null) lines.Add(Format(ConnectorTexts.KindRefused, kind.Refusal));
        else if (!kind.Enabled) lines.Add(localize(ConnectorTexts.KindDisabled));
        else if (kind.DeclarationProblem is not null) lines.Add(Format(ConnectorTexts.DeclarationInvalid, kind.DeclarationProblem));
        else if (UnrenderableField(kind) is { } key) lines.Add(Format(ConnectorTexts.DeclarationInvalid, "'" + key + "'"));

        if (kind is not null && !string.Equals(kind.Engine, PluginEngine, StringComparison.OrdinalIgnoreCase))
            lines.Add(localize(string.Equals(kind.Engine, "paused", StringComparison.OrdinalIgnoreCase)
                ? ConnectorTexts.EnginePaused
                : ConnectorTexts.EngineBuiltin));
        if (kind?.StringsProblem is { } strings) lines.Add(Format(ConnectorTexts.StringsProblem, strings));

        return lines.Count == 0 ? null : string.Join(Environment.NewLine, lines);
    }

    private void OnFieldChanged(object? sender, PropertyChangedEventArgs e) => RaiseState();

    private void Set<T>(ref T field, T value, string name)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        Raise(name);
        RaiseState();
    }

    private void RaiseState() =>
        Raise(nameof(IsDirty), nameof(RequiresSecretReentry), nameof(CanSave), nameof(CanTest), nameof(CanSync));

    private void Raise(params string[] names)
    {
        foreach (var name in names) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
