using DAL.Entities;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using Xunit;

namespace DAL.IntegrationTests;

/// <summary>
/// S60 T431 on a real MariaDB: an existing account keeps signing in with its password and an existing key is pending; a
/// Structure retry converges; every reference of <c>security_key_events</c> sets null, so an event outlives the user, the
/// administrator and the credential it names; EF round-trips the new columns. The version is found by its marker.
/// </summary>
[Collection("mariadb")]
[Trait("Category", "Integration")]
public class SecurityKeySignInSchemaTests(MariaDbContainerFixture fixture)
{
    private static int V => MariaDbContainerFixture.VersionIntroducing("CREATE TABLE IF NOT EXISTS `security_key_events`");

    private static int N => MariaDbContainerFixture.TargetSchemaVersion;

    private async Task<MySqlConnection> OpenAsync()
    {
        var conn = new MySqlConnection(fixture.ConnectionString);
        await conn.OpenAsync();
        return conn;
    }

    private static Task ExecAsync(MySqlConnection conn, string sql) => MariaDbContainerFixture.ExecAsync(conn, sql);

    private static async Task<object?> ScalarAsync(MySqlConnection conn, string sql)
    {
        await using var cmd = new MySqlCommand(sql, conn);
        var value = await cmd.ExecuteScalarAsync();
        return value is DBNull ? null : value;
    }

    private static async Task ApplyAsync(MySqlConnection conn, int version, string part) =>
        await ExecAsync(conn, await File.ReadAllTextAsync(
            Path.Combine(MariaDbContainerFixture.RepoDbDir(), part, $"{version}.sql")));

    /// <summary>Bare rows, as the sibling tests seed them: the session mode and the role key are restored afterwards.</summary>
    private static Task InsertUsersAsync(MySqlConnection conn, params int[] ids) => ExecAsync(conn,
        "SET SESSION sql_mode = ''; SET FOREIGN_KEY_CHECKS = 0;" +
        "INSERT INTO `user` (`value`, `name`, `type`, `lang`) VALUES " +
        string.Join(",", ids.Select(id => $"({id}, 'user {id}', 'local', 'en')")) + ";" +
        "SET FOREIGN_KEY_CHECKS = 1; SET SESSION sql_mode = DEFAULT;");

    private static Task InsertCredentialAsync(MySqlConnection conn, int id, int userId) => ExecAsync(conn,
        "INSERT INTO `webauthn_credentials` (`id`,`user_id`,`credential_id`,`public_key`,`sign_count`,`name`," +
        $"`is_backup_eligible`,`is_backed_up`,`created_at`) VALUES ({id},{userId},'cred-{id}','pk',0,'key {id}',0,0," +
        "UTC_TIMESTAMP());");

    /// <summary>[R] Applied over V-1 data: every account is in Password, none must enrol, every existing key is pending.</summary>
    [Fact]
    public async Task TestExistingAccountsKeepTheirPasswordAndExistingKeysArePending()
    {
        await fixture.InitializeNumberedSchemaAsync(V - 1);
        await using var conn = await OpenAsync();
        await InsertUsersAsync(conn, 9001, 9002);
        await InsertCredentialAsync(conn, 9101, 9001);

        await ApplyAsync(conn, V, "Structure");
        await ApplyAsync(conn, V, "Data");

        Assert.Equal(V.ToString(), await ScalarAsync(conn, "SELECT value FROM settings WHERE name = 'db_version'"));
        Assert.Equal(0L, Convert.ToInt64(await ScalarAsync(conn,
            "SELECT COUNT(*) FROM `user` WHERE `value` IN (9001, 9002) " +
            "AND (`sign_in_method` <> 0 OR `security_key_enrolment_required` <> 0)")));
        Assert.Null(await ScalarAsync(conn, "SELECT `confirmed_at` FROM `webauthn_credentials` WHERE `id` = 9101"));
        Assert.Null(await ScalarAsync(conn, "SELECT `registered_by_id` FROM `webauthn_credentials` WHERE `id` = 9101"));
        Assert.Equal(0L, Convert.ToInt64(await ScalarAsync(conn, "SELECT COUNT(*) FROM `security_key_events`")));
    }

    /// <summary>The Structure script twice and the Data script twice: the same schema, one history row.</summary>
    [Fact]
    public async Task TestRetryingBothScriptsConverges()
    {
        await fixture.InitializeNumberedSchemaAsync(V - 1);
        await using var conn = await OpenAsync();

        await ApplyAsync(conn, V, "Structure");
        await ApplyAsync(conn, V, "Structure");
        await ApplyAsync(conn, V, "Data");
        await ApplyAsync(conn, V, "Data");

        Assert.Equal(1L, Convert.ToInt64(await ScalarAsync(conn,
            "SELECT COUNT(*) FROM `__EFMigrationsHistory` WHERE MigrationId LIKE '%_SecurityKeySignInState'")));
        Assert.Equal(3L, Convert.ToInt64(await ScalarAsync(conn,
            "SELECT COUNT(*) FROM information_schema.TABLE_CONSTRAINTS WHERE TABLE_SCHEMA = DATABASE() " +
            "AND BINARY TABLE_NAME = 'security_key_events' AND CONSTRAINT_TYPE = 'FOREIGN KEY'")));
        Assert.Equal(1L, Convert.ToInt64(await ScalarAsync(conn,
            "SELECT COUNT(*) FROM information_schema.TABLE_CONSTRAINTS WHERE TABLE_SCHEMA = DATABASE() " +
            "AND BINARY CONSTRAINT_NAME = 'fk_webauthn_credentials_registered_by_id'")));
        Assert.Equal("tinyint(1)", await ScalarAsync(conn,
            "SELECT COLUMN_TYPE FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() " +
            "AND BINARY TABLE_NAME = 'user' AND BINARY COLUMN_NAME = 'security_key_enrolment_required'"));
    }

    /// <summary>[R] Deleting the user, the administrator and the credential leaves the event, with its references cleared.</summary>
    [Fact]
    public async Task TestAnEventOutlivesEverythingItNames()
    {
        await fixture.InitializeNumberedSchemaAsync(N);
        await using var conn = await OpenAsync();
        await InsertUsersAsync(conn, 9201, 9202);
        await InsertCredentialAsync(conn, 9301, 9201);
        await ExecAsync(conn,
            "UPDATE `webauthn_credentials` SET `registered_by_id` = 9202, `confirmed_at` = UTC_TIMESTAMP() WHERE `id` = 9301;");
        await ExecAsync(conn,
            "INSERT INTO `security_key_events` (`created_at`,`event_type`,`user_id`,`actor_user_id`,`actor`,`credential_id`) " +
            "VALUES (UTC_TIMESTAMP(), 3, 9201, 9202, 'admin', 9301);");

        await ExecAsync(conn, "DELETE FROM `user` WHERE `value` = 9202;");
        Assert.Null(await ScalarAsync(conn, "SELECT `registered_by_id` FROM `webauthn_credentials` WHERE `id` = 9301"));
        Assert.Null(await ScalarAsync(conn, "SELECT `actor_user_id` FROM `security_key_events` WHERE `actor` = 'admin'"));

        // The user's deletion cascades to the credential (fk_webauthn_credentials_user_id), and both references clear.
        await ExecAsync(conn, "DELETE FROM `user` WHERE `value` = 9201;");
        Assert.Equal(1L, Convert.ToInt64(await ScalarAsync(conn, "SELECT COUNT(*) FROM `security_key_events`")));
        Assert.Null(await ScalarAsync(conn, "SELECT `user_id` FROM `security_key_events` WHERE `actor` = 'admin'"));
        Assert.Null(await ScalarAsync(conn, "SELECT `credential_id` FROM `security_key_events` WHERE `actor` = 'admin'"));

        await Assert.ThrowsAsync<MySqlException>(() => ExecAsync(conn,
            "INSERT INTO `security_key_events` (`created_at`,`event_type`,`user_id`,`actor`) " +
            "VALUES (UTC_TIMESTAMP(), 1, 999999, 'x');"));
    }

    /// <summary>The model maps onto the shipped DDL: the account state, a key's new columns and an event read back as written.</summary>
    [Fact]
    public async Task TestTheModelRoundTripsTheNewColumns()
    {
        await fixture.InitializeNumberedSchemaAsync(N);
        var now = new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);

        int userId, adminId, credentialId;
        long eventId;
        await using (var write = fixture.NewContext())
        {
            var role = new Role { Name = "security-key-role" };
            write.Roles.Add(role);
            await write.SaveChangesAsync();

            var admin = new User
            {
                Login = "sk-admin", Name = "Admin", Email = "a@example.invalid", Type = "local", Lang = "en", Enabled = true,
                Password = "x"u8.ToArray(), Salt = "s", RoleId = role.Value
            };
            var user = new User
            {
                Login = "sk-user", Name = "User", Email = "u@example.invalid", Type = "local", Lang = "en", Enabled = true,
                Password = "x"u8.ToArray(), Salt = "s", RoleId = role.Value, SignInMethod = SignInMethod.SecurityKey,
                SecurityKeyEnrolmentRequired = true
            };
            write.Users.AddRange(admin, user);
            await write.SaveChangesAsync();

            var credential = new WebAuthnCredential
            {
                UserId = user.Value, CredentialId = "cred-ef", PublicKey = "pk", Name = "desk key", CreatedAt = now,
                ConfirmedAt = now, Transports = "usb,nfc", RegisteredById = admin.Value
            };
            write.WebAuthnCredentials.Add(credential);
            await write.SaveChangesAsync();

            var row = new SecurityKeyEvent
            {
                CreatedAt = now, EventType = SecurityKeyEventType.KeyRegisteredOnBehalf, UserId = user.Value,
                ActorUserId = admin.Value, Actor = "sk-admin", CredentialId = credential.Id, ClientAddress = "10.0.0.1",
                Detail = "registered on behalf"
            };
            write.SecurityKeyEvents.Add(row);
            await write.SaveChangesAsync();

            (userId, adminId, credentialId, eventId) = (user.Value, admin.Value, credential.Id, row.Id);
        }

        await using var read = fixture.NewContext();
        var storedUser = await read.Users.AsNoTracking().SingleAsync(u => u.Value == userId);
        Assert.Equal((SignInMethod.SecurityKey, true), (storedUser.SignInMethod, storedUser.SecurityKeyEnrolmentRequired));

        var storedKey = await read.WebAuthnCredentials.AsNoTracking().SingleAsync(c => c.Id == credentialId);
        Assert.Equal(((DateTime?)now, "usb,nfc", (int?)adminId), (storedKey.ConfirmedAt, storedKey.Transports, storedKey.RegisteredById));

        var storedEvent = await read.SecurityKeyEvents.AsNoTracking().SingleAsync(e => e.Id == eventId);
        Assert.Equal((SecurityKeyEventType.KeyRegisteredOnBehalf, (int?)userId, (int?)adminId, "sk-admin", (int?)credentialId),
            (storedEvent.EventType, storedEvent.UserId, storedEvent.ActorUserId, storedEvent.Actor, storedEvent.CredentialId));
        Assert.Equal(("10.0.0.1", "registered on behalf"), (storedEvent.ClientAddress, storedEvent.Detail));
    }
}
