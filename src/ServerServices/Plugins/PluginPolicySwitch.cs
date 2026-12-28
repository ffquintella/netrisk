using ServerServices.Interfaces;

namespace ServerServices.Plugins;

/// <summary>
/// How an on/off plugin policy is read from <c>settings</c> (<c>plugins_require_signature</c>,
/// <c>plugins_require_manifest</c>): a row that is absent is off, so an upgrade never turns one on. Throws when the
/// settings cannot be read; each caller decides what that means for it.
/// </summary>
public static class PluginPolicySwitch
{
    public static async Task<bool> IsOnAsync(ISettingsService settings, string name)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (!await settings.ConfigurationKeyExistsAsync(name)) return false;

        var value = await settings.GetConfigurationKeyValueAsync(name);
        return (value ?? string.Empty).Trim().ToLowerInvariant() is "true" or "1" or "yes";
    }
}
