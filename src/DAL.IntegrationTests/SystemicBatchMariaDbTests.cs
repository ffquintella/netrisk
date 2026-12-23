using System.Text.Json;
using DAL.Context;
using Model.Entities;
using MySqlConnector;
using NSubstitute;
using ServerServices.Interfaces;
using ServerServices.Services;
using ServerServices.Systemic;
using Xunit;

namespace DAL.IntegrationTests;

/// <summary>
/// T691 (S82 D7) on MariaDB at the target schema: a full batch of 200 items (100 applications, 100 hosts) through the real
/// entity and host services, on the real clock, then the same batch replayed with the answered ETags. The first run creates
/// every row once, the replay changes nothing and writes no audit row. Invented data only. Needs Docker.
/// </summary>
[Collection("mariadb")]
[Trait("Category", "Integration")]
public class SystemicBatchMariaDbTests(MariaDbContainerFixture fixture)
{
    private const int Actor = 9991, Org = 9992, Pairs = 100;
    private const string Provider = "ExampleCmdb";

    private sealed class ContainerDal(MariaDbContainerFixture f) : IDalService
    {
        public AuditableContext GetContext(bool withIdentity = true, bool bypassEntityScope = false) => f.NewContext();

        public EntityScope GetCurrentEntityScope() => EntityScope.Unrestricted;
    }

    private static readonly SystemicBatchCaller Caller = new(Actor,
        new HashSet<SystemicBatchOp> { SystemicBatchOp.PutEntity, SystemicBatchOp.PatchEntity, SystemicBatchOp.PutHost, SystemicBatchOp.PatchHost },
        IncludeFindings: false);

    private static EntityType Text(bool nullable) =>
        new() { Type = "String", MaxSize = 250, Nullable = nullable, TokenWritable = true };

    private static IEntitiesService Configuration()
    {
        var entities = Substitute.For<IEntitiesService>();
        entities.GetEntitiesConfigurationAsync().Returns(new EntitiesConfiguration
        {
            Version = "2.11",
            Definitions =
            {
                ["organization"] = new EntityDefinition
                    { IsRoot = true, AllowedChildren = ["application"], Properties = { ["name"] = Text(false) } },
                ["application"] = new EntityDefinition
                {
                    IsRoot = false, AllowedChildren = [], TokenCreatable = true,
                    Properties = { ["name"] = Text(false), ["technology"] = Text(true) }
                }
            }
        });
        return entities;
    }

    private SystemicBatchService Service()
    {
        var dal = new ContainerDal(fixture);
        var identityLock = new ExternalIdentityLock(ExternalIdentityLock.DefaultTimeout);
        return new SystemicBatchService(new SystemicEntitiesService(dal, Configuration()),
            new SystemicHostsService(dal, Substitute.For<IHostsService>(), identityLock), TimeProvider.System);
    }

    private async Task<long> ScalarAsync(string sql)
    {
        await using var connection = new MySqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new MySqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private async Task SeedAsync()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        await using var connection = new MySqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await MariaDbContainerFixture.ExecAsync(connection,
            "INSERT INTO `entities` (`Id`,`DefinitionName`,`DefinitionVersion`,`Created`,`Updated`,`CreatedBy`,`UpdatedBy`,`Status`,`Parent`) VALUES " +
            $"({Org},'organization','2.11','2026-01-01 00:00:00','2026-01-01 00:00:00',{Actor},{Actor},'active',NULL);");
        await MariaDbContainerFixture.ExecAsync(connection,
            $"INSERT INTO `entities_properties` (`Type`,`Value`,`OldValue`,`Entity`,`Name`) VALUES ('name','Org A','',{Org},'name-{Org}');");
    }

    /// <summary>Applications first, then hosts; with <paramref name="etags"/> every item carries the tag answered before.</summary>
    private static JsonElement Batch(IReadOnlyList<string>? etags = null)
    {
        string IfMatch(int index) => etags is null ? "" : $",\"ifMatch\":\"{etags[index].Replace("\"", "\\\"")}\"";
        var items = new List<string>();
        for (var n = 1; n <= Pairs; n++)
            items.Add($"{{\"op\":\"put-entity\",\"provider\":\"{Provider}\",\"externalId\":\"app-{n:0000}\"{IfMatch(items.Count)}," +
                      $"\"body\":{{\"type\":\"application\",\"parentId\":{Org},\"name\":\"Application {n}\"}}}}");
        for (var n = 1; n <= Pairs; n++)
            items.Add($"{{\"op\":\"put-host\",\"provider\":\"{Provider}\",\"externalId\":\"srv-{n:0000}\"{IfMatch(items.Count)}," +
                      $"\"body\":{{\"hostName\":\"cmdb{n:000}\",\"ip\":\"192.0.2.{n}\"}}}}");
        return JsonDocument.Parse("{\"items\":[" + string.Join(",", items) + "]}").RootElement.Clone();
    }

    [Fact]
    public async Task TestTwoHundredItemsCreateEveryRowOnceAndAReplayChangesNothing()
    {
        await SeedAsync();
        var service = Service();

        var first = await service.RunAsync(Batch(), Caller);
        var audits = await ScalarAsync("SELECT COUNT(*) FROM `audit`");
        var replay = await service.RunAsync(Batch(first.Results.Select(r => r.Etag!).ToList()), Caller);

        Assert.Equal(Enumerable.Range(0, 2 * Pairs), first.Results.Select(r => r.Index));
        Assert.All(first.Results, r => Assert.Equal(201, r.Status));
        Assert.All(replay.Results, r => Assert.Equal(200, r.Status));
        Assert.Equal(first.Results.Select(r => (r.Id, r.Etag)), replay.Results.Select(r => (r.Id, r.Etag)));
        Assert.Equal(Pairs, await ScalarAsync(
            $"SELECT COUNT(*) FROM `entities` WHERE `external_provider` = '{Provider}' AND `Parent` = {Org}"));
        Assert.Equal(Pairs, await ScalarAsync(
            $"SELECT COUNT(*) FROM `hosts` WHERE `external_provider` = '{Provider}' AND `external_id` LIKE 'srv-%'"));
        Assert.Equal(audits, await ScalarAsync("SELECT COUNT(*) FROM `audit`"));
    }
}
