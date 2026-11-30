using System.Text.Json.Serialization;

namespace Model.Plugins;

/// <summary>
/// What one plugin sync receiver concluded on its last pass (S57 Q6), stored as JSON in the <c>settings</c> row
/// <c>plugins_sync_status_&lt;hostId&gt;</c> and read back by the admin-only status endpoint (T401). Wire names are pinned
/// because two hosts read and write it. Nothing in it is secret: never a token, a header or a file's content.
/// </summary>
public sealed class PluginSyncStatus
{
    [JsonPropertyName("hostId")]
    public string HostId { get; set; } = string.Empty;

    [JsonPropertyName("lastAttemptUtc")]
    public DateTime LastAttemptUtc { get; set; }

    [JsonPropertyName("lastSuccessUtc")]
    public DateTime? LastSuccessUtc { get; set; }

    /// <summary>What the pass did: one of <see cref="PluginSyncOutcomes"/>.</summary>
    [JsonPropertyName("outcome")]
    public string Outcome { get; set; } = string.Empty;

    /// <summary>Why the pass did not succeed, one line; null after a success.</summary>
    [JsonPropertyName("lastError")]
    public string? LastError { get; set; }

    /// <summary>The digest of the last manifest the receiver accepted.</summary>
    [JsonPropertyName("manifestDigest")]
    public string? ManifestDigest { get; set; }

    [JsonPropertyName("credentialKeyId")]
    public string? CredentialKeyId { get; set; }

    [JsonPropertyName("credentialExpiresAtUtc")]
    public DateTime? CredentialExpiresAtUtc { get; set; }

    /// <summary>One of <see cref="PluginSyncCredentialStates"/>.</summary>
    [JsonPropertyName("credentialState")]
    public string? CredentialState { get; set; }

    /// <summary>One of <see cref="PluginSyncServerStates"/>.</summary>
    [JsonPropertyName("serverState")]
    public string? ServerState { get; set; }

    /// <summary>The non-secret id of the master key this host decrypts the credential with.</summary>
    [JsonPropertyName("masterKeyId")]
    public string? MasterKeyId { get; set; }

    /// <summary>The leaf-certificate SHA-256 values this host pins (not secret).</summary>
    [JsonPropertyName("pinnedCertificateSha256")]
    public List<string> PinnedCertificateSha256 { get; set; } = [];

    /// <summary>Each distinct leaf-certificate SHA-256 the API presented that matched no pin, once.</summary>
    [JsonPropertyName("presentedCertificateSha256")]
    public List<string> PresentedCertificateSha256 { get; set; } = [];

    [JsonPropertyName("consecutiveFailures")]
    public int ConsecutiveFailures { get; set; }

    [JsonPropertyName("packages")]
    public List<PluginSyncPackageStatus> Packages { get; set; } = [];
}

/// <summary>One package or plugin directory in a receiver's status.</summary>
public sealed class PluginSyncPackageStatus
{
    /// <summary>The plugin names the package provides, comma-separated, or its assembly when they are unknown.</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("version")]
    public string? Version { get; set; }

    [JsonPropertyName("assemblyName")]
    public string? AssemblyName { get; set; }

    [JsonPropertyName("packageDigest")]
    public string? PackageDigest { get; set; }

    /// <summary>The directory under this host's plugins root, when there is one.</summary>
    [JsonPropertyName("directory")]
    public string? Directory { get; set; }

    /// <summary>One of <see cref="PluginSyncPackageStates"/>.</summary>
    [JsonPropertyName("state")]
    public string State { get; set; } = string.Empty;

    [JsonPropertyName("detail")]
    public string? Detail { get; set; }
}

public static class PluginSyncOutcomes
{
    public const string Synced = "synced";
    public const string NotModified = "not-modified";
    public const string Unsupported = "unsupported";
    public const string Deferred = "deferred";
    public const string Failed = "failed";
}

public static class PluginSyncCredentialStates
{
    public const string Ok = "ok";
    public const string Refused = "refused";
    public const string Undecryptable = "credential-undecryptable";
    public const string Absent = "absent";
}

public static class PluginSyncServerStates
{
    public const string Ok = "ok";
    public const string PinMismatch = "server-pin-mismatch";
    public const string PinInvalid = "pin-invalid";
}

public static class PluginSyncPackageStates
{
    public const string Synced = "synced";

    /// <summary>Listed but not installed yet for a reason that is retried next pass (package 404, transfer failure).</summary>
    public const string Pending = "pending";

    public const string Refused = "refused";
    public const string LoadFailed = "load-failed";
    public const string PendingRemoval = "pending-removal";
    public const string Local = "local";
    public const string LocalShadowed = "local-shadowed";
}
