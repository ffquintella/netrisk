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

    /// <summary>Third-party getters: one that throws is a refusal of that plugin, never an exception for its caller.</summary>
    public static string? Refusal(INetriskIntegrationConnectorPlugin plugin)
    {
        int major, minor;
        try
        {
            major = plugin.ContractMajor;
            minor = plugin.ContractMinor;
        }
        catch (Exception ex)
        {
            return $"The connector plugin's contract version could not be read ({ex.GetType().Name}).";
        }

        return Refusal(major, minor);
    }
}

/// <summary>
/// The answer to "give me the connector plugin called X". <see cref="Plugin"/> is set only when it is installed and
/// compatible. <see cref="Refusal"/> is set when it is installed but cannot run; both null means none is installed.
/// <see cref="KindRefused"/> tells a kind collision (<see cref="ConnectorKindRules"/>) from a contract-version refusal,
/// <see cref="Broken"/> a plugin whose constructor or identity getter threw. A plugin handed out here has been
/// initialised with no logger (S2 §2, SEC-1b).
/// </summary>
public sealed record ConnectorResolution(INetriskIntegrationConnectorPlugin? Plugin, string? Refusal,
    bool KindRefused = false, bool Broken = false);

/// <summary>
/// One loaded connector plugin (newest version per name) as the connection store sees it. <see cref="Plugin"/> is
/// null when <see cref="Refusal"/> is set. To decide that, the host constructs the plugin and reads its identity —
/// <c>PluginName</c>, <c>PluginVersion</c>, <c>ConnectorKind</c>, <c>ContractMajor</c>/<c>ContractMinor</c> — each
/// guarded (ConnectorPluginHostRulesTest); a refused connector is never initialised, described, probed or run.
/// </summary>
public sealed record ConnectorCandidate(
    INetriskIntegrationConnectorPlugin? Plugin,
    string PluginName,
    string? Kind,
    bool Enabled,
    string? Refusal,
    bool KindRefused);
