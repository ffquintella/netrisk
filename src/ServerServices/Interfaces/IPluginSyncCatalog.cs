using Model.Plugins;

namespace ServerServices.Interfaces;

/// <summary>
/// The API's plugin sync catalogue (T395, S57 Q2): every plugin directory the host loaded in its last load pass, as
/// content-addressed packages. Held in memory and rebuilt when <see cref="IPluginsService.CatalogueGeneration"/> moves.
/// </summary>
public interface IPluginSyncCatalog
{
    /// <summary>The current catalogue. The instance is shared: callers copy it rather than change it.</summary>
    Task<PluginSyncManifest> GetManifestAsync(CancellationToken ct = default);

    /// <summary>
    /// The package the current catalogue holds under <paramref name="packageDigest"/>, or null for any other value,
    /// malformed ones included. Null too when a listed file no longer has its catalogued size, which also drops the
    /// cached catalogue. The digest is only ever a dictionary key: no caller input reaches the filesystem.
    /// </summary>
    Task<PluginSyncPackageSource?> FindPackageAsync(string? packageDigest, CancellationToken ct = default);

    /// <summary>
    /// Writes a zip of exactly the package's listed files, each copied at exactly its listed size, asynchronously and
    /// without buffering the archive. Throws <see cref="PluginSyncPackageUnavailableException"/> when a file changed under it.
    /// </summary>
    Task WritePackageAsync(PluginSyncPackageSource package, Stream destination, CancellationToken ct = default);

    /// <summary>Drops the cached catalogue, so the next call rebuilds it.</summary>
    void Invalidate();
}

/// <summary>A catalogued package and the directory it was built from. The directory never leaves the API.</summary>
public sealed record PluginSyncPackageSource(PluginSyncPackage Package, string Directory);

/// <summary>
/// A package cannot be written as catalogued: a listed file is missing or changed size, or the archive would pass
/// <c>PluginSyncLimits.MaxArchiveBytes</c>. The caller aborts the response.
/// </summary>
public sealed class PluginSyncPackageUnavailableException(string message) : Exception(message);
