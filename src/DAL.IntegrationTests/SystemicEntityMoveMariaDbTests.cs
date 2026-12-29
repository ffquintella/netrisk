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
/// T719 (S82 D10) on MariaDB at the target schema: a token's move stores the new parent, moves <c>updatedAt</c> (so
/// <c>updatedSince</c> finds the entity), answers the ETag its next read computes, records the parent before and after in
/// the <c>audit</c> trail, and updates the property that mirrors the parent; the same parent again writes nothing.
/// <c>updatedAt</c> belongs to the store (<c>ON UPDATE CURRENT_TIMESTAMP</c>), which is why this needs the real database.
/// Invented data only. Needs Docker.
/// </summary>
[Collection("mariadb")]
[Trait("Category", "Integration")]
public class SystemicEntityMoveMariaDbTests(MariaDbContainerFixture fixture)
{
    private const int Actor = 9971, Org = 9972, UnitA = 9973, UnitB = 9974, Service = 9975, OtherOrg = 9976;

    private sealed class ContainerDal(MariaDbContainerFixture f) : IDalService
    {
        public AuditableContext GetContext(bool withIdentity = true, bool bypassEntityScope = false) => f.NewContext();

        public EntityScope GetCurrentEntityScope() => EntityScope.Unrestricted;
    }

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private static EntityType Name() => new() { Type = "String", MaxSize = 250, Nullable = false, TokenWritable = true };

    private static IEntitiesService Configuration()
    {
        var entities = Substitute.For<IEntitiesService>();
        entities.GetEntitiesConfigurationAsync().Returns(new EntitiesConfiguration
        {
            Version = "2.13",
            Definitions =
            {
                ["organization"] = new EntityDefinition
                    { IsRoot = true, AllowedChildren = ["organizationUnit"], Properties = { ["name"] = Name() } },
                ["organizationUnit"] = new EntityDefinition
                {
                    IsRoot = false, AllowedChildren = ["itService"], TokenCreatable = true,
                    Properties =
                    {
                        ["name"] = Name(),
                        ["mainOrganization"] = new EntityType
                            { Type = "Definition(organization)", MaxSize = -1, DefaultValue = "Parent", DerivedFromParent = true }
                    }
                },
                ["itService"] = new EntityDefinition
                    { IsRoot = true, AllowedChildren = [], TokenCreatable = true, Properties = { ["name"] = Name() } }
            }
        });
        return entities;
    }

    private async Task<long> ScalarAsync(string sql)
    {
        await using var connection = new MySqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new MySqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private async Task SeedAsync()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        await using var connection = new MySqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        // Long ago, and by the same actor: only the parent will differ, so the stored updatedAt must move because of it.
        const string at = "'2026-01-01 00:00:00'";
        await MariaDbContainerFixture.ExecAsync(connection,
            "INSERT INTO `entities` (`Id`,`DefinitionName`,`DefinitionVersion`,`Created`,`Updated`,`CreatedBy`,`UpdatedBy`,`Status`,`Parent`) VALUES " +
            $"({Org},'organization','2.13',{at},{at},{Actor},{Actor},'active',NULL)," +
            $"({OtherOrg},'organization','2.13',{at},{at},{Actor},{Actor},'active',NULL)," +
            $"({UnitA},'organizationUnit','2.13',{at},{at},{Actor},{Actor},'active',{Org})," +
            $"({UnitB},'organizationUnit','2.13',{at},{at},{Actor},{Actor},'active',{Org})," +
            $"({Service},'itService','2.13',{at},{at},{Actor},{Actor},'active',{UnitA});");
        await MariaDbContainerFixture.ExecAsync(connection,
            "INSERT INTO `entities_properties` (`Type`,`Value`,`OldValue`,`Entity`,`Name`) VALUES " +
            $"('name','Org A','',{Org},'name-{Org}'),('name','Org B','',{OtherOrg},'name-{OtherOrg}')," +
            $"('name','Unit A','',{UnitA},'name-{UnitA}'),('mainOrganization','{Org}','',{UnitA},'mainOrganization-{UnitA}')," +
            $"('name','Unit B','',{UnitB},'name-{UnitB}'),('mainOrganization','{Org}','',{UnitB},'mainOrganization-{UnitB}')," +
            $"('name','Mail','',{Service},'name-{Service}');");
    }

    /// <summary>
    /// [R] A move stores the parent, moves <c>updatedAt</c>, answers the stored ETag (the next <c>PATCH</c> with it is
    /// accepted), is found by <c>updatedSince</c> and leaves an <c>audit</c> row naming the parent before and after. The same
    /// parent again is a no-op: the same ETag and no audit row.
    /// </summary>
    [Fact]
    public async Task TestAMoveMovesUpdatedAtAnswersTheStoredEtagAndAuditsTheParent()
    {
        await SeedAsync();
        var service = new SystemicEntitiesService(new ContainerDal(fixture), Configuration());
        var before = await service.GetAsync(Service);
        var audits = await ScalarAsync("SELECT COUNT(*) FROM `audit`");

        var moved = await service.UpdateAsync(Actor, Service, before.Etag, Json($$"""{"parentId":{{UnitB}}}"""), mayMove: true);
        var read = await service.GetAsync(Service);

        Assert.Equal((int?)UnitB, read.Summary.ParentId);
        Assert.Equal(read.Etag, moved.Etag);
        Assert.NotEqual(before.Etag, moved.Etag);
        Assert.True(read.Summary.UpdatedAt > before.Summary.UpdatedAt, $"updatedAt stayed at {read.Summary.UpdatedAt:O}");
        var since = await service.ListAsync(new SystemicEntityQuery(UpdatedSince: before.Summary.UpdatedAt.AddSeconds(1)));
        Assert.Contains(since.Items, e => e.Id == Service);
        Assert.Equal(UnitB, await ScalarAsync($"SELECT `Parent` FROM `entities` WHERE `Id` = {Service}"));
        Assert.Equal(1, await ScalarAsync(
            "SELECT COUNT(*) FROM `audit` WHERE `TableName` = 'Entity' AND `AffectedColumns` LIKE '%\"Parent\"%' " +
            $"AND `OldValues` LIKE '%\"Parent\":{UnitA}%' AND `NewValues` LIKE '%\"Parent\":{UnitB}%'"));
        var written = await ScalarAsync("SELECT COUNT(*) FROM `audit`");
        Assert.True(written > audits);

        var again = await service.UpdateAsync(Actor, Service, moved.Etag, Json($$"""{"parentId":{{UnitB}}}"""), mayMove: true);
        Assert.Equal(moved.Etag, again.Etag);
        Assert.Equal(written, await ScalarAsync("SELECT COUNT(*) FROM `audit`"));
    }

    /// <summary>[R] A unit moved to another organization stores that organization in the property that mirrors its parent.</summary>
    [Fact]
    public async Task TestAMovedUnitMirrorsItsNewParentInTheDerivedProperty()
    {
        await SeedAsync();
        var service = new SystemicEntitiesService(new ContainerDal(fixture), Configuration());
        var before = await service.GetAsync(UnitA);

        var moved = await service.UpdateAsync(Actor, UnitA, before.Etag, Json($$"""{"parentId":{{OtherOrg}}}"""), mayMove: true);

        Assert.Equal((int?)OtherOrg, moved.Summary.ParentId);
        Assert.Equal(OtherOrg, await ScalarAsync(
            $"SELECT CAST(`Value` AS SIGNED) FROM `entities_properties` WHERE `Entity` = {UnitA} AND `Type` = 'mainOrganization'"));
        Assert.Equal(UnitA, await ScalarAsync($"SELECT `Parent` FROM `entities` WHERE `Id` = {Service}"));
        Assert.Equal((await service.GetAsync(UnitA)).Etag, moved.Etag);
    }
}
