namespace ServerServices.Plugins.Data;

/// <summary>
/// What one query of a plugin may spend (S79 D3.7). The defaults are the specification's and are not configurable: a budget
/// an operator can raise is one a plugin will ask to have raised. Only a test passes others.
/// </summary>
internal sealed record PluginDataLimits
{
    public static PluginDataLimits Default { get; } = new();

    /// <summary>Reader calls and outbound requests together, denied ones included.</summary>
    public int Calls { get; init; } = 10;

    /// <summary>Records returned, over every call of the query.</summary>
    public int Rows { get; init; } = 2000;

    public TimeSpan Duration { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>How long writing one access row may take before the read is refused; not taken from the query's time.</summary>
    public TimeSpan AuditTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>The largest answer an outbound request may bring back.</summary>
    public long MaxResponseBytes { get; init; } = 4L * 1024 * 1024;
}
