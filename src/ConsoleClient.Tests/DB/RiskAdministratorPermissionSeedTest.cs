using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using JetBrains.Annotations;
using Model.Entities;
using Xunit;

namespace ConsoleClient.Tests.DB;

/// <summary>
/// T496 (S66): the <c>risk_administrator</c> permission is seeded by pure DML in its own numbered version, by natural key,
/// and granted to nobody. Applying it twice is <c>SchemaUpgradeIdempotenceTest</c>'s and, on MariaDB,
/// <c>DAL.IntegrationTests/SchemaUpgradeRetryTests</c>'s.
/// </summary>
[TestSubject(typeof(RiskAdministratorPermission))]
public class RiskAdministratorPermissionSeedTest
{
    private static readonly RegexOptions Opts = RegexOptions.IgnoreCase | RegexOptions.Singleline;

    /// <summary>The one Data script that inserts <c>risk_administrator</c>, found by content rather than by number.</summary>
    private static FileInfo SeedScript()
    {
        var matches = new DirectoryInfo(Path.Combine(RepoLayout.DbDirectory.FullName, "Data"))
            .GetFiles("*.sql")
            .Where(f => File.ReadAllText(f.FullName).Contains($"('{RiskAdministratorPermission.PermissionKey}',"))
            .ToList();

        return Assert.Single(matches);
    }

    private static string WithoutComments(FileInfo file) =>
        Regex.Replace(File.ReadAllText(file.FullName), @"--[^\n]*", " ");

    [Fact]
    public void TestTheKeyIsSeededUnderTheNameTheServerReads()
    {
        var file = SeedScript();
        Assert.Equal("127.sql", file.Name);

        var sql = WithoutComments(file);
        var insert = Regex.Match(sql,
            @"INSERT\s+IGNORE\s+INTO\s+`permissions`\s*\(([^)]*)\)\s*VALUES\s*\(\s*'([a-z_]+)'\s*,\s*'([^']+)'", Opts);

        Assert.True(insert.Success, "risk_administrator must be inserted with INSERT IGNORE keyed on `key`.");
        Assert.DoesNotContain("`id`", insert.Groups[1].Value);
        Assert.Equal(RiskAdministratorPermission.PermissionKey, insert.Groups[2].Value);
        Assert.Equal("Able to close a risk past the governance rules", insert.Groups[3].Value);
        Assert.Single(Regex.Matches(sql, @"INSERT\s+IGNORE\s+INTO\s+`permissions`", Opts));
    }

    /// <summary>Granted to nobody, through no role and to no user: only an administrator grants it, directly.</summary>
    [Fact]
    public void TestTheKeyIsGrantedToNobody()
    {
        var sql = WithoutComments(SeedScript());

        Assert.DoesNotMatch(new Regex(@"`?role_responsibilities`?", Opts), sql);
        Assert.DoesNotMatch(new Regex(@"`?permission_to_user`?", Opts), sql);
    }

    /// <summary>The hyphenated spelling the request first proposed is nowhere: keys are compared ordinally.</summary>
    [Fact]
    public void TestNoScriptSeedsTheHyphenatedSpelling() =>
        Assert.DoesNotContain(new DirectoryInfo(Path.Combine(RepoLayout.DbDirectory.FullName, "Data")).GetFiles("*.sql"),
            f => File.ReadAllText(f.FullName).Contains("risk-administrator"));

    /// <summary>Pure DML in a real transaction whose last write is the version bump; <c>Structure/127.sql</c> is empty.</summary>
    [Fact]
    public void TestTheVersionIsPureDmlWithTheBumpInsideTheTransaction()
    {
        var sql = WithoutComments(SeedScript()).Trim();

        Assert.StartsWith("START TRANSACTION;", sql);
        Assert.Matches(new Regex(@"update\s+settings\s+SET\s+value\s*=\s*'127'\s+where\s+name\s*=\s*'db_version'\s*;\s*COMMIT\s*;$", Opts),
            sql);
        Assert.DoesNotMatch(new Regex(@"\b(CREATE|ALTER|DROP|RENAME|TRUNCATE)\b", Opts), sql);

        var structure = Path.Combine(RepoLayout.DbDirectory.FullName, "Structure", "127.sql");
        Assert.True(File.Exists(structure));
        Assert.Equal(string.Empty, Regex.Replace(File.ReadAllText(structure), @"--[^\n]*", string.Empty).Trim());
    }
}
