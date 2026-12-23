using System.Text.Json;
using DAL.Context;
using MySqlConnector;
using NSubstitute;
using ServerServices.Interfaces;
using ServerServices.Services;
using ServerServices.Systemic;
using Xunit;

namespace DAL.IntegrationTests;

/// <summary>
/// T688 (S82 D5) on MariaDB at the target schema: a host's <c>entityIds</c> through the real store. The primary stays in
/// <c>hosts.entity_id</c>; every other entity is a <c>host_application_links</c> row stamped <c>systemic-api</c>, one per
/// pair (the unique index of version 116), and a repeated upsert confirms them without an audit row. Invented data only.
/// Needs Docker.
/// </summary>
[Collection("mariadb")]
[Trait("Category", "Integration")]
public class SystemicHostEntityLinksMariaDbTests(MariaDbContainerFixture fixture)
{
    private const int Actor = 9981, Org = 9982, Portal = 9983, Crm = 9984, Billing = 9985;
    private const string Provider = "ExampleCmdb";

    private sealed class ContainerDal(MariaDbContainerFixture f) : IDalService
    {
        public AuditableContext GetContext(bool withIdentity = true, bool bypassEntityScope = false) => f.NewContext();

        public EntityScope GetCurrentEntityScope() => EntityScope.Unrestricted;
    }

    private SystemicHostsService Service() =>
        new(new ContainerDal(fixture), Substitute.For<IHostsService>(), new ExternalIdentityLock(ExternalIdentityLock.DefaultTimeout));

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private async Task SeedAsync()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        await using var connection = new MySqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        string Row(int id, string type, int? parent) =>
            $"({id},'{type}','2.12','2026-01-01 00:00:00','2026-01-01 00:00:00',{Actor},{Actor},'active',{(parent?.ToString() ?? "NULL")})";
        await MariaDbContainerFixture.ExecAsync(connection,
            "INSERT INTO `entities` (`Id`,`DefinitionName`,`DefinitionVersion`,`Created`,`Updated`,`CreatedBy`,`UpdatedBy`,`Status`,`Parent`) VALUES " +
            string.Join(",", Row(Org, "organization", null), Row(Portal, "application", Org), Row(Crm, "application", Org),
                Row(Billing, "application", Org)) + ";");
    }

    private async Task<long> ScalarAsync(string sql)
    {
        await using var connection = new MySqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new MySqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private async Task<List<(int EntityId, string Source, bool NoConnection, bool Seen)>> RowsAsync(int hostId)
    {
        await using var connection = new MySqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new MySqlCommand(
            "SELECT `entity_id`, `source`, `connection_id` IS NULL, `last_seen_at` IS NOT NULL FROM `host_application_links` " +
            $"WHERE `host_id` = {hostId} ORDER BY `entity_id`", connection);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<(int, string, bool, bool)>();
        while (await reader.ReadAsync())
            rows.Add((reader.GetInt32(0), reader.GetString(1), reader.GetInt64(2) == 1, reader.GetInt64(3) == 1));
        return rows;
    }

    /// <summary>
    /// [R] Create, repeat and replace: the first PUT writes the host and one stamped row per non-primary id; the second,
    /// equal, finds the host, answers the same tag and writes no audit row; a smaller set removes the row it leaves out.
    /// </summary>
    [Fact]
    public async Task TestAnUpsertWritesStampedRowsOnceAndASmallerSetRemovesOne()
    {
        await SeedAsync();
        var service = Service();
        var body = Json($$"""{"hostName":"cmdb81","ip":"192.0.2.81","entityIds":[{{Portal}},{{Crm}},{{Billing}}]}""");

        var first = await service.UpsertByExternalAsync(Provider, "srv-0081", null, null, body, false);
        var id = first.Detail.Summary.Id;
        var created = await RowsAsync(id);
        var audits = await ScalarAsync("SELECT COUNT(*) FROM `audit`");
        var second = await service.UpsertByExternalAsync(Provider, "srv-0081", first.Detail.Etag, null, body, false);
        var auditsAfterSecond = await ScalarAsync("SELECT COUNT(*) FROM `audit`");
        var smaller = await service.UpsertByExternalAsync(Provider, "srv-0081", second.Detail.Etag, null,
            Json($$"""{"entityIds":[{{Portal}},{{Crm}}]}"""), false);
        var read = await service.GetAsync(id, false);

        Assert.Equal((true, false, false), (first.Created, second.Created, smaller.Created));
        Assert.Equal([Portal, Crm, Billing], first.Detail.Summary.EntityIds);
        Assert.Equal(Portal, (int?)await ScalarAsync($"SELECT `entity_id` FROM `hosts` WHERE `Id` = {id}"));
        Assert.Equal([(Crm, "systemic-api", true, true), (Billing, "systemic-api", true, true)], created);
        Assert.Equal(first.Detail.Etag, second.Detail.Etag);
        Assert.Equal(audits, auditsAfterSecond);
        Assert.Equal([(Crm, "systemic-api", true, true)], await RowsAsync(id));
        Assert.Equal([Portal, Crm], read.Summary.EntityIds);
        Assert.Equal(read.Etag, smaller.Detail.Etag);
        Assert.NotEqual(second.Detail.Etag, smaller.Detail.Etag);
    }

    /// <summary>An import's row the token lists becomes the token's in place: the same row, re-stamped, its connection cleared.</summary>
    [Fact]
    public async Task TestAnImportsRowTheTokenListsIsReStampedInPlace()
    {
        await SeedAsync();
        await using (var connection = new MySqlConnection(fixture.ConnectionString))
        {
            await connection.OpenAsync();
            await MariaDbContainerFixture.ExecAsync(connection,
                $"INSERT INTO `hosts` (`Id`,`HostName`,`Source`,`entity_id`) VALUES (9986,'jira86','JiraAssets',{Portal});" +
                $"INSERT INTO `host_application_links` (`host_id`,`entity_id`,`source`,`created_at`,`last_seen_at`) VALUES " +
                $"(9986,{Billing},'cmdb','2026-01-01 00:00:00','2026-01-01 00:00:00');");
        }
        var service = Service();
        var rowId = await ScalarAsync("SELECT `id` FROM `host_application_links` WHERE `host_id` = 9986");
        var before = await service.GetAsync(9986, false);

        var after = await service.UpdateAsync(9986, before.Etag, Json($$"""{"entityIds":[{{Portal}},{{Billing}}]}"""), false);

        Assert.Equal(before.Etag, after.Etag);
        Assert.Equal([(Billing, "systemic-api", true, true)], await RowsAsync(9986));
        Assert.Equal(rowId, await ScalarAsync("SELECT `id` FROM `host_application_links` WHERE `host_id` = 9986"));
        Assert.Equal(1, await ScalarAsync(
            "SELECT COUNT(*) FROM `host_application_links` WHERE `host_id` = 9986 AND `last_seen_at` > '2026-06-01'"));
    }

    /// <summary>No new schema (S82 D5): version 116's unique pair index and its 32-character source column hold the rows.</summary>
    [Fact]
    public async Task TestTheLinkTableAlreadyHasThePairIndexAndTheSourceColumn()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);

        Assert.Equal(2, await ScalarAsync(
            "SELECT COUNT(*) FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE() " +
            "AND TABLE_NAME = 'host_application_links' AND INDEX_NAME = 'uq_host_application_links_host_id_entity_id' " +
            "AND NON_UNIQUE = 0 AND COLUMN_NAME IN ('host_id','entity_id')"));
        Assert.Equal(32, await ScalarAsync(
            "SELECT CHARACTER_MAXIMUM_LENGTH FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() " +
            "AND TABLE_NAME = 'host_application_links' AND COLUMN_NAME = 'source' AND IS_NULLABLE = 'NO'"));
    }
}
