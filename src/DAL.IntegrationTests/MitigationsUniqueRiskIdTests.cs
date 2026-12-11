using System.Reflection;
using DAL.Context;
using DAL.Entities;
using DAL.Migrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Model.Exceptions;
using MySqlConnector;
using NSubstitute;
using ServerServices.Interfaces;
using ServerServices.Services;
using Xunit;

namespace DAL.IntegrationTests;

/// <summary>
/// T500 (S67) — one mitigation per risk, on MariaDB: the unique index refuses a second row, the upgrade stops on a
/// database that already holds duplicates without touching them, converges once the operator keeps one, and
/// <see cref="MitigationsService.Create"/> turns a lost race on the index into a conflict that writes nothing.
/// </summary>
[Collection("mariadb")]
[Trait("Category", "Integration")]
public class MitigationsUniqueRiskIdTests(MariaDbContainerFixture fixture)
{
    private const int User = 9901;
    private const int OpenRisk = 9911;

    private static int V => MariaDbContainerFixture.VersionIntroducing("Cannot add uq_mitigations_risk_id");

    private async Task<MySqlConnection> OpenAsync()
    {
        var connection = new MySqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    private static Task ExecAsync(MySqlConnection connection, string sql) =>
        MariaDbContainerFixture.ExecAsync(connection, sql);

    private static async Task<long> CountAsync(MySqlConnection connection, string sql)
    {
        await using var command = new MySqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private static Task<long> IndexAsync(MySqlConnection connection, string name, bool unique) => CountAsync(connection,
        "SELECT COUNT(*) FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE() " +
        $"AND TABLE_NAME = 'mitigations' AND INDEX_NAME = '{name}' AND NON_UNIQUE = {(unique ? 0 : 1)}");

    private static Task<long> RiskForeignKeyAsync(MySqlConnection connection) => CountAsync(connection,
        "SELECT COUNT(*) FROM information_schema.KEY_COLUMN_USAGE WHERE TABLE_SCHEMA = DATABASE() " +
        "AND TABLE_NAME = 'mitigations' AND CONSTRAINT_NAME = 'fk_risks' AND COLUMN_NAME = 'risk_id' " +
        "AND REFERENCED_TABLE_NAME = 'risks' AND REFERENCED_COLUMN_NAME = 'id'");

    private static async Task<string?> DbVersionAsync(MySqlConnection connection)
    {
        await using var command = new MySqlCommand("SELECT `value` FROM `settings` WHERE `name` = 'db_version'", connection);
        return (string?)await command.ExecuteScalarAsync();
    }

    private static string InsertMitigationSql(int id, int riskId) =>
        "INSERT INTO `mitigations` (`id`,`risk_id`,`planning_strategy`,`mitigation_effort`,`mitigation_cost`," +
        "`mitigation_owner`,`current_solution`,`security_requirements`,`security_recommendations`,`submitted_by`," +
        $"`planning_date`,`mitigation_percent`) VALUES ({id},{riskId},1,1,1,{User},'','','',{User},'2026-06-01',100);";

    private static Task SeedAsync(MySqlConnection connection) => ExecAsync(connection,
        "INSERT INTO `user` (`value`,`enabled`,`lockout`,`type`,`name`,`email`,`salt`,`password`,`role_id`,`admin`,`login`) " +
        $"VALUES ({User},1,0,'local','U{User}','u{User}@x.test','s',REPEAT('x',60),1,0,'user{User}');" +
        MariaDbContainerFixture.InsertRisksSql((OpenRisk, "New"), (OpenRisk + 1, "Mgmt Reviewed")));

    private static async Task ApplyAsync(MySqlConnection connection, string part) =>
        await ExecAsync(connection, await File.ReadAllTextAsync(
            Path.Combine(MariaDbContainerFixture.RepoDbDir(), part, $"{V}.sql")));

    [Fact]
    public async Task TestOneRiskCannotHaveTwoMitigations()
    {
        await fixture.InitializeNumberedSchemaAsync(V);
        await using var connection = await OpenAsync();
        await SeedAsync(connection);
        await ExecAsync(connection, InsertMitigationSql(9921, OpenRisk));

        var error = await Assert.ThrowsAsync<MySqlException>(() => ExecAsync(connection, InsertMitigationSql(9922, OpenRisk)));

        Assert.Equal(1062, error.Number);
        Assert.Contains(MitigationsService.UniqueRiskIndex, error.Message);
        Assert.Equal(1L, await IndexAsync(connection, MitigationsService.UniqueRiskIndex, unique: true));
        Assert.Equal(0L, await CountAsync(connection,
            "SELECT COUNT(*) FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE() " +
            "AND TABLE_NAME = 'mitigations' AND INDEX_NAME = 'fk_risks'"));
        Assert.Equal(1L, await RiskForeignKeyAsync(connection));
    }

    [Fact]
    public async Task TestUpgradeStopsOnExistingDuplicatesWithoutChangingThemAndConvergesOnceOneIsKept()
    {
        await fixture.InitializeNumberedSchemaAsync(V - 1);
        await using var connection = await OpenAsync();
        await SeedAsync(connection);
        await ExecAsync(connection, InsertMitigationSql(9921, OpenRisk) + InsertMitigationSql(9922, OpenRisk) +
                                    InsertMitigationSql(9923, OpenRisk + 1));

        var stopped = await Assert.ThrowsAsync<MySqlException>(() => ApplyAsync(connection, "Structure"));

        Assert.Contains("Cannot add uq_mitigations_risk_id: 1 risk(s) have more than one mitigation", stopped.Message);
        Assert.Equal(2L, await CountAsync(connection, $"SELECT COUNT(*) FROM `mitigations` WHERE `risk_id` = {OpenRisk}"));
        Assert.Equal(0L, await IndexAsync(connection, MitigationsService.UniqueRiskIndex, unique: true));
        Assert.Equal(1L, await IndexAsync(connection, "fk_risks", unique: false));
        Assert.Equal((V - 1).ToString(), await DbVersionAsync(connection));

        // The operator's decision (docs/product-guides/installation.md, db_version 128), then the retried upgrade.
        await ExecAsync(connection, "DELETE FROM `mitigations` WHERE `id` = 9922;");
        await ApplyAsync(connection, "Structure");
        await ApplyAsync(connection, "Structure");
        await ApplyAsync(connection, "Data");

        Assert.Equal(V.ToString(), await DbVersionAsync(connection));
        Assert.Equal(1L, await IndexAsync(connection, MitigationsService.UniqueRiskIndex, unique: true));
        Assert.Equal(0L, await IndexAsync(connection, "fk_risks", unique: false));
        Assert.Equal(1L, await RiskForeignKeyAsync(connection));
        Assert.Equal(1L, await CountAsync(connection,
            "SELECT COUNT(*) FROM `__EFMigrationsHistory` WHERE `MigrationId` = '20261211120000_MitigationsUniqueRiskId'"));
    }

    [Fact]
    public async Task TestEfMigrationUpRefusesDuplicatesAndUpDownKeepTheRiskForeignKeySupported()
    {
        await fixture.InitializeNumberedSchemaAsync(V - 1);
        await using var connection = await OpenAsync();
        await SeedAsync(connection);
        await ExecAsync(connection, InsertMitigationSql(9921, OpenRisk) + InsertMitigationSql(9922, OpenRisk));

        await using var context = fixture.NewContext();
        var generator = context.Database.GetService<IMigrationsSqlGenerator>();

        async Task RunAsync(string method)
        {
            var builder = new MigrationBuilder(context.Database.ProviderName!);
            typeof(MitigationsUniqueRiskId).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(new MitigationsUniqueRiskId(), [builder]);
            foreach (var command in generator.Generate(builder.Operations, context.Model))
                await ExecAsync(connection, command.CommandText);
        }

        var stopped = await Assert.ThrowsAsync<MySqlException>(() => RunAsync("Up"));
        Assert.Contains("Cannot add uq_mitigations_risk_id", stopped.Message);
        Assert.Equal(1L, await IndexAsync(connection, "fk_risks", unique: false));

        await ExecAsync(connection, "DELETE FROM `mitigations` WHERE `id` = 9922;");
        await RunAsync("Up");
        Assert.Equal(1L, await IndexAsync(connection, MitigationsService.UniqueRiskIndex, unique: true));
        Assert.Equal(0L, await IndexAsync(connection, "fk_risks", unique: false));

        await RunAsync("Down");
        Assert.Equal(0L, await IndexAsync(connection, MitigationsService.UniqueRiskIndex, unique: true));
        Assert.Equal(1L, await IndexAsync(connection, "fk_risks", unique: false));
        Assert.Equal(1L, await RiskForeignKeyAsync(connection));
    }

    [Fact]
    public async Task TestCreateWritesTheMitigationAndTheRiskTogether()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        await using var connection = await OpenAsync();
        await SeedAsync(connection);

        var created = Service(new Racer()).Create(NewMitigation());

        Assert.Equal(created.Id, await CountAsync(connection,
            $"SELECT `mitigation_id` FROM `risks` WHERE `id` = {OpenRisk} AND `status` = 'Mitigation Planned'"));
        Assert.Equal(1L, await CountAsync(connection, $"SELECT COUNT(*) FROM `mitigations` WHERE `risk_id` = {OpenRisk}"));
    }

    [Fact]
    public async Task TestCreateLosingTheRaceOnTheIndexIsAConflictAndLeavesTheRiskAsItWas()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        await using var connection = await OpenAsync();
        await SeedAsync(connection);

        // The concurrent request: it passes the same "no mitigation yet" check and commits first.
        var racer = new Racer(() =>
        {
            using var winner = new MySqlConnection(fixture.ConnectionString);
            winner.Open();
            using var insert = new MySqlCommand(InsertMitigationSql(9931, OpenRisk), winner);
            insert.ExecuteNonQuery();
        });

        Assert.Throws<DataAlreadyExistsException>(() => Service(racer).Create(NewMitigation()));

        Assert.Equal(1, racer.Raced);
        Assert.Equal(1L, await CountAsync(connection, $"SELECT COUNT(*) FROM `mitigations` WHERE `risk_id` = {OpenRisk}"));
        Assert.Equal(1L, await CountAsync(connection,
            $"SELECT COUNT(*) FROM `risks` WHERE `id` = {OpenRisk} AND `status` = 'New' AND `mitigation_id` IS NULL"));
    }

    private static Mitigation NewMitigation() => new()
    {
        RiskId = OpenRisk, PlanningStrategy = 1, MitigationEffort = 1, MitigationCost = 1, MitigationOwner = User,
        SubmittedBy = User, CurrentSolution = "", SecurityRequirements = "", SecurityRecommendations = "",
        SubmissionDate = DateTime.UtcNow, LastUpdate = DateTime.UtcNow, PlanningDate = new DateOnly(2026, 6, 1),
        MitigationPercent = 100
    };

    private MitigationsService Service(Racer racer) =>
        new(Substitute.For<Serilog.ILogger>(), new ContainerDal(fixture, racer), Substitute.For<IRolesService>());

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

    /// <summary>Runs <paramref name="winner"/> once, just before the service saves a new mitigation.</summary>
    private sealed class Racer(Action? winner = null) : SaveChangesInterceptor
    {
        public int Raced { get; private set; }

        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
        {
            if (winner is not null && Raced == 0 &&
                eventData.Context!.ChangeTracker.Entries<Mitigation>().Any(e => e.State == EntityState.Added))
            {
                Raced++;
                winner();
            }

            return base.SavingChanges(eventData, result);
        }
    }
}
