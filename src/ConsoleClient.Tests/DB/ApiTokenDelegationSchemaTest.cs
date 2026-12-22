using System.IO;
using System.Text.RegularExpressions;
using DAL.Entities;
using JetBrains.Annotations;
using Xunit;

namespace ConsoleClient.Tests.DB;

/// <summary>
/// M90, T581 (S77 D7) — db_version 139: the delegation columns on <c>api_tokens</c> and <c>api_token_permissions</c>, born
/// to the Track 6 convention; existing tokens become legacy (default 1) and bound ones are marked bound; the permission and
/// the six policy settings seeded idempotently; the Data script pure DML with the bump inside the transaction. Applying it
/// twice is <c>SchemaUpgradeIdempotenceTest</c>'s and, on MariaDB, <c>DAL.IntegrationTests/SchemaUpgradeRetryTests</c>'s.
/// </summary>
[TestSubject(typeof(ApiTokenPermission))]
public class ApiTokenDelegationSchemaTest
{
    private static readonly RegexOptions Opts = RegexOptions.IgnoreCase | RegexOptions.Singleline;

    private static string Script(string kind) => Regex.Replace(
        File.ReadAllText(Path.Combine(RepoLayout.DbDirectory.FullName, kind, "139.sql")), @"--[^\n]*", " ");

    [Theory]
    [InlineData("inherits_user_permissions", @"tinyint\(1\)\s+NOT NULL\s+DEFAULT\s+1")]
    [InlineData("is_entity_bound", @"tinyint\(1\)\s+NOT NULL\s+DEFAULT\s+0")]
    [InlineData("last_used_ip", @"varchar\(45\)[^;]*NULL")]
    [InlineData("replaces_token_id", @"int\(11\)\s+NULL")]
    [InlineData("revocation_reason", @"int\(11\)\s+NULL")]
    public void TestEachApiTokensColumnIsAddedGuarded(string column, string definition)
    {
        Assert.Matches(new Regex(
            $@"ALTER\s+TABLE\s+`api_tokens`\s+ADD\s+COLUMN\s+IF\s+NOT\s+EXISTS\s+`{column}`\s+{definition}\s*;", Opts),
            Script("Structure"));
    }

    /// <summary>The link is unique (a token has one successor: T590 review) and set to null when the old token goes.</summary>
    [Fact]
    public void TestTheRotationLinkIsUniqueAndSetToNullWhenTheOldTokenGoes()
    {
        var sql = Script("Structure");

        Assert.Matches(new Regex(
            @"CREATE\s+UNIQUE\s+INDEX\s+IF\s+NOT\s+EXISTS\s+`uq_api_tokens_replaces_token_id`\s+ON\s+`api_tokens`\s*\(`replaces_token_id`\)",
            Opts), sql);
        Assert.DoesNotContain("idx_api_tokens_replaces_token_id", sql);
        Assert.Matches(new Regex(
            @"ADD\s+CONSTRAINT\s+`fk_api_tokens_replaces_token_id`\s+FOREIGN\s+KEY\s+IF\s+NOT\s+EXISTS\s*\(`replaces_token_id`\)\s+REFERENCES\s+`api_tokens`\s*\(`id`\)\s+ON\s+DELETE\s+SET\s+NULL",
            Opts), sql);
        // The entity binding's own foreign key is not touched: is_entity_bound is what fails closed (G5).
        Assert.DoesNotContain("fk_api_tokens_entity_id", sql);
        Assert.DoesNotMatch(new Regex(@"START\s+TRANSACTION|COMMIT", Opts), sql);
    }

    [Fact]
    public void TestThePermissionTableFollowsTheTrack6ConventionAndCascadesFromBothSides()
    {
        var sql = Script("Structure");

        var table = Regex.Match(sql,
            @"CREATE\s+TABLE\s+IF\s+NOT\s+EXISTS\s+`api_token_permissions`\s*\((.*?)\)\s*CHARACTER\s+SET\s*=utf8mb4\s+COLLATE\s*=utf8mb4_unicode_ci", Opts);
        Assert.True(table.Success, "The table must be created with CREATE TABLE IF NOT EXISTS, utf8mb4 like api_tokens.");
        var body = table.Groups[1].Value;

        Assert.Matches(new Regex(@"`id`\s+int\(11\)\s+NOT NULL\s+AUTO_INCREMENT", Opts), body);
        Assert.Matches(new Regex(@"`api_token_id`\s+int\(11\)\s+NOT NULL", Opts), body);
        Assert.Matches(new Regex(@"`permission_id`\s+int\(11\)\s+NOT NULL", Opts), body);
        Assert.Matches(new Regex(@"`created_at`\s+datetime\s+NOT NULL", Opts), body);
        Assert.DoesNotMatch(new Regex(@"\bchar\(|\bblob\b|\btimestamp\b", Opts), body);
        Assert.Matches(new Regex(
            @"CONSTRAINT\s+`fk_api_token_permissions_api_token_id`\s+FOREIGN\s+KEY\s*\(`api_token_id`\)\s+REFERENCES\s+`api_tokens`\s*\(`id`\)\s+ON\s+DELETE\s+CASCADE",
            Opts), body);
        Assert.Matches(new Regex(
            @"CONSTRAINT\s+`fk_api_token_permissions_permission_id`\s+FOREIGN\s+KEY\s*\(`permission_id`\)\s+REFERENCES\s+`permissions`\s*\(`id`\)\s+ON\s+DELETE\s+CASCADE",
            Opts), body);

        Assert.Matches(new Regex(
            @"CREATE\s+UNIQUE\s+INDEX\s+IF\s+NOT\s+EXISTS\s+`uq_api_token_permissions_api_token_id_permission_id`\s+ON\s+`api_token_permissions`\s*\(`api_token_id`,\s*`permission_id`\)",
            Opts), sql);
        Assert.Matches(new Regex(
            @"CREATE\s+INDEX\s+IF\s+NOT\s+EXISTS\s+`idx_api_token_permissions_permission_id`\s+ON\s+`api_token_permissions`\s*\(`permission_id`\)",
            Opts), sql);
    }

    [Fact]
    public void TestTheDataScriptIsPureDmlWithTheBumpInsideTheTransaction()
    {
        var sql = Script("Data").Trim();

        Assert.StartsWith("START TRANSACTION;", sql);
        Assert.Matches(new Regex(@"update\s+settings\s+SET\s+value\s*=\s*'139'\s+where\s+name\s*=\s*'db_version'\s*;\s*COMMIT\s*;$",
            Opts), sql);
        Assert.DoesNotMatch(new Regex(@"\b(CREATE|ALTER|DROP|RENAME|TRUNCATE)\b", Opts), sql);
        Assert.Matches(new Regex(@"'20261222105732_ApiTokenDelegation'.*?ON\s+DUPLICATE\s+KEY\s+UPDATE", Opts), sql);
    }

    /// <summary>G5: every token that exists bound to an entity is marked bound, and a second run touches nothing.</summary>
    [Fact]
    public void TestTheDataScriptMarksTheBoundTokensOnlyOnce()
    {
        Assert.Matches(new Regex(
            @"UPDATE\s+`api_tokens`\s+SET\s+`is_entity_bound`\s*=\s*1\s+WHERE\s+`entity_id`\s+IS\s+NOT\s+NULL\s+AND\s+`is_entity_bound`\s*=\s*0\s*;",
            Opts), Script("Data"));
    }

    [Fact]
    public void TestThePermissionIsSeededIdempotentlyAndGrantedToNobody()
    {
        var sql = Script("Data");

        Assert.Matches(new Regex(@"INSERT\s+IGNORE\s+INTO\s+`permissions`\s*\(`key`,\s*`name`,\s*`description`,\s*`order`\)\s*VALUES\s*\('api_tokens_own'",
            Opts), sql);
        Assert.DoesNotMatch(new Regex(@"permission_to_role|permission_to_user|role_permissions|user_permissions", Opts), sql);
    }

    [Theory]
    [InlineData(Model.Findings.ApiTokenPolicy.DefaultLifetimeDaysSetting, "90")]
    [InlineData(Model.Findings.ApiTokenPolicy.MaxLifetimeDaysSetting, "180")]
    [InlineData(Model.Findings.ApiTokenPolicy.RotationOverlapHoursSetting, "24")]
    [InlineData(Model.Findings.ApiTokenPolicy.DefaultRateLimitPerMinuteSetting, "120")]
    [InlineData(Model.Findings.ApiTokenPolicy.MaxActivePerUserSetting, "10")]
    [InlineData(Model.Findings.ApiTokenPolicy.ScopeConfinementSetting, "observe")]
    public void TestEachPolicySettingIsSeededWithoutOverwritingAnOperatorsValue(string name, string value)
    {
        Assert.Matches(new Regex(
            $@"INSERT\s+IGNORE\s+INTO\s+`settings`\s*\(`name`,\s*`value`\)\s*VALUES\s*\('{Regex.Escape(name)}',\s*'{value}'\)\s*;",
            Opts), Script("Data"));
    }
}
