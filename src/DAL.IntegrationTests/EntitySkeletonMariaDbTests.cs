using DAL.Context;
using DAL.Entities;
using DAL.Enums;
using Model.Entities;
using MySqlConnector;
using NSubstitute;
using ServerServices.Interfaces;
using ServerServices.Services;
using Xunit;

namespace DAL.IntegrationTests;

/// <summary>
/// T674 (S81) on a real MariaDB at the target schema: the skeleton's reads run inside its one repeatable-read transaction and
/// under the retrying execution strategy, a property only the collation matches is not carried, and a closure brings its
/// ancestors and the level it points at. Needs Docker.
/// </summary>
[Collection("mariadb")]
[Trait("Category", "Integration")]
public class EntitySkeletonMariaDbTests(MariaDbContainerFixture fixture)
{
    private const int Org = 8100, Unit = 8101, Data = 8102, Level = 8103, Other = 8104;

    private sealed class ContainerDal(MariaDbContainerFixture f) : IDalService
    {
        public AuditableContext GetContext(bool withIdentity = true, bool bypassEntityScope = false) => f.NewContext();

        public EntityScope GetCurrentEntityScope() => EntityScope.Unrestricted;
    }

    private async Task<EntitySkeletonDto> ReadAsync(EntitySkeletonQuery query, bool catalogue) =>
        await new EntitiesService(Substitute.For<Serilog.ILogger>(), new ContainerDal(fixture))
            .GetSkeletonAsync(query, catalogue, TestContext.Current.CancellationToken);

    private async Task SeedAsync()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);

        await using var conn = new MySqlConnection(fixture.ConnectionString);
        await conn.OpenAsync();
        await MariaDbContainerFixture.ExecAsync(conn, $@"
            INSERT INTO entities (Id, DefinitionName, DefinitionVersion, Created, Updated, CreatedBy, UpdatedBy, Status, Parent) VALUES
              ({Org},'organization','2.7',NOW(),NOW(),1,1,'active',NULL),
              ({Unit},'organizationUnit','2.7',NOW(),NOW(),1,1,'active',{Org}),
              ({Data},'organizationData','2.7',NOW(),NOW(),1,1,'active',{Unit}),
              ({Level},'securityClassificationLevel','2.7',NOW(),NOW(),1,1,'active',NULL),
              ({Other},'application','2.7',NOW(),NOW(),1,1,'active',{Org});
            INSERT INTO entities_properties (Type, Value, OldValue, Entity, Name) VALUES
              ('name','Unit','',{Unit},'name-{Unit}'),
              ('securityClassification','{Level}','',{Unit},'securityClassification-{Unit}'),
              ('SECURITYCLASSIFICATION','{Level}','',{Other},'securityClassification-{Other}'),
              ('sensitive','true','',{Level},'sensitive-{Level}');");

        await using var db = fixture.NewContext();
        db.DataCatalogueEntries.Add(new DataCatalogueEntry { EntityId = Data, PersonalData = PersonalDataCategory.Personal, InvolvesMinors = true });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task TestTheCompleteMapIsReadInOneTransactionWithoutWhatOnlyTheCollationMatches()
    {
        await SeedAsync();

        var skeleton = await ReadAsync(EntitySkeletonQuery.Complete(EntitySkeletonFields.Summary), catalogue: true);

        Assert.Null(skeleton.Answerable);
        var rows = skeleton.Rows.ToDictionary(r => r.Id);
        Assert.Equal((Unit, (int?)Org, "Unit", "active"), (rows[Unit].Id, rows[Unit].ParentId, rows[Unit].Name, rows[Unit].Status));
        Assert.Equal([Level.ToString()], rows[Unit].Classification);
        Assert.Null(rows[Other].Classification); // MariaDB matched it; the classifier reads the exact name and never saw it
        Assert.Equal(["true"], rows[Level].Sensitive);
        Assert.True(rows[Data].Catalogue is { Catalogued: true, PersonalData: PersonalDataCategory.Personal, InvolvesMinors: true });
    }

    [Fact]
    public async Task TestAClosureBringsTheAncestorsAndTheLevelAndNothingElse()
    {
        await SeedAsync();

        var skeleton = await ReadAsync(
            EntitySkeletonQuery.Closure([Data], children: false, EntitySkeletonFields.Classification), catalogue: false);

        Assert.Equal([Org, Unit, Data], skeleton.Answerable);
        Assert.Equal([Org, Unit, Data, Level], skeleton.Rows.Select(r => r.Id));
        Assert.All(skeleton.Rows, r => Assert.Null(r.Name));
        Assert.All(skeleton.Rows, r => Assert.Null(r.Catalogue));
    }
}
