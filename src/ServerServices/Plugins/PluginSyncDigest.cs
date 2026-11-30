using System.Globalization;
using System.Text;
using Model.Plugins;
using Tools.Security;

namespace ServerServices.Plugins;

/// <summary>
/// The canonical digests of S57 Q2, shared by the API's catalogue and the receiver, which recomputes both and trusts
/// neither as sent. All hex is uppercase. A package digest is SHA-256 over <c>path \n sha256 \n bytes \n</c> per file in
/// ordinal order of path; a manifest digest is SHA-256 over <c>packageDigest \n</c> per package in ordinal order.
/// </summary>
public static class PluginSyncDigest
{
    /// <summary>Hex characters in a SHA-256 value.</summary>
    public const int HexLength = 64;

    public static string Package(IEnumerable<PluginSyncFile> files)
    {
        var canonical = new StringBuilder();

        foreach (var file in files.OrderBy(f => f.Path, StringComparer.Ordinal))
            canonical.Append(file.Path).Append('\n')
                .Append(file.Sha256.ToUpperInvariant()).Append('\n')
                .Append(file.Bytes.ToString(CultureInfo.InvariantCulture)).Append('\n');

        return HashTool.CreateSha256(canonical.ToString());
    }

    public static string Manifest(IEnumerable<string> packageDigests)
    {
        var canonical = new StringBuilder();

        foreach (var digest in packageDigests.Select(d => d.ToUpperInvariant()).OrderBy(d => d, StringComparer.Ordinal))
            canonical.Append(digest).Append('\n');

        return HashTool.CreateSha256(canonical.ToString());
    }

    /// <summary>Whether <paramref name="value"/> is exactly 64 hex characters (either case).</summary>
    public static bool IsDigest(string? value) =>
        value is { Length: HexLength } && value.All(char.IsAsciiHexDigit);

    /// <summary>The ETag the manifest is served with: <c>"sha256:&lt;manifestDigest&gt;"</c>.</summary>
    public static string ETag(string manifestDigest) => $"\"sha256:{manifestDigest}\"";
}

/// <summary>The caps of S57 Q2 that are not already <see cref="PluginPackageInstaller"/>'s.</summary>
public static class PluginSyncLimits
{
    /// <summary>Largest manifest body the receiver reads.</summary>
    public const long MaxManifestBytes = 8L * 1024 * 1024;

    /// <summary>Most packages one manifest may list; the receiver rejects a longer manifest whole.</summary>
    public const int MaxPackages = 128;

    /// <summary>
    /// The most bytes <paramref name="package"/>'s zip may take: its files' bytes, plus deflate's worst-case expansion
    /// and the zip headers of every entry, never more than <see cref="PluginPackageInstaller.MaxPackageBytes"/>. The API
    /// stops writing past it, and the receiver (T398) downloads with it as the cap.
    /// </summary>
    public static long MaxArchiveBytes(PluginSyncPackage package) =>
        Math.Min(ArchiveBound(package), PluginPackageInstaller.MaxPackageBytes);

    /// <summary>
    /// The worst-case zip size before the cap. A package above <see cref="PluginPackageInstaller.MaxPackageBytes"/> is not
    /// offered by the catalogue and is refused by the receiver before any download: served, the API would cut it at the
    /// cap and the receiver would retry a failed transfer every interval.
    /// </summary>
    public static long ArchiveBound(PluginSyncPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);

        var headers = (package.Files ?? []).Sum(f => 512L + 2L * System.Text.Encoding.UTF8.GetByteCount(f.Path ?? string.Empty));
        return package.TotalBytes + package.TotalBytes / 2048 + headers + 4096;
    }

    public static bool FitsThePackageCap(PluginSyncPackage package) =>
        ArchiveBound(package) <= PluginPackageInstaller.MaxPackageBytes;
}
