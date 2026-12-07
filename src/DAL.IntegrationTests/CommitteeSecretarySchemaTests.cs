using DAL.Context;
using DAL.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Model.DecisionCycle;
using Model.Exceptions;
using MySqlConnector;
using NSubstitute;
using ServerServices.Governance;
using ServerServices.Services;
using Xunit;

namespace DAL.IntegrationTests;

/// <summary>
/// M75 (S65) — the model facts the committee-secretary schema rests on, checked without a database so they run in the fast
/// suite: one original minutes per meeting, a deleted account keeps its designation, a meeting update carries a
/// concurrency token. <see cref="CommitteeSecretarySchemaTests"/> proves the same on MariaDB.
/// </summary>
public class CommitteeSecretaryModelTests
{
    private static NRDbContext Context() => new(new DbContextOptionsBuilder<NRDbContext>()
        .UseMySql("server=unused;database=netrisk;user=x;password=y", ServerVersion.Parse("10.11.0-mariadb"))
        .Options);

    [Fact]
    public void TestOneOriginalMinutesPerMeetingIsAUniqueIndex()
    {
        using var ctx = Context();
        // The design-time model: the read-optimized one does not keep CHECK constraints.
        var minutes = ctx.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(RiskCommitteeMinutes))!;

        var marker = minutes.FindProperty("IsOriginal");
        Assert.NotNull(marker);
        Assert.Equal(("is_original", true), (marker.GetColumnName(), marker.IsNullable));

        var index = Assert.Single(minutes.GetIndexes(), i => i.GetDatabaseName() == "uq_risk_committee_minutes_meeting_id_is_original");
        Assert.True(index.IsUnique);
        Assert.Equal(["MeetingId", "IsOriginal"], index.Properties.Select(p => p.Name));
        Assert.Contains(minutes.GetCheckConstraints(), c => c.Name == "ck_risk_committee_minutes_original");
    }

    [Fact]
    public void TestDeletingTheSecretarysAccountSetsNull()
    {
        using var ctx = Context();
        var designation = ctx.Model.FindEntityType(typeof(RiskCommitteeSecretary))!;

        var user = designation.GetForeignKeys().Single(fk => fk.Properties.Single().Name == "UserId");
        Assert.Equal(DeleteBehavior.SetNull, user.DeleteBehavior);
        Assert.True(user.Properties.Single().IsNullable);
    }

    [Fact]
    public void TestAMeetingUpdateCarriesAConcurrencyToken()
    {
        using var ctx = Context();
        var version = ctx.Model.FindEntityType(typeof(RiskCommitteeMeeting))!.FindProperty("Version");

        Assert.NotNull(version);
        Assert.True(version.IsConcurrencyToken);
    }
}

/// <summary>
/// M75 (S65) on a real MariaDB: the four committee-secretary tables. One serving secretary per committee and one original
/// minutes per meeting are the database's rules (D2, D7); minutes cannot be cascaded away from their meeting and are
/// superseded at most once; deleting a user or a risk keeps the designation and the records; the CHECKs hold; the seat
/// changes hands through the service; and both scripts converge when applied twice. The version is found by its marker.
/// </summary>
[Collection("mariadb")]
[Trait("Category", "Integration")]
public class CommitteeSecretarySchemaTests(MariaDbContainerFixture fixture)
{
    private static int V => MariaDbContainerFixture.VersionIntroducing("CREATE TABLE IF NOT EXISTS `risk_committee_secretaries`");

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

    private static async Task<long> CountAsync(MySqlConnection conn, string sql) =>
        Convert.ToInt64(await ScalarAsync(conn, sql));

    private static async Task ApplyAsync(MySqlConnection conn, int version, string part) =>
        await ExecAsync(conn, await File.ReadAllTextAsync(
            Path.Combine(MariaDbContainerFixture.RepoDbDir(), part, $"{version}.sql")));

    /// <summary>A user, a risk, a committee and a held meeting (9801) to hang records on.</summary>
    private static Task SeedAsync(MySqlConnection conn) => ExecAsync(conn,
        "SET SESSION sql_mode = '';" +
        "INSERT INTO `user` (`value`,`enabled`,`lockout`,`type`,`name`,`email`,`salt`,`password`,`role_id`,`admin`,`login`) " +
        "VALUES (9701,1,0,'local','Secretary','s@x.test','s',REPEAT('x',60),1,0,'secretary9701')," +
        "(9702,1,0,'local','Other','o@x.test','s',REPEAT('x',60),1,0,'other9702')," +
        "(9703,1,0,'local','Admin','a@x.test','s',REPEAT('x',60),1,1,'admin9703');" +
        "INSERT INTO `risks` (`id`,`status`,`subject`,`reference_id`,`assessment`,`notes`,`submission_date`,`last_update`," +
        "`risk_catalog_mapping`,`threat_catalog_mapping`,`template_group_id`,`owner`,`manager`,`submitted_by`) VALUES " +
        "(9601,'New','Ransomware','R-9601','','',UTC_TIMESTAMP(),UTC_TIMESTAMP(),'','',1,9702,9702,9702);" +
        "INSERT INTO `risk_committees` (`id`,`name`,`required_approvals`,`created_at`) VALUES (9501,'ISC',2,UTC_TIMESTAMP());" +
        "INSERT INTO `risk_committee_meetings` (`id`,`committee_id`,`title`,`status`,`proposed_at`,`scheduled_at`,`held_at`," +
        "`requested_by_id`,`acting_capacity`,`created_at`,`version`) VALUES " +
        "(9801,9501,'Q4',3,UTC_TIMESTAMP(),UTC_TIMESTAMP(),UTC_TIMESTAMP(),9701,1,UTC_TIMESTAMP(),2);" +
        "SET SESSION sql_mode = DEFAULT;");

    private const string Serving =
        "INSERT INTO `risk_committee_secretaries` (`committee_id`,`user_id`,`appointed_at`,`is_serving`,`created_at`) " +
        "VALUES (9501,{0},UTC_TIMESTAMP(),1,UTC_TIMESTAMP());";

    /// <summary>id, supersedes_id, is_original.</summary>
    private const string Minutes =
        "INSERT INTO `risk_committee_minutes` (`id`,`meeting_id`,`content`,`supersedes_id`,`is_original`," +
        "`registered_by_id`,`acting_capacity`,`registered_at`,`created_at`) VALUES " +
        "({0},9801,'Present: A, B.',{1},{2},9701,1,UTC_TIMESTAMP(),UTC_TIMESTAMP());";

    /// <summary>The production context options against the container, the retrying execution strategy included.</summary>
    private sealed class ContainerDal(MariaDbContainerFixture f) : IDalService
    {
        private readonly ServerVersion _version = ServerVersion.AutoDetect(f.ConnectionString);

        public AuditableContext GetContext(bool withIdentity = true, bool bypassEntityScope = false) =>
            new(new DbContextOptionsBuilder<NRDbContext>()
                .UseMySql(f.ConnectionString + "ConvertZeroDateTime=True;", _version,
                    o => o.EnableRetryOnFailure(15, TimeSpan.FromSeconds(60), null))
                .Options) { EntityScope = EntityScope.Unrestricted };

        public EntityScope GetCurrentEntityScope() => EntityScope.Unrestricted;
    }

    private RiskCommitteeSecretaryService Service() => new(Substitute.For<Serilog.ILogger>(), new ContainerDal(fixture));

    [Fact]
    public async Task TestOneServingSecretaryPerCommitteeAndEndedRowsStay()
    {
        await fixture.InitializeNumberedSchemaAsync(V);
        await using var conn = await OpenAsync();
        await SeedAsync(conn);

        await ExecAsync(conn, string.Format(Serving, 9701));
        await Assert.ThrowsAsync<MySqlException>(() => ExecAsync(conn, string.Format(Serving, 9702)));

        // Ending sets ended_at and clears the marker; the seat is then free, and both rows remain.
        await ExecAsync(conn, "UPDATE `risk_committee_secretaries` SET `ended_at` = UTC_TIMESTAMP(), `is_serving` = NULL " +
                              "WHERE `user_id` = 9701;");
        await ExecAsync(conn, string.Format(Serving, 9702));
        Assert.Equal(2, await CountAsync(conn, "SELECT COUNT(*) FROM `risk_committee_secretaries` WHERE `committee_id` = 9501"));

        // CHECK: an ended row cannot still be marked serving, nor a serving row lack the mark.
        await Assert.ThrowsAsync<MySqlException>(() => ExecAsync(conn,
            "UPDATE `risk_committee_secretaries` SET `is_serving` = 1 WHERE `user_id` = 9701;"));
        await Assert.ThrowsAsync<MySqlException>(() => ExecAsync(conn,
            "INSERT INTO `risk_committee_secretaries` (`committee_id`,`user_id`,`appointed_at`,`created_at`) " +
            "VALUES (9501,9701,UTC_TIMESTAMP(),UTC_TIMESTAMP());"));
    }

    /// <summary>D2 (regression) — deleting the serving secretary's account keeps the designation; it used to CASCADE away.</summary>
    [Fact]
    public async Task TestDeletingTheSecretarysAccountKeepsTheDesignation()
    {
        await fixture.InitializeNumberedSchemaAsync(V);
        await using var conn = await OpenAsync();
        await SeedAsync(conn);
        await ExecAsync(conn, string.Format(Serving, 9701));

        await ExecAsync(conn, "DELETE FROM `user` WHERE `value` = 9701;");

        Assert.Equal(1, await CountAsync(conn, "SELECT COUNT(*) FROM `risk_committee_secretaries` WHERE `committee_id` = 9501"));
        Assert.Null(await ScalarAsync(conn, "SELECT `user_id` FROM `risk_committee_secretaries` WHERE `committee_id` = 9501"));
        Assert.Equal(1L, Convert.ToInt64(await ScalarAsync(conn,
            "SELECT `is_serving` FROM `risk_committee_secretaries` WHERE `committee_id` = 9501")));
    }

    [Fact]
    public async Task TestMinutesAreNotCascadedAwayAndAreSupersededOnce()
    {
        await fixture.InitializeNumberedSchemaAsync(V);
        await using var conn = await OpenAsync();
        await SeedAsync(conn);

        await ExecAsync(conn, string.Format(Minutes, 9901, "NULL", "1"));
        await ExecAsync(conn, string.Format(Minutes, 9902, "9901", "NULL"));
        await Assert.ThrowsAsync<MySqlException>(() => ExecAsync(conn, string.Format(Minutes, 9903, "9901", "NULL")));

        await Assert.ThrowsAsync<MySqlException>(() => ExecAsync(conn, "DELETE FROM `risk_committee_meetings` WHERE `id` = 9801;"));
        await Assert.ThrowsAsync<MySqlException>(() => ExecAsync(conn, "DELETE FROM `risk_committees` WHERE `id` = 9501;"));
        Assert.Equal(2, await CountAsync(conn, "SELECT COUNT(*) FROM `risk_committee_minutes` WHERE `meeting_id` = 9801"));

        // Deleting the registering account clears the reference and keeps the row.
        await ExecAsync(conn, "DELETE FROM `user` WHERE `value` = 9701;");
        Assert.Equal(0, await CountAsync(conn, "SELECT COUNT(*) FROM `risk_committee_minutes` WHERE `registered_by_id` IS NOT NULL"));
    }

    /// <summary>
    /// D7 (regression) — a second original minutes for one meeting is refused by the database, not only by the service's
    /// read-then-write check (uq on supersedes_id ignores the NULL every original carries); the marker is CHECKed.
    /// </summary>
    [Fact]
    public async Task TestOneOriginalMinutesPerMeeting()
    {
        await fixture.InitializeNumberedSchemaAsync(V);
        await using var conn = await OpenAsync();
        await SeedAsync(conn);

        await ExecAsync(conn, string.Format(Minutes, 9901, "NULL", "1"));
        var duplicate = await Assert.ThrowsAsync<MySqlException>(() =>
            ExecAsync(conn, string.Format(Minutes, 9902, "NULL", "1")));
        Assert.Contains("uq_risk_committee_minutes_meeting_id_is_original", duplicate.Message);
        await ExecAsync(conn, string.Format(Minutes, 9903, "9901", "NULL"));

        await Assert.ThrowsAsync<MySqlException>(() => ExecAsync(conn, string.Format(Minutes, 9904, "NULL", "NULL")));
        await Assert.ThrowsAsync<MySqlException>(() => ExecAsync(conn, string.Format(Minutes, 9905, "9903", "1")));
        Assert.Equal(2, await CountAsync(conn, "SELECT COUNT(*) FROM `risk_committee_minutes` WHERE `meeting_id` = 9801"));
    }

    /// <summary>
    /// D7 (regression) — eight first registrations of one meeting's minutes at once, through the service: exactly one is
    /// recorded and every other is a 409, whether it lost at the service's check or at the unique index (which
    /// <c>SaveRacingAsync</c> maps). Before the fix two interleaved registrations could both commit an original.
    /// </summary>
    [Fact]
    public async Task TestRacingOriginalMinutesThroughTheServiceRecordOne()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        await using var conn = await OpenAsync();
        await SeedAsync(conn);
        await ExecAsync(conn, string.Format(Serving, 9701));

        var attempts = Enumerable.Range(0, 8).Select(i => Task.Run(async () =>
        {
            try
            {
                await Service().RegisterMinutesAsync(9801, new RiskCommitteeMinutesRequest
                {
                    Content = $"Attempt {i}.", ActingCapacity = DAL.Enums.ActingCapacity.Committee
                }, 9701);
                return true;
            }
            catch (DataAlreadyExistsException)
            {
                return false;
            }
        })).ToList();

        var outcomes = await Task.WhenAll(attempts);
        Assert.Equal(1, outcomes.Count(recorded => recorded));
        Assert.Equal(1, await CountAsync(conn, "SELECT COUNT(*) FROM `risk_committee_minutes` WHERE `meeting_id` = 9801"));
    }

    /// <summary>
    /// D2 — the seat changes hands through <see cref="RiskCommitteeSecretaryService.AppointAsync"/> on MariaDB: the outgoing
    /// designation is ended and saved before the incoming one in one transaction, so uq_..._is_serving never sees two
    /// serving rows whatever order EF would give a single batch; concurrent appointments still leave exactly one serving.
    /// </summary>
    [Fact]
    public async Task TestAppointingThroughTheServiceReplacesTheSecretary()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        await using var conn = await OpenAsync();
        await SeedAsync(conn);

        await Service().AppointAsync(9501, new RiskCommitteeSecretaryAppointRequest { UserId = 9701 }, 9703);
        var replaced = await Service().AppointAsync(9501, new RiskCommitteeSecretaryAppointRequest { UserId = 9702 }, 9703);

        Assert.Equal(9702, replaced.Current!.UserId);
        Assert.Equal(2, replaced.History.Count);
        Assert.NotNull(replaced.History.Single(h => h.UserId == 9701).EndedAt);

        var racing = await Task.WhenAll(new[] { 9701, 9702, 9701, 9702 }.Select(user => Task.Run(async () =>
        {
            try
            {
                await Service().AppointAsync(9501, new RiskCommitteeSecretaryAppointRequest { UserId = user }, 9703);
                return true;
            }
            catch (DataAlreadyExistsException)
            {
                return false;
            }
        })));

        Assert.Contains(true, racing);
        Assert.Equal(1, await CountAsync(conn,
            "SELECT COUNT(*) FROM `risk_committee_secretaries` WHERE `committee_id` = 9501 AND `is_serving` = 1"));
        Assert.Equal(0, await CountAsync(conn,
            "SELECT COUNT(*) FROM `risk_committee_secretaries` WHERE `committee_id` = 9501 AND `ended_at` IS NULL " +
            "AND `is_serving` IS NULL"));
    }

    [Fact]
    public async Task TestDeletingTheRiskKeepsTheResolutionAndTheChecksHold()
    {
        await fixture.InitializeNumberedSchemaAsync(V);
        await using var conn = await OpenAsync();
        await SeedAsync(conn);

        await ExecAsync(conn, "INSERT INTO `risk_committee_resolutions` (`id`,`meeting_id`,`risk_id`,`kind`,`text`," +
                              "`registered_by_id`,`acting_capacity`,`registered_at`,`created_at`) VALUES " +
                              "(9911,9801,9601,2,'Treat it.',9701,1,UTC_TIMESTAMP(),UTC_TIMESTAMP());");
        await ExecAsync(conn, "SET FOREIGN_KEY_CHECKS = 1; DELETE FROM `risks` WHERE `id` = 9601;");
        Assert.Equal(1, await CountAsync(conn, "SELECT COUNT(*) FROM `risk_committee_resolutions` WHERE `id` = 9911"));
        Assert.Null(await ScalarAsync(conn, "SELECT `risk_id` FROM `risk_committee_resolutions` WHERE `id` = 9911"));

        await Assert.ThrowsAsync<MySqlException>(() => ExecAsync(conn,
            "UPDATE `risk_committee_resolutions` SET `kind` = 9 WHERE `id` = 9911;"));
        await Assert.ThrowsAsync<MySqlException>(() => ExecAsync(conn,
            "UPDATE `risk_committee_meetings` SET `status` = 4 WHERE `id` = 9801;"));
        await Assert.ThrowsAsync<MySqlException>(() => ExecAsync(conn,
            "UPDATE `risk_committee_meetings` SET `acting_capacity` = 4 WHERE `id` = 9801;"));
    }

    /// <summary>Structure twice, Data twice: four tables, the unique indexes once, one history row, five keys, no duplicate grant.</summary>
    [Fact]
    public async Task TestRetryingBothScriptsConverges()
    {
        await fixture.InitializeNumberedSchemaAsync(V - 1);
        await using var conn = await OpenAsync();

        await ApplyAsync(conn, V, "Structure");
        await ApplyAsync(conn, V, "Structure");
        await ApplyAsync(conn, V, "Data");
        var grants = await CountAsync(conn, "SELECT COUNT(*) FROM `role_responsibilities`");
        await ApplyAsync(conn, V, "Data");

        Assert.Equal(V.ToString(), await ScalarAsync(conn, "SELECT value FROM settings WHERE name = 'db_version'"));
        Assert.Equal(1, await CountAsync(conn,
            "SELECT COUNT(*) FROM `__EFMigrationsHistory` WHERE MigrationId LIKE '%_CommitteeSecretary'"));
        Assert.Equal(4, await CountAsync(conn,
            "SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA = DATABASE() AND BINARY TABLE_NAME IN " +
            "('risk_committee_secretaries','risk_committee_meetings','risk_committee_minutes','risk_committee_resolutions')"));
        Assert.Equal(3, await CountAsync(conn,
            "SELECT COUNT(DISTINCT INDEX_NAME) FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE() AND BINARY " +
            "INDEX_NAME IN ('uq_risk_committee_secretaries_committee_id_is_serving','uq_risk_committee_minutes_supersedes_id'," +
            "'uq_risk_committee_minutes_meeting_id_is_original')"));
        Assert.Equal(5, await CountAsync(conn, "SELECT COUNT(*) FROM `permissions` WHERE `key` LIKE 'committee\\_%'"));
        Assert.Equal(grants, await CountAsync(conn, "SELECT COUNT(*) FROM `role_responsibilities`"));
        Assert.Equal(0, await CountAsync(conn,
            "SELECT COUNT(*) FROM `role_responsibilities` rr JOIN `permissions` p ON p.`id` = rr.`permission_id` " +
            "WHERE p.`key` IN ('committee_secretary_manage','committee_meeting_request','committee_minutes_register'," +
            "'committee_resolution_register')"));
        Assert.Equal("longtext", await ScalarAsync(conn,
            "SELECT DATA_TYPE FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND " +
            "BINARY TABLE_NAME = 'risk_committee_minutes' AND BINARY COLUMN_NAME = 'content'"));
    }
}
