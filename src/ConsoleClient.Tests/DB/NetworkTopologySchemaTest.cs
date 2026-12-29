using System.IO;
using System.Text.RegularExpressions;
using DAL.Entities;
using JetBrains.Annotations;
using Xunit;

namespace ConsoleClient.Tests.DB;

/// <summary>
/// M112, T710 (S83) — db_version 143: the locations and subnets a user declares for the network topology map. Two new
/// tables, nothing altered, so no existing row changes. The Structure script is guarded and carries no transaction; the Data
/// script is pure DML with the bump inside the transaction. Applying it twice is <c>SchemaUpgradeIdempotenceTest</c>'s.
/// </summary>
[TestSubject(typeof(NetworkSegment))]
public class NetworkTopologySchemaTest
{
    private static readonly RegexOptions Opts = RegexOptions.IgnoreCase | RegexOptions.Singleline;

    private static string Script(string kind) => Regex.Replace(
        File.ReadAllText(Path.Combine(RepoLayout.DbDirectory.FullName, kind, "143.sql")), @"--[^\n]*", " ");

    [Theory]
    [InlineData("network_locations")]
    [InlineData("network_segments")]
    public void TestEachTableIsCreatedOnlyIfMissing(string table)
    {
        var sql = Script("Structure");

        Assert.Matches(new Regex($@"CREATE\s+TABLE\s+IF\s+NOT\s+EXISTS\s+`{table}`", Opts), sql);
        Assert.DoesNotMatch(new Regex($@"CREATE\s+TABLE\s+`{table}`", Opts), sql);
    }

    [Fact]
    public void TestEveryIndexIsGuardedAndTheScriptHasNoTransactionNoCharAndNoDestructiveStatement()
    {
        var sql = Script("Structure");

        Assert.DoesNotMatch(new Regex(@"CREATE\s+(UNIQUE\s+)?INDEX\s+`", Opts), sql);
        Assert.Matches(new Regex(@"CREATE\s+UNIQUE\s+INDEX\s+IF\s+NOT\s+EXISTS\s+`uq_network_segments_entity_id_cidr`", Opts), sql);
        Assert.DoesNotMatch(new Regex(@"\bchar\(|START\s+TRANSACTION|COMMIT|\bDROP\b|\bUPDATE\b|DELETE\s+FROM|\bALTER\b", Opts), sql);
    }

    /// <summary>Deleting a location must never delete subnets or hosts; deleting an entity removes only its own definitions.</summary>
    [Fact]
    public void TestDeletionRulesOfTheKeys()
    {
        var sql = Script("Structure");

        Assert.Matches(new Regex(@"fk_network_segments_location_id`[^,]*ON\s+DELETE\s+SET\s+NULL", Opts), sql);
        Assert.Matches(new Regex(@"fk_network_locations_parent_id`[^,]*ON\s+DELETE\s+RESTRICT", Opts), sql);
        Assert.Matches(new Regex(@"fk_network_segments_parent_id`[^,]*ON\s+DELETE\s+RESTRICT", Opts), sql);
    }

    [Fact]
    public void TestTheDataScriptIsPureDmlWithTheBumpInsideTheTransaction()
    {
        var sql = Script("Data").Trim();

        Assert.StartsWith("START TRANSACTION;", sql);
        Assert.Matches(new Regex(@"update\s+settings\s+SET\s+value\s*=\s*'143'\s+where\s+name\s*=\s*'db_version'\s*;\s*COMMIT\s*;$",
            Opts), sql);
        Assert.DoesNotMatch(new Regex(@"\b(CREATE|ALTER|DROP|RENAME|TRUNCATE)\b", Opts), sql);
        Assert.Matches(new Regex(@"'20261229204440_NetworkTopology'.*?ON\s+DUPLICATE\s+KEY\s+UPDATE", Opts), sql);
    }

    private static string V144(string kind) => Regex.Replace(
        File.ReadAllText(Path.Combine(RepoLayout.DbDirectory.FullName, kind, "144.sql")), @"--[^\n]*", " ");

    /// <summary>T716 — db_version 144: the route hops a scan reports. One new table, guarded, nothing altered.</summary>
    [Fact]
    public void TestVersion144CreatesRouteHopsGuardedAndBumpsInsideTheTransaction()
    {
        var structure = V144("Structure");
        Assert.Matches(new Regex(@"CREATE\s+TABLE\s+IF\s+NOT\s+EXISTS\s+`host_route_hops`", Opts), structure);
        Assert.Matches(new Regex(@"CREATE\s+UNIQUE\s+INDEX\s+IF\s+NOT\s+EXISTS\s+`uq_host_route_hops_host_id_source_hop_index`", Opts), structure);
        Assert.Matches(new Regex(@"fk_host_route_hops_host_id`[^,]*ON\s+DELETE\s+CASCADE", Opts), structure);
        Assert.DoesNotMatch(new Regex(@"\bchar\(|START\s+TRANSACTION|COMMIT|\bDROP\b|\bUPDATE\b|DELETE\s+FROM|\bALTER\b", Opts), structure);

        var data = V144("Data").Trim();
        Assert.StartsWith("START TRANSACTION;", data);
        Assert.Matches(new Regex(@"'144'\s+where\s+name\s*=\s*'db_version'\s*;\s*COMMIT\s*;$", Opts), data);
        Assert.DoesNotMatch(new Regex(@"\b(CREATE|ALTER|DROP|RENAME|TRUNCATE)\b", Opts), data);
        Assert.Matches(new Regex(@"'20261229205549_HostRouteHops'.*?ON\s+DUPLICATE\s+KEY\s+UPDATE", Opts), data);
    }

    /// <summary>T718 — db_version 145: links drawn by hand between two subnets. One new table, guarded, nothing altered.</summary>
    [Fact]
    public void TestVersion145CreatesSegmentLinksGuardedAndBumpsInsideTheTransaction()
    {
        string Read(string kind) => Regex.Replace(
            File.ReadAllText(Path.Combine(RepoLayout.DbDirectory.FullName, kind, "145.sql")), @"--[^\n]*", " ");

        var structure = Read("Structure");
        Assert.Matches(new Regex(@"CREATE\s+TABLE\s+IF\s+NOT\s+EXISTS\s+`network_segment_links`", Opts), structure);
        Assert.Matches(new Regex(@"CREATE\s+UNIQUE\s+INDEX\s+IF\s+NOT\s+EXISTS\s+`uq_network_segment_links_from_segment_id_to_segment_id`", Opts), structure);
        Assert.DoesNotMatch(new Regex(@"\bchar\(|START\s+TRANSACTION|COMMIT|\bDROP\b|\bUPDATE\b|DELETE\s+FROM|\bALTER\b", Opts), structure);

        var data = Read("Data").Trim();
        Assert.StartsWith("START TRANSACTION;", data);
        Assert.Matches(new Regex(@"'145'\s+where\s+name\s*=\s*'db_version'\s*;\s*COMMIT\s*;$", Opts), data);
        Assert.DoesNotMatch(new Regex(@"\b(CREATE|ALTER|DROP|RENAME|TRUNCATE)\b", Opts), data);
        Assert.Matches(new Regex(@"'20261229210326_NetworkSegmentLinks'.*?ON\s+DUPLICATE\s+KEY\s+UPDATE", Opts), data);
    }
}
