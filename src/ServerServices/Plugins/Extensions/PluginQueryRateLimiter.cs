using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.Extensions.Configuration;

namespace ServerServices.Plugins.Extensions;

/// <summary>
/// The queries one user may run through one plugin in a minute (S79 D3.7, T616), so neither a window left refreshing nor a
/// client in a loop can keep a plugin busy. In memory and per process, like the API's other limiters. It is asked by the
/// query service and not by the rate-limiting middleware, which runs before authentication and knows no user.
/// </summary>
public sealed class PluginQueryRateLimiter : IDisposable
{
    public const string SettingKey = "PluginExtensions:QueriesPerMinute";
    public const int DefaultPerMinute = 60;
    public const int MaxPerMinute = 600;

    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly PartitionedRateLimiter<(int UserId, string PluginKey)> _limiter;

    public PluginQueryRateLimiter(IConfiguration configuration) : this(PerMinute(configuration[SettingKey]))
    {
    }

    internal PluginQueryRateLimiter(int perMinute)
    {
        _limiter = PartitionedRateLimiter.Create<(int UserId, string PluginKey), (int UserId, string PluginKey)>(key =>
            RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = perMinute, Window = Window, QueueLimit = 0, AutoReplenishment = true
            }));
    }

    /// <summary>The configured limit; one that is missing, unreadable or not positive is the default, never "no limit".</summary>
    internal static int PerMinute(string? configured) =>
        int.TryParse(configured, NumberStyles.None, CultureInfo.InvariantCulture, out var limit) && limit > 0
            ? Math.Min(limit, MaxPerMinute)
            : DefaultPerMinute;

    public bool TryAcquire(int userId, string pluginKey, out TimeSpan retryAfter)
    {
        using var lease = _limiter.AttemptAcquire((userId, pluginKey));
        retryAfter = lease.IsAcquired ? TimeSpan.Zero
            : lease.TryGetMetadata(MetadataName.RetryAfter, out var wait) ? wait
            : Window;
        return lease.IsAcquired;
    }

    public void Dispose() => _limiter.Dispose();
}
