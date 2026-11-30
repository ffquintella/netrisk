using ServerServices.Interfaces;
using ServerServices.Security;
using ServerServices.Services;

namespace ServerServices.Plugins;

/// <summary>
/// The shared plugin signature policy (<c>plugins_require_signature</c>, <c>plugins_trusted_publishers</c>), read the
/// same way by the load path and by the sync receiver. Reading throws when the settings cannot be read: the load path
/// falls back to report-only, the receiver refuses to install (S57 Q2 step 6).
/// </summary>
public sealed record PluginSignaturePolicy(bool RequireSignature, IReadOnlyList<string> TrustedPublishers)
{
    public static async Task<PluginSignaturePolicy> ReadAsync(ISettingsService settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var require = false;
        if (await settings.ConfigurationKeyExistsAsync(PluginsService.RequireSignatureSetting))
        {
            var value = await settings.GetConfigurationKeyValueAsync(PluginsService.RequireSignatureSetting);
            require = (value ?? string.Empty).Trim().ToLowerInvariant() is "true" or "1" or "yes";
        }

        var trusted = Array.Empty<string>();
        if (await settings.ConfigurationKeyExistsAsync(PluginsService.TrustedPublishersSetting))
            trusted = PluginSignatureVerifier.ParseThumbprints(
                await settings.GetConfigurationKeyValueAsync(PluginsService.TrustedPublishersSetting));

        return new PluginSignaturePolicy(require, trusted);
    }

    /// <summary>Changes whenever the policy does, so a package it refused is retried after a policy change.</summary>
    public string Fingerprint =>
        (RequireSignature ? "require|" : "report|") +
        string.Join(',', TrustedPublishers.OrderBy(t => t, StringComparer.Ordinal));
}
