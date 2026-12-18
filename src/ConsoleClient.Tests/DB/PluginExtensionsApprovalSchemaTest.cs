using System.IO;
using System.Text.RegularExpressions;
using DAL.Entities;
using JetBrains.Annotations;
using Xunit;

namespace ConsoleClient.Tests.DB;

/// <summary>
/// T603 (S79 D2.11) — db_version 136: the four plugin approval tables born to the Track 6 convention, and the triggers
/// that make the two event tables append-only. Applying it twice is <c>SchemaUpgradeIdempotenceTest</c>'s; the triggers
/// refusing a real UPDATE or DELETE need MariaDB (<c>DAL.IntegrationTests/PluginEventTablesAreAppendOnlyTests</c>).
/// </summary>
[TestSubject(typeof(PluginInstallation))]
public class PluginExtensionsApprovalSchemaTest
{
    private static readonly RegexOptions Opts = RegexOptions.IgnoreCase | RegexOptions.Singleline;

    private static string Script(string kind) => Regex.Replace(
        File.ReadAllText(Path.Combine(RepoLayout.DbDirectory.FullName, kind, "136.sql")), @"--[^\n]*", " ");

    [Theory]
    [InlineData("plugin_installations")]
    [InlineData("plugin_capability_grants")]
    [InlineData("plugin_grant_events")]
    [InlineData("plugin_data_access_events")]
    public void TestEachTableIsCreatedGuardedWithTheUnicodeCollation(string table)
    {
        var sql = Script("Structure");

        var create = Regex.Match(sql, $@"CREATE\s+TABLE\s+IF\s+NOT\s+EXISTS\s+`{table}`\s*\((?<body>.*?)\)\s*CHARACTER\s+SET=utf8mb4\s+COLLATE=utf8mb4_unicode_ci;", Opts);
        Assert.True(create.Success, $"No guarded CREATE TABLE for {table}.");
        Assert.Matches(new Regex(@"`created_at`\s+datetime\s+NOT\s+NULL", Opts), create.Groups["body"].Value);
        Assert.DoesNotMatch(new Regex(@"\bchar\(\d+\)", Opts), create.Groups["body"].Value);
    }

    [Theory]
    [InlineData("plugin_grant_events")]
    [InlineData("plugin_data_access_events")]
    public void TestEachEventTableRefusesUpdateAndDeleteByTrigger(string table)
    {
        var sql = Script("Structure");

        foreach (var (suffix, verb) in new[] { ("no_update", "UPDATE"), ("no_delete", "DELETE") })
        {
            Assert.Matches(new Regex(
                $@"CREATE\s+TRIGGER\s+IF\s+NOT\s+EXISTS\s+`trg_{table}_{suffix}`\s+BEFORE\s+{verb}\s+ON\s+`{table}`\s+FOR\s+EACH\s+ROW\s+" +
                @"BEGIN\s+SIGNAL\s+SQLSTATE\s+'45000'\s+SET\s+MESSAGE_TEXT\s*=\s*'[^']*append-only'\s*;\s*END\s*;", Opts), sql);
        }
    }

    [Fact]
    public void TestTheStructureScriptHasNoTransactionAndNoClientDelimiter()
    {
        var sql = Script("Structure");

        Assert.DoesNotMatch(new Regex(@"START\s+TRANSACTION|\bCOMMIT\b|\bDELIMITER\b", Opts), sql);
        Assert.Matches(new Regex(
            @"CREATE\s+UNIQUE\s+INDEX\s+IF\s+NOT\s+EXISTS\s+`uq_plugin_installations_plugin_key_package_sha256`\s+ON\s+`plugin_installations`\s*\(`plugin_key`,\s*`package_sha256`\)", Opts), sql);
        Assert.Matches(new Regex(
            @"CONSTRAINT\s+`fk_plugin_grant_events_plugin_installation_id`\s+FOREIGN\s+KEY\s*\(`plugin_installation_id`\)\s+REFERENCES\s+`plugin_installations`\s*\(`id`\)\s+ON\s+DELETE\s+RESTRICT", Opts), sql);
    }

    [Fact]
    public void TestTheDataScriptIsPureDmlWithTheBumpInsideTheTransaction()
    {
        var sql = Script("Data").Trim();

        Assert.StartsWith("START TRANSACTION;", sql);
        Assert.Matches(new Regex(@"update\s+settings\s+SET\s+value\s*=\s*'136'\s+where\s+name\s*=\s*'db_version'\s*;\s*COMMIT\s*;$", Opts), sql);
        Assert.DoesNotMatch(new Regex(@"\b(CREATE|ALTER|DROP|RENAME|TRUNCATE)\b", Opts), sql);
        Assert.Matches(new Regex(@"'20261218142253_PluginExtensionsApproval'.*?ON\s+DUPLICATE\s+KEY\s+UPDATE", Opts), sql);
    }
}
