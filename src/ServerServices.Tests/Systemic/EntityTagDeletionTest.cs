using System;
using System.Linq;
using DAL.Entities;
using JetBrains.Annotations;
using ServerServices.Interfaces;
using ServerServices.Services;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Systemic;

/// <summary>
/// T689 (S82 D6): deleting an entity drops its tag links in the same audited save, so an entity id never carries a
/// deleted entity's tags. The shared tag rows stay, and so does every link of another entity or another module's type.
/// Invented data.
/// </summary>
[TestSubject(typeof(EntitiesService))]
public class EntityTagDeletionTest : InMemoryServiceTestBase
{
    private const int Org = 1, Doomed = 2, Kept = 3, Prod = 11, Web = 12;

    public EntityTagDeletionTest()
    {
        Seed(ctx =>
        {
            foreach (var (id, parent, type) in new[] { (Org, (int?)null, "organization"), (Doomed, Org, "application"), (Kept, Org, "application") })
                ctx.Entities.Add(new Entity
                {
                    Id = id, Parent = parent, DefinitionName = type, DefinitionVersion = "2.12", Status = "active",
                    Created = DateTime.UtcNow, Updated = DateTime.UtcNow
                });
            ctx.Tags.AddRange(new Tag { Id = Prod, Tag1 = "prod" }, new Tag { Id = Web, Tag1 = "web" });
            ctx.TagsTaggees.AddRange(
                new TagsTaggee { TagId = Prod, TaggeeId = Doomed, Type = TagsTaggee.EntityTaggee },
                new TagsTaggee { TagId = Web, TaggeeId = Doomed, Type = TagsTaggee.EntityTaggee },
                new TagsTaggee { TagId = Prod, TaggeeId = Kept, Type = TagsTaggee.EntityTaggee },
                new TagsTaggee { TagId = Web, TaggeeId = Doomed, Type = "risk" });
        });
    }

    [Fact]
    public void TestDeletingAnEntityDropsOnlyItsOwnTagLinks()
    {
        GetService<IEntitiesService>().DeleteEntity(Doomed);

        using var ctx = OpenContext();
        Assert.Equal([(Prod, Kept, TagsTaggee.EntityTaggee), (Web, Doomed, "risk")],
            ctx.TagsTaggees.AsEnumerable().Select(l => (l.TagId, l.TaggeeId, l.Type)).OrderBy(l => l.Type).ToList());
        Assert.Equal(2, ctx.Tags.Count());
    }
}
