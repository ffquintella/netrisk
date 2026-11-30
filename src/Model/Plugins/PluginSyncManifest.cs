using System.Text.Json.Serialization;

namespace Model.Plugins;

/// <summary>
/// What the API offers for plugin sync (S57 Q2, schema 1): every plugin directory it loaded in its last load pass, each as
/// a content-addressed package. The wire names are pinned here, not left to a host's JSON options, because the
/// background-job host deserialises the same contract. Digests are recomputed by the receiver, never trusted as sent.
/// </summary>
public sealed class PluginSyncManifest
{
    public const int CurrentSchemaVersion = 1;

    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    [JsonPropertyName("generatedAtUtc")]
    public DateTime GeneratedAtUtc { get; init; }

    [JsonPropertyName("serverVersion")]
    public string? ServerVersion { get; init; }

    /// <summary>The calling API token's own expiry, so the receiver can warn before it lapses; null for a person.</summary>
    [JsonPropertyName("credentialExpiresAtUtc")]
    public DateTime? CredentialExpiresAtUtc { get; init; }

    /// <summary>SHA-256 over the package digests in ordinal order, uppercase hex. Also the ETag.</summary>
    [JsonPropertyName("manifestDigest")]
    public string ManifestDigest { get; init; } = string.Empty;

    [JsonPropertyName("packages")]
    public IReadOnlyList<PluginSyncPackage> Packages { get; init; } = [];
}

/// <summary>One loaded plugin directory.</summary>
public sealed class PluginSyncPackage
{
    /// <summary>SHA-256 over the canonical file list (path, sha256, bytes per file, ordinal by path), uppercase hex.</summary>
    [JsonPropertyName("packageDigest")]
    public string PackageDigest { get; init; } = string.Empty;

    /// <summary>The single top-level <c>*Plugin.dll</c>.</summary>
    [JsonPropertyName("assemblyName")]
    public string AssemblyName { get; init; } = string.Empty;

    /// <summary>Informational: the API's directory name. The receiver derives its own from the archive.</summary>
    [JsonPropertyName("installDirectory")]
    public string InstallDirectory { get; init; } = string.Empty;

    [JsonPropertyName("plugins")]
    public IReadOnlyList<PluginSyncPluginIdentity> Plugins { get; init; } = [];

    [JsonPropertyName("totalBytes")]
    public long TotalBytes { get; init; }

    /// <summary>Every file of the directory, '/'-separated relative paths, in ordinal order of path.</summary>
    [JsonPropertyName("files")]
    public IReadOnlyList<PluginSyncFile> Files { get; init; } = [];

    /// <summary>Informational: the receiver applies its own signature policy to the staged assembly.</summary>
    [JsonPropertyName("signature")]
    public PluginSyncSignature Signature { get; init; } = new();
}

public sealed class PluginSyncPluginIdentity
{
    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("version")]
    public string Version { get; init; } = string.Empty;
}

public sealed class PluginSyncFile
{
    [JsonPropertyName("path")]
    public string Path { get; init; } = string.Empty;

    /// <summary>Uppercase hex, as <c>HashTool.CreateSha256(Stream)</c> writes it.</summary>
    [JsonPropertyName("sha256")]
    public string Sha256 { get; init; } = string.Empty;

    [JsonPropertyName("bytes")]
    public long Bytes { get; init; }
}

public sealed class PluginSyncSignature
{
    [JsonPropertyName("signed")]
    public bool Signed { get; init; }

    [JsonPropertyName("thumbprint")]
    public string? Thumbprint { get; init; }
}
