using System.IO;
using System.Text.RegularExpressions;
using JetBrains.Annotations;
using Model.Assessments;
using Xunit;

namespace ConsoleClient.Tests.DB;

/// <summary>
/// M86, T544 (S72 D1) — db_version 134: the two link tables born to the Track 6 convention, their run, answer and risk
/// FKs ON DELETE CASCADE on the link row only and their user FK SET NULL. Applying it twice is
/// <c>SchemaUpgradeIdempotenceTest</c>'s and, on MariaDB, <c>DAL.IntegrationTests/SchemaUpgradeRetryTests</c>'s.
/// </summary>
[TestSubject(typeof(AssessmentRiskLinkRules))]
public class AssessmentRiskLinksSchemaTest
{
    private static readonly RegexOptions Opts = RegexOptions.IgnoreCase | RegexOptions.Singleline;

    private static string Script(string kind) => Regex.Replace(
        File.ReadAllText(Path.Combine(RepoLayout.DbDirectory.FullName, kind, "134.sql")), @"--[^\n]*", " ");

    private static string TableBody(string sql, string table)
    {
        var match = Regex.Match(sql,
            $@"CREATE\s+TABLE\s+IF\s+NOT\s+EXISTS\s+`{table}`\s*\((.*?)\)\s*CHARACTER\s+SET\s*=\s*utf8mb4\s+COLLATE\s*=\s*utf8mb4_unicode_ci", Opts);
        Assert.True(match.Success, $"{table} must be created with CREATE TABLE IF NOT EXISTS, utf8mb4.");
        return match.Groups[1].Value;
    }

    [Theory]
    [InlineData("assessment_run_risks", "assessment_run_id", "assessment_runs", "Id")]
    [InlineData("assessment_run_answer_risks", "assessment_run_answer_id", "assessment_run_answers", "id")]
    public void TestTheLinkTableFollowsTheTrack6Convention(string table, string parentColumn, string parent, string parentKey)
    {
        var sql = Script("Structure");
        var body = TableBody(sql, table);

        Assert.Matches(new Regex($@"`{parentColumn}`\s+int\(11\)\s+NOT NULL", Opts), body);
        Assert.Matches(new Regex(@"`risk_id`\s+int\(11\)\s+NOT NULL", Opts), body);
        Assert.Matches(new Regex(@"`created_at`\s+datetime\s+NOT NULL", Opts), body);
        Assert.Matches(new Regex(@"`created_by_id`\s+int\(11\)\s+NULL", Opts), body);
        Assert.DoesNotMatch(new Regex(@"\bchar\(|\bblob\b|\btimestamp\b", Opts), body);

        Assert.Matches(new Regex(
            $@"CONSTRAINT\s+`fk_{table}_{parentColumn}`\s+FOREIGN\s+KEY\s*\(`{parentColumn}`\)\s+REFERENCES\s+`{parent}`\s*\(`{parentKey}`\)\s+ON\s+DELETE\s+CASCADE",
            Opts), body);
        Assert.Matches(new Regex(
            $@"CONSTRAINT\s+`fk_{table}_risk_id`\s+FOREIGN\s+KEY\s*\(`risk_id`\)\s+REFERENCES\s+`risks`\s*\(`id`\)\s+ON\s+DELETE\s+CASCADE",
            Opts), body);
        Assert.Matches(new Regex(
            $@"CONSTRAINT\s+`fk_{table}_created_by_id`\s+FOREIGN\s+KEY\s*\(`created_by_id`\)\s+REFERENCES\s+`user`\s*\(`value`\)\s+ON\s+DELETE\s+SET\s+NULL",
            Opts), body);

        Assert.Matches(new Regex(
            $@"CREATE\s+UNIQUE\s+INDEX\s+IF\s+NOT\s+EXISTS\s+`uq_{table}_{parentColumn}_risk_id`\s+ON\s+`{table}`\s*\(`{parentColumn}`,\s*`risk_id`\)",
            Opts), sql);
        Assert.Matches(new Regex($@"CREATE\s+INDEX\s+IF\s+NOT\s+EXISTS\s+`idx_{table}_risk_id`", Opts), sql);
        Assert.Matches(new Regex($@"CREATE\s+INDEX\s+IF\s+NOT\s+EXISTS\s+`idx_{table}_created_by_id`", Opts), sql);
    }

    [Fact]
    public void TestTheStructureScriptCarriesNoTransaction()
    {
        Assert.DoesNotMatch(new Regex(@"START\s+TRANSACTION|COMMIT", Opts), Script("Structure"));
    }

    [Fact]
    public void TestTheDataScriptIsPureDmlWithTheBumpInsideTheTransaction()
    {
        var sql = Script("Data").Trim();

        Assert.StartsWith("START TRANSACTION;", sql);
        Assert.Matches(new Regex(@"update\s+settings\s+SET\s+value\s*=\s*'134'\s+where\s+name\s*=\s*'db_version'\s*;\s*COMMIT\s*;$",
            Opts), sql);
        Assert.DoesNotMatch(new Regex(@"\b(CREATE|ALTER|DROP|RENAME|TRUNCATE)\b", Opts), sql);
        Assert.Matches(new Regex(@"'20261216143145_AssessmentRiskLinks'.*?ON\s+DUPLICATE\s+KEY\s+UPDATE", Opts), sql);
    }
}
