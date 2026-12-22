using System;
using System.Collections.Generic;
using System.Globalization;

namespace Model.Findings;

/// <summary>
/// Whether a <i>legacy</i> API token (one that inherits every permission of its owner) is refused on an action that
/// declares none of its scopes (S77 D4). Delegated tokens are always refused there, whatever this says.
/// </summary>
public enum ApiTokenScopeConfinementMode
{
    /// <summary>Allow the request and log it, once per token and route per hour. The default after the upgrade.</summary>
    Observe = 0,

    /// <summary>Refuse the request, as for a delegated token.</summary>
    Enforce = 1
}

/// <summary>
/// The API token policy (S77 D7), read from the <c>api_tokens_*</c> rows of <c>settings</c> (database version 139).
/// A missing or unreadable value takes its documented default; a value out of range is clamped into it. The one
/// exception is <see cref="ScopeConfinement"/>: any value that is present and is not <c>observe</c> enforces, so a typo
/// fails closed rather than open.
/// </summary>
public sealed record ApiTokenPolicy
{
    public const string DefaultLifetimeDaysSetting = "api_tokens_default_lifetime_days";
    public const string MaxLifetimeDaysSetting = "api_tokens_max_lifetime_days";
    public const string RotationOverlapHoursSetting = "api_tokens_rotation_overlap_hours";
    public const string DefaultRateLimitPerMinuteSetting = "api_tokens_default_rate_limit_per_minute";
    public const string MaxActivePerUserSetting = "api_tokens_max_active_per_user";
    public const string ScopeConfinementSetting = "api_tokens_scope_confinement";

    /// <summary>The permission that lets a user issue tokens acting as themselves (S77 D7), seeded by version 139.</summary>
    public const string OwnTokensPermission = "api_tokens_own";

    /// <summary>The highest per-minute rate a token may be given or default to. A guard, not a recommendation.</summary>
    public const int MaxRateLimitPerMinute = 100_000;

    /// <summary>Every setting the policy reads, for a single query.</summary>
    public static readonly IReadOnlyList<string> SettingNames =
    [
        DefaultLifetimeDaysSetting, MaxLifetimeDaysSetting, RotationOverlapHoursSetting,
        DefaultRateLimitPerMinuteSetting, MaxActivePerUserSetting, ScopeConfinementSetting
    ];

    public static ApiTokenPolicy Default { get; } = new();

    public int DefaultLifetimeDays { get; init; } = 90;

    /// <summary>The norm's six-month ceiling for an integration credential; the setting cannot exceed 365.</summary>
    public int MaxLifetimeDays { get; init; } = 180;

    public int RotationOverlapHours { get; init; } = 24;

    /// <summary>Requests a minute for a token without a value of its own.</summary>
    public int DefaultRateLimitPerMinute { get; init; } = 120;

    public int MaxActivePerUser { get; init; } = 10;

    public ApiTokenScopeConfinementMode ScopeConfinement { get; init; } = ApiTokenScopeConfinementMode.Observe;

    /// <summary>Builds the policy from the stored values; <paramref name="read"/> answers null for a missing row.</summary>
    public static ApiTokenPolicy FromSettings(Func<string, string?> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        var defaults = Default;

        return new ApiTokenPolicy
        {
            DefaultLifetimeDays = Int(read(DefaultLifetimeDaysSetting), defaults.DefaultLifetimeDays, 1, 365),
            MaxLifetimeDays = Int(read(MaxLifetimeDaysSetting), defaults.MaxLifetimeDays, 1, 365),
            RotationOverlapHours = Int(read(RotationOverlapHoursSetting), defaults.RotationOverlapHours, 0, 168),
            DefaultRateLimitPerMinute = Int(read(DefaultRateLimitPerMinuteSetting), defaults.DefaultRateLimitPerMinute, 1,
                MaxRateLimitPerMinute),
            MaxActivePerUser = Int(read(MaxActivePerUserSetting), defaults.MaxActivePerUser, 1, 1000),
            ScopeConfinement = ParseConfinement(read(ScopeConfinementSetting))
        };
    }

    /// <summary>Null or blank: <see cref="ApiTokenScopeConfinementMode.Observe"/>, the default; <c>observe</c>: observe;
    /// anything else, <c>enforce</c> or a typo: <see cref="ApiTokenScopeConfinementMode.Enforce"/>.</summary>
    public static ApiTokenScopeConfinementMode ParseConfinement(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return ApiTokenScopeConfinementMode.Observe;
        return string.Equals(value.Trim(), "observe", StringComparison.OrdinalIgnoreCase)
            ? ApiTokenScopeConfinementMode.Observe
            : ApiTokenScopeConfinementMode.Enforce;
    }

    private static int Int(string? value, int fallback, int min, int max)
    {
        if (!int.TryParse(value?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            return fallback;
        return Math.Clamp(parsed, min, max);
    }
}
