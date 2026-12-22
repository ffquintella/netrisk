using DAL.Context;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using Xunit;

namespace DAL.IntegrationTests;

/// <summary>
/// S77 G5 and database version 139 on MariaDB: deleting a bound entity nulls the token's <c>entity_id</c> (the foreign key
/// is <c>ON DELETE SET NULL</c>) and <c>is_entity_bound</c> is what makes the token stop working; version 139 marks the
/// bound tokens that exist and leaves every existing token legacy; deleting a permission narrows a delegated token.
/// </summary>
[Collection("mariadb")]
[Trait("Category", "Integration")]
public class ApiTokenEntityDeletionTests(MariaDbContainerFixture fixture)
{
    private const int Owner = 9801;
    private const int Unit = 9802;

    private static int V => MariaDbContainerFixture.VersionIntroducing("ADD COLUMN IF NOT EXISTS `is_entity_bound`");

    private async Task<MySqlConnection> OpenAsync()
    {
        var connection = new MySqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    private static async Task<object?> ScalarAsync(MySqlConnection connection, string sql)
    {
        await using var command = new MySqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }

    private static async Task SeedOwnerAndEntityAsync(MySqlConnection connection)
    {
        await MariaDbContainerFixture.ExecAsync(connection, "SET FOREIGN_KEY_CHECKS = 0;");
        await MariaDbContainerFixture.ExecAsync(connection,
            "INSERT INTO `user` (`value`,`enabled`,`lockout`,`type`,`name`,`email`,`salt`,`password`,`role_id`,`admin`,`login`) " +
            $"VALUES ({Owner},1,0,'local','U{Owner}','u{Owner}@example.invalid','s',REPEAT('x',60),1,0,'user{Owner}');");
        await MariaDbContainerFixture.ExecAsync(connection,
            "INSERT INTO `entities` (`Id`,`DefinitionName`,`DefinitionVersion`,`CreatedBy`,`UpdatedBy`,`Status`) " +
            $"VALUES ({Unit},'organizationUnit','2.7',1,1,'active');");
        await MariaDbContainerFixture.ExecAsync(connection, "SET FOREIGN_KEY_CHECKS = 1;");
    }

    private static string InsertTokenSql(int id, string keyId, string entityId) =>
        "INSERT INTO `api_tokens` (`id`,`name`,`key_id`,`secret_hash`,`scopes`,`entity_id`,`user_id`,`created_at`) " +
        $"VALUES ({id},'pipeline','{keyId}','h','vulnerabilities:read',{entityId},{Owner},UTC_TIMESTAMP());";

    /// <summary>[G5] The entity goes, the binding id goes with it, and the token is no longer usable.</summary>
    [Fact]
    public async Task TestDeletingTheBoundEntityDisablesTheToken()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        await using (var connection = await OpenAsync())
        {
            await SeedOwnerAndEntityAsync(connection);
            await MariaDbContainerFixture.ExecAsync(connection, InsertTokenSql(1, "aa00000000000001", Unit.ToString()));
            await MariaDbContainerFixture.ExecAsync(connection,
                "UPDATE `api_tokens` SET `is_entity_bound` = 1, `inherits_user_permissions` = 0 WHERE `id` = 1;");

            await MariaDbContainerFixture.ExecAsync(connection, $"DELETE FROM `entities` WHERE `Id` = {Unit};");

            Assert.Equal(1L, Convert.ToInt64(await ScalarAsync(connection,
                "SELECT COUNT(*) FROM `api_tokens` WHERE `id` = 1 AND `entity_id` IS NULL AND `is_entity_bound` = 1")));
        }

        await using var db = fixture.NewContext();
        var token = await db.ApiTokens.AsNoTracking().SingleAsync(t => t.Id == 1);
        Assert.True(token.IsBindingLost);
        Assert.False(token.IsUsable(DateTime.UtcNow));
    }

    /// <summary>Version 139 marks the bound tokens an install already has, and every existing token stays legacy.</summary>
    [Fact]
    public async Task TestTheUpgradeMarksExistingBoundTokensAndKeepsThemLegacy()
    {
        await fixture.InitializeNumberedSchemaAcrossAsync(V, async connection =>
        {
            await SeedOwnerAndEntityAsync(connection);
            await MariaDbContainerFixture.ExecAsync(connection, InsertTokenSql(1, "aa00000000000001", Unit.ToString()));
            await MariaDbContainerFixture.ExecAsync(connection, InsertTokenSql(2, "aa00000000000002", "NULL"));
        });

        await using var connection = await OpenAsync();
        Assert.Equal(1L, Convert.ToInt64(await ScalarAsync(connection,
            "SELECT `is_entity_bound` FROM `api_tokens` WHERE `id` = 1")));
        Assert.Equal(0L, Convert.ToInt64(await ScalarAsync(connection,
            "SELECT `is_entity_bound` FROM `api_tokens` WHERE `id` = 2")));
        Assert.Equal(2L, Convert.ToInt64(await ScalarAsync(connection,
            "SELECT COUNT(*) FROM `api_tokens` WHERE `inherits_user_permissions` = 1")));
    }

    /// <summary>Deleting a permission removes it from every delegated token (CASCADE): it narrows them, never widens them.</summary>
    [Fact]
    public async Task TestDeletingAPermissionNarrowsADelegatedToken()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        await using var connection = await OpenAsync();
        await SeedOwnerAndEntityAsync(connection);
        await MariaDbContainerFixture.ExecAsync(connection, InsertTokenSql(1, "aa00000000000001", "NULL"));
        await MariaDbContainerFixture.ExecAsync(connection,
            "UPDATE `api_tokens` SET `inherits_user_permissions` = 0 WHERE `id` = 1;");
        await MariaDbContainerFixture.ExecAsync(connection,
            "INSERT INTO `permissions` (`id`,`key`,`name`,`description`,`order`) VALUES (9811,'zz_delegated','N','D',1);");
        await MariaDbContainerFixture.ExecAsync(connection,
            "INSERT INTO `api_token_permissions` (`api_token_id`,`permission_id`,`created_at`) VALUES (1,9811,UTC_TIMESTAMP());");

        await MariaDbContainerFixture.ExecAsync(connection, "DELETE FROM `permissions` WHERE `id` = 9811;");

        Assert.Equal(0L, Convert.ToInt64(await ScalarAsync(connection, "SELECT COUNT(*) FROM `api_token_permissions`")));
        Assert.Equal(0L, Convert.ToInt64(await ScalarAsync(connection,
            "SELECT `inherits_user_permissions` FROM `api_tokens` WHERE `id` = 1")));
    }
}
