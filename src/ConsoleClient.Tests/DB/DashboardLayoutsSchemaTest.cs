using System.IO;
using System.Text.RegularExpressions;
using JetBrains.Annotations;
using Model.Layouts;
using Xunit;

namespace ConsoleClient.Tests.DB;

/// <summary>
/// M71, T452 (S61 §7.1) — db_version 137: <c>user_dashboard_layouts</c> born to the Track 6 convention, one row per user
/// and dashboard, deleted with its user; the Data script pure DML with the bump inside the transaction. Applying it twice
/// is <c>SchemaUpgradeIdempotenceTest</c>'s and, on MariaDB, <c>DAL.IntegrationTests/SchemaUpgradeRetryTests</c>'s.
/// </summary>
[TestSubject(typeof(DashboardLayoutRules))]
public class DashboardLayoutsSchemaTest
{
    private static readonly RegexOptions Opts = RegexOptions.IgnoreCase | RegexOptions.Singleline;

    private static string Script(string kind) => Regex.Replace(
        File.ReadAllText(Path.Combine(RepoLayout.DbDirectory.FullName, kind, "137.sql")), @"--[^\n]*", " ");

    [Fact]
    public void TestTheTableFollowsTheTrack6Convention()
    {
        var sql = Script("Structure");

        var table = Regex.Match(sql,
            @"CREATE\s+TABLE\s+IF\s+NOT\s+EXISTS\s+`user_dashboard_layouts`\s*\((.*?)\)\s*CHARACTER\s+SET\s*=", Opts);
        Assert.True(table.Success, "The table must be created with CREATE TABLE IF NOT EXISTS.");
        var body = table.Groups[1].Value;

        Assert.Matches(new Regex(@"`id`\s+int\(11\)\s+NOT NULL\s+AUTO_INCREMENT", Opts), body);
        Assert.Matches(new Regex(@"`user_id`\s+int\(11\)\s+NOT NULL", Opts), body);
        Assert.Matches(new Regex(@"`dashboard_key`\s+varchar\(64\)[^,]*NOT NULL", Opts), body);
        Assert.Matches(new Regex(@"`schema_version`\s+int\(11\)\s+NOT NULL", Opts), body);
        Assert.Matches(new Regex(@"`layout`\s+longtext[^,]*NOT NULL", Opts), body);
        Assert.Matches(new Regex(@"`revision`\s+int\(11\)\s+NOT NULL", Opts), body);
        Assert.Matches(new Regex(@"`created_at`\s+datetime\s+NOT NULL", Opts), body);
        Assert.Matches(new Regex(@"`updated_at`\s+datetime\s+NULL", Opts), body);
        Assert.DoesNotMatch(new Regex(@"\bchar\(|\bblob\b|\btimestamp\b", Opts), body);
        Assert.Matches(new Regex(
            @"CONSTRAINT\s+`fk_user_dashboard_layouts_user_id`\s+FOREIGN\s+KEY\s*\(`user_id`\)\s+REFERENCES\s+`user`\s*\(`value`\)\s+ON\s+DELETE\s+CASCADE",
            Opts), body);

        Assert.Matches(new Regex(
            @"CREATE\s+UNIQUE\s+INDEX\s+IF\s+NOT\s+EXISTS\s+`uq_user_dashboard_layouts_user_id_dashboard_key`\s+ON\s+`user_dashboard_layouts`\s*\(`user_id`,\s*`dashboard_key`\)",
            Opts), sql);
        Assert.DoesNotMatch(new Regex(@"START\s+TRANSACTION|COMMIT", Opts), sql);
    }

    [Fact]
    public void TestTheIndexNameIsTheOneTheServiceRecognisesInADuplicateKeyError()
    {
        Assert.Contains($"`{DAL.Context.NRDbContext.UserDashboardLayoutUniqueIndex}`", Script("Structure"));
    }

    [Fact]
    public void TestTheDataScriptIsPureDmlWithTheBumpInsideTheTransaction()
    {
        var sql = Script("Data").Trim();

        Assert.StartsWith("START TRANSACTION;", sql);
        Assert.Matches(new Regex(@"update\s+settings\s+SET\s+value\s*=\s*'137'\s+where\s+name\s*=\s*'db_version'\s*;\s*COMMIT\s*;$",
            Opts), sql);
        Assert.DoesNotMatch(new Regex(@"\b(CREATE|ALTER|DROP|RENAME|TRUNCATE)\b", Opts), sql);
        Assert.Matches(new Regex(@"'20261218163134_UserDashboardLayouts'.*?ON\s+DUPLICATE\s+KEY\s+UPDATE", Opts), sql);
    }
}
