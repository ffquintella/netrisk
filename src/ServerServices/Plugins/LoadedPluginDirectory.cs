namespace ServerServices.Plugins;

/// <summary>One plugin directory a load pass loaded, as the sync catalogue needs it (T395, S57).</summary>
/// <param name="Path">The directory's full path.</param>
/// <param name="AssemblyFileName">The <c>*Plugin.dll</c> that was loaded from it.</param>
/// <param name="Plugins">The plugins its assembly provides.</param>
/// <param name="IsSigned">Whether the load pass found a valid signature (informational in the manifest).</param>
/// <param name="SignatureThumbprint">The signing certificate's SHA-256 thumbprint, when signed.</param>
public sealed record LoadedPluginDirectory(
    string Path,
    string AssemblyFileName,
    IReadOnlyList<LoadedPluginIdentity> Plugins,
    bool IsSigned,
    string? SignatureThumbprint);

/// <summary>A plugin's name and version as its instance reports them.</summary>
public readonly record struct LoadedPluginIdentity(string Name, string Version);
