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
/// T681 (S82 D1) on MariaDB at the target schema (db_version 140): the upsert by external identity is idempotent against
/// the real store — two equal PUTs leave one row, answer one ETag and write no audit row the second time — and the unique
/// index <c>uq_entities_external_provider_external_id</c> holds one entity per pair, comparing byte for byte
/// (<c>utf8mb4_bin</c>) as the service does. Invented data only. Needs Docker.
/// </summary>
[Collection("mariadb")]
[Trait("Category", "Integration")]
public class SystemicEntityExternalIdentityMariaDbTests(MariaDbContainerFixture fixture)
{
    private const int Actor = 9961, Org = 9962;

    private sealed class ContainerDal(MariaDbContainerFixture f) : IDalService
    {
        public AuditableContext GetContext(bool withIdentity = true, bool bypassEntityScope = false) => f.NewContext();

        public EntityScope GetCurrentEntityScope() => EntityScope.Unrestricted;
    }

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    // T684: a token writes a property only when the configuration declares it tokenWritable, as the shipped one does.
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
                // 2.11 (T683): a token creates a type only when the configuration declares it, as the shipped one does.
                ["application"] = new EntityDefinition
                {
                    IsRoot = false, AllowedChildren = [], TokenCreatable = true,
                    Properties = { ["name"] = Text(false), ["technology"] = Text(true) }
                }
            }
        });
        return entities;
    }

    private async Task<long> ScalarAsync(string sql)
    {
        await using var connection = new MySqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new MySqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private async Task SeedOrganizationAsync()
    {
        await using var connection = new MySqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await MariaDbContainerFixture.ExecAsync(connection,
            "INSERT INTO `entities` (`Id`,`DefinitionName`,`DefinitionVersion`,`Created`,`Updated`,`CreatedBy`,`UpdatedBy`,`Status`,`Parent`) VALUES " +
            $"({Org},'organization','2.10','2026-01-01 00:00:00','2026-01-01 00:00:00',{Actor},{Actor},'active',NULL);");
        await MariaDbContainerFixture.ExecAsync(connection,
            $"INSERT INTO `entities_properties` (`Type`,`Value`,`OldValue`,`Entity`,`Name`) VALUES ('name','Org A','',{Org},'name-{Org}');");
    }

    [Fact]
    public async Task TestTwoEqualPutsLeaveOneRowAnswerOneEtagAndAuditOnlyTheFirst()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        await SeedOrganizationAsync();
        var service = new SystemicEntitiesService(new ContainerDal(fixture), Configuration());
        var body = Json($$"""{"type":"application","parentId":{{Org}},"name":"Inventory","technology":"Invented stack"}""");

        var first = await service.UpsertByExternalAsync(Actor, "ExampleCmdb", "app-0100", null, null, body);
        var audits = await ScalarAsync("SELECT COUNT(*) FROM `audit`");
        var second = await service.UpsertByExternalAsync(Actor, "ExampleCmdb", "app-0100", first.Detail.Etag, null, body);
        var read = await service.GetAsync(first.Detail.Summary.Id);

        Assert.True(first.Created);
        Assert.False(second.Created);
        Assert.Equal(first.Detail.Etag, second.Detail.Etag);
        Assert.Equal(read.Etag, second.Detail.Etag);
        Assert.Equal(audits, await ScalarAsync("SELECT COUNT(*) FROM `audit`"));
        Assert.Equal(1, await ScalarAsync(
            "SELECT COUNT(*) FROM `entities` WHERE `external_provider` = 'ExampleCmdb' AND `external_id` = 'app-0100'"));
    }

    [Fact]
    public async Task TestTheIndexHoldsOnePairAndComparesByteForByte()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        await SeedOrganizationAsync();
        await using var connection = new MySqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        const string insert =
            "INSERT INTO `entities` (`DefinitionName`,`DefinitionVersion`,`CreatedBy`,`UpdatedBy`,`Status`,`Parent`,`external_provider`,`external_id`) VALUES ";

        await MariaDbContainerFixture.ExecAsync(connection, insert + $"('application','2.10',{Actor},{Actor},'active',{Org},'ExampleCmdb','app-0200');");
        // Another case is another id: the register, not the database's collation, decides what is the same.
        await MariaDbContainerFixture.ExecAsync(connection, insert + $"('application','2.10',{Actor},{Actor},'active',{Org},'ExampleCmdb','APP-0200');");
        // NULL pairs never collide.
        await MariaDbContainerFixture.ExecAsync(connection, insert + $"('application','2.10',{Actor},{Actor},'active',{Org},NULL,NULL),('application','2.10',{Actor},{Actor},'active',{Org},NULL,NULL);");

        var duplicate = await Assert.ThrowsAsync<MySqlException>(() => MariaDbContainerFixture.ExecAsync(connection,
            insert + $"('application','2.10',{Actor},{Actor},'active',{Org},'ExampleCmdb','app-0200');"));
        Assert.Contains("uq_entities_external_provider_external_id", duplicate.Message);
    }

    /// <summary>A pair the store already holds is 409 for a create, naming the holder (this caller is global).</summary>
    [Fact]
    public async Task TestACreateOfAHeldPairIsAConflict()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        await SeedOrganizationAsync();
        var service = new SystemicEntitiesService(new ContainerDal(fixture), Configuration());
        var created = await service.CreateAsync(Actor, Json(
            $$"""{"type":"application","parentId":{{Org}},"name":"Inventory","externalProvider":"ExampleCmdb","externalId":"app-0300"}"""));

        var refused = await Assert.ThrowsAsync<SystemicRequestException>(() => service.CreateAsync(Actor, Json(
            $$"""{"type":"application","parentId":{{Org}},"name":"Copy","externalProvider":"ExampleCmdb","externalId":"app-0300"}""")));

        Assert.Equal((409, "already_exists", (int?)created.Summary.Id), (refused.Status, refused.Error, refused.Id));
    }
}
