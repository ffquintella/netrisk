using System.IO;
using System.Text.RegularExpressions;
using JetBrains.Annotations;
using Model.Layouts;
using Xunit;

namespace ConsoleClient.Tests.DB;

/// <summary>
/// M71, T460 (S61 §7.1.1) — db_version 138: <c>dashboard_default_layouts</c> born to the Track 6 convention, one row per
/// dashboard kept by a unique key, the last writer's id set to null when that user goes; the Data script pure DML with the
/// bump inside the transaction. Applying it twice is <c>SchemaUpgradeIdempotenceTest</c>'s and, on MariaDB,
/// <c>DAL.IntegrationTests/SchemaUpgradeRetryTests</c>'s.
/// </summary>
[TestSubject(typeof(DashboardLayoutRules))]
public class DashboardDefaultLayoutsSchemaTest
{
    private static readonly RegexOptions Opts = RegexOptions.IgnoreCase | RegexOptions.Singleline;

    private static string Script(string kind) => Regex.Replace(
        File.ReadAllText(Path.Combine(RepoLayout.DbDirectory.FullName, kind, "138.sql")), @"--[^\n]*", " ");

    [Fact]
    public void TestTheTableFollowsTheTrack6Convention()
    {
        var sql = Script("Structure");

        var table = Regex.Match(sql,
            @"CREATE\s+TABLE\s+IF\s+NOT\s+EXISTS\s+`dashboard_default_layouts`\s*\((.*?)\)\s*CHARACTER\s+SET\s*=", Opts);
        Assert.True(table.Success, "The table must be created with CREATE TABLE IF NOT EXISTS.");
        var body = table.Groups[1].Value;

        Assert.Matches(new Regex(@"`id`\s+int\(11\)\s+NOT NULL\s+AUTO_INCREMENT", Opts), body);
        Assert.Matches(new Regex(@"`dashboard_key`\s+varchar\(64\)[^,]*NOT NULL", Opts), body);
        Assert.Matches(new Regex(@"`schema_version`\s+int\(11\)\s+NOT NULL", Opts), body);
        Assert.Matches(new Regex(@"`layout`\s+longtext[^,]*NOT NULL", Opts), body);
        Assert.Matches(new Regex(@"`revision`\s+int\(11\)\s+NOT NULL", Opts), body);
        Assert.Matches(new Regex(@"`updated_by_id`\s+int\(11\)\s+NULL", Opts), body);
        Assert.Matches(new Regex(@"`created_at`\s+datetime\s+NOT NULL", Opts), body);
        Assert.Matches(new Regex(@"`updated_at`\s+datetime\s+NULL", Opts), body);
        Assert.DoesNotMatch(new Regex(@"\bchar\(|\bblob\b|\btimestamp\b|`user_id`", Opts), body);
        Assert.Matches(new Regex(
            @"CONSTRAINT\s+`fk_dashboard_default_layouts_updated_by_id`\s+FOREIGN\s+KEY\s*\(`updated_by_id`\)\s+REFERENCES\s+`user`\s*\(`value`\)\s+ON\s+DELETE\s+SET\s+NULL",
            Opts), body);

        Assert.Matches(new Regex(
            @"CREATE\s+UNIQUE\s+INDEX\s+IF\s+NOT\s+EXISTS\s+`uq_dashboard_default_layouts_dashboard_key`\s+ON\s+`dashboard_default_layouts`\s*\(`dashboard_key`\)",
            Opts), sql);
        Assert.Matches(new Regex(
            @"CREATE\s+INDEX\s+IF\s+NOT\s+EXISTS\s+`idx_dashboard_default_layouts_updated_by_id`\s+ON\s+`dashboard_default_layouts`\s*\(`updated_by_id`\)",
            Opts), sql);
        Assert.DoesNotMatch(new Regex(@"START\s+TRANSACTION|COMMIT", Opts), sql);
    }

    [Fact]
    public void TestTheIndexNameIsTheOneTheServiceRecognisesInADuplicateKeyError()
    {
        Assert.Contains($"`{DAL.Context.NRDbContext.DashboardDefaultLayoutUniqueIndex}`", Script("Structure"));
    }

    [Fact]
    public void TestTheDataScriptIsPureDmlWithTheBumpInsideTheTransaction()
    {
        var sql = Script("Data").Trim();

        Assert.StartsWith("START TRANSACTION;", sql);
        Assert.Matches(new Regex(@"update\s+settings\s+SET\s+value\s*=\s*'138'\s+where\s+name\s*=\s*'db_version'\s*;\s*COMMIT\s*;$",
            Opts), sql);
        Assert.DoesNotMatch(new Regex(@"\b(CREATE|ALTER|DROP|RENAME|TRUNCATE)\b", Opts), sql);
        Assert.Matches(new Regex(@"'20261218200000_DashboardDefaultLayouts'.*?ON\s+DUPLICATE\s+KEY\s+UPDATE", Opts), sql);
        // No default is seeded: until one is set, the factory default applies.
        Assert.DoesNotMatch(new Regex(@"INSERT\s+INTO\s+`?dashboard_default_layouts", Opts), sql);
    }
}
