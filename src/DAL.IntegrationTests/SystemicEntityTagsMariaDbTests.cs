using System.Text.Json;
using DAL.Context;
using Model.Entities;
using MySqlConnector;
using NSubstitute;
using ServerServices.Interfaces;
using ServerServices.Services;
using ServerServices.Systemic;
using Xunit;

namespace DAL.IntegrationTests;

/// <summary>
/// T689, T690 (S82 D6, D7) on MariaDB at the target schema: an entity's tags through the real <c>tags</c> and
/// <c>tags_taggees</c> (version 141's key, the case-insensitive collation of the shared table, the 24-hour window of the
/// cap) and a host's environment and owner. Invented data only. Needs Docker.
/// </summary>
[Collection("mariadb")]
[Trait("Category", "Integration")]
public class SystemicEntityTagsMariaDbTests(MariaDbContainerFixture fixture)
{
    private const int Actor = 9991, Org = 9992, Portal = 9993, Plain = 9994;
    private const string Provider = "ExampleCmdb";

    /// <summary>The store, with <paramref name="onContext"/> run before the n-th context is handed out (1-based).</summary>
    private sealed class ContainerDal(MariaDbContainerFixture f, Func<int, Task>? onContext = null) : IDalService
    {
        private int _opened;

        public AuditableContext GetContext(bool withIdentity = true, bool bypassEntityScope = false)
        {
            var count = Interlocked.Increment(ref _opened);
            onContext?.Invoke(count).GetAwaiter().GetResult();
            return f.NewContext();
        }

        public EntityScope GetCurrentEntityScope() => EntityScope.Unrestricted;
    }

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private static EntityType Name() => new() { Type = "String", MaxSize = 250, Nullable = false, TokenWritable = true };

    private static IEntitiesService Configuration()
    {
        var entities = Substitute.For<IEntitiesService>();
        entities.GetEntitiesConfigurationAsync().Returns(new EntitiesConfiguration
        {
            Version = "2.12",
            Definitions =
            {
                ["organization"] = new EntityDefinition
                    { IsRoot = true, AllowedChildren = ["application"], Properties = { ["name"] = Name() } },
                ["application"] = new EntityDefinition
                    { IsRoot = false, AllowedChildren = [], TokenCreatable = true, Properties = { ["name"] = Name() } }
            }
        });
        return entities;
    }

    private SystemicEntitiesService Entities(Func<int, Task>? onContext = null) =>
        new(new ContainerDal(fixture, onContext), Configuration());

    private async Task SeedAsync(params string[] more)
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        await ExecAsync(
            "INSERT INTO `entities` (`Id`,`DefinitionName`,`DefinitionVersion`,`Created`,`Updated`,`CreatedBy`,`UpdatedBy`,`Status`,`Parent`) VALUES " +
            $"({Org},'organization','2.12','2026-01-01 00:00:00','2026-01-01 00:00:00',{Actor},{Actor},'active',NULL)," +
            $"({Portal},'application','2.12','2026-01-01 00:00:00','2026-01-01 00:00:00',{Actor},{Actor},'active',{Org})," +
            $"({Plain},'application','2.12','2026-01-01 00:00:00','2026-01-01 00:00:00',{Actor},{Actor},'active',{Org});");
        await ExecAsync("INSERT INTO `entities_properties` (`Type`,`Value`,`OldValue`,`Entity`,`Name`) VALUES " +
                        $"('name','Org A','',{Org},'name-{Org}'),('name','Portal','',{Portal},'name-{Portal}'),('name','Plain','',{Plain},'name-{Plain}');");
        foreach (var sql in more) await ExecAsync(sql);
    }

    private async Task ExecAsync(string sql)
    {
        await using var connection = new MySqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await MariaDbContainerFixture.ExecAsync(connection, sql);
    }

    private async Task<long> ScalarAsync(string sql)
    {
        await using var connection = new MySqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new MySqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    /// <summary>[R] Written, read back sorted, filtered, and the answered ETag is the next read's; a second equal write is a no-op.</summary>
    [Fact]
    public async Task TestTagsRoundTripAndARepeatedWriteIsANoOp()
    {
        await SeedAsync();
        var service = Entities();
        var before = await service.GetAsync(Portal);

        var tagged = await service.UpdateAsync(Actor, Portal, before.Etag, Json("""{"tags":["web","prod"]}"""));
        var read = await service.GetAsync(Portal);
        var audits = await ScalarAsync("SELECT COUNT(*) FROM `audit`");
        var again = await service.UpdateAsync(Actor, Portal, read.Etag, Json("""{"tags":["prod","web"]}"""));
        var page = await service.ListAsync(new SystemicEntityQuery(Tags: ["web", "prod"]));

        Assert.Equal(["prod", "web"], read.Summary.Tags);
        Assert.Equal(read.Etag, tagged.Etag);
        Assert.True(read.Summary.UpdatedAt > before.Summary.UpdatedAt, $"updatedAt stayed at {read.Summary.UpdatedAt:O}");
        Assert.Equal(read.Etag, again.Etag);
        Assert.Equal(audits, await ScalarAsync("SELECT COUNT(*) FROM `audit`"));
        Assert.Equal([Portal], page.Items.Select(i => i.Id));
        Assert.Equal(2, await ScalarAsync("SELECT COUNT(*) FROM `tags_taggees` WHERE `type` = 'entity' AND `id` > 0"));
        Assert.Equal(2, await ScalarAsync("SELECT COUNT(*) FROM `tags` WHERE `created_at` IS NOT NULL"));
    }

    /// <summary>
    /// [R] The shared table compares without regard to case or accents: a legacy <c>PCI</c> is the tag <c>pci</c>, reused and
    /// read as sent (no second row could exist), and found by the filter; a legacy <c>prõd</c> blocks <c>prod</c> with 409
    /// <c>tag_conflict</c> instead of a duplicate-key failure.
    /// </summary>
    [Fact]
    public async Task TestTheCollationReusesACaseVariantAndRefusesAnAccentVariant()
    {
        await SeedAsync("INSERT INTO `tags` (`tag`) VALUES ('PCI'), ('prõd');");
        var service = Entities();

        var tagged = await service.UpdateAsync(Actor, Portal, (await service.GetAsync(Portal)).Etag, Json("""{"tags":["pci"]}"""));
        var refused = await Assert.ThrowsAsync<SystemicRequestException>(async () =>
            await service.UpdateAsync(Actor, Plain, (await service.GetAsync(Plain)).Etag, Json("""{"tags":["prod"]}""")));
        var page = await service.ListAsync(new SystemicEntityQuery(Tags: ["pci"]));

        Assert.Equal(["pci"], tagged.Summary.Tags);
        Assert.Equal(2, await ScalarAsync("SELECT COUNT(*) FROM `tags`"));
        Assert.Equal((409, "tag_conflict"), (refused.Status, refused.Error));
        Assert.Equal(0, await ScalarAsync($"SELECT COUNT(*) FROM `tags_taggees` WHERE `taggee_id` = {Plain}"));
        Assert.Equal([Portal], page.Items.Select(i => i.Id));
    }

    /// <summary>
    /// [R] Two requests creating one new tag together: the row the other wrote first (here inserted just before this
    /// request's own insert) makes its insert fail on the unique index, and the second pass takes that row.
    /// </summary>
    [Fact]
    public async Task TestALostRaceForANewTagTakesTheWinnersRow()
    {
        await SeedAsync();
        // Context 1 reads and checks; context 2 is the first pass of the tag insert.
        var service = Entities(async opened =>
        {
            if (opened == 2) await ExecAsync("INSERT INTO `tags` (`tag`, `created_at`) VALUES ('racy', UTC_TIMESTAMP());");
        });

        var tagged = await service.UpdateAsync(Actor, Portal, (await Entities().GetAsync(Portal)).Etag, Json("""{"tags":["racy"]}"""));

        Assert.Equal(["racy"], tagged.Summary.Tags);
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM `tags` WHERE `tag` = 'racy'"));
    }

    /// <summary>[R] The cap reads the setting and the UTC window on MariaDB: one made 23 hours ago counts, one made 25 hours ago does not.</summary>
    [Fact]
    public async Task TestTheCapCountsTheLast24HoursOnMariaDb()
    {
        await SeedAsync(
            "UPDATE `settings` SET `value` = '2' WHERE `name` = 'systemic_api_max_new_tags_per_day';",
            "INSERT INTO `tags` (`tag`, `created_at`) VALUES ('recent', UTC_TIMESTAMP() - INTERVAL 23 HOUR), ('old', UTC_TIMESTAMP() - INTERVAL 25 HOUR);");
        var service = Entities();

        var refused = await Assert.ThrowsAsync<SystemicRequestException>(async () =>
            await service.UpdateAsync(Actor, Portal, (await service.GetAsync(Portal)).Etag, Json("""{"tags":["new-a","new-b"]}""")));
        var tagged = await service.UpdateAsync(Actor, Portal, (await service.GetAsync(Portal)).Etag, Json("""{"tags":["new-a","old"]}"""));

        Assert.Equal((409, "tag_quota_exceeded"), (refused.Status, refused.Error));
        Assert.Equal(["new-a", "old"], tagged.Summary.Tags);
    }

    /// <summary>[R] Version 141 keys the rows an install already held, keeps them, and seeds the cap without overwriting an operator's value.</summary>
    [Fact]
    public async Task TestTheUpgradeKeysExistingLinksAndKeepsAnOperatorsCap()
    {
        await fixture.InitializeNumberedSchemaAcrossAsync(141, async connection =>
        {
            await MariaDbContainerFixture.ExecAsync(connection,
                "INSERT INTO `tags` (`id`, `tag`) VALUES (1, 'legacy');" +
                "INSERT INTO `tags_taggees` (`tag_id`, `taggee_id`, `type`) VALUES (1, 5, 'risk'), (1, 6, NULL);" +
                "INSERT INTO `settings` (`name`, `value`) VALUES ('systemic_api_max_new_tags_per_day', '7');");
        });

        Assert.Equal(2, await ScalarAsync("SELECT COUNT(DISTINCT `id`) FROM `tags_taggees` WHERE `id` > 0"));
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM `tags` WHERE `created_at` IS NULL"));
        Assert.Equal(7, await ScalarAsync("SELECT `value` FROM `settings` WHERE `name` = 'systemic_api_max_new_tags_per_day'"));
    }

    /// <summary>[R] A host's environment and owner are written, read back, and the answered ETag is the next read's.</summary>
    [Fact]
    public async Task TestAHostsEnvironmentAndOwnerRoundTrip()
    {
        await SeedAsync();
        var hosts = new SystemicHostsService(new ContainerDal(fixture), Substitute.For<IHostsService>(),
            new ExternalIdentityLock(ExternalIdentityLock.DefaultTimeout));
        var body = Json($$"""{"hostName":"app01","ip":"192.0.2.10","entityId":{{Portal}},"environment":"Production","owner":"Platform team"}""");

        var (created, isNew) = await hosts.UpsertByExternalAsync(Provider, "srv-0001", null, null, body, false);
        var read = await hosts.GetAsync(created.Summary.Id, false);
        var (again, againNew) = await hosts.UpsertByExternalAsync(Provider, "srv-0001", read.Etag, null, body, false);

        Assert.True(isNew);
        Assert.False(againNew);
        Assert.Equal(("Production", "Platform team"), (read.Summary.Environment, read.Summary.Owner));
        Assert.Equal(read.Etag, created.Etag);
        Assert.Equal(read.Etag, again.Etag);
    }
}
