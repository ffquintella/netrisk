using DAL.Entities;
using Microsoft.EntityFrameworkCore;
using Model.Findings;
using MySqlConnector;
using Xunit;

namespace DAL.IntegrationTests;

/// <summary>
/// T596 (S77, S82 N8) and database version 142 on MariaDB: the upgrade restricts no token that exists, and the longest
/// list a token may carry (20 IPv6 host routes) is stored and read back whole through EF. Invented data only. Needs Docker.
/// </summary>
[Collection("mariadb")]
[Trait("Category", "Integration")]
public class ApiTokenAllowedNetworksMariaDbTests(MariaDbContainerFixture fixture)
{
    private const int Owner = 9821;

    private static int V => MariaDbContainerFixture.VersionIntroducing("`allowed_networks` varchar(1024)");

    private async Task<object?> ScalarAsync(string sql)
    {
        await using var connection = new MySqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new MySqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }

    private static async Task SeedOwnerAsync(MySqlConnection connection)
    {
        await MariaDbContainerFixture.ExecAsync(connection, "SET FOREIGN_KEY_CHECKS = 0;");
        await MariaDbContainerFixture.ExecAsync(connection,
            "INSERT INTO `user` (`value`,`enabled`,`lockout`,`type`,`name`,`email`,`salt`,`password`,`role_id`,`admin`,`login`) " +
            $"VALUES ({Owner},1,0,'local','U{Owner}','u{Owner}@example.invalid','s',REPEAT('x',60),1,0,'user{Owner}');");
        await MariaDbContainerFixture.ExecAsync(connection, "SET FOREIGN_KEY_CHECKS = 1;");
    }

    private static string InsertTokenSql(int id, string keyId) =>
        "INSERT INTO `api_tokens` (`id`,`name`,`key_id`,`secret_hash`,`scopes`,`user_id`,`created_at`) " +
        $"VALUES ({id},'pipeline-{id}','{keyId}','h','hosts:read',{Owner},UTC_TIMESTAMP());";

    /// <summary>Every token an install already holds comes out of the upgrade with no list, so none is refused anywhere.</summary>
    [Fact]
    public async Task TestTheUpgradeLeavesEveryExistingTokenUnrestricted()
    {
        await fixture.InitializeNumberedSchemaAcrossAsync(V, async connection =>
        {
            await SeedOwnerAsync(connection);
            await MariaDbContainerFixture.ExecAsync(connection, InsertTokenSql(1, "bb00000000000001"));
            await MariaDbContainerFixture.ExecAsync(connection, InsertTokenSql(2, "bb00000000000002"));
        });

        Assert.Equal(2L, Convert.ToInt64(await ScalarAsync(
            "SELECT COUNT(*) FROM `api_tokens` WHERE `allowed_networks` IS NULL")));
        Assert.Equal("varchar(1024)|YES", await ScalarAsync(
            "SELECT CONCAT(`COLUMN_TYPE`, '|', `IS_NULLABLE`) FROM information_schema.COLUMNS " +
            "WHERE `TABLE_SCHEMA` = DATABASE() AND `TABLE_NAME` = 'api_tokens' AND `COLUMN_NAME` = 'allowed_networks'"));
    }

    /// <summary>The longest list fits the column and reads back as the same 20 networks, in the order sent.</summary>
    [Fact]
    public async Task TestTheLongestListRoundTripsThroughEf()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        await using (var connection = new MySqlConnection(fixture.ConnectionString))
        {
            await connection.OpenAsync();
            await SeedOwnerAsync(connection);
            await MariaDbContainerFixture.ExecAsync(connection, InsertTokenSql(1, "bb00000000000001"));
        }

        var entries = Enumerable.Range(0, 20).Select(n => $"2001:db8:ffff:ffff:ffff:ffff:ffff:a{n:x3}").ToArray();
        Assert.True(ApiTokenNetworks.TryNormalize(entries, out var networks, out var problem), problem);
        var stored = ApiTokenNetworks.ToStored(networks);

        await using (var db = fixture.NewContext())
        {
            var token = await db.ApiTokens.SingleAsync(t => t.Id == 1);
            token.AllowedNetworks = stored;
            await db.SaveChangesAsync();
        }

        await using var read = fixture.NewContext();
        var back = (await read.ApiTokens.AsNoTracking().SingleAsync(t => t.Id == 1)).AllowedNetworks;
        Assert.Equal(859, back!.Length);
        Assert.Equal("2001:db8:ffff:ffff:ffff:ffff:ffff:a000/128", ApiTokenNetworks.ToDisplay(back).First());
        Assert.Equal(20, ApiTokenNetworks.ToDisplay(back).Count);
    }
}
