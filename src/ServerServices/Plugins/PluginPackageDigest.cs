using Model.Plugins;
using Tools.Security;

namespace ServerServices.Plugins;

/// <summary>
/// <c>package_sha256</c> of S79 D1.7: <see cref="PluginSyncDigest.Package"/> over an installation directory, walked by the
/// same rules the plugin sync catalogue uses (dot-files skipped, a link anywhere refuses the directory). One walk for both,
/// so the digest the API records at approval is the digest the job host computes over its synced copy.
/// </summary>
public static class PluginPackageDigest
{
    /// <summary>The digest, or null with <paramref name="problem"/> when the directory cannot be digested.</summary>
    public static string? Compute(string directoryPath, out string? problem)
    {
        try
        {
            var directory = new DirectoryInfo(directoryPath);
            if (!directory.Exists)
            {
                problem = "the directory is gone";
                return null;
            }

            if (directory.LinkTarget is not null || directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                problem = "the directory is a link";
                return null;
            }

            var found = new List<(string Relative, string Full)>();
            problem = PluginSyncCatalog.Collect(directory, string.Empty, found);
            if (problem is not null) return null;

            var files = new List<PluginSyncFile>();
            foreach (var (relative, full) in found.OrderBy(f => f.Relative, StringComparer.Ordinal))
            {
                using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                    81920, FileOptions.SequentialScan);
                var sha256 = HashTool.CreateSha256(stream);
                files.Add(new PluginSyncFile { Path = relative, Sha256 = sha256, Bytes = stream.Position });
            }

            return PluginSyncDigest.Package(files);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = ex.Message;
            return null;
        }
    }
}
