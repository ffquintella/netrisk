using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DAL.Context;
using DAL.Entities;
using Microsoft.EntityFrameworkCore;
using Model.Exceptions;
using MySqlConnector;
using NSubstitute;
using ServerServices.Interfaces;
using ServerServices.Security;
using ServerServices.Services;
using Xunit;

namespace DAL.IntegrationTests;

/// <summary>
/// T505 on a real MariaDB: <c>nr_files.risk_id</c> had <c>DEFAULT 0</c>, so an attachment saved without a risk was stored
/// with risk 0 and the file access check asked for <c>riskmanagement</c> instead of its real parent's permission. The EF
/// in-memory store applies no SQL default, which is why only this harness shows the defect. Needs Docker.
/// </summary>
[Collection("mariadb")]
[Trait("Category", "Integration")]
public class NrFilesRiskIdIntegrationTests(MariaDbContainerFixture fixture)
{
    private const int IncidentId = 4201;
    private static readonly User Uploader = new() { Value = 4202, Name = "Uploader", Type = "local", Lang = "en" };
    private static readonly User Reader = new() { Value = 4203, Name = "Reader", Type = "local", Lang = "en" };

    private sealed class ContainerDal(MariaDbContainerFixture f) : IDalService
    {
        public AuditableContext GetContext(bool withIdentity = true, bool bypassEntityScope = false) => f.NewContext();

        public EntityScope GetCurrentEntityScope() => EntityScope.Unrestricted;
    }

    private static async Task<object?> ScalarAsync(MySqlConnection conn, string sql)
    {
        await using var cmd = new MySqlCommand(sql, conn);
        return await cmd.ExecuteScalarAsync();
    }

    private static IFileAccessAuthorizer Authorizer(IDalService dal, params string[] readerPermissions)
    {
        var permissions = Substitute.For<IPermissionsService>();
        permissions.GetUserPermissionsAsync(Arg.Any<User>()).Returns(_ => Task.FromResult(readerPermissions.ToList()));
        return new FileAccessAuthorizer(Substitute.For<Serilog.ILogger>(), dal, permissions);
    }

    /// <summary>
    /// The regression: an incident file created through the files service stores no risk, so a reader with
    /// <c>incident_management</c> reads it and one with only <c>riskmanagement</c> does not. On the pre-fix model and
    /// schema the row held risk 0 and both answers were the other way round.
    /// </summary>
    [Fact]
    public async Task TestAnIncidentFileWithoutARiskIsReadWithIncidentManagementNotRiskManagement()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        await using var conn = new MySqlConnection(fixture.ConnectionString);
        await conn.OpenAsync();
        await MariaDbContainerFixture.ExecAsync(conn, "SET SESSION sql_mode = ''; SET FOREIGN_KEY_CHECKS = 0;" +
            $"INSERT INTO `user` (`value`, `name`, `type`, `lang`) VALUES ({Uploader.Value}, 'Uploader', 'local', 'en');" +
            "INSERT INTO incidents (Id, Year, Sequence, Name, Description, Category, CreationDate, LastUpdate, CreatedById, Status) " +
            $"VALUES ({IncidentId}, 2026, 1, 'SI-2026-0001', 'd', 'not_specified', NOW(), NOW(), {Uploader.Value}, 1);" +
            "SET FOREIGN_KEY_CHECKS = 1;");

        var dal = new ContainerDal(fixture);
        string type;
        await using (var db = fixture.NewContext()) type = (await db.FileTypes.AsNoTracking().FirstAsync()).Value.ToString();

        var listing = new FilesService(Substitute.For<Serilog.ILogger>(), dal).Create(new NrFile
        {
            Name = "timeline.pdf", Type = type, Content = [1, 2, 3], UniqueName = "", IncidentId = IncidentId
        }, Uploader);

        Assert.IsType<System.DBNull>(await ScalarAsync(conn,
            $"SELECT risk_id FROM nr_files WHERE unique_name = '{listing.UniqueName}'"));

        NrFile stored;
        await using (var db = fixture.NewContext())
            stored = await db.NrFiles.AsNoTracking().SingleAsync(f => f.UniqueName == listing.UniqueName);

        await Authorizer(dal, FileAccessAuthorizer.IncidentPermission).EnsureCanReadAsync(stored, Reader);
        await Assert.ThrowsAsync<UserNotAuthorizedException>(() =>
            Authorizer(dal, FileAccessAuthorizer.RiskPermission).EnsureCanReadAsync(stored, Reader));
    }

    /// <summary>
    /// The upgrade: the column keeps NULL and loses its default, stored zeros become NULL, real risk ids stay, and a
    /// row that names no risk is stored with none.
    /// </summary>
    [Fact]
    public async Task TestTheUpgradeDropsTheDefaultAndTurnsStoredZerosIntoNull()
    {
        var version = MariaDbContainerFixture.VersionIntroducing("T505");
        await fixture.InitializeNumberedSchemaAcrossAsync(version, conn => MariaDbContainerFixture.ExecAsync(conn,
            "INSERT INTO `nr_files` (`name`, `unique_name`, `size`, `user`, `content`, `risk_id`) VALUES " +
            "('zero', 'u-zero', 1, 1, 'x', 0), ('real', 'u-real', 1, 1, 'x', 7);"));

        await using var conn = new MySqlConnection(fixture.ConnectionString);
        await conn.OpenAsync();

        Assert.Equal("YES", await ScalarAsync(conn, "SELECT IS_NULLABLE FROM information_schema.COLUMNS " +
            "WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'nr_files' AND COLUMN_NAME = 'risk_id'"));
        var columnDefault = await ScalarAsync(conn, "SELECT COLUMN_DEFAULT FROM information_schema.COLUMNS " +
            "WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'nr_files' AND COLUMN_NAME = 'risk_id'");
        Assert.True(columnDefault is System.DBNull || Equals(columnDefault, "NULL"), $"default is {columnDefault}");

        Assert.IsType<System.DBNull>(await ScalarAsync(conn, "SELECT risk_id FROM nr_files WHERE unique_name = 'u-zero'"));
        Assert.Equal(7, System.Convert.ToInt32(await ScalarAsync(conn,
            "SELECT risk_id FROM nr_files WHERE unique_name = 'u-real'")));

        await MariaDbContainerFixture.ExecAsync(conn,
            "INSERT INTO `nr_files` (`name`, `unique_name`, `size`, `user`, `content`) VALUES ('new', 'u-new', 1, 1, 'x');");
        Assert.IsType<System.DBNull>(await ScalarAsync(conn, "SELECT risk_id FROM nr_files WHERE unique_name = 'u-new'"));

        Assert.Contains("idx_risk_id", (await IndexesAsync(conn)).ToList());
    }

    private static async Task<IEnumerable<string>> IndexesAsync(MySqlConnection conn)
    {
        var names = new List<string>();
        await using var cmd = new MySqlCommand("SELECT INDEX_NAME FROM information_schema.STATISTICS " +
            "WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'nr_files' AND COLUMN_NAME = 'risk_id'", conn);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync()) names.Add(reader.GetString(0));
        return names;
    }
}
