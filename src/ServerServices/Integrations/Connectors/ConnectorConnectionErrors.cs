using ServerServices.Integrations.Tenable;

namespace ServerServices.Integrations.Connectors;

/// <summary>
/// The stable codes of /Connectors (connector spec S4 §6). The Tenable codes keep their spelling, so the shim and a client
/// written for /Tenable read the same <c>{ error, message }</c>; the rest name what only a plugin-hosted connector can hit.
/// </summary>
public static class ConnectorErrors
{
    public const string InvalidParameter = TenableErrors.InvalidParameter;
    public const string NotFound = TenableErrors.NotFound;
    public const string NameTaken = TenableErrors.NameTaken;
    public const string EntityNotFound = TenableErrors.EntityNotFound;
    public const string SyncRunning = TenableErrors.SyncRunning;
    public const string ConnectionDisabled = TenableErrors.ConnectionDisabled;
    public const string CredentialsRequired = TenableErrors.CredentialsRequired;
    public const string VaultReferenceInvalid = TenableErrors.VaultReferenceInvalid;

    /// <summary>A key the connector did not declare (S2 §2.4).</summary>
    public const string FieldNotDeclared = "field_not_declared";

    /// <summary>A <c>ReadOnly</c> field given anything but its default; the shim reads it as <c>base_url_invalid</c>.</summary>
    public const string FieldReadOnly = "field_read_only";

    /// <summary>A <c>BindsSecrets</c> field changed and a stored secret was not entered again (S2 §2.4 rule 1).</summary>
    public const string SecretsReentryRequired = "secrets_reentry_required";

    /// <summary>A setting holds a value of one of the connection's secrets (S6 §3).</summary>
    public const string SettingsContainSecret = "settings_contain_secret";

    public const string KindUnknown = "connector_kind_unknown";
    public const string NotInstalled = "connector_not_installed";
    public const string PluginDisabled = "connector_disabled";
    public const string Incompatible = "connector_incompatible";
    public const string DeclarationInvalid = "connector_declaration_invalid";
    public const string ValidationFailed = "connector_validation_failed";

    /// <summary>The kind's engine switch is <c>builtin</c>: the built-in implementation owns its connections (S6 §8).</summary>
    public const string EngineBuiltin = "connector_engine_builtin";

    /// <summary>The kind's engine switch is <c>plugin</c>: the built-in service refuses to serve it (S6 §8; T36).</summary>
    public const string EnginePlugin = "connector_engine_plugin";

    /// <summary>The kind's engine switch is <c>paused</c> (S6 §8): 409 "adoption in progress".</summary>
    public const string AdoptionInProgress = "adoption_in_progress";
}

/// <summary>A refusal of /Connectors with its stable code, mapped by the controller to <see cref="Status"/>.</summary>
public sealed class ConnectorConnectionException(int status, string code, string message, string? field = null)
    : Exception(message)
{
    public int Status { get; } = status;
    public string Code { get; } = code;

    /// <summary>The declared field the refusal is about, when there is one (a key is not a secret).</summary>
    public string? Field { get; } = field;

    public static ConnectorConnectionException BadRequest(string code, string message, string? field = null) =>
        new(400, code, message, field);

    public static ConnectorConnectionException NotFound(string message) => new(404, ConnectorErrors.NotFound, message);

    public static ConnectorConnectionException Conflict(string code, string message) => new(409, code, message);
}
