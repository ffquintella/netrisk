using ServerServices.Services;
using Xunit;

namespace ServerServices.Tests.ServiceTests;

/// <summary>
/// Regression for a production report: <c>netrisk-console database update</c> against a database at
/// version 142 with a build that targets 139 printed "Error: 20 - Database already has tables". The
/// loop that applies numbered scripts never ran (142 &gt; 139), so the default result leaked out, and the
/// command only short-circuited on strict equality. The operator was sent to look at the tables instead
/// of at the fact that the installed build is older than the database.
/// </summary>
public class DatabaseVersionCheckTest
{
    [Fact]
    public void Evaluate_DatabaseAheadOfBuild_IsAheadAndNamesBothVersions()
    {
        var check = DatabaseVersionCheck.Evaluate(currentVersion: 142, targetVersion: 139);

        Assert.Equal(DatabaseVersionState.AheadOfBuild, check.State);
        Assert.Contains("142", check.Message);
        Assert.Contains("139", check.Message);
        Assert.DoesNotContain("already has tables", check.Message);
    }

    [Fact]
    public void Evaluate_EqualVersions_IsUpToDate()
    {
        Assert.Equal(DatabaseVersionState.UpToDate, DatabaseVersionCheck.Evaluate(142, 142).State);
    }

    [Fact]
    public void Evaluate_DatabaseBehindBuild_NeedsUpdate()
    {
        Assert.Equal(DatabaseVersionState.NeedsUpdate, DatabaseVersionCheck.Evaluate(139, 142).State);
    }
}
