using System.IO;
using System.Text.RegularExpressions;
using DAL.Entities;
using JetBrains.Annotations;
using Xunit;

namespace ConsoleClient.Tests.DB;

/// <summary>
/// M110, T689 (S82 D6) — db_version 141: an entity's tags reuse the legacy <c>tags</c> and <c>tags_taggees</c>. The link
/// table had no key at all (the model mapped it keyless, so nothing could write it), so it gains a surrogate <c>id</c>;
/// <c>tags</c> gains <c>created_at</c>, which the daily cap on new tags counts. The Data script seeds the cap's setting,
/// pure DML with the bump inside the transaction. Applying it twice is <c>SchemaUpgradeIdempotenceTest</c>'s and, on
/// MariaDB, <c>DAL.IntegrationTests/SchemaUpgradeRetryTests</c>'s.
/// </summary>
[TestSubject(typeof(TagsTaggee))]
public class SystemicEntityTagsSchemaTest
{
    private static readonly RegexOptions Opts = RegexOptions.IgnoreCase | RegexOptions.Singleline;

    private static string Script(string kind) => Regex.Replace(
        File.ReadAllText(Path.Combine(RepoLayout.DbDirectory.FullName, kind, "141.sql")), @"--[^\n]*", " ");

    [Fact]
    public void TestTheLinkTableGainsAGuardedSurrogateKey()
    {
        Assert.Matches(new Regex(
            @"ALTER\s+TABLE\s+`tags_taggees`\s+ADD\s+COLUMN\s+IF\s+NOT\s+EXISTS\s+`id`\s+int\(11\)\s+NOT\s+NULL\s+AUTO_INCREMENT\s+PRIMARY\s+KEY\s+FIRST\s*;",
            Opts), Script("Structure"));
    }

    /// <summary>Nullable: a tag that predates the column has no known creation time, and the cap counts only known ones.</summary>
    [Fact]
    public void TestTagsGainANullableCreationTimeAndItsIndex()
    {
        var sql = Script("Structure");

        Assert.Matches(new Regex(@"ALTER\s+TABLE\s+`tags`\s+ADD\s+COLUMN\s+IF\s+NOT\s+EXISTS\s+`created_at`\s+datetime\s+NULL\s*;", Opts), sql);
        Assert.Matches(new Regex(
            @"CREATE\s+INDEX\s+IF\s+NOT\s+EXISTS\s+`idx_tags_created_at`\s+ON\s+`tags`\s*\(`created_at`\)\s*;", Opts), sql);
        Assert.DoesNotMatch(new Regex(@"\bchar\(|START\s+TRANSACTION|COMMIT|\bDROP\b|\bUPDATE\b|\bDELETE\b", Opts), sql);
    }

    [Fact]
    public void TestTheDataScriptSeedsTheCapAndIsPureDmlWithTheBumpInsideTheTransaction()
    {
        var sql = Script("Data").Trim();

        Assert.StartsWith("START TRANSACTION;", sql);
        Assert.Matches(new Regex(
            @"INSERT\s+IGNORE\s+INTO\s+`settings`\s*\(`name`,\s*`value`\)\s*VALUES\s*\('systemic_api_max_new_tags_per_day',\s*'100'\)\s*;",
            Opts), sql);
        Assert.Matches(new Regex(@"update\s+settings\s+SET\s+value\s*=\s*'141'\s+where\s+name\s*=\s*'db_version'\s*;\s*COMMIT\s*;$",
            Opts), sql);
        Assert.DoesNotMatch(new Regex(@"\b(CREATE|ALTER|DROP|RENAME|TRUNCATE)\b", Opts), sql);
        Assert.Matches(new Regex(@"'20261222200000_SystemicEntityTags'.*?ON\s+DUPLICATE\s+KEY\s+UPDATE", Opts), sql);
    }
}
