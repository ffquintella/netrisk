using DAL.Auditing;
using DAL.Context;
using DAL.Entities;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Model.Entities;
using MySqlConnector;
using NSubstitute;
using ServerServices.Interfaces;
using ServerServices.Services;
using Xunit;

namespace DAL.IntegrationTests;

/// <summary>
/// S68 (T510, T511, T512) on a real MariaDB, where an entity's id is allocated on insert: the create rows of a new entity
/// and of its properties are re-keyed to the real ids after the save, so the entity's history starts with its creation;
/// a person's email reaches the history; one change set spans the request's saves; and a later save on the same context
/// still writes one create row and keys its update by the real id. Needs Docker.
/// </summary>
[Collection("mariadb")]
[Trait("Category", "Integration")]
public class EntityHistoryIntegrationTests(MariaDbContainerFixture fixture)
{
    private const int Org = 7200;

    private sealed class ContainerDal(MariaDbContainerFixture f) : IDalService
    {
        public AuditableContext GetContext(bool withIdentity = true, bool bypassEntityScope = false) => f.NewContext();

        public EntityScope GetCurrentEntityScope() => EntityScope.Unrestricted;
    }

    private IEntitiesService NewService() => new EntitiesService(Substitute.For<Serilog.ILogger>(), new ContainerDal(fixture));

    private async Task SeedAsync()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);

        await using var db = fixture.NewContext();
        db.Entities.Add(new Entity
        {
            Id = Org, DefinitionName = "organization", DefinitionVersion = "2.8", Status = "active", Created = DateTime.UtcNow,
            Updated = DateTime.UtcNow, CreatedBy = 1, UpdatedBy = 1
        });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task TestANewEntitysCreationIsKeyedByItsRealIdAndStartsItsHistory()
    {
        await SeedAsync();
        var service = NewService();

        Entity person;
        string changeSet;
        using (AuditCorrelation.Begin())
        {
            changeSet = AuditCorrelation.CurrentId!;
            person = service.CreateInstance(1, "person", Org);
            service.CreateProperty("person", ref person,
                new EntitiesPropertyDto { Type = "name", Name = "name", Value = "Ana Lima" });
            service.CreateProperty("person", ref person,
                new EntitiesPropertyDto { Type = "email", Name = "email", Value = "ana@example.invalid" });
        }

        Assert.True(person.Id > 0);
        var email = person.EntitiesProperties.Single(p => p.Type == "email");

        await using (var db = fixture.NewContext())
        {
            var created = await db.AuditLogs.AsNoTracking()
                .SingleAsync(a => a.EntityType == nameof(Entity) && a.Action == AuditLogAction.Create && a.EntityId == person.Id);
            Assert.Contains($"Id={person.Id}", created.NewValue);
            Assert.DoesNotContain(await db.AuditLogs.AsNoTracking().ToListAsync(), a => a.EntityId < 0);

            var emailRow = await db.AuditLogs.AsNoTracking()
                .SingleAsync(a => a.EntityType == nameof(EntitiesProperty) && a.EntityId == email.Id);
            Assert.Equal($"Entity={person.Id}; Id={email.Id}; Type=email; Value=ana@example.invalid", emailRow.NewValue);
        }

        var history = await service.GetHistoryAsync(person.Id, 200, isAdmin: true, []);
        Assert.Contains(history, h => h is { Action: "Create", Property: "" });
        Assert.Contains(history, h => h is { Action: "Create", Property: "email", NewValue: "ana@example.invalid" });
        Assert.All(history, h => Assert.Equal(changeSet, h.CorrelationId));
    }

    [Fact]
    public async Task TestALaterSaveOnTheSameContextKeepsOneCreateRowAndKeysItsUpdate()
    {
        await SeedAsync();

        int id;
        await using (var db = fixture.NewContext())
        {
            var unit = new Entity
            {
                DefinitionName = "organizationUnit", DefinitionVersion = "2.8", Status = "active", Parent = Org,
                Created = DateTime.UtcNow, Updated = DateTime.UtcNow, CreatedBy = 1, UpdatedBy = 1
            };
            db.Entities.Add(unit);
            await db.SaveChangesAsync();
            id = unit.Id;

            unit.Status = "inactive";
            await db.SaveChangesAsync();
        }

        await using var read = fixture.NewContext();
        var rows = await read.AuditLogs.AsNoTracking().Where(a => a.EntityType == nameof(Entity) && a.EntityId == id)
            .OrderBy(a => a.Id).ToListAsync();
        Assert.Equal(new[] { AuditLogAction.Create, AuditLogAction.Update }, rows.Select(r => r.Action));
        Assert.Equal((nameof(Entity.Status), "active", "inactive"), (rows[1].Field, rows[1].OldValue, rows[1].NewValue));
    }

    /// <summary>
    /// S68 (T519): a property saved in the same save as its new entity names a placeholder owner until the save; the
    /// fix-up gives its row the real property id, the real owner field and a dump of real ids, and the history finds it
    /// through <c>idx_audit_logs_entity_type_field</c>, which the numbered schema creates.
    /// </summary>
    [Fact]
    public async Task TestAPropertySavedWithItsNewEntityIsOwnedByTheRealIdAndSoughtByTheIndex()
    {
        await SeedAsync();

        int id, propertyId;
        await using (var db = fixture.NewContext())
        {
            var unit = new Entity
            {
                DefinitionName = "organizationUnit", DefinitionVersion = "2.8", Status = "active", Parent = Org,
                Created = DateTime.UtcNow, Updated = DateTime.UtcNow, CreatedBy = 1, UpdatedBy = 1
            };
            unit.EntitiesProperties.Add(new EntitiesProperty { Type = "name", Name = "name", Value = "Unit Z", OldValue = "" });
            db.Entities.Add(unit);
            await db.SaveChangesAsync();
            id = unit.Id;
            propertyId = unit.EntitiesProperties.Single().Id;
        }

        await using (var db = fixture.NewContext())
        {
            var row = await db.AuditLogs.AsNoTracking()
                .SingleAsync(a => a.EntityType == nameof(EntitiesProperty) && a.EntityId == propertyId);
            Assert.Equal(($"entity:{id}", $"Entity={id}; Id={propertyId}; Type=name; Value=Unit Z"), (row.Field, row.NewValue));
            Assert.DoesNotContain(await db.AuditLogs.AsNoTracking().ToListAsync(),
                a => a.EntityId < 0 || a.Field.StartsWith("entity:-"));
        }

        var history = await NewService().GetHistoryAsync(id, 200, isAdmin: true, []);
        Assert.Contains(history, h => h is { Action: "Create", Property: "name", NewValue: "Unit Z" });

        await using var conn = new MySqlConnection(fixture.ConnectionString);
        await conn.OpenAsync();
        await using (var columns = new MySqlCommand(
                         "SELECT GROUP_CONCAT(COLUMN_NAME ORDER BY SEQ_IN_INDEX) FROM information_schema.STATISTICS " +
                         "WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'audit_logs' " +
                         "AND INDEX_NAME = 'idx_audit_logs_entity_type_field'", conn))
            Assert.Equal("entity_type,field", await columns.ExecuteScalarAsync() as string);

        await using var explain = new MySqlCommand(
            $"EXPLAIN SELECT id FROM audit_logs WHERE entity_type = 'EntitiesProperty' AND field = 'entity:{id}'", conn);
        await using var reader = await explain.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Contains("idx_audit_logs_entity_type_field", reader["possible_keys"] as string ?? "");
    }
}
