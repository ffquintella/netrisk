using ClientServices.Interfaces;

namespace GUIClient.Tools.Severity;

/// <summary>Keeps the shell's severity choice in the user's own client configuration, so it follows them between sessions.</summary>
public sealed class ConfigurationSeverityFilterStore(IMutableConfigurationService configuration) : ISeverityFilterStore
{
    public string? Read() => configuration.GetConfigurationValue(SeverityFilterState.StorageKey);

    public void Write(string value) => configuration.SetConfigurationValue(SeverityFilterState.StorageKey, value);
}
