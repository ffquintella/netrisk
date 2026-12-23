using System.Text;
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
/// T692 (S82 D3, N5) on MariaDB at the target schema, over the shipped entity configuration: an application's descriptive
/// properties at their limits (a 4000-character description, two 2000-character URLs) are stored and read back exactly, and
/// the same upsert sent again writes nothing — one entity, the same ETag, no audit row. Invented data only. Needs Docker.
/// </summary>
[Collection("mariadb")]
[Trait("Category", "Integration")]
public class SystemicApplicationDescriptiveFieldsMariaDbTests(MariaDbContainerFixture fixture)
{
    private const int Actor = 9971, Org = 9972;

    private sealed class ContainerDal(MariaDbContainerFixture f) : IDalService
    {
        public AuditableContext GetContext(bool withIdentity = true, bool bypassEntityScope = false) => f.NewContext();

        public EntityScope GetCurrentEntityScope() => EntityScope.Unrestricted;
    }

    /// <summary>The configuration the API ships (copied next to the test binary), through the loader and its guard.</summary>
    private static IEntitiesService ShippedConfiguration()
    {
        var configuration = EntitiesService.ParseConfiguration(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "EntitiesConfiguration.yaml")));
        var entities = Substitute.For<IEntitiesService>();
        entities.GetEntitiesConfigurationAsync().Returns(configuration);
        return entities;
    }

    private async Task<string?> TextAsync(string sql)
    {
        await using var connection = new MySqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new MySqlCommand(sql, connection);
        return (await command.ExecuteScalarAsync())?.ToString();
    }

    private static string UrlOfLength(string site, int length)
    {
        var path = new StringBuilder();
        while (site.Length + path.Length < length) path.Append("abcdefgh/");
        return (site + path)[..length];
    }

    [Fact]
    public async Task TestTheDescriptivePropertiesAtTheirLimitsRoundTripAndAnEqualUpsertWritesNothing()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        await using (var connection = new MySqlConnection(fixture.ConnectionString))
        {
            await connection.OpenAsync();
            await MariaDbContainerFixture.ExecAsync(connection,
                "INSERT INTO `entities` (`Id`,`DefinitionName`,`DefinitionVersion`,`Created`,`Updated`,`CreatedBy`,`UpdatedBy`,`Status`,`Parent`) VALUES " +
                $"({Org},'organization','2.12','2026-01-01 00:00:00','2026-01-01 00:00:00',{Actor},{Actor},'active',NULL);");
            await MariaDbContainerFixture.ExecAsync(connection,
                $"INSERT INTO `entities_properties` (`Type`,`Value`,`OldValue`,`Entity`,`Name`) VALUES ('name','Org A','',{Org},'name-{Org}');");
        }

        var description = "Line one\n" + new string('d', 3991);
        var url = UrlOfLength("https://ledger.example.com/", 2000);
        var repository = UrlOfLength("https://git.example.com/", 2000);
        var body = JsonSerializer.SerializeToElement(new Dictionary<string, object>
        {
            ["type"] = "application", ["parentId"] = Org, ["name"] = "Ledger", ["description"] = description, ["url"] = url,
            ["repository"] = repository, ["version"] = "2.4.1", ["origin"] = "Supplier A", ["cloud"] = "Region A",
            ["usesAI"] = true
        });
        var service = new SystemicEntitiesService(new ContainerDal(fixture), ShippedConfiguration());

        var first = await service.UpsertByExternalAsync(Actor, "ExampleCmdb", "app-0100", null, null, body);
        var audits = await TextAsync("SELECT COUNT(*) FROM `audit`");
        var second = await service.UpsertByExternalAsync(Actor, "ExampleCmdb", "app-0100", first.Detail.Etag, null, body);
        var read = await service.GetAsync(first.Detail.Summary.Id);
        var id = first.Detail.Summary.Id;

        Assert.True(first.Created);
        Assert.False(second.Created);
        Assert.Equal((first.Detail.Etag, first.Detail.Etag), (second.Detail.Etag, read.Etag));
        Assert.Equal(audits, await TextAsync("SELECT COUNT(*) FROM `audit`"));
        Assert.Equal(description, await TextAsync($"SELECT `Value` FROM `entities_properties` WHERE `Entity` = {id} AND `Type` = 'description'"));
        Assert.Equal(url, await TextAsync($"SELECT `Value` FROM `entities_properties` WHERE `Entity` = {id} AND `Type` = 'url'"));
        Assert.Equal(repository, await TextAsync($"SELECT `Value` FROM `entities_properties` WHERE `Entity` = {id} AND `Type` = 'repository'"));
        Assert.Equal("true", await TextAsync($"SELECT `Value` FROM `entities_properties` WHERE `Entity` = {id} AND `Type` = 'usesAI'"));
        Assert.Equal(
            [
                ("cloud", "Region A"), ("description", description), ("name", "Ledger"), ("origin", "Supplier A"),
                ("repository", repository), ("url", url), ("usesAI", "true"), ("version", "2.4.1")
            ],
            read.Properties.Select(p => (p.Key, p.Value)));
    }
}
