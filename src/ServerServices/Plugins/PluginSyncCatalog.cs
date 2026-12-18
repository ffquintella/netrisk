using System.IO.Compression;
using System.Reflection;
using Model.Plugins;
using Serilog;
using ServerServices.Interfaces;
using Tools.Security;

namespace ServerServices.Plugins;

/// <summary>
/// The API's plugin sync catalogue (T395, S57 Q2). Built from <see cref="IPluginsService.GetLoadedDirectories"/>, so only
/// what the last load pass actually loaded is offered (mirror all: no capability filter, disabled plugins included), and
/// cached until <see cref="IPluginsService.CatalogueGeneration"/> moves or <see cref="Invalidate"/> is called.
/// A directory the receiver would refuse (S57 Q2 caps) is left out with a Warning rather than listed, because one bad
/// package rejects the receiver's whole manifest.
/// </summary>
public sealed class PluginSyncCatalog(ILogger logger, IPluginsService plugins) : IPluginSyncCatalog
{
    private sealed record Snapshot(long Generation, long Epoch, PluginSyncManifest Manifest,
        IReadOnlyDictionary<string, PluginSyncPackageSource> ByDigest);

    private readonly SemaphoreSlim _build = new(1, 1);
    private Snapshot? _snapshot;
    private long _epoch;

    public async Task<PluginSyncManifest> GetManifestAsync(CancellationToken ct = default) =>
        (await CurrentAsync(ct)).Manifest;

    public async Task<PluginSyncPackageSource?> FindPackageAsync(string? packageDigest, CancellationToken ct = default)
    {
        if (!PluginSyncDigest.IsDigest(packageDigest)) return null;

        var snapshot = await CurrentAsync(ct);
        if (!snapshot.ByDigest.TryGetValue(packageDigest!.ToUpperInvariant(), out var source)) return null;

        foreach (var file in source.Package.Files)
        {
            var info = new FileInfo(FullPath(source, file));
            if (info.Exists && info.LinkTarget is null && info.Length == file.Bytes) continue;

            logger.Warning("Plugin sync package {Digest} in {Directory} no longer matches its catalogue entry ({File}); " +
                           "rebuilding the catalogue", Short(source.Package.PackageDigest), source.Directory, file.Path);
            Invalidate();
            return null;
        }

        return source;
    }

    public async Task WritePackageAsync(PluginSyncPackageSource package, Stream destination,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(destination);

        var bounded = new BoundedWriteStream(destination, PluginSyncLimits.MaxArchiveBytes(package.Package));
        await using var archive = await ZipArchive.CreateAsync(bounded, ZipArchiveMode.Create, leaveOpen: true,
            entryNameEncoding: null, ct);
        var buffer = new byte[81920];

        foreach (var file in package.Package.Files)
        {
            var path = FullPath(package, file);
            if (new FileInfo(path).LinkTarget is not null) throw Changed(package, file, "became a link");

            FileStream input;
            try
            {
                input = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.Read | FileShare.Delete, buffer.Length, FileOptions.Asynchronous | FileOptions.SequentialScan);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                throw Changed(package, file, "is gone");
            }

            await using (input)
            {
                if (input.Length != file.Bytes) throw Changed(package, file, "changed size");

                var entry = archive.CreateEntry(file.Path, CompressionLevel.Optimal);
                await using var output = await entry.OpenAsync(ct);

                // Exactly the listed bytes: the archive never carries more than the manifest says.
                var remaining = file.Bytes;
                while (remaining > 0)
                {
                    var read = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)), ct);
                    if (read == 0) throw Changed(package, file, "shrank while being read");
                    await output.WriteAsync(buffer.AsMemory(0, read), ct);
                    remaining -= read;
                }
            }
        }
    }

    public void Invalidate() => Interlocked.Increment(ref _epoch);

    private async Task<Snapshot> CurrentAsync(CancellationToken ct)
    {
        var current = Volatile.Read(ref _snapshot);
        if (IsCurrent(current)) return current!;

        await _build.WaitAsync(ct);
        try
        {
            if (!plugins.IsInitialized()) await plugins.LoadPluginsAsync();

            current = Volatile.Read(ref _snapshot);
            if (IsCurrent(current)) return current!;

            // Read before building: a load pass that lands mid-build moves the generation and the next call rebuilds.
            var built = Build(plugins.CatalogueGeneration, Interlocked.Read(ref _epoch), ct);
            Volatile.Write(ref _snapshot, built);
            return built;
        }
        finally
        {
            _build.Release();
        }
    }

    private bool IsCurrent(Snapshot? snapshot) =>
        snapshot is not null && plugins.IsInitialized() &&
        snapshot.Generation == plugins.CatalogueGeneration && snapshot.Epoch == Interlocked.Read(ref _epoch);

    private Snapshot Build(long generation, long epoch, CancellationToken ct)
    {
        var byDigest = new Dictionary<string, PluginSyncPackageSource>(StringComparer.Ordinal);

        var directories = plugins.GetLoadedDirectories()
            .GroupBy(d => d.Path, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal);

        foreach (var loaded in directories)
        {
            ct.ThrowIfCancellationRequested();

            var package = Describe(loaded.ToList());
            if (package is null) continue;

            if (!byDigest.TryAdd(package.PackageDigest, new PluginSyncPackageSource(package, loaded.Key)))
                logger.Information("Plugin directory {Directory} has the same content as another loaded directory; " +
                                   "it is offered once", loaded.Key);
        }

        var packages = byDigest.Values.Select(s => s.Package)
            .OrderBy(p => p.PackageDigest, StringComparer.Ordinal)
            .ToList();

        if (packages.Count > PluginSyncLimits.MaxPackages)
            logger.Warning("The plugin sync catalogue lists {Count} packages, more than the {Max} a receiver accepts; " +
                           "receivers will refuse it until plugins are removed", packages.Count, PluginSyncLimits.MaxPackages);

        var manifest = new PluginSyncManifest
        {
            GeneratedAtUtc = DateTime.UtcNow,
            ServerVersion = Assembly.GetEntryAssembly()?.GetName().Version?.ToString(),
            ManifestDigest = PluginSyncDigest.Manifest(packages.Select(p => p.PackageDigest)),
            Packages = packages
        };

        logger.Information("Plugin sync catalogue built: {Count} package(s), manifest {Digest}",
            packages.Count, Short(manifest.ManifestDigest));

        return new Snapshot(generation, epoch, manifest, byDigest);
    }

    /// <summary>The package for one loaded directory, or null (logged) when the receiver would refuse it.</summary>
    private PluginSyncPackage? Describe(IReadOnlyList<LoadedPluginDirectory> loaded)
    {
        var root = loaded[0].Path;

        try
        {
            var directory = new DirectoryInfo(root);
            if (!directory.Exists) return Skip(root, "the directory is gone");
            if (directory.LinkTarget is not null || directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return Skip(root, "the directory is a link");

            var found = new List<(string Relative, string Full)>();
            var problem = Collect(directory, string.Empty, found);
            if (problem is not null) return Skip(root, problem);

            var assemblies = PluginPackageInstaller.PluginAssemblyNames(found.Select(f => f.Relative));
            if (assemblies.Count != 1)
                return Skip(root, $"it has {assemblies.Count} top-level *{PluginPackageInstaller.PluginAssemblySuffix} files, not one");
            if (!loaded.Any(l => string.Equals(l.AssemblyFileName, assemblies[0], StringComparison.OrdinalIgnoreCase)))
                return Skip(root, $"{assemblies[0]} is not the assembly the load pass loaded");

            var files = new List<PluginSyncFile>();
            long total = 0;

            foreach (var (relative, full) in found.OrderBy(f => f.Relative, StringComparer.Ordinal))
            {
                using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                    81920, FileOptions.SequentialScan);
                var sha256 = HashTool.CreateSha256(stream);
                var bytes = stream.Position;

                total += bytes;
                if (total > PluginPackageInstaller.MaxUncompressedBytes)
                    return Skip(root, $"it holds more than {PluginPackageInstaller.MaxUncompressedBytes} bytes");

                files.Add(new PluginSyncFile { Path = relative, Sha256 = sha256, Bytes = bytes });
            }

            var assembly = loaded.First(l =>
                string.Equals(l.AssemblyFileName, assemblies[0], StringComparison.OrdinalIgnoreCase));

            var package = new PluginSyncPackage
            {
                PackageDigest = PluginSyncDigest.Package(files),
                AssemblyName = assemblies[0],
                InstallDirectory = directory.Name,
                Plugins = assembly.Plugins
                    .Select(p => new PluginSyncPluginIdentity { Name = p.Name, Version = p.Version })
                    .ToList(),
                TotalBytes = total,
                Files = files,
                Signature = new PluginSyncSignature { Signed = assembly.IsSigned, Thumbprint = assembly.SignatureThumbprint }
            };

            // The receiver refuses a package whose zip could pass the cap, so it is not offered (T395 review).
            return PluginSyncLimits.FitsThePackageCap(package)
                ? package
                : Skip(root, $"its archive could exceed the {PluginPackageInstaller.MaxPackageBytes}-byte package cap");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Skip(root, ex.Message);
        }
    }

    /// <summary>
    /// Every file under <paramref name="directory"/>, or why the directory cannot be offered. Dot-files and
    /// dot-directories are skipped (no plugin needs one, and their names fail <see cref="SafePathTool.IsSafeSegment"/>);
    /// a link anywhere refuses the directory, because following it could serve a file from outside the plugins root.
    /// </summary>
    internal static string? Collect(DirectoryInfo directory, string prefix, List<(string, string)> found)
    {
        var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false };

        foreach (var entry in directory.EnumerateFileSystemInfos("*", options))
        {
            if (entry.Name.StartsWith('.')) continue;

            var relative = prefix + entry.Name;
            if (entry.LinkTarget is not null || entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return $"'{relative}' is a link";
            if (!SafePathTool.IsSafeSegment(entry.Name))
                return $"'{relative}' is not a name the receiver accepts";

            if (entry is DirectoryInfo child)
            {
                var problem = Collect(child, relative + "/", found);
                if (problem is not null) return problem;
                continue;
            }

            if (string.Equals(entry.Name, PluginPackageInstaller.ForbiddenAssembly, StringComparison.OrdinalIgnoreCase))
                return $"it ships {PluginPackageInstaller.ForbiddenAssembly}";

            found.Add((relative, entry.FullName));
            if (found.Count > PluginPackageInstaller.MaxEntries)
                return $"it holds more than {PluginPackageInstaller.MaxEntries} files";
        }

        return null;
    }

    private PluginSyncPackage? Skip(string directory, string reason)
    {
        logger.Warning("Plugin directory {Directory} is not offered for plugin sync: {Reason}", directory, reason);
        return null;
    }

    private static string FullPath(PluginSyncPackageSource source, PluginSyncFile file) =>
        SafePathTool.CombineWithin(source.Directory, file.Path.Split('/'));

    private PluginSyncPackageUnavailableException Changed(PluginSyncPackageSource source, PluginSyncFile file, string what)
    {
        Invalidate();
        return new PluginSyncPackageUnavailableException(
            $"'{file.Path}' of plugin sync package {Short(source.Package.PackageDigest)} {what} since it was catalogued.");
    }

    private static string Short(string digest) => digest.Length > 12 ? digest[..12] : digest;

    /// <summary>Passes writes through until <paramref name="limit"/> bytes, then refuses the rest.</summary>
    private sealed class BoundedWriteStream(Stream inner, long limit) : Stream
    {
        private long _written;

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => _written;
            set => throw new NotSupportedException();
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        {
            Count(buffer.Length);
            await inner.WriteAsync(buffer, ct);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
            WriteAsync(buffer.AsMemory(offset, count), ct).AsTask();

        public override void Write(byte[] buffer, int offset, int count)
        {
            Count(count);
            inner.Write(buffer, offset, count);
        }

        public override Task FlushAsync(CancellationToken ct) => inner.FlushAsync(ct);
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        private void Count(int bytes)
        {
            _written += bytes;
            if (_written > limit)
                throw new PluginSyncPackageUnavailableException(
                    $"The plugin sync package archive would exceed its {limit} byte bound.");
        }
    }
}
