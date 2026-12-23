using System.IO;
using System.Text.RegularExpressions;
using DAL.Entities;
using JetBrains.Annotations;
using Xunit;

namespace ConsoleClient.Tests.DB;

/// <summary>
/// M110, T596 (S77, S82 N8) — db_version 142: an API token may carry the client networks it is accepted from. One nullable
/// column, NULL meaning "no restriction", so every token issued before it keeps working. The Data script is pure DML with
/// the bump inside the transaction. Applying it twice is <c>SchemaUpgradeIdempotenceTest</c>'s and, on MariaDB,
/// <c>DAL.IntegrationTests/SchemaUpgradeRetryTests</c>'s.
/// </summary>
[TestSubject(typeof(ApiToken))]
public class ApiTokenAllowedNetworksSchemaTest
{
    private static readonly RegexOptions Opts = RegexOptions.IgnoreCase | RegexOptions.Singleline;

    private static string Script(string kind) => Regex.Replace(
        File.ReadAllText(Path.Combine(RepoLayout.DbDirectory.FullName, kind, "142.sql")), @"--[^\n]*", " ");

    [Fact]
    public void TestApiTokensGainAGuardedNullableVarcharColumn()
    {
        var sql = Script("Structure");

        Assert.Matches(new Regex(
            @"ALTER\s+TABLE\s+`api_tokens`\s+ADD\s+COLUMN\s+IF\s+NOT\s+EXISTS\s+`allowed_networks`\s+varchar\(1024\)\s+NULL\s*;",
            Opts), sql);
        Assert.DoesNotMatch(new Regex(@"\bchar\(|START\s+TRANSACTION|COMMIT|\bDROP\b|\bUPDATE\b|\bDELETE\b|NOT\s+NULL", Opts), sql);
    }

    [Fact]
    public void TestTheDataScriptIsPureDmlWithTheBumpInsideTheTransaction()
    {
        var sql = Script("Data").Trim();

        Assert.StartsWith("START TRANSACTION;", sql);
        Assert.Matches(new Regex(@"update\s+settings\s+SET\s+value\s*=\s*'142'\s+where\s+name\s*=\s*'db_version'\s*;\s*COMMIT\s*;$",
            Opts), sql);
        Assert.DoesNotMatch(new Regex(@"\b(CREATE|ALTER|DROP|RENAME|TRUNCATE)\b", Opts), sql);
        Assert.Matches(new Regex(@"'20261222230000_ApiTokenAllowedNetworks'.*?ON\s+DUPLICATE\s+KEY\s+UPDATE", Opts), sql);
    }

    /// <summary>No existing token is restricted by the upgrade: the Data script writes nothing to <c>api_tokens</c>.</summary>
    [Fact]
    public void TestTheUpgradeRestrictsNoExistingToken()
    {
        Assert.DoesNotMatch(new Regex(@"api_tokens", Opts), Script("Data"));
    }
}
