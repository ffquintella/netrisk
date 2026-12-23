using System.Text.Json;
using DAL.Context;
using Model.Entities;
using NSubstitute;
using ServerServices.Interfaces;
using ServerServices.Services;
using ServerServices.Systemic;
using Xunit;

namespace DAL.IntegrationTests;

/// <summary>
/// T594 (S77 D6) on MariaDB: the ETag a <c>/Systemic/v1</c> write answers with is the one its next read computes, since the
/// caller's next write sends it as <c>If-Match</c>. Seen wrong against a running API: a created host answered with its
/// in-memory registration date, and an entity patched again by the same actor with an <c>updatedAt</c> never stored (the
/// row did not change, so <c>ON UPDATE CURRENT_TIMESTAMP</c> did not fire and <c>updatedSince</c> missed it). Needs Docker.
/// </summary>
[Collection("mariadb")]
[Trait("Category", "Integration")]
public class SystemicWriteRoundTripMariaDbTests(MariaDbContainerFixture fixture)
{
    private const int Actor = 9951, Org = 9952, App = 9953;

    private sealed class ContainerDal(MariaDbContainerFixture f) : IDalService
    {
        public AuditableContext GetContext(bool withIdentity = true, bool bypassEntityScope = false) => f.NewContext();

        public EntityScope GetCurrentEntityScope() => EntityScope.Unrestricted;
    }

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    // T684: a token writes a property only when the configuration declares it tokenWritable, as the shipped one does.
    private static EntityType Text(bool nullable) =>
        new() { Type = "String", MaxSize = 250, Nullable = nullable, TokenWritable = true };

    private static IEntitiesService Configuration()
    {
        var entities = Substitute.For<IEntitiesService>();
        entities.GetEntitiesConfigurationAsync().Returns(new EntitiesConfiguration
        {
            Version = "2.10",
            Definitions =
            {
                ["organization"] = new EntityDefinition
                    { IsRoot = true, AllowedChildren = ["application"], Properties = { ["name"] = Text(false) } },
                ["application"] = new EntityDefinition
                {
                    IsRoot = false, AllowedChildren = [],
                    Properties = { ["name"] = Text(false), ["technology"] = Text(true) }
                }
            }
        });
        return entities;
    }

    /// <summary>[R] The tag of a created host is the tag of its next read, so the caller's first patch is not refused.</summary>
    [Fact]
    public async Task TestACreatedHostAnswersTheEtagItsNextReadComputes()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        var service = new SystemicHostsService(new ContainerDal(fixture), Substitute.For<IHostsService>());

        var created = await service.CreateAsync(Json("""{"hostName":"rt01","ip":"192.0.2.70"}"""), includeFindings: false);
        var read = await service.GetAsync(created.Summary.Id, includeFindings: false);

        Assert.Equal(read.Etag, created.Etag);
        Assert.Equal(read.Summary.RegistrationDate, created.Summary.RegistrationDate);

        var patched = await service.UpdateAsync(created.Summary.Id, created.Etag, Json("""{"os":"Linux"}"""), false);
        Assert.Equal("Linux", patched.Summary.Os);
    }

    /// <summary>
    /// [R] An entity patched by the actor that last changed it: the stored <c>updatedAt</c> moves, so <c>updatedSince</c>
    /// finds it, and the tag answered is the stored one, so the same caller's next patch with it is not refused.
    /// </summary>
    [Fact]
    public async Task TestAnEntityPatchedAgainByTheSameActorMovesUpdatedAtAndAnswersTheStoredEtag()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        await using (var connection = new MySqlConnector.MySqlConnection(fixture.ConnectionString))
        {
            await connection.OpenAsync();
            // The last change was the same actor's, long ago: a patch now changes no column of the entity row itself.
            await MariaDbContainerFixture.ExecAsync(connection,
                "INSERT INTO `entities` (`Id`,`DefinitionName`,`DefinitionVersion`,`Created`,`Updated`,`CreatedBy`,`UpdatedBy`,`Status`,`Parent`) VALUES " +
                $"({Org},'organization','2.10','2026-01-01 00:00:00','2026-01-01 00:00:00',{Actor},{Actor},'active',NULL)," +
                $"({App},'application','2.10','2026-01-01 00:00:00','2026-01-01 00:00:00',{Actor},{Actor},'active',{Org});");
            await MariaDbContainerFixture.ExecAsync(connection,
                "INSERT INTO `entities_properties` (`Type`,`Value`,`OldValue`,`Entity`,`Name`) VALUES " +
                $"('name','Org A','',{Org},'name-{Org}'),('name','Application A','',{App},'name-{App}');");
        }

        var service = new SystemicEntitiesService(new ContainerDal(fixture), Configuration());
        var before = await service.GetAsync(App);

        var patched = await service.UpdateAsync(Actor, App, before.Etag, Json("""{"technology":"Invented stack"}"""));
        var read = await service.GetAsync(App);

        Assert.Equal(read.Etag, patched.Etag);
        Assert.True(read.Summary.UpdatedAt > before.Summary.UpdatedAt,
            $"updatedAt stayed at {read.Summary.UpdatedAt:O} after a change");
        var since = await service.ListAsync(new SystemicEntityQuery(UpdatedSince: before.Summary.UpdatedAt.AddSeconds(1)));
        Assert.Contains(since.Items, e => e.Id == App);

        var again = await service.UpdateAsync(Actor, App, patched.Etag, Json("""{"technology":"Invented stack 2"}"""));
        Assert.Contains(again.Properties, p => p is { Key: "technology", Value: "Invented stack 2" });
    }
}
