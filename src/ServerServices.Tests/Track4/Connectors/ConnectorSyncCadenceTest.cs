using System;
using System.Globalization;
using JetBrains.Annotations;
using ServerServices.Integrations.Connectors;
using Xunit;

namespace ServerServices.Tests.Track4.Connectors;

/// <summary>
/// Connector spec S4 §4: the next due time is <c>anchor + k·interval</c> for the smallest <c>k ≥ 1</c> after now, so a
/// late tick never shifts the grid and missed slots are skipped rather than replayed.
/// </summary>
[TestSubject(typeof(ConnectorSyncCadence))]
public class ConnectorSyncCadenceTest
{
    private static readonly DateTime Anchor = new(2026, 11, 18, 2, 0, 0, DateTimeKind.Utc);

    private static DateTime Utc(string text) =>
        DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);

    [Theory]
    [InlineData("2026-11-18T02:00:00Z", 24, "2026-11-19T02:00:00Z")] // at the anchor: one interval on
    [InlineData("2026-11-18T02:10:00Z", 24, "2026-11-19T02:00:00Z")] // a late tick keeps the grid
    [InlineData("2026-11-21T05:00:00Z", 24, "2026-11-22T02:00:00Z")] // missed slots are skipped, not replayed
    [InlineData("2026-11-20T02:00:00Z", 24, "2026-11-21T02:00:00Z")] // exactly on a slot: strictly after now
    [InlineData("2026-11-17T20:00:00Z", 24, "2026-11-19T02:00:00Z")] // before the anchor: k is still at least 1
    [InlineData("2026-11-18T02:30:00Z", 0, "2026-11-18T03:00:00Z")] // the interval is clamped up to 1 h
    [InlineData("2026-11-18T02:30:00Z", 500, "2026-11-25T02:00:00Z")] // and down to 168 h
    public void TestTheNextDueTimeIsTheFirstSlotOfTheAnchoredGridAfterNow(string now, int hours, string next) =>
        Assert.Equal(Utc(next), ConnectorSyncCadence.NextDue(Anchor, hours, Utc(now)));

    [Fact]
    public void TestAConnectionIsDueWhenNeverAnchoredOrWhenItsAnchorHasCome()
    {
        Assert.True(ConnectorSyncCadence.IsDue(null, Anchor));
        Assert.True(ConnectorSyncCadence.IsDue(Anchor, Anchor));
        Assert.True(ConnectorSyncCadence.IsDue(Anchor.AddMinutes(-1), Anchor));
        Assert.False(ConnectorSyncCadence.IsDue(Anchor.AddMinutes(1), Anchor));
    }
}
