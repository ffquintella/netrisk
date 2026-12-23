using System;
using System.Collections.Generic;
using System.Security.Claims;
using DAL.Context;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using ServerServices.Services;
using Xunit;

namespace API.Tests.Security;

/// <summary>
/// T694: <see cref="IDalService.GetCurrentEntityScopeUncached"/> on the production <see cref="DalService"/> (only the
/// provider is in-memory). An entity saved while the host's tree cache still holds the tree from before it — another
/// API process, or the instant between a commit and its invalidation — is missing from the cached scope; the uncached
/// one sees it, and still grants nothing outside the claimed subtree. Ids are invented: organization 1 holds unit 2;
/// organization 5 is outside the claim.
/// </summary>
[TestSubject(typeof(DalService))]
public class EntityScopeUncachedTest
{
    private const int Org = 1, Unit = 2, NewApp = 3, OtherOrg = 5, OtherApp = 6;

    private sealed class FixedAccessor : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get; set; }
    }

    private sealed class InMemoryPrincipalDal(string name, IHttpContextAccessor accessor)
        : DalService(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:ConnectionString"] = "server=localhost;database=netrisk_tests"
        }).Build(), accessor)
    {
        protected override DbContextOptionsBuilder<NRDbContext> GetDbContextOptionsBuilder() =>
            new DbContextOptionsBuilder<NRDbContext>().UseInMemoryDatabase(name);
    }

    private static Entity NewEntity(int id, string definition, int? parent) => new()
    {
        Id = id, DefinitionName = definition, DefinitionVersion = "2.12", Status = "active", Parent = parent,
        Created = DateTime.UtcNow, Updated = DateTime.UtcNow, CreatedBy = 1, UpdatedBy = 1
    };

    private static (IDalService Dal, FixedAccessor Accessor) Setup(string name)
    {
        var accessor = new FixedAccessor();
        var dal = new InMemoryPrincipalDal(nameof(EntityScopeUncachedTest) + "." + name, accessor);
        accessor.HttpContext = new DefaultHttpContext { User = Principal(new Claim("scope", "global")) };
        using (var db = dal.GetContext())
        {
            db.Entities.AddRange(NewEntity(Org, "organization", null), NewEntity(Unit, "organizationUnit", Org),
                NewEntity(OtherOrg, "organization", null));
            db.SaveChanges();
        }
        accessor.HttpContext = new DefaultHttpContext { User = Principal(new Claim("entity_id", Org.ToString())) };
        return (dal, accessor);
    }

    private static ClaimsPrincipal Principal(Claim scope) =>
        new(new ClaimsIdentity([new Claim(ClaimTypes.Name, "testUser"), new Claim(ClaimTypes.Sid, "1"), scope], "Bearer"));

    /// <summary>Saves without telling the host's cache, as a save in another API process does.</summary>
    private static void SaveElsewhere(IDalService dal, params Entity[] entities)
    {
        using var db = dal.GetContext(bypassEntityScope: true);
        db.EntityTreeChanged = null;
        db.Entities.AddRange(entities);
        db.SaveChanges();
    }

    [Fact]
    public void TestTheUncachedScopeSeesAnEntityTheCachedTreePredates()
    {
        var (dal, _) = Setup(nameof(TestTheUncachedScopeSeesAnEntityTheCachedTreePredates));
        Assert.True(dal.GetCurrentEntityScope().Allows(Unit)); // loads and caches the tree

        SaveElsewhere(dal, NewEntity(NewApp, "application", Unit));

        Assert.False(dal.GetCurrentEntityScope().Allows(NewApp)); // the cached tree predates it (its documented staleness)
        Assert.True(dal.GetCurrentEntityScopeUncached().Allows(NewApp));
    }

    [Fact]
    public void TestTheUncachedScopeGrantsNothingOutsideTheClaimedSubtree()
    {
        var (dal, _) = Setup(nameof(TestTheUncachedScopeGrantsNothingOutsideTheClaimedSubtree));
        dal.GetCurrentEntityScope();

        SaveElsewhere(dal, NewEntity(OtherApp, "application", OtherOrg));

        var uncached = dal.GetCurrentEntityScopeUncached();
        Assert.False(uncached.Allows(OtherApp));
        Assert.False(uncached.Allows(OtherOrg));
        Assert.True(uncached.Allows(Org));
    }

    [Fact]
    public void TestAPrincipalWithoutAClaimStaysDenied()
    {
        var (dal, accessor) = Setup(nameof(TestAPrincipalWithoutAClaimStaysDenied));
        accessor.HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "testUser")], "Bearer"))
        };

        Assert.False(dal.GetCurrentEntityScopeUncached().Allows(Org));
    }
}
