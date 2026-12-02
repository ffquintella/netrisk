using DAL.Context;
using DAL.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace DAL.IntegrationTests;

/// <summary>
/// T7 (connector spec S6 §2): the EF model of the generic connection store — Track 6 names, column types, the two delete
/// behaviours and the unique indexes — checked without a database, so it runs in the fast suite like
/// <see cref="SchemaConsistencyTests"/>. The shipped DDL itself is <see cref="IntegrationConnectionStoreSchemaTests"/>.
/// </summary>
public class IntegrationConnectionStoreModelTests
{
    private static IModel Model()
    {
        var options = new DbContextOptionsBuilder<NRDbContext>()
            .UseMySql("server=unused;database=netrisk;user=x;password=y", ServerVersion.Parse("10.11.0-mariadb"))
            .Options;
        using var context = new NRDbContext(options);
        return context.Model;
    }

    private static string Columns(IEntityType type) => string.Join(",", type.GetProperties()
        .OrderBy(p => p.GetColumnName(), StringComparer.Ordinal)
        .Select(p => $"{p.GetColumnName()}:{p.GetColumnType()}:{(p.IsNullable ? "null" : "not null")}"));

    [Fact]
    public void TestTheConnectionTableFollowsTheConventions()
    {
        var type = Model().FindEntityType(typeof(IntegrationConnection))!;

        Assert.Equal("integration_connections", type.GetTableName());
        Assert.Equal(
            "adopted_from_id:int(11):null,config_version:int(11):not null,created_at:datetime:not null," +
            "cursors:text:not null,enabled:tinyint(1):not null,entity_id:int(11):null,id:int(11):not null," +
            "kind:varchar(64):not null,last_sync_at:datetime:null,last_sync_error:text:null,last_sync_status:int(11):null," +
            "name:varchar(120):not null,next_due_at:datetime:null,plugin_name:varchar(100):not null,settings:text:not null," +
            "sync_interval_hours:int(11):not null,updated_at:datetime:null",
            Columns(type));

        // No store default: the service writes every one of these explicitly (S6 §3, §4).
        foreach (var name in new[] { "config_version", "settings", "cursors" })
        {
            var property = type.GetProperties().Single(p => p.GetColumnName() == name);
            Assert.Null(property.GetDefaultValueSql());
            Assert.Null(property.FindAnnotation(RelationalAnnotationNames.DefaultValue));
        }

        Assert.Empty(type.GetDeclaredQueryFilters());
    }

    [Fact]
    public void TestTheSecretTableFollowsTheConventions()
    {
        var type = Model().FindEntityType(typeof(IntegrationConnectionSecret))!;

        Assert.Equal("integration_connection_secrets", type.GetTableName());
        Assert.Equal(
            "connection_id:int(11):not null,created_at:datetime:not null,encrypted_value:text:not null," +
            "field_key:varchar(64):not null,id:int(11):not null,updated_at:datetime:null",
            Columns(type));
        Assert.Empty(type.GetDeclaredQueryFilters());
    }

    [Fact]
    public void TestTheForeignKeysAreNamedAndDeleteAsSpecified()
    {
        var model = Model();

        var entity = model.FindEntityType(typeof(IntegrationConnection))!.GetForeignKeys().Single();
        Assert.Equal((typeof(Entity), "fk_integration_connections_entity_id", DeleteBehavior.SetNull),
            (entity.PrincipalEntityType.ClrType, entity.GetConstraintName(), entity.DeleteBehavior));

        var connection = model.FindEntityType(typeof(IntegrationConnectionSecret))!.GetForeignKeys().Single();
        Assert.Equal((typeof(IntegrationConnection), "fk_integration_connection_secrets_connection_id", DeleteBehavior.Cascade),
            (connection.PrincipalEntityType.ClrType, connection.GetConstraintName(), connection.DeleteBehavior));
    }

    [Fact]
    public void TestTheIndexesAreNamedAndUniqueWhereSpecified()
    {
        var model = Model();

        static string Indexes(IEntityType type) => string.Join(";", type.GetIndexes()
            .OrderBy(i => i.GetDatabaseName(), StringComparer.Ordinal)
            .Select(i => $"{i.GetDatabaseName()}({string.Join(",", i.Properties.Cast<IProperty>().Select(p => p.GetColumnName()))})" +
                         (i.IsUnique ? " unique" : "")));

        Assert.Equal(
            "idx_integration_connections_entity_id(entity_id);" +
            "uq_integration_connections_adopted_from_id(adopted_from_id) unique;" +
            "uq_integration_connections_kind_name(kind,name) unique",
            Indexes(model.FindEntityType(typeof(IntegrationConnection))!));

        // The unique key leads with connection_id, so it also serves the foreign key: no separate index exists.
        Assert.Equal("uq_integration_connection_secrets_connection_field(connection_id,field_key) unique",
            Indexes(model.FindEntityType(typeof(IntegrationConnectionSecret))!));
    }
}
