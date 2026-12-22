using DAL.Context;
using Model.Systemic;
using NSubstitute;
using ServerServices.Interfaces;
using ServerServices.Services;
using ServerServices.Systemic;
using Xunit;

namespace DAL.IntegrationTests;

/// <summary>
/// T588 review on MariaDB: the list's <c>q</c> on the shown name, the shown-name projection and <c>sort=name</c> translate
/// to SQL and behave as <c>API.Tests/SystemicEntitiesControllerTest</c> pins them on the in-memory provider (where the
/// regression tests were seen failing): a withheld name matches nothing and sorts as none, and a parent outside the scope
/// is an empty page. Checks the translation and the store's collation, not new behaviour. Needs Docker.
/// </summary>
[Collection("mariadb")]
[Trait("Category", "Integration")]
public class SystemicEntityListMariaDbTests(MariaDbContainerFixture fixture)
{
    private const int Actor = 9961, Org = 9962, Portal = 9963, Billing = 9964, Hidden = 9965, HiddenToo = 9966;

    private sealed class ScopedDal(MariaDbContainerFixture f, EntityScope scope) : IDalService
    {
        public AuditableContext GetContext(bool withIdentity = true, bool bypassEntityScope = false) => f.NewContext();

        public EntityScope GetCurrentEntityScope() => scope;
    }

    [Fact]
    public async Task TestTheListNeitherMatchesNorSortsByAWithheldNameAndHidesAnOutOfScopeParent()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        await using (var connection = new MySqlConnector.MySqlConnection(fixture.ConnectionString))
        {
            await connection.OpenAsync();
            await MariaDbContainerFixture.ExecAsync(connection,
                "INSERT INTO `entities` (`Id`,`DefinitionName`,`DefinitionVersion`,`Created`,`Updated`,`CreatedBy`,`UpdatedBy`,`Status`,`Parent`) VALUES " +
                $"({Org},'organization','2.10',NOW(),NOW(),{Actor},{Actor},'active',NULL)," +
                $"({Portal},'application','2.10',NOW(),NOW(),{Actor},{Actor},'active',{Org})," +
                $"({Billing},'application','2.10',NOW(),NOW(),{Actor},{Actor},'active',{Org})," +
                $"({Hidden},'application','2.10',NOW(),NOW(),{Actor},{Actor},'active',{Org})," +
                $"({HiddenToo},'application','2.10',NOW(),NOW(),{Actor},{Actor},'active',{Org});");
            await MariaDbContainerFixture.ExecAsync(connection,
                "INSERT INTO `entities_properties` (`Type`,`Value`,`OldValue`,`Entity`,`Name`) VALUES " +
                $"('name','Organization A','',{Org},'name-{Org}'),('name','Portal','',{Portal},'name-{Portal}')," +
                $"('name','billing','',{Billing},'name-{Billing}'),('name','password=zzzzvalue1','',{Hidden},'name-{Hidden}')," +
                $"('name','password=aaaavalue1','',{HiddenToo},'name-{HiddenToo}');");
        }

        var service = new SystemicEntitiesService(
            new ScopedDal(fixture, EntityScope.ForEntities([Portal, Billing, Hidden, HiddenToo])),
            Substitute.For<IEntitiesService>());

        var probe = await service.ListAsync(new SystemicEntityQuery(Q: "zzzz"));
        var shown = await service.ListAsync(new SystemicEntityQuery(Q: "PORT"));
        var sorted = await service.ListAsync(new SystemicEntityQuery(Sort: "name"));
        var foreign = await service.ListAsync(new SystemicEntityQuery(ParentId: Org));
        var missing = await service.ListAsync(new SystemicEntityQuery(ParentId: 999999));

        Assert.Equal((0, 0), (probe.Items.Count, probe.Total));
        Assert.Equal([Portal], shown.Items.Select(i => i.Id));
        Assert.Equal([Hidden, HiddenToo, Billing, Portal], sorted.Items.Select(i => i.Id));
        Assert.Equal(4, sorted.Total);
        Assert.Empty(foreign.Items);
        Assert.Equal(missing, foreign with { Items = missing.Items });
    }
}
