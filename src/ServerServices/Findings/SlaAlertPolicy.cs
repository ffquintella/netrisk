using DAL.Context;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Model.Exceptions;

namespace ServerServices.Findings;

/// <summary>
/// Reads, writes and applies the remediation-deadline alert threshold (T666). Static so the digest and the event
/// publisher apply the same rule from the same row. A missing or malformed value falls back to
/// <see cref="SlaAlertThreshold.All"/>: an unreadable setting must over-alert rather than go silent.
/// </summary>
public static class SlaAlertPolicy
{
    public const string SettingKey = SlaAlertSettingKeys.MinimumSeverity;

    public const SlaAlertThreshold Default = SlaAlertThreshold.All;

    /// <summary>Whether a finding of this severity (0–4, null when unknown) is alerted under the threshold.</summary>
    public static bool Admits(SlaAlertThreshold threshold, int? severity) => threshold switch
    {
        SlaAlertThreshold.Off => false,
        SlaAlertThreshold.All => true,
        _ => severity is { } value && value >= (int)threshold
    };

    /// <summary>The stored text: the lower-case name, which is what an auditor reads in the trail.</summary>
    public static string Format(SlaAlertThreshold threshold)
    {
        if (!Enum.IsDefined(threshold))
            throw new InvalidParameterException(nameof(threshold), $"Unknown SLA alert threshold {(int)threshold}.");

        return threshold.ToString().ToLowerInvariant();
    }

    /// <summary>The threshold a stored value names; <paramref name="valid"/> is false when it fell back to the default.</summary>
    public static SlaAlertThreshold Parse(string? raw, out bool valid)
    {
        valid = true;
        if (string.IsNullOrWhiteSpace(raw)) return Default;

        var text = raw.Trim();

        // Names only: Enum.TryParse would also accept "7", an undefined value, and treat it as a threshold.
        if (!text.Any(char.IsDigit) && Enum.TryParse<SlaAlertThreshold>(text, ignoreCase: true, out var parsed)
                                    && Enum.IsDefined(parsed))
            return parsed;

        valid = false;
        return Default;
    }

    /// <summary>The stored value as an optional string, for the read path and the write path alike.</summary>
    public static Task<string?> ReadRawAsync(NRDbContext db) =>
        db.Settings.AsNoTracking()
            .Where(s => s.Name == SettingKey)
            .Select(s => s.Value)
            .FirstOrDefaultAsync();
}
