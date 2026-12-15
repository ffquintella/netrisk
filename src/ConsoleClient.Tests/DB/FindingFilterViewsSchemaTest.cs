using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using JetBrains.Annotations;
using Model.Findings;
using Xunit;

namespace ConsoleClient.Tests.DB;

/// <summary>
/// M81, T528 (S69) — db_version 132: <c>vulnerability_filter_views</c> born to the Track 6 convention, and the share
/// permission seeded by natural key and granted to the Administrator role only. Applying it twice is
/// <c>SchemaUpgradeIdempotenceTest</c>'s and, on MariaDB, <c>DAL.IntegrationTests/SchemaUpgradeRetryTests</c>'s.
/// </summary>
[TestSubject(typeof(FindingFilterViewRules))]
public class FindingFilterViewsSchemaTest
{
    private static readonly RegexOptions Opts = RegexOptions.IgnoreCase | RegexOptions.Singleline;

    private static string Script(string kind) => Regex.Replace(
        File.ReadAllText(Path.Combine(RepoLayout.DbDirectory.FullName, kind, "132.sql")), @"--[^\n]*", " ");

    [Fact]
    public void TestTheTableFollowsTheTrack6Convention()
    {
        var sql = Script("Structure");

        var table = Regex.Match(sql, @"CREATE\s+TABLE\s+IF\s+NOT\s+EXISTS\s+`vulnerability_filter_views`\s*\((.*?)\)\s*CHARACTER\s+SET\s*=", Opts);
        Assert.True(table.Success, "The table must be created with CREATE TABLE IF NOT EXISTS.");
        var body = table.Groups[1].Value;

        Assert.Matches(new Regex(@"`name`\s+varchar\(100\)[^,]*NOT NULL", Opts), body);
        Assert.Matches(new Regex(@"`filter`\s+varchar\(4000\)[^,]*NOT NULL", Opts), body);
        Assert.Matches(new Regex(@"`search_text`\s+varchar\(500\)[^,]*NULL", Opts), body);
        Assert.Matches(new Regex(@"`is_shared`\s+tinyint\(1\)\s+NOT NULL", Opts), body);
        Assert.Matches(new Regex(@"`is_default`\s+tinyint\(1\)\s+NOT NULL", Opts), body);
        Assert.Matches(new Regex(@"`created_at`\s+datetime\s+NOT NULL", Opts), body);
        Assert.Matches(new Regex(@"`updated_at`\s+datetime\s+NULL", Opts), body);
        Assert.DoesNotMatch(new Regex(@"\bchar\(|\bblob\b|\btimestamp\b", Opts), body);
        Assert.Matches(new Regex(
            @"CONSTRAINT\s+`fk_vulnerability_filter_views_owner_id`\s+FOREIGN\s+KEY\s*\(`owner_id`\)\s+REFERENCES\s+`user`\s*\(`value`\)\s+ON\s+DELETE\s+CASCADE",
            Opts), body);

        Assert.Matches(new Regex(@"CREATE\s+INDEX\s+IF\s+NOT\s+EXISTS\s+`idx_vulnerability_filter_views_owner_id`", Opts), sql);
        Assert.Matches(new Regex(@"CREATE\s+INDEX\s+IF\s+NOT\s+EXISTS\s+`idx_vulnerability_filter_views_is_shared`", Opts), sql);
        Assert.DoesNotMatch(new Regex(@"START\s+TRANSACTION|COMMIT", Opts), sql);
    }

    [Fact]
    public void TestTheSharePermissionIsSeededByNaturalKeyAndGrantedToAdministratorOnly()
    {
        var sql = Script("Data");

        var insert = Regex.Match(sql, @"INSERT\s+IGNORE\s+INTO\s+`permissions`\s*\(([^)]*)\)\s*VALUES(.*?);", Opts);
        Assert.True(insert.Success, "The permission must be inserted with INSERT IGNORE keyed on `key`.");
        Assert.DoesNotContain("`id`", insert.Groups[1].Value);
        Assert.Equal([FindingFilterViewRules.SharePermission],
            Regex.Matches(insert.Groups[2].Value, @"\(\s*'([a-z_]+)'", Opts).Select(m => m.Groups[1].Value));

        var grant = Assert.Single(Regex.Matches(sql, @"INSERT\s+IGNORE\s+INTO\s+`role_responsibilities`(.*?);", Opts));
        Assert.Contains($"'{FindingFilterViewRules.SharePermission}'", grant.Groups[1].Value);
        Assert.Matches(new Regex(@"WHERE\s+r\.`name`\s*=\s*'Administrator'\s*$", Opts), grant.Groups[1].Value.Trim());
        Assert.DoesNotMatch(new Regex(@"`permission_to_user`", Opts), sql);
    }

    [Fact]
    public void TestTheDataScriptIsPureDmlWithTheBumpInsideTheTransaction()
    {
        var sql = Script("Data").Trim();

        Assert.StartsWith("START TRANSACTION;", sql);
        Assert.Matches(new Regex(@"update\s+settings\s+SET\s+value\s*=\s*'132'\s+where\s+name\s*=\s*'db_version'\s*;\s*COMMIT\s*;$",
            Opts), sql);
        Assert.DoesNotMatch(new Regex(@"\b(CREATE|ALTER|DROP|RENAME|TRUNCATE)\b", Opts), sql);
        Assert.Matches(new Regex(@"'20261215115609_VulnerabilityFilterViews'.*?ON\s+DUPLICATE\s+KEY\s+UPDATE", Opts), sql);
    }
}
