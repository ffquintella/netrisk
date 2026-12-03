using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using JetBrains.Annotations;
using Model.Entities;
using Xunit;

namespace ConsoleClient.Tests.DB;

/// <summary>
/// T463 (S40 §11.4.1): <c>risk_index_exceptional_publish</c> is seeded by pure DML in its own numbered version, by natural
/// key, and granted to nobody — neither to a role nor to a user. The <see cref="GlobalScopePermissionSeedTest"/> pattern.
/// </summary>
[TestSubject(typeof(ExceptionalPublishPermission))]
public class ExceptionalPublishPermissionSeedTest
{
    private static readonly RegexOptions Opts = RegexOptions.IgnoreCase | RegexOptions.Singleline;

    /// <summary>The one Data script that inserts the key, found by content rather than by number.</summary>
    private static FileInfo SeedScript() =>
        Assert.Single(new DirectoryInfo(Path.Combine(RepoLayout.DbDirectory.FullName, "Data"))
            .GetFiles("*.sql")
            .Where(f => File.ReadAllText(f.FullName).Contains($"('{ExceptionalPublishPermission.PermissionKey}',"))
            .ToList());

    private static string WithoutComments(FileInfo file) =>
        Regex.Replace(File.ReadAllText(file.FullName), @"--[^\n]*", " ");

    [Fact]
    public void TestTheKeyIsSeededUnderTheNameTheServerReads()
    {
        var file = SeedScript();
        Assert.Equal("122.sql", file.Name);

        var sql = WithoutComments(file);
        var insert = Regex.Match(sql,
            @"INSERT\s+IGNORE\s+INTO\s+`permissions`\s*\(([^)]*)\)\s*VALUES\s*\(\s*'([a-z_]+)'\s*,\s*'([^']+)'", Opts);

        Assert.True(insert.Success, "The key must be inserted with INSERT IGNORE keyed on `key`.");
        Assert.DoesNotContain("`id`", insert.Groups[1].Value);
        Assert.Equal(ExceptionalPublishPermission.PermissionKey, insert.Groups[2].Value);
        Assert.Single(Regex.Matches(sql, @"INSERT\s+IGNORE\s+INTO\s+`permissions`", Opts));
    }

    /// <summary>Granted to nobody: a role's grant would not count, and a user's is an administrator's deliberate act.</summary>
    [Fact]
    public void TestTheKeyIsGrantedToNobody()
    {
        var sql = WithoutComments(SeedScript());

        Assert.DoesNotMatch(new Regex(@"`?role_responsibilities`?", Opts), sql);
        Assert.DoesNotMatch(new Regex(@"`?permission_to_user`?", Opts), sql);
    }

    /// <summary>Pure DML in a real transaction whose last write is the version bump; <c>Structure/122.sql</c> is empty.</summary>
    [Fact]
    public void TestTheVersionIsPureDmlWithTheBumpInsideTheTransaction()
    {
        var sql = WithoutComments(SeedScript()).Trim();

        Assert.StartsWith("START TRANSACTION;", sql);
        Assert.Matches(new Regex(@"update\s+settings\s+SET\s+value\s*=\s*'122'\s+where\s+name\s*=\s*'db_version'\s*;\s*COMMIT\s*;$", Opts),
            sql);
        Assert.DoesNotMatch(new Regex(@"\b(CREATE|ALTER|DROP|RENAME|TRUNCATE)\b", Opts), sql);

        var structure = Path.Combine(RepoLayout.DbDirectory.FullName, "Structure", "122.sql");
        Assert.True(File.Exists(structure));
        Assert.Equal(string.Empty, Regex.Replace(File.ReadAllText(structure), @"--[^\n]*", string.Empty).Trim());
    }
}
