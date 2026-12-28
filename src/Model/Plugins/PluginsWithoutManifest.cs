using System.Collections.Generic;

namespace Model.Plugins;

/// <summary>
/// The installed plugins that carry no manifest, and whether <c>plugins_require_manifest</c> is on (S79 D2.9, T619):
/// what the setting would refuse before it is turned on, and what it refused after.
/// </summary>
public class PluginsWithoutManifestView
{
    /// <summary>The setting now. A plugin already loaded stays loaded until the next reload.</summary>
    public bool RequireManifest { get; set; }

    public List<PluginWithoutManifestView> Plugins { get; set; } = [];
}

/// <summary>One plugin assembly without a manifest, as the last load pass of this server saw it.</summary>
public class PluginWithoutManifestView
{
    /// <summary>The name the plugin gives itself, or its assembly name when it was refused: its code never ran.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The version the plugin gives itself; null when it is not loaded.</summary>
    public string? Version { get; set; }

    public string AssemblyName { get; set; } = string.Empty;

    /// <summary>The directory under the host's <c>Plugins/</c> that holds it.</summary>
    public string PackageName { get; set; } = string.Empty;

    public bool IsLoaded { get; set; }
}
