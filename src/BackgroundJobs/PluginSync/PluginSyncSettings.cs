using System;
using Microsoft.Extensions.Configuration;
using Serilog;
using ServerServices.Http;
using ServerServices.Plugins;
using ServerServices.Services;

namespace BackgroundJobs.PluginSync;

/// <summary>
/// The job host's <c>PluginSync:*</c> configuration (T400, S57 Q5), validated once at start-up. An empty
/// <c>PluginSync:ApiUrl</c> means sync is off and the local <c>Plugins</c> folder serves exactly as before. Any invalid
/// value also turns sync off, with one Error naming the setting: an invalid pin never falls back to trust-store
/// validation, and there is no switch that disables server authentication.
/// </summary>
public sealed class PluginSyncSettings
{
    public const string ApiUrlKey = "PluginSync:ApiUrl";
    public const string PinKey = "PluginSync:ApiCertificateSha256";
    public const string IntervalKey = "PluginSync:IntervalMinutes";
    public const string HostIdKey = "PluginSync:HostId";

    public const int DefaultIntervalMinutes = 5;
    public const int MinIntervalMinutes = 1;
    public const int MaxIntervalMinutes = 60;
    public const string DefaultHostId = "backgroundjobs";

    private PluginSyncSettings(PluginSyncReceiverOptions? options, int intervalMinutes, string? disabledReason)
    {
        Options = options;
        IntervalMinutes = intervalMinutes;
        DisabledReason = disabledReason;
    }

    /// <summary>The receiver's options; null when sync is off.</summary>
    public PluginSyncReceiverOptions? Options { get; }

    public bool Enabled => Options is not null;

    public int IntervalMinutes { get; }

    /// <summary>Why sync is off, one line; null when it is on.</summary>
    public string? DisabledReason { get; }

    /// <param name="pluginsRoot">This host's plugins root; <see cref="PluginsService.PluginsRoot"/> unless a test says.</param>
    public static PluginSyncSettings From(IConfiguration configuration, ILogger logger, string? pluginsRoot = null)
    {
        var interval = ReadInterval(configuration[IntervalKey], logger);

        var apiUrl = configuration[ApiUrlKey]?.Trim();
        if (string.IsNullOrEmpty(apiUrl))
        {
            logger.Information("Plugin sync is off: {Setting} is not set. Plugins load from this host's folder only",
                ApiUrlKey);
            return Off(interval, $"{ApiUrlKey} is not set");
        }

        if (!Uri.TryCreate(apiUrl, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(url.UserInfo) || !string.IsNullOrEmpty(url.Query) || !string.IsNullOrEmpty(url.Fragment))
            return Refuse(logger, interval, ApiUrlKey,
                "it must be a plain https:// base URL (no user, query or fragment); plugin code is never fetched " +
                "over plain HTTP");

        LeafCertificatePins? pins = null;
        var configuredPins = configuration[PinKey];
        if (!string.IsNullOrWhiteSpace(configuredPins) &&
            !LeafCertificatePins.TryParse(configuredPins, out pins, out var pinError))
            return Refuse(logger, interval, PinKey,
                $"{pinError} Give one or two leaf-certificate SHA-256 values (current, next), comma-separated; " +
                "an invalid pin never falls back to trust-store validation");

        var hostId = configuration[HostIdKey]?.Trim();
        if (string.IsNullOrEmpty(hostId)) hostId = DefaultHostId;
        if (!SettingsPluginSyncStatusStore.IsValidHostId(hostId))
            return Refuse(logger, interval, HostIdKey,
                $"it may use letters, digits, dashes, underscores and dots only, at most " +
                $"{SettingsPluginSyncStatusStore.MaxHostIdLength} characters");

        logger.Information("Plugin sync is on: every {Minutes} minutes from {Host}, {Trust}, status row for {HostId}",
            interval, url.Authority, pins is null ? "trust-store validation" : $"{pins.Fingerprints.Count} pinned certificate(s)",
            hostId);

        return new PluginSyncSettings(new PluginSyncReceiverOptions
        {
            ApiUrl = url.GetLeftPart(UriPartial.Path).TrimEnd('/'),
            CertificatePins = pins,
            PluginsRoot = pluginsRoot ?? PluginsService.PluginsRoot,
            HostId = hostId,
            PollInterval = TimeSpan.FromMinutes(interval)
        }, interval, null);
    }

    private static int ReadInterval(string? configured, ILogger logger)
    {
        if (string.IsNullOrWhiteSpace(configured)) return DefaultIntervalMinutes;
        if (int.TryParse(configured.Trim(), out var minutes) && minutes is >= MinIntervalMinutes and <= MaxIntervalMinutes)
            return minutes;

        logger.Warning("{Setting} is '{Value}', outside {Min}-{Max} minutes; using {Default}", IntervalKey, configured,
            MinIntervalMinutes, MaxIntervalMinutes, DefaultIntervalMinutes);
        return DefaultIntervalMinutes;
    }

    private static PluginSyncSettings Off(int interval, string reason) => new(null, interval, reason);

    private static PluginSyncSettings Refuse(ILogger logger, int interval, string setting, string problem)
    {
        logger.Error("Plugin sync is off: {Setting} is invalid: {Problem}. Plugins load from this host's folder only",
            setting, problem);
        return Off(interval, $"{setting} is invalid");
    }
}
