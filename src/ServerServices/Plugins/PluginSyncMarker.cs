using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ServerServices.Plugins;

/// <summary>
/// The <c>.netrisk-synced</c> file the sync receiver writes into a package directory before the rename that commits it
/// (S57 Q2 step 7). Its presence is what makes a directory "synced": it takes precedence over a local copy of the same
/// assembly (Q5), and only such a directory is ever superseded or removed by sync (Q3).
/// </summary>
public sealed class PluginSyncMarker
{
    public const string FileName = ".netrisk-synced";

    /// <summary>A marker is a few hundred bytes; anything larger is not one this host wrote.</summary>
    private const int MaxBytes = 4096;

    [JsonPropertyName("packageDigest")]
    public string PackageDigest { get; init; } = string.Empty;

    [JsonPropertyName("sourceHost")]
    public string? SourceHost { get; init; }

    [JsonPropertyName("syncedAtUtc")]
    public DateTime SyncedAtUtc { get; init; }

    public static bool IsPresent(string directory) => File.Exists(Path.Combine(directory, FileName));

    /// <summary>The marker in <paramref name="directory"/>, or null when it is absent, oversized or unreadable.</summary>
    public static PluginSyncMarker? TryRead(string directory)
    {
        try
        {
            var path = Path.Combine(directory, FileName);
            var info = new FileInfo(path);
            if (!info.Exists || info.LinkTarget is not null || info.Length > MaxBytes) return null;

            return JsonSerializer.Deserialize<PluginSyncMarker>(File.ReadAllText(path, Encoding.UTF8));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public void WriteTo(string directory) =>
        File.WriteAllText(Path.Combine(directory, FileName), JsonSerializer.Serialize(this), Encoding.UTF8);
}
