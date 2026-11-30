using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using JetBrains.Annotations;
using Model.Plugins;
using Xunit;

namespace ConsoleClient.Tests.DB;

/// <summary>
/// T394 (S57, M67): the <c>plugins_sync</c> permission is seeded by pure DML in its own numbered version, by natural key,
/// and granted to nobody. Applying it twice is <c>SchemaUpgradeIdempotenceTest</c>'s and, on MariaDB,
/// <c>DAL.IntegrationTests/SchemaUpgradeRetryTests</c>'s.
/// </summary>
[TestSubject(typeof(PluginSyncPermissions))]
public class PluginSyncPermissionSeedTest
{
    private static readonly RegexOptions Opts = RegexOptions.IgnoreCase | RegexOptions.Singleline;

    /// <summary>The one Data script that inserts <c>plugins_sync</c>, found by content rather than by number.</summary>
    private static FileInfo SeedScript()
    {
        var matches = new DirectoryInfo(Path.Combine(RepoLayout.DbDirectory.FullName, "Data"))
            .GetFiles("*.sql")
            .Where(f => File.ReadAllText(f.FullName).Contains($"('{PluginSyncPermissions.Sync}',"))
            .ToList();

        return Assert.Single(matches);
    }

    private static string WithoutComments(FileInfo file) =>
        Regex.Replace(File.ReadAllText(file.FullName), @"--[^\n]*", " ");

    [Fact]
    public void TestPluginsSyncPermissionIsSeeded()
    {
        var file = SeedScript();
        Assert.Equal("118.sql", file.Name);

        var sql = WithoutComments(file);
        var insert = Regex.Match(sql,
            @"INSERT\s+IGNORE\s+INTO\s+`permissions`\s*\(([^)]*)\)\s*VALUES\s*\(\s*'([a-z_]+)'", Opts);

        Assert.True(insert.Success, "plugins_sync must be inserted with INSERT IGNORE keyed on `key`.");
        Assert.DoesNotContain("`id`", insert.Groups[1].Value);
        Assert.Equal(PluginSyncPermissions.Sync, insert.Groups[2].Value);
        Assert.Single(Regex.Matches(sql, @"INSERT\s+IGNORE\s+INTO\s+`permissions`", Opts));
    }

    /// <summary>The spec grants it to nobody: the Admin role passes it, and the sync service user gets it from T402.</summary>
    [Fact]
    public void TestPluginsSyncIsGrantedToNobody()
    {
        var sql = WithoutComments(SeedScript());

        Assert.DoesNotMatch(new Regex(@"`role_responsibilities`", Opts), sql);
        Assert.DoesNotMatch(new Regex(@"`permission_to_user`", Opts), sql);
    }

    /// <summary>
    /// Pure DML in a real transaction whose last write is the version bump, and no DDL in either script: there is no EF
    /// migration, so <c>Structure/118.sql</c> is empty, as 103, 104 and 117 are.
    /// </summary>
    [Fact]
    public void TestTheVersionIsPureDmlWithTheBumpInsideTheTransaction()
    {
        var sql = WithoutComments(SeedScript()).Trim();

        Assert.StartsWith("START TRANSACTION;", sql);
        Assert.Matches(new Regex(@"update\s+settings\s+SET\s+value\s*=\s*'118'\s+where\s+name\s*=\s*'db_version'\s*;\s*COMMIT\s*;$", Opts),
            sql);
        Assert.DoesNotMatch(new Regex(@"\b(CREATE|ALTER|DROP|RENAME|TRUNCATE)\b", Opts), sql);

        var structure = Path.Combine(RepoLayout.DbDirectory.FullName, "Structure", "118.sql");
        Assert.True(File.Exists(structure));
        Assert.Equal(string.Empty, Regex.Replace(File.ReadAllText(structure), @"--[^\n]*", string.Empty).Trim());
    }
}
