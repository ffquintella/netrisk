using System;
using System.Globalization;
using DAL.Entities;
using Xunit;

namespace ServerServices.Tests.Track4.Connectors;

/// <summary>
/// The parity comparison must not depend on whether a run crossed a second boundary. A stamp truncated to the second
/// (<c>EpssScore.AsOf</c>) is in a row's update audit only when two runs read different seconds, so the same data
/// produced two different audits and <c>TenablePluginParityTest</c> failed about once in twenty runs.
/// </summary>
public class ParityDiffClockOnlyColumnsTest
{
    private static string Stamp(DateTime at) => at.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    private static Audit Update(string oldValues, string newValues, string columns) => new()
    {
        Id = 7, UserId = 1, Type = "Update", TableName = "EpssScore", PrimaryKey = "{\"Id\":2}",
        OldValues = oldValues, NewValues = newValues, AffectedColumns = columns
    };

    [Fact]
    public void TestARunThatCrossedASecondAuditsTheSameAsOneThatDidNot()
    {
        var now = DateTime.UtcNow;
        var crossed = Update(
            $"{{\"AsOf\":\"{Stamp(now.AddSeconds(-1))}\",\"Score\":0.5}}",
            $"{{\"AsOf\":\"{Stamp(now)}\",\"Score\":0.61}}",
            "[\"AsOf\",\"Score\",\"UpdatedAt\"]");
        var sameSecond = Update("{\"Score\":0.5}", "{\"Score\":0.61}", "[\"Score\",\"UpdatedAt\"]");

        var a = ParityDiff.WithoutClockOnlyColumns(crossed);
        var b = ParityDiff.WithoutClockOnlyColumns(sameSecond);

        Assert.Equal(b.AffectedColumns, a.AffectedColumns);
        Assert.Equal(b.OldValues, a.OldValues);
        Assert.Equal(b.NewValues, a.NewValues);
        Assert.Equal("[\"Score\",\"UpdatedAt\"]", a.AffectedColumns);
    }

    [Fact]
    public void TestADateThatMovedFromADataValueIsKept()
    {
        // The old value is data (a recorded export's date), not this run's clock: the change is real and stays compared.
        var audit = Update(
            "{\"AsOf\":\"2020-01-01T00:00:00Z\",\"Score\":0.5}",
            $"{{\"AsOf\":\"{Stamp(DateTime.UtcNow)}\",\"Score\":0.61}}",
            "[\"AsOf\",\"Score\"]");

        var result = ParityDiff.WithoutClockOnlyColumns(audit);

        Assert.Equal(audit.AffectedColumns, result.AffectedColumns);
        Assert.Equal(audit.OldValues, result.OldValues);
        Assert.Equal(audit.NewValues, result.NewValues);
    }

    [Fact]
    public void TestAnAuditWithoutBothSnapshotsIsLeftAlone()
    {
        var created = new Audit
        {
            Type = "Create", TableName = "EpssScore", PrimaryKey = "{\"Id\":2}", OldValues = null,
            NewValues = $"{{\"AsOf\":\"{Stamp(DateTime.UtcNow)}\"}}", AffectedColumns = "[]"
        };

        Assert.Same(created, ParityDiff.WithoutClockOnlyColumns(created));
    }
}
