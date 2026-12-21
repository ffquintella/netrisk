using System.Text;
using DAL.Context;
using DAL.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Model.Layouts;
using MySqlConnector;
using ServerServices.DashboardLayouts;
using ServerServices.Services;
using Xunit;

namespace DAL.IntegrationTests;

/// <summary>
/// M71, T460 (S61 §7.1.1, §8.1) — <c>dashboard_default_layouts</c> on MariaDB: the unique index keeps one default per
/// dashboard, deleting the last writer keeps the default and forgets who wrote it, and two simultaneous first saves end
/// with one default and a stale refusal for the loser. The in-memory provider enforces neither, so they are shown here.
/// </summary>
[Collection("mariadb")]
[Trait("Category", "Integration")]
public class DashboardDefaultLayoutsMariaDbTests(MariaDbContainerFixture fixture)
{
    private const int Admin = 9721;
    private const int Reader = 9722;
    private const string Main = DashboardLayoutRules.MainKey;

    private static int V => MariaDbContainerFixture.VersionIntroducing("CREATE TABLE IF NOT EXISTS `dashboard_default_layouts`");

    private async Task<MySqlConnection> OpenAsync()
    {
        var connection = new MySqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    private static async Task<long> CountAsync(MySqlConnection connection, string sql)
    {
        await using var command = new MySqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private static Task SeedUserAsync(MySqlConnection connection, int id) => MariaDbContainerFixture.ExecAsync(connection,
        "INSERT INTO `user` (`value`,`enabled`,`lockout`,`type`,`name`,`email`,`salt`,`password`,`role_id`,`admin`,`login`) " +
        $"VALUES ({id},1,0,'local','U{id}','u{id}@x.test','s',REPEAT('x',60),1,0,'user{id}');");

    private static string InsertDefaultSql(int revision, string updatedBy = "NULL") =>
        "INSERT INTO `dashboard_default_layouts` (`dashboard_key`,`schema_version`,`layout`,`revision`,`updated_by_id`,`created_at`) " +
        $"VALUES ('{Main}',1,'{{\"schema\":1,\"panels\":[]}}',{revision},{updatedBy},UTC_TIMESTAMP());";

    private static ReadOnlyMemory<byte> Body(int? revision, string type) => Encoding.UTF8.GetBytes(
        "{\"schema\":1,\"revision\":" + (revision?.ToString() ?? "null") + ",\"panels\":[{\"id\":\"p1\",\"type\":\"" + type +
        "\",\"colSpan\":6,\"rowSpan\":2,\"settings\":{}}]}");

    [Fact]
    public async Task TestOneDefaultPerDashboardAndItOutlivesItsAuthor()
    {
        await fixture.InitializeNumberedSchemaAsync(V);
        await using var connection = await OpenAsync();
        await SeedUserAsync(connection, Admin);
        await MariaDbContainerFixture.ExecAsync(connection, InsertDefaultSql(1, Admin.ToString()));

        var duplicate = await Assert.ThrowsAsync<MySqlException>(
            () => MariaDbContainerFixture.ExecAsync(connection, InsertDefaultSql(1)));

        Assert.Equal(1062, duplicate.Number);
        Assert.Contains(NRDbContext.DashboardDefaultLayoutUniqueIndex, duplicate.Message);

        await MariaDbContainerFixture.ExecAsync(connection, $"DELETE FROM `user` WHERE `value` = {Admin};");
        Assert.Equal(1L, await CountAsync(connection, "SELECT COUNT(*) FROM `dashboard_default_layouts`"));
        Assert.Equal(0L, await CountAsync(connection,
            "SELECT COUNT(*) FROM `dashboard_default_layouts` WHERE `updated_by_id` IS NOT NULL"));
    }

    [Fact]
    public async Task TestASaveRoundTripsThroughTheRealSchemaAndEveryUserReadsIt()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        await using var connection = await OpenAsync();
        await SeedUserAsync(connection, Admin);
        await SeedUserAsync(connection, Reader);
        var service = Service(new Racer());

        var created = await service.SaveDefaultAsync(Admin, Main, Body(null, "icr.headline"));
        var replaced = await service.SaveDefaultAsync(Admin, Main, Body(1, "risks.panel"));
        var read = await service.GetDefaultAsync(Main);

        Assert.Equal((1, 2), (created.Revision, replaced.Revision));
        Assert.Equal("risks.panel", Assert.Single(read!.Panels).Type);
        Assert.Equal(DateTimeKind.Utc, read.UpdatedAtUtc.Kind);
        Assert.Equal((long)Admin, await CountAsync(connection, "SELECT `updated_by_id` FROM `dashboard_default_layouts`"));
        Assert.True((await service.GetDefaultReachAsync(Main)).UsersWithoutOwnLayout >= 2);

        await service.ResetDefaultAsync(Admin, Main);
        Assert.Null(await service.GetDefaultAsync(Main));
        Assert.Equal(0L, await CountAsync(connection, "SELECT COUNT(*) FROM `dashboard_default_layouts`"));
    }

    /// <summary>Two first saves at once: both see no row, the unique index lets one through, the other is stale.</summary>
    [Fact]
    public async Task TestLosingTheRaceToCreateIsStaleAndWritesNothing()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        await using var connection = await OpenAsync();
        await SeedUserAsync(connection, Admin);
        var racer = new Racer(EntityState.Added, () => Exec(InsertDefaultSql(1)));

        var ex = await Assert.ThrowsAsync<DashboardLayoutRefusedException>(
            () => Service(racer).SaveDefaultAsync(Admin, Main, Body(null, "icr.headline")));

        Assert.Equal(DashboardLayoutRules.LayoutStale, ex.Code);
        Assert.Equal(1, racer.Raced);
        Assert.Equal(1L, await CountAsync(connection, "SELECT COUNT(*) FROM `dashboard_default_layouts`"));
        Assert.Equal(0L, await CountAsync(connection,
            "SELECT COUNT(*) FROM `dashboard_default_layouts` WHERE `layout` LIKE '%icr.headline%'"));
    }

    /// <summary>Two replacements from the same revision: the revision token makes the later UPDATE match no row.</summary>
    [Fact]
    public async Task TestLosingTheRaceToReplaceIsStaleAndWritesNothing()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        await using var connection = await OpenAsync();
        await SeedUserAsync(connection, Admin);
        await MariaDbContainerFixture.ExecAsync(connection, InsertDefaultSql(1));
        var racer = new Racer(EntityState.Modified, () => Exec(
            $"UPDATE `dashboard_default_layouts` SET `revision` = 2 WHERE `dashboard_key` = '{Main}';"));

        var ex = await Assert.ThrowsAsync<DashboardLayoutRefusedException>(
            () => Service(racer).SaveDefaultAsync(Admin, Main, Body(1, "icr.headline")));

        Assert.Equal(DashboardLayoutRules.LayoutStale, ex.Code);
        Assert.Equal(1, racer.Raced);
        Assert.Equal(2L, await CountAsync(connection, "SELECT `revision` FROM `dashboard_default_layouts`"));
        Assert.Equal(0L, await CountAsync(connection,
            "SELECT COUNT(*) FROM `dashboard_default_layouts` WHERE `layout` LIKE '%icr.headline%'"));
    }

    private void Exec(string sql)
    {
        using var winner = new MySqlConnection(fixture.ConnectionString);
        winner.Open();
        using var command = new MySqlCommand(sql, winner);
        command.ExecuteNonQuery();
    }

    private DashboardLayoutsService Service(Racer racer) =>
        new(Serilog.Core.Logger.None, new ContainerDal(fixture, racer));

    private sealed class ContainerDal(MariaDbContainerFixture f, IInterceptor interceptor) : IDalService
    {
        private readonly ServerVersion _version = ServerVersion.AutoDetect(f.ConnectionString);

        public AuditableContext GetContext(bool withIdentity = true, bool bypassEntityScope = false) =>
            new(new DbContextOptionsBuilder<NRDbContext>()
                .UseMySql(f.ConnectionString + "ConvertZeroDateTime=True;", _version)
                .AddInterceptors(interceptor)
                .Options) { EntityScope = EntityScope.Unrestricted };

        public EntityScope GetCurrentEntityScope() => EntityScope.Unrestricted;
    }

    /// <summary>Runs <paramref name="winner"/> once, just before the service saves a default in <paramref name="state"/>.</summary>
    private sealed class Racer(EntityState state = EntityState.Detached, Action? winner = null) : SaveChangesInterceptor
    {
        public int Raced { get; private set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (winner is not null && Raced == 0 &&
                eventData.Context!.ChangeTracker.Entries<DashboardDefaultLayout>().Any(e => e.State == state))
            {
                Raced++;
                winner();
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}
