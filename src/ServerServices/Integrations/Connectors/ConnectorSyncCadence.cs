namespace ServerServices.Integrations.Connectors;

/// <summary>
/// The anchored cadence of a connector connection (connector spec S4 §4): the next due time is
/// <c>anchor + k·interval</c> for the smallest <c>k ≥ 1</c> that is after now, so a late tick never shifts the grid,
/// and a manual sync never moves the anchor. Pure, so it is tested without a database.
/// </summary>
public static class ConnectorSyncCadence
{
    public const int MinIntervalHours = 1;
    public const int MaxIntervalHours = 168;

    /// <summary>Due when it was never anchored or its anchor has come.</summary>
    public static bool IsDue(DateTime? nextDueAt, DateTime nowUtc) => nextDueAt is null || nextDueAt.Value <= nowUtc;

    /// <summary><c>anchor + k·interval</c> with the smallest <c>k ≥ 1</c> that is after <paramref name="nowUtc"/>.</summary>
    public static DateTime NextDue(DateTime anchor, int intervalHours, DateTime nowUtc)
    {
        var interval = TimeSpan.FromHours(Math.Clamp(intervalHours, MinIntervalHours, MaxIntervalHours));
        var k = Math.Max(1L, (long)Math.Floor((nowUtc - anchor).Ticks / (double)interval.Ticks) + 1);
        return anchor + TimeSpan.FromTicks(interval.Ticks * k);
    }
}
