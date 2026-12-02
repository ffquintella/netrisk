using Contracts.Connectors;

namespace ServerServices.Plugins;

/// <summary>
/// The version rule for integration-connector plugins (S4 §2). The host runs a connector built
/// against its own contract major, and no newer minor than its own: a newer minor may call a member
/// this host does not have.
/// </summary>
public static class ConnectorCompatibility
{
    /// <summary>The sentence explaining why the plugin cannot run, or null when it can.</summary>
    public static string? Refusal(int major, int minor)
    {
        var host = $"{ConnectorContract.Major}.{ConnectorContract.Minor}";

        if (major != ConnectorContract.Major)
            return $"Built for connector contract {major}.{minor}; this host runs {host} and refuses another major version.";

        if (minor > ConnectorContract.Minor)
            return $"Built for connector contract {major}.{minor}, which is newer than this host's {host}; update NetRisk or install an older release of the plugin.";

        return null;
    }

    public static string? Refusal(INetriskIntegrationConnectorPlugin plugin) =>
        Refusal(plugin.ContractMajor, plugin.ContractMinor);
}

/// <summary>
/// The answer to "give me the connector plugin called X". <see cref="Plugin"/> is set only when it
/// is installed and compatible. <see cref="Refusal"/> is set when it is installed but cannot run;
/// both null means no such connector is installed.
/// </summary>
public sealed record ConnectorResolution(INetriskIntegrationConnectorPlugin? Plugin, string? Refusal);
