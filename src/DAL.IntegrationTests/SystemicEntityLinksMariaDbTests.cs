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
/// T686, T687 (S82 D4) on MariaDB: a link call by the actor that last changed the entity moves the stored
/// <c>updatedAt</c> and answers the tag its next read computes, and the namesake query translates to MariaDB SQL.
/// Invented data only. Needs Docker.
/// </summary>
[Collection("mariadb")]
[Trait("Category", "Integration")]
public class SystemicEntityLinksMariaDbTests(MariaDbContainerFixture fixture)
{
    private const int Actor = 9961, Org = 9962, UnitA = 9963, UnitB = 9964, Service = 9965, App = 9966,
        AnaA = 9967, AnaB = 9968;

    private sealed class ContainerDal(MariaDbContainerFixture f) : IDalService
    {
        public AuditableContext GetContext(bool withIdentity = true, bool bypassEntityScope = false) => f.NewContext();

        public EntityScope GetCurrentEntityScope() => EntityScope.Unrestricted;
    }

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private static EntityType Name() => new() { Type = "String", MaxSize = 250, Nullable = false };

    private static EntityType References(string target) =>
        new() { Type = $"Definition({target})", Multiple = true, Nullable = true };

    private static IEntitiesService Configuration()
    {
        var entities = Substitute.For<IEntitiesService>();
        entities.GetEntitiesConfigurationAsync().Returns(new EntitiesConfiguration
        {
            Version = "2.12",
            Definitions =
            {
                ["organization"] = new EntityDefinition
                {
                    IsRoot = true, AllowedChildren = ["organizationUnit", "itService", "application"],
                    Properties = { ["name"] = Name() }
                },
                ["organizationUnit"] = new EntityDefinition
                    { IsRoot = false, AllowedChildren = ["person"], Properties = { ["name"] = Name() } },
                ["person"] = new EntityDefinition
                    { IsRoot = false, AllowedChildren = [], Properties = { ["name"] = Name() } },
                ["itService"] = new EntityDefinition
                {
                    IsRoot = false, AllowedChildren = [],
                    Properties = { ["name"] = Name(), ["applications"] = References("application") }
                },
                ["application"] = new EntityDefinition
                {
                    IsRoot = false, AllowedChildren = [],
                    Properties = { ["name"] = Name(), ["responsible"] = References("person") }
                }
            }
        });
        return entities;
    }

    /// <summary>Every row was last changed by <see cref="Actor"/> long ago, so a link adds a row and changes none of the entity's.</summary>
    private async Task SeedAsync()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        await using var connection = new MySqlConnector.MySqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        string Row(int id, string type, int? parent) =>
            $"({id},'{type}','2.12','2026-01-01 00:00:00','2026-01-01 00:00:00',{Actor},{Actor},'active',{(parent?.ToString() ?? "NULL")})";
        await MariaDbContainerFixture.ExecAsync(connection,
            "INSERT INTO `entities` (`Id`,`DefinitionName`,`DefinitionVersion`,`Created`,`Updated`,`CreatedBy`,`UpdatedBy`,`Status`,`Parent`) VALUES " +
            string.Join(",", Row(Org, "organization", null), Row(UnitA, "organizationUnit", Org),
                Row(UnitB, "organizationUnit", Org), Row(Service, "itService", Org), Row(App, "application", Org),
                Row(AnaA, "person", UnitA), Row(AnaB, "person", UnitB)) + ";");
        string Name(int id, string value) => $"('name','{value}','',{id},'name-{id}')";
        await MariaDbContainerFixture.ExecAsync(connection,
            "INSERT INTO `entities_properties` (`Type`,`Value`,`OldValue`,`Entity`,`Name`) VALUES " +
            string.Join(",", Name(Org, "Org A"), Name(UnitA, "Unit A"), Name(UnitB, "Unit B"), Name(Service, "Service A"),
                Name(App, "Application A"), Name(AnaA, "Ana Example"), Name(AnaB, "ana  EXAMPLE")) + ";");
    }

    /// <summary>[R] A link and an unlink each move <c>updatedAt</c> and answer the tag the next read computes.</summary>
    [Fact]
    public async Task TestLinkingAndUnlinkingAnApplicationAnswerTheStoredEtag()
    {
        await SeedAsync();
        var service = new SystemicEntitiesService(new ContainerDal(fixture), Configuration());
        var before = await service.GetAsync(Service);

        var linked = await service.AddLinksAsync(Actor, Service, SystemicLinkKind.Applications, before.Etag,
            Json($$"""{"applicationIds":[{{App}}]}"""));
        var read = await service.GetAsync(Service);

        Assert.Equal(read.Etag, linked.Etag);
        Assert.NotEqual(before.Etag, linked.Etag);
        Assert.True(read.Summary.UpdatedAt > before.Summary.UpdatedAt,
            $"updatedAt stayed at {read.Summary.UpdatedAt:O} after a link");
        Assert.Contains(read.Properties, p => p is { Key: "applications", Value: "9966" });

        var unlinked = await service.RemoveLinksAsync(Actor, Service, SystemicLinkKind.Applications, linked.Etag,
            [App.ToString()]);
        var after = await service.GetAsync(Service);

        Assert.Equal(after.Etag, unlinked.Etag);
        Assert.DoesNotContain(after.Properties, p => p.Key == "applications");
    }

    /// <summary>[R] A responsible link on MariaDB: the namesake query runs, and both namesakes carry their unit's name.</summary>
    [Fact]
    public async Task TestAssigningNamesakesAnswersEachOnesUnitAndTheStoredEtag()
    {
        await SeedAsync();
        var service = new SystemicEntitiesService(new ContainerDal(fixture), Configuration());
        var before = await service.GetAsync(App);

        var assigned = await service.AddLinksAsync(Actor, App, SystemicLinkKind.Responsible, before.Etag,
            Json($$"""{"personIds":[{{AnaA}},{{AnaB}}]}"""));
        var read = await service.GetAsync(App);

        Assert.Equal(read.Etag, assigned.Etag);
        Assert.Equal("responsible", assigned.Links!.Property);
        Assert.Collection(assigned.Links.Items,
            item => Assert.Equal((AnaA, "Ana Example", "added", "Unit A"), (item.Id, item.Name, item.Status, item.HomonymHint)),
            item => Assert.Equal((AnaB, "ana  EXAMPLE", "added", "Unit B"), (item.Id, item.Name, item.Status, item.HomonymHint)));
    }
}
