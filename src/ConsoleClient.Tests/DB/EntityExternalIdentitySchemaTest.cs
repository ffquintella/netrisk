using System.IO;
using System.Text.RegularExpressions;
using DAL.Entities;
using JetBrains.Annotations;
using Xunit;

namespace ConsoleClient.Tests.DB;

/// <summary>
/// M110, T681 (S82 D1) — db_version 140: an entity's external identity, <c>entities.external_provider</c> and
/// <c>external_id</c>, born to the Track 6 convention (snake_case, varchar never char(n), compared byte for byte) with a
/// unique index on the pair; the Data script pure DML with the bump inside the transaction. Applying it twice is
/// <c>SchemaUpgradeIdempotenceTest</c>'s and, on MariaDB, <c>DAL.IntegrationTests/SchemaUpgradeRetryTests</c>'s.
/// </summary>
[TestSubject(typeof(Entity))]
public class EntityExternalIdentitySchemaTest
{
    private static readonly RegexOptions Opts = RegexOptions.IgnoreCase | RegexOptions.Singleline;

    private static string Script(string kind) => Regex.Replace(
        File.ReadAllText(Path.Combine(RepoLayout.DbDirectory.FullName, kind, "140.sql")), @"--[^\n]*", " ");

    [Theory]
    [InlineData("external_provider", 32)]
    [InlineData("external_id", 128)]
    public void TestEachIdentityColumnIsAddedGuardedAsANullableBinaryVarchar(string column, int length)
    {
        Assert.Matches(new Regex(
            $@"ALTER\s+TABLE\s+`entities`\s+ADD\s+COLUMN\s+IF\s+NOT\s+EXISTS\s+`{column}`\s+varchar\({length}\)\s+CHARACTER\s+SET\s+utf8mb4\s+COLLATE\s+utf8mb4_bin\s+NULL\s*;",
            Opts), Script("Structure"));
    }

    /// <summary>One entity per pair; NULL pairs (every existing row) never collide. Hosts are T682's, not this version's.</summary>
    [Fact]
    public void TestThePairIsUniqueAndNothingElseIsTouched()
    {
        var sql = Script("Structure");

        Assert.Matches(new Regex(
            @"CREATE\s+UNIQUE\s+INDEX\s+IF\s+NOT\s+EXISTS\s+`uq_entities_external_provider_external_id`\s+ON\s+`entities`\s*\(`external_provider`,\s*`external_id`\)\s*;",
            Opts), sql);
        Assert.DoesNotMatch(new Regex(@"\bchar\(|`hosts`|START\s+TRANSACTION|COMMIT", Opts), sql);
    }

    [Fact]
    public void TestTheDataScriptIsPureDmlWithTheBumpInsideTheTransaction()
    {
        var sql = Script("Data").Trim();

        Assert.StartsWith("START TRANSACTION;", sql);
        Assert.Matches(new Regex(@"update\s+settings\s+SET\s+value\s*=\s*'140'\s+where\s+name\s*=\s*'db_version'\s*;\s*COMMIT\s*;$",
            Opts), sql);
        Assert.DoesNotMatch(new Regex(@"\b(CREATE|ALTER|DROP|RENAME|TRUNCATE)\b", Opts), sql);
        Assert.Matches(new Regex(@"'20261222180000_EntityExternalIdentity'.*?ON\s+DUPLICATE\s+KEY\s+UPDATE", Opts), sql);
    }
}
