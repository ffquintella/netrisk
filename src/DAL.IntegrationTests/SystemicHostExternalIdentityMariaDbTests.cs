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
/// T682 (S82 D1) on MariaDB at the target schema: a host's upsert by external identity against the real store. Hosts may
/// already repeat a pair, so no unique index holds one host per pair; the service's named lock (<c>GET_LOCK</c>) does,
/// and the columns' case-insensitive collation (<c>utf8mb4_unicode_ci</c>) is narrowed to an exact match by the service.
/// Invented data only. Needs Docker.
/// </summary>
[Collection("mariadb")]
[Trait("Category", "Integration")]
public class SystemicHostExternalIdentityMariaDbTests(MariaDbContainerFixture fixture)
{
    private const string Provider = "ExampleCmdb";

    private sealed class ContainerDal(MariaDbContainerFixture f) : IDalService
    {
        public AuditableContext GetContext(bool withIdentity = true, bool bypassEntityScope = false) => f.NewContext();

        public EntityScope GetCurrentEntityScope() => EntityScope.Unrestricted;
    }

    private SystemicHostsService Service(TimeSpan? timeout = null) =>
        new(new ContainerDal(fixture), Substitute.For<IHostsService>(),
            new ExternalIdentityLock(timeout ?? ExternalIdentityLock.DefaultTimeout));

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private async Task<long> ScalarAsync(string sql)
    {
        await using var connection = new MySqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new MySqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    [Fact]
    public async Task TestTwoEqualPutsLeaveOneRowAnswerOneEtagAndAuditOnlyTheFirst()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        var service = Service();
        var body = Json("""{"hostName":"cmdb01","ip":"192.0.2.60","macAddress":"00:00:5e:00:53:60","comment":"From a register"}""");

        var first = await service.UpsertByExternalAsync(Provider, "srv-0100", null, null, body, false);
        var audits = await ScalarAsync("SELECT COUNT(*) FROM `audit`");
        var second = await service.UpsertByExternalAsync(Provider, "srv-0100", first.Detail.Etag, null, body, false);
        var read = await service.GetAsync(first.Detail.Summary.Id, false);

        Assert.True(first.Created);
        Assert.False(second.Created);
        Assert.Equal(first.Detail.Etag, second.Detail.Etag);
        Assert.Equal(read.Etag, second.Detail.Etag);
        Assert.Equal(audits, await ScalarAsync("SELECT COUNT(*) FROM `audit`"));
        Assert.Equal(1, await ScalarAsync(
            "SELECT COUNT(*) FROM `hosts` WHERE `external_provider` = 'ExampleCmdb' AND `external_id` = 'srv-0100'"));
    }

    /// <summary>
    /// Eight PUTs of one new pair at once: the lock lets one create, and every other finds that host and asks for its etag
    /// (428). Without the lock more than one would pass the lookup and insert.
    /// </summary>
    [Fact]
    public async Task TestConcurrentPutsOfOnePairCreateOneHost()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        var body = Json("""{"hostName":"race01"}""");

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            try
            {
                return (await Service().UpsertByExternalAsync(Provider, "srv-race", null, null, body, false)).Created ? 201 : 200;
            }
            catch (SystemicRequestException refused)
            {
                return refused.Status;
            }
        })));

        Assert.Equal(1, outcomes.Count(o => o == 201));
        Assert.Equal(7, outcomes.Count(o => o == 428));
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM `hosts` WHERE `external_id` = 'srv-race'"));
    }

    /// <summary>
    /// The service takes the very lock <see cref="ExternalIdentityLock.NameFor"/> names: held elsewhere past the timeout it
    /// answers 409 <c>identity_busy</c> and writes nothing; released, the same request creates the host. The lock is
    /// released after each request (a pooled connection would otherwise keep it).
    /// </summary>
    [Fact]
    public async Task TestAHeldNamedLockMakesThePutAnswerBusyAndItsReleaseLetsItThrough()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        var name = ExternalIdentityLock.NameFor(ExternalIdentityLock.Hosts, Provider, "srv-held");
        var body = Json("""{"hostName":"held01"}""");

        await using (var holder = new MySqlConnection(fixture.ConnectionString))
        {
            await holder.OpenAsync();
            await using (var take = new MySqlCommand("SELECT GET_LOCK(@name, 0)", holder))
            {
                take.Parameters.AddWithValue("@name", name);
                Assert.Equal(1L, Convert.ToInt64(await take.ExecuteScalarAsync()));
            }

            var busy = await Assert.ThrowsAsync<SystemicRequestException>(() =>
                Service(TimeSpan.FromSeconds(1)).UpsertByExternalAsync(Provider, "srv-held", null, null, body, false));
            Assert.Equal((409, "identity_busy"), (busy.Status, busy.Error));
            Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM `hosts` WHERE `external_id` = 'srv-held'"));

            // Released explicitly, as the service does: closing a pooled connection keeps its session, and the lock.
            await using var release = new MySqlCommand("SELECT RELEASE_LOCK(@name)", holder);
            release.Parameters.AddWithValue("@name", name);
            Assert.Equal(1L, Convert.ToInt64(await release.ExecuteScalarAsync()));
        }

        var created = await Service(TimeSpan.FromSeconds(1)).UpsertByExternalAsync(Provider, "srv-held", null, null, body, false);
        Assert.True(created.Created);
        await using var probe = new MySqlConnection(fixture.ConnectionString);
        await probe.OpenAsync();
        await using var free = new MySqlCommand("SELECT IS_FREE_LOCK(@name)", probe);
        free.Parameters.AddWithValue("@name", name);
        Assert.Equal(1L, Convert.ToInt64(await free.ExecuteScalarAsync()));
    }

    /// <summary>
    /// The columns compare without regard to case; the register's id does not. A pair in another case is another host's,
    /// and the filter and the upsert keep them apart.
    /// </summary>
    [Fact]
    public async Task TestTheLookupIsExactOnTheCaseInsensitiveColumns()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        await using (var connection = new MySqlConnection(fixture.ConnectionString))
        {
            await connection.OpenAsync();
            await MariaDbContainerFixture.ExecAsync(connection,
                "INSERT INTO `hosts` (`HostName`,`Source`,`external_provider`,`external_id`) VALUES ('upper01','manual','ExampleCmdb','SRV-0200');");
        }
        var service = Service();

        var created = await service.UpsertByExternalAsync(Provider, "srv-0200", null, null, Json("""{"hostName":"lower01"}"""), false);
        var lower = await service.ListAsync(new SystemicHostQuery(ExternalProvider: Provider, ExternalId: "srv-0200"));
        var upper = await service.ListAsync(new SystemicHostQuery(ExternalProvider: Provider, ExternalId: "SRV-0200"));

        Assert.True(created.Created);
        Assert.Equal([created.Detail.Summary.Id], lower.Items.Select(i => i.Id));
        Assert.Equal(["upper01"], upper.Items.Select(i => i.HostName));
    }

    /// <summary>
    /// A legacy host the Jira import created is found by its own pair, and the chain keeps a new register object off it:
    /// a create matching its MAC in another spelling is 409 <c>host_exists</c> naming it.
    /// </summary>
    [Fact]
    public async Task TestALegacyImportedHostIsFoundAndMatchedByTheChain()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        await using (var connection = new MySqlConnection(fixture.ConnectionString))
        {
            await connection.OpenAsync();
            await MariaDbContainerFixture.ExecAsync(connection,
                "INSERT INTO `hosts` (`Id`,`HostName`,`MacAddress`,`Source`,`external_provider`,`external_id`) VALUES " +
                "(9971,'jira01','00:00:5e:00:53:71','JiraAssets','JiraAssets','OBJ-0071');");
        }
        var service = Service();

        var found = await service.ListAsync(new SystemicHostQuery(ExternalProvider: "JiraAssets", ExternalId: "OBJ-0071"));
        var refused = await Assert.ThrowsAsync<SystemicRequestException>(() => service.UpsertByExternalAsync(Provider,
            "srv-0071", null, null, Json("""{"hostName":"cmdb71","macAddress":"00-00-5E-00-53-71"}"""), false));

        Assert.Equal([9971], found.Items.Select(i => i.Id));
        Assert.Equal((409, "host_exists", (int?)9971, "macAddress"), (refused.Status, refused.Error, refused.Id, refused.MatchedBy));
    }

    /// <summary>No new schema: the hosts' lookup by pair rides the existing non-unique index.</summary>
    [Fact]
    public async Task TestHostsAlreadyIndexThePair()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);

        Assert.Equal(2, await ScalarAsync(
            "SELECT COUNT(*) FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'hosts' " +
            "AND INDEX_NAME = 'idx_hosts_external_provider_id' AND NON_UNIQUE = 1 " +
            "AND COLUMN_NAME IN ('external_provider','external_id')"));
    }
}
