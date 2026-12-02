using System;
using System.Collections.Generic;

namespace Model.Integrations;

// T11 (connector spec S4 §6, S6): the /Connectors contract. A view never carries a secret value or its ciphertext — only
// which secret fields hold a value and, for a vault-backed one, its reference (a reference names a secret, it is not one).

/// <summary>
/// A connector plugin installed on this host, as the connection editor needs it. <see cref="StringsProblem"/> says why the
/// host dropped the plugin's string table (T28): its messages then show their keys, and nothing else is blocked.
/// </summary>
public record ConnectorKindView(string PluginName, string? Kind, string? DisplayName, bool Enabled, string? Refusal,
    string? DeclarationProblem, string Engine, int DefaultIntervalHours, IReadOnlyList<ConnectorFieldView> Fields,
    string? StringsProblem = null);

/// <summary>One declared field of a connector's connection editor (S2 §2.4), bounded and sanitised by the host.</summary>
public record ConnectorFieldView(string Key, string Label, string? Help, IReadOnlyDictionary<string, string> LabelTranslations,
    IReadOnlyDictionary<string, string> HelpTranslations, string Kind, bool Required, string? DefaultValue, string Format,
    int MaxLength, int? Minimum, int? Maximum, bool ReadOnly, bool BindsSecrets);

/// <summary>Whether a secret field holds a value; the value itself is write-only.</summary>
public record ConnectorSecretState(string FieldKey, bool IsSet, string? VaultReference);

public record ConnectorConnectionView(int Id, string Kind, string PluginName, string Name, int? EntityId, bool Enabled,
    int SyncIntervalHours, IReadOnlyDictionary<string, string> Settings, bool SettingsReadable,
    IReadOnlyList<ConnectorSecretState> Secrets, int ConfigVersion, DateTime? NextDueAtUtc, DateTime? LastSyncAtUtc,
    int? LastSyncStatus, string? LastSyncError);

/// <summary>
/// A create or update. <see cref="Settings"/> is the whole set of declared, non-secret fields; on an update, null keeps the
/// stored settings untouched (the only form allowed while the connector's declaration is unusable). A secret field left
/// out of <see cref="Secrets"/> keeps its stored value, unless a <c>BindsSecrets</c> field changes.
/// </summary>
public class ConnectorConnectionUpsert
{
    /// <summary>Required on create; on update it may only repeat the stored kind.</summary>
    public string? Kind { get; set; }

    public string? Name { get; set; }

    public int? EntityId { get; set; }

    public bool Enabled { get; set; } = true;

    /// <summary>1–168 h. Null: the connector's suggested default on create, the stored value on update.</summary>
    public int? SyncIntervalHours { get; set; }

    public Dictionary<string, string?>? Settings { get; set; }

    public Dictionary<string, ConnectorSecretInput>? Secrets { get; set; }
}

/// <summary>One secret field's change: a typed value, a vault reference, or an explicit clear — at most one.</summary>
public class ConnectorSecretInput
{
    public string? Value { get; set; }

    public string? VaultReference { get; set; }

    public bool Clear { get; set; }

    /// <summary>Never prints the value (a request object can reach a log line by accident).</summary>
    public override string ToString() =>
        Clear ? "clear" : VaultReference is not null ? "vault reference" : Value is null ? "keep" : "typed value [redacted]";
}

public record ConnectorTestResultView(bool Success, IReadOnlyList<ConnectorTestStepView> Steps);

/// <summary>
/// One probe step: a message key plus values, and a detail the host has redacted and clipped. <see cref="Text"/> is the key
/// resolved through the connector's bounded string table in the caller's culture, else the detail, else the key (T28).
/// </summary>
public record ConnectorTestStepView(string StepKey, bool Passed, string? MessageKey, IReadOnlyList<string> Values,
    string? Detail, string? Text = null);

public record ConnectorSyncQueuedDto(int LogId);
