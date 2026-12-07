using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using JetBrains.Annotations;
using Model.DecisionCycle;
using Xunit;

namespace ConsoleClient.Tests.DB;

/// <summary>
/// M75 (S65 §Permissions): the five committee-secretary permissions are seeded by pure DML, by natural key; the read
/// key goes to every role holding riskmanagement, the three secretary write keys to RiskManager, the manage key to no role. Applying the version twice is
/// <c>SchemaUpgradeIdempotenceTest</c>'s and, on MariaDB, <c>DAL.IntegrationTests/SchemaUpgradeRetryTests</c>'s.
/// </summary>
[TestSubject(typeof(CommitteeSecretaryPermissions))]
public class CommitteeSecretaryPermissionSeedTest
{
    private static readonly RegexOptions Opts = RegexOptions.IgnoreCase | RegexOptions.Singleline;

    private static readonly string[] Keys =
    [
        CommitteeSecretaryPermissions.Manage, CommitteeSecretaryPermissions.MeetingRequest,
        CommitteeSecretaryPermissions.MinutesRegister, CommitteeSecretaryPermissions.ResolutionRegister,
        CommitteeSecretaryPermissions.RecordsView
    ];

    /// <summary>The one Data script that inserts the keys, found by content rather than by number.</summary>
    private static FileInfo SeedScript() => Assert.Single(
        new DirectoryInfo(Path.Combine(RepoLayout.DbDirectory.FullName, "Data")).GetFiles("*.sql"),
        f => File.ReadAllText(f.FullName).Contains($"('{CommitteeSecretaryPermissions.MinutesRegister}',"));

    private static string WithoutComments(FileInfo file) =>
        Regex.Replace(File.ReadAllText(file.FullName), @"--[^\n]*", " ");

    [Fact]
    public void TestEveryKeyIsSeededByNaturalKey()
    {
        var file = SeedScript();
        Assert.Equal("125.sql", file.Name);

        var sql = WithoutComments(file);
        var insert = Regex.Match(sql, @"INSERT\s+IGNORE\s+INTO\s+`permissions`\s*\(([^)]*)\)\s*VALUES(.*?);", Opts);
        Assert.True(insert.Success, "The keys must be inserted with INSERT IGNORE keyed on `key`.");
        Assert.DoesNotContain("`id`", insert.Groups[1].Value);

        var seeded = Regex.Matches(insert.Groups[2].Value, @"\(\s*'([a-z_]+)'", Opts).Select(m => m.Groups[1].Value);
        Assert.Equal(Keys.OrderBy(k => k), seeded.OrderBy(k => k));
    }

    /// <summary>
    /// Reading follows the committee's own read audience (every riskmanagement role); the three secretary write keys go
    /// to the RiskManager role only; appointing (<c>committee_secretary_manage</c>) goes to no role. A key is not
    /// authority (D8: the seat is), so this grant widens nothing a non-secretary can do.
    /// </summary>
    [Fact]
    public void TestReadGoesToRiskManagementRolesAndTheSecretaryWritesOnlyToRiskManager()
    {
        var sql = WithoutComments(SeedScript());

        var grants = Regex.Matches(sql, @"INSERT\s+IGNORE\s+INTO\s+`role_responsibilities`(.*?);", Opts)
            .Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(2, grants.Count);

        var read = Assert.Single(grants, g => g.Contains("'riskmanagement'"));
        Assert.Contains($"'{CommitteeSecretaryPermissions.RecordsView}'", read);
        foreach (var write in Keys.Where(k => k != CommitteeSecretaryPermissions.RecordsView))
            Assert.DoesNotContain($"'{write}'", read);

        var writes = Assert.Single(grants, g => g.Contains("'RiskManager'"));
        foreach (var key in new[]
                 {
                     CommitteeSecretaryPermissions.MeetingRequest, CommitteeSecretaryPermissions.MinutesRegister,
                     CommitteeSecretaryPermissions.ResolutionRegister
                 })
            Assert.Contains($"'{key}'", writes);
        Assert.DoesNotContain($"'{CommitteeSecretaryPermissions.Manage}'", writes);
        Assert.DoesNotContain($"'{CommitteeSecretaryPermissions.Manage}'", read);

        Assert.DoesNotMatch(new Regex(@"`permission_to_user`", Opts), sql);
    }

    [Fact]
    public void TestTheDataScriptIsPureDmlWithTheBumpInsideTheTransaction()
    {
        var sql = WithoutComments(SeedScript()).Trim();

        Assert.StartsWith("START TRANSACTION;", sql);
        Assert.Matches(new Regex(@"update\s+settings\s+SET\s+value\s*=\s*'125'\s+where\s+name\s*=\s*'db_version'\s*;\s*COMMIT\s*;$",
            Opts), sql);
        Assert.DoesNotMatch(new Regex(@"\b(CREATE|ALTER|DROP|RENAME|TRUNCATE)\b", Opts), sql);
        Assert.Matches(new Regex(@"'20261207161020_CommitteeSecretary'.*?ON\s+DUPLICATE\s+KEY\s+UPDATE", Opts), sql);
    }
}
