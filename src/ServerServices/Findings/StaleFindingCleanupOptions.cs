using ServerServices.Interfaces;
using ILogger = Serilog.ILogger;

namespace ServerServices.Findings;

/// <summary>
/// The <c>stale_finding_cleanup_*</c> settings (S63 §Configuration). A key that is absent, empty or unreadable means its
/// default; a value outside its range is rejected with a warning and the default is used, so a typo can neither disable
/// the safeguard nor turn a 90-day threshold into a zero-day one.
/// </summary>
public sealed record StaleFindingCleanupOptions(bool Enabled, int StaleDays, bool RequireRecentScan, int BatchSize)
{
    public const string EnabledKey = "stale_finding_cleanup_enabled";
    public const string DaysKey = "stale_finding_cleanup_days";
    public const string RequireRecentScanKey = "stale_finding_cleanup_require_recent_scan";
    public const string BatchSizeKey = "stale_finding_cleanup_batch_size";

    public const int DefaultDays = 90;
    public const int DefaultBatchSize = 500;

    /// <summary>
    /// A source with no successful import for this many months is treated as retired rather than broken, so the
    /// silent-scanner safeguard stops protecting its findings and they can be closed.
    /// </summary>
    public const int AbandonedAfterMonths = 6;

    /// <summary>
    /// The largest threshold accepted: a hundred years. Not in the spec; it exists because a larger value makes
    /// <c>now.AddDays(-days)</c> fall before <see cref="DateTime.MinValue"/> and throw, which would stop every run.
    /// </summary>
    public const int MaxDays = 36500;

    public static StaleFindingCleanupOptions Default { get; } = new(true, DefaultDays, true, DefaultBatchSize);

    public static async Task<StaleFindingCleanupOptions> ReadAsync(ISettingsService settings, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(logger);

        var enabled = ParseBool(await ReadRawAsync(settings, logger, EnabledKey), EnabledKey, Default.Enabled, logger);
        var days = ParseInt(await ReadRawAsync(settings, logger, DaysKey), DaysKey, DefaultDays, MaxDays, logger);
        var requireRecentScan = ParseBool(await ReadRawAsync(settings, logger, RequireRecentScanKey),
            RequireRecentScanKey, Default.RequireRecentScan, logger);
        var batchSize = ParseInt(await ReadRawAsync(settings, logger, BatchSizeKey), BatchSizeKey, DefaultBatchSize,
            int.MaxValue, logger);

        return new StaleFindingCleanupOptions(enabled, days, requireRecentScan, batchSize);
    }

    private static async Task<string?> ReadRawAsync(ISettingsService settings, ILogger logger, string key)
    {
        if (!await settings.ConfigurationKeyExistsAsync(key)) return null;

        try
        {
            return await settings.GetConfigurationKeyValueAsync(key);
        }
        catch (Exception ex)
        {
            // SettingsService throws for a row whose value is NULL; that is an unset key, not a failed run.
            logger.Warning("Setting {Key} could not be read ({Message}); using its default", key, ex.Message);
            return null;
        }
    }

    private static bool ParseBool(string? raw, string key, bool fallback, ILogger logger)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;

        switch (raw.Trim().ToLowerInvariant())
        {
            case "true" or "1" or "yes" or "on":
                return true;
            case "false" or "0" or "no" or "off":
                return false;
            default:
                logger.Warning("Setting {Key} has the value '{Value}', which is not a boolean; using {Default}", key,
                    raw.Length <= 32 ? raw : raw[..32], fallback);
                return fallback;
        }
    }

    private static int ParseInt(string? raw, string key, int fallback, int max, ILogger logger)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;

        if (int.TryParse(raw.Trim(), System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out var value) && value >= 1 && value <= max)
            return value;

        logger.Warning("Setting {Key} has the value '{Value}', outside 1..{Max}; using {Default}", key,
            raw.Length <= 32 ? raw : raw[..32], max, fallback);
        return fallback;
    }
}
