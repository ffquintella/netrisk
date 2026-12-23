using DAL.Context;
using DAL.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace DAL.IntegrationTests;

/// <summary>
/// T581 (S77 D7): the EF model of the delegated-token columns and <c>api_token_permissions</c> — Track 6 names, column
/// types, no EF default on the two flags, and the delete behaviours — checked without a database, like
/// <see cref="IntegrationConnectionStoreModelTests"/>. The shipped DDL is <c>ConsoleClient.Tests/DB/ApiTokenDelegationSchemaTest</c>.
/// </summary>
public class ApiTokenDelegationModelTest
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
    public void TestTheNewApiTokenColumnsFollowTheConventions()
    {
        var type = Model().FindEntityType(typeof(ApiToken))!;

        Assert.Equal("api_tokens", type.GetTableName());
        Assert.Equal(
            "allowed_networks:varchar(1024):null," + // T596, database version 142
            "created_at:datetime:not null,created_by_id:int(11):null,entity_id:int(11):null,expires_at:datetime:null," +
            "id:int(11):not null,inherits_user_permissions:tinyint(1):not null,is_entity_bound:tinyint(1):not null," +
            "key_id:varchar(64):not null,last_used_at:datetime:null,last_used_ip:varchar(45):null,name:varchar(255):not null," +
            "rate_limit_per_minute:int(11):null,replaces_token_id:int(11):null,revocation_reason:int(11):null," +
            "revoked_at:datetime:null,revoked_by_id:int(11):null,scopes:varchar(512):not null," +
            "secret_hash:varchar(255):not null,user_id:int(11):not null",
            Columns(type));

        // An EF default of true on a bool would make EF omit an explicit false, so a delegated token would be written
        // as a legacy one. The column default lives in the DDL only.
        foreach (var name in new[] { "inherits_user_permissions", "is_entity_bound" })
        {
            var property = type.GetProperties().Single(p => p.GetColumnName() == name);
            Assert.Null(property.FindAnnotation(RelationalAnnotationNames.DefaultValue));
            Assert.Null(property.GetDefaultValueSql());
        }

        var replaces = type.GetForeignKeys().Single(f => f.Properties.Single().Name == nameof(ApiToken.ReplacesTokenId));
        Assert.Equal("fk_api_tokens_replaces_token_id", replaces.GetConstraintName());
        Assert.Equal(DeleteBehavior.SetNull, replaces.DeleteBehavior);
        // T590 review: one successor per token (two racing rotations issue one), and every update of a row is conditional
        // on its revoked_at, so a revocation that won a race is never overwritten.
        var successor = type.GetIndexes().Single(i => i.Properties.Single().Name == nameof(ApiToken.ReplacesTokenId));
        Assert.Equal("uq_api_tokens_replaces_token_id", successor.GetDatabaseName());
        Assert.True(successor.IsUnique);
        Assert.True(type.FindProperty(nameof(ApiToken.RevokedAt))!.IsConcurrencyToken);

        // G5: the binding's foreign key still nulls the id; is_entity_bound is what fails closed.
        var entity = type.GetForeignKeys().Single(f => f.Properties.Single().Name == nameof(ApiToken.EntityId));
        Assert.Equal(DeleteBehavior.SetNull, entity.DeleteBehavior);
    }

    [Fact]
    public void TestThePermissionTableFollowsTheConventionsAndCascades()
    {
        var type = Model().FindEntityType(typeof(ApiTokenPermission))!;

        Assert.Equal("api_token_permissions", type.GetTableName());
        Assert.Equal(
            "api_token_id:int(11):not null,created_at:datetime:not null,id:int(11):not null,permission_id:int(11):not null",
            Columns(type));

        var unique = type.GetIndexes().Single(i => i.IsUnique);
        Assert.Equal("uq_api_token_permissions_api_token_id_permission_id", unique.GetDatabaseName());
        Assert.Equal(["ApiTokenId", "PermissionId"], unique.Properties.Select(p => p.Name));
        Assert.Contains(type.GetIndexes(), i => i.GetDatabaseName() == "idx_api_token_permissions_permission_id");

        foreach (var (property, constraint) in new[]
                 {
                     (nameof(ApiTokenPermission.ApiTokenId), "fk_api_token_permissions_api_token_id"),
                     (nameof(ApiTokenPermission.PermissionId), "fk_api_token_permissions_permission_id")
                 })
        {
            var key = type.GetForeignKeys().Single(f => f.Properties.Single().Name == property);
            Assert.Equal(constraint, key.GetConstraintName());
            Assert.Equal(DeleteBehavior.Cascade, key.DeleteBehavior);
        }
    }

    [Fact]
    public void TestTheRevocationReasonIsStoredAsItsExplicitInt()
    {
        var property = Model().FindEntityType(typeof(ApiToken))!.FindProperty(nameof(ApiToken.RevocationReason))!;

        // HasConversion<int?>() records the provider type; the mapping's converter is what turns the enum into it.
        var provider = property.GetProviderClrType();
        Assert.NotNull(provider);
        Assert.Equal(typeof(int), Nullable.GetUnderlyingType(provider!) ?? provider);
        Assert.NotNull(property.GetTypeMapping().Converter);
        Assert.True(property.IsNullable);
    }
}
