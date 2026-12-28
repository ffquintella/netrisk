using Contracts;
using Contracts.Connectors;
using Contracts.Extensions;
using Contracts.Importers;
using Contracts.Secrets;

namespace ServerServices.Plugins.Manifest;

/// <summary>
/// S79 D2.8 step 3: after instantiation a manifest plugin must be what its manifest says, or its loader is discarded.
/// The approval was given to a name, a version and a list of capability interfaces; a plugin that is something else
/// was not approved.
/// </summary>
public static class PluginIdentityCheck
{
    /// <summary>The capability interfaces the host knows, each with the <c>provides</c> value that declares it.</summary>
    internal static readonly (Type Interface, string Provides)[] CapabilityInterfaces =
    [
        (typeof(INetriskUiExtensionPlugin), "uiExtension"),
        (typeof(INetriskSecretVaultPlugin), "secretVault"),
        (typeof(INetriskIntegrationConnectorPlugin), "integrationConnector"),
        (typeof(INetriskVulnerabilityImporterPlugin), "vulnerabilityImporter"),
        (typeof(IDeduplicationStrategyPlugin), "deduplicationStrategy"),
        (typeof(INetriskFaceIDPlugin), "faceId"),
        (typeof(INetriskModelPlugin), "model"),
        (typeof(INetriskVulnerabilityClassificationPlugin), "vulnerabilityClassification")
    ];

    /// <summary>Why <paramref name="plugins"/> (every plugin type of one assembly) is not what the manifest says, or null.</summary>
    public static string? Refusal(PluginManifest manifest, IReadOnlyList<INetriskPlugin> plugins)
    {
        if (plugins.Count == 0) return "the assembly has no INetriskPlugin type";

        foreach (var plugin in plugins)
        {
            if (!string.Equals(plugin.PluginName, manifest.Name, StringComparison.Ordinal))
                return $"the plugin reports the name '{plugin.PluginName}', and the manifest says '{manifest.Name}'";

            if (!string.Equals(plugin.PluginVersion, manifest.Version, StringComparison.Ordinal))
                return $"the plugin reports the version '{plugin.PluginVersion}', and the manifest says '{manifest.Version}'";

            foreach (var (capability, provides) in CapabilityInterfaces)
                if (capability.IsInstanceOfType(plugin) && !manifest.Provides.Contains(provides, StringComparer.Ordinal))
                    return $"the plugin implements the {provides} capability, which the manifest does not provide";
        }

        return null;
    }
}
