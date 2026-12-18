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
/// M71, T452 (S61 §7.1, §8.1) — <c>user_dashboard_layouts</c> on MariaDB: the unique index keeps one layout per user and
/// dashboard, deleting the user deletes the layout, and <see cref="DashboardLayoutsService"/> turns both ways of losing a
/// simultaneous save — the index on a first save, the revision token on a replacement — into <c>layout_stale</c> without
/// writing. The in-memory provider enforces neither the index nor the cascade, so these can only be shown here.
/// </summary>
[Collection("mariadb")]
[Trait("Category", "Integration")]
public class UserDashboardLayoutsMariaDbTests(MariaDbContainerFixture fixture)
{
    private const int User = 9711;
    private const string Main = DashboardLayoutRules.MainKey;

    private static int V => MariaDbContainerFixture.VersionIntroducing("CREATE TABLE IF NOT EXISTS `user_dashboard_layouts`");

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

    private static Task SeedUserAsync(MySqlConnection connection) => MariaDbContainerFixture.ExecAsync(connection,
        "INSERT INTO `user` (`value`,`enabled`,`lockout`,`type`,`name`,`email`,`salt`,`password`,`role_id`,`admin`,`login`) " +
        $"VALUES ({User},1,0,'local','U{User}','u{User}@x.test','s',REPEAT('x',60),1,0,'user{User}');");

    private static string InsertLayoutSql(int revision, string layout = """{"schema":1,"panels":[]}""") =>
        "INSERT INTO `user_dashboard_layouts` (`user_id`,`dashboard_key`,`schema_version`,`layout`,`revision`,`created_at`) " +
        $"VALUES ({User},'{Main}',1,'{layout}',{revision},UTC_TIMESTAMP());";

    private static ReadOnlyMemory<byte> Body(int? revision, string type) => Encoding.UTF8.GetBytes(
        "{\"schema\":1,\"revision\":" + (revision?.ToString() ?? "null") + ",\"panels\":[{\"id\":\"p1\",\"type\":\"" + type +
        "\",\"colSpan\":6,\"rowSpan\":2,\"settings\":{}}]}");

    [Fact]
    public async Task TestOneLayoutPerUserAndDashboardAndItGoesWithTheUser()
    {
        await fixture.InitializeNumberedSchemaAsync(V);
        await using var connection = await OpenAsync();
        await SeedUserAsync(connection);
        await MariaDbContainerFixture.ExecAsync(connection, InsertLayoutSql(1));

        var duplicate = await Assert.ThrowsAsync<MySqlException>(
            () => MariaDbContainerFixture.ExecAsync(connection, InsertLayoutSql(1)));

        Assert.Equal(1062, duplicate.Number);
        Assert.Contains(NRDbContext.UserDashboardLayoutUniqueIndex, duplicate.Message);

        await MariaDbContainerFixture.ExecAsync(connection, $"DELETE FROM `user` WHERE `value` = {User};");
        Assert.Equal(0L, await CountAsync(connection, "SELECT COUNT(*) FROM `user_dashboard_layouts`"));
    }

    [Fact]
    public async Task TestASaveRoundTripsThroughTheRealSchema()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        await using var connection = await OpenAsync();
        await SeedUserAsync(connection);
        var service = Service(new Racer());

        var created = await service.SaveAsync(User, Main, Body(null, "icr.headline"));
        var replaced = await service.SaveAsync(User, Main, Body(1, "risks.panel"));
        var read = await service.GetAsync(User, Main);

        Assert.Equal((1, 2), (created.Revision, replaced.Revision));
        Assert.Equal("risks.panel", Assert.Single(read!.Panels).Type);
        Assert.Equal(DateTimeKind.Utc, read.UpdatedAtUtc.Kind);

        await service.ResetAsync(User, Main);
        Assert.Null(await service.GetAsync(User, Main));
    }

    /// <summary>Two first saves at once: both see no row, the unique index lets one through, the other is stale.</summary>
    [Fact]
    public async Task TestLosingTheRaceToCreateIsStaleAndWritesNothing()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        await using var connection = await OpenAsync();
        await SeedUserAsync(connection);
        var racer = new Racer(EntityState.Added, () => Exec(InsertLayoutSql(1, """{"schema":1,"panels":[]}""")));

        var ex = await Assert.ThrowsAsync<DashboardLayoutRefusedException>(
            () => Service(racer).SaveAsync(User, Main, Body(null, "icr.headline")));

        Assert.Equal(DashboardLayoutRules.LayoutStale, ex.Code);
        Assert.Equal(1, racer.Raced);
        Assert.Equal(1L, await CountAsync(connection, "SELECT COUNT(*) FROM `user_dashboard_layouts`"));
        Assert.Equal(0L, await CountAsync(connection,
            "SELECT COUNT(*) FROM `user_dashboard_layouts` WHERE `layout` LIKE '%icr.headline%'"));
    }

    /// <summary>Two replacements from the same revision: the revision token makes the later UPDATE match no row.</summary>
    [Fact]
    public async Task TestLosingTheRaceToReplaceIsStaleAndWritesNothing()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        await using var connection = await OpenAsync();
        await SeedUserAsync(connection);
        await MariaDbContainerFixture.ExecAsync(connection, InsertLayoutSql(1));
        var racer = new Racer(EntityState.Modified, () => Exec(
            $"UPDATE `user_dashboard_layouts` SET `revision` = 2 WHERE `user_id` = {User};"));

        var ex = await Assert.ThrowsAsync<DashboardLayoutRefusedException>(
            () => Service(racer).SaveAsync(User, Main, Body(1, "icr.headline")));

        Assert.Equal(DashboardLayoutRules.LayoutStale, ex.Code);
        Assert.Equal(1, racer.Raced);
        Assert.Equal(2L, await CountAsync(connection, "SELECT `revision` FROM `user_dashboard_layouts`"));
        Assert.Equal(0L, await CountAsync(connection,
            "SELECT COUNT(*) FROM `user_dashboard_layouts` WHERE `layout` LIKE '%icr.headline%'"));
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

    /// <summary>Runs <paramref name="winner"/> once, just before the service saves a layout in <paramref name="state"/>.</summary>
    private sealed class Racer(EntityState state = EntityState.Detached, Action? winner = null) : SaveChangesInterceptor
    {
        public int Raced { get; private set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (winner is not null && Raced == 0 &&
                eventData.Context!.ChangeTracker.Entries<UserDashboardLayout>().Any(e => e.State == state))
            {
                Raced++;
                winner();
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}
