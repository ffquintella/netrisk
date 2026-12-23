using System;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using API.Controllers.Systemic;
using API.Tests.Mock;
using DAL.Context;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Model.Systemic;
using NSubstitute;
using Serilog;
using ServerServices.Services;
using ServerServices.Systemic;
using Xunit;

namespace API.Tests.APITests;

/// <summary>
/// T694 (S82 D1.5): two runs upserting one new register object at once. Against a running API, 20 concurrent PUTs of
/// one new pair answered 404 and 409 (no id) besides 201 and 428, for an entity inside the scope: the scope snapshot
/// predates the other request's create. The loser must answer as a replay does. <see cref="RacingDal"/> replays the
/// race: the scope each call would compute, and the other create landing at a chosen call. Every id is invented.
/// </summary>
[TestSubject(typeof(SystemicEntitiesController))]
public class SystemicEntityUpsertRaceTest : BaseControllerTest
{
    private const int Org = 1, Raced = 6, Actor = 7;
    private const string Provider = "ExampleCmdb", RacedId = "app-0003";
    private const string NewApp = """{"type":"application","parentId":1,"name":"Inventory"}""";

    private static readonly EntityScope Before = EntityScope.ForEntities([Org]);
    private static readonly EntityScope After = EntityScope.ForEntities([Org, Raced]);

    /// <summary>
    /// The scope each call would compute; the function may land the other request's create first. The host's tree cache
    /// is as stale as the first scope: it holds the organization only, unless <paramref name="cacheKnowsRaced"/>.
    /// <see cref="UncachedCalls"/> counts the scope reloads from the database.
    /// </summary>
    private sealed class RacingDal(InMemoryDalService inner, Func<int, EntityScope> scopeAtCall, bool cacheKnowsRaced = false)
        : IDalService
    {
        private int _calls;

        public int UncachedCalls { get; private set; }

        public AuditableContext GetContext(bool withIdentity = true, bool bypassEntityScope = false) =>
            inner.GetContext(withIdentity, bypassEntityScope);

        public EntityScope GetCurrentEntityScope() => scopeAtCall(++_calls);

        public EntityScope GetCurrentEntityScopeUncached()
        {
            UncachedCalls++;
            return GetCurrentEntityScope();
        }

        public EntityTree GetEntityTree() => EntityTree.Build(
            cacheKnowsRaced ? [new EntityTreeRow(Org, null), new EntityTreeRow(Raced, Org)] : [new EntityTreeRow(Org, null)], 0);
    }

    private static InMemoryDalService Seed(string name, bool racedExists)
    {
        var dal = new InMemoryDalService(nameof(SystemicEntityUpsertRaceTest) + "." + name);
        using (var ctx = dal.GetContext())
        {
            ctx.Entities.Add(new Entity
            {
                Id = Org, DefinitionName = "organization", DefinitionVersion = "2.12", Status = "active", CreatedBy = 1,
                UpdatedBy = 1
            });
            ctx.EntitiesProperties.Add(new EntitiesProperty
                { Entity = Org, Type = "name", Value = "Organization A", OldValue = "", Name = $"name-{Org}" });
            ctx.SaveChanges();
        }
        dal.Scope = After;
        if (racedExists) CreateRaced(dal);
        return dal;
    }

    /// <summary>What the other request's create leaves behind: the application with the pair, under the organization.</summary>
    private static void CreateRaced(InMemoryDalService dal)
    {
        using var ctx = dal.GetContext(bypassEntityScope: true);
        ctx.Entities.Add(new Entity
        {
            Id = Raced, DefinitionName = "application", DefinitionVersion = "2.12", Status = "active", Parent = Org,
            CreatedBy = Actor, UpdatedBy = Actor, ExternalProvider = Provider, ExternalId = RacedId
        });
        ctx.EntitiesProperties.Add(new EntitiesProperty
            { Entity = Raced, Type = "name", Value = "Inventory", OldValue = "", Name = $"name-{Raced}" });
        ctx.SaveChanges();
    }

    private static SystemicEntitiesController Controller(IDalService dal, string? ifMatch = null, string? ifNoneMatch = null)
    {
        var service = new SystemicEntitiesService(dal, new EntitiesService(Substitute.For<ILogger>(), dal));
        var controller = ResolveController<SystemicEntitiesController>(s => s.AddSingleton<ISystemicEntitiesService>(service));
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Sid, Actor.ToString())], "test"))
        };
        if (ifMatch is not null) http.Request.Headers.IfMatch = ifMatch;
        if (ifNoneMatch is not null) http.Request.Headers.IfNoneMatch = ifNoneMatch;
        controller.ControllerContext = new ControllerContext { HttpContext = http };
        return controller;
    }

    private static (int Status, T Value) Read<T>(IActionResult result)
    {
        var answer = Assert.IsAssignableFrom<ObjectResult>(result);
        return (answer.StatusCode ?? StatusCodes.Status200OK, Assert.IsType<T>(answer.Value));
    }

    private static JsonElement Body(string json) => JsonDocument.Parse(json).RootElement;

    private static async Task<string> CurrentEtagAsync(InMemoryDalService dal) =>
        Read<SystemicEntityDetail>(await Controller(dal).Get(Raced)).Value.Etag;

    private static int EntitiesWithThePair(InMemoryDalService dal)
    {
        using var ctx = dal.GetContext(bypassEntityScope: true);
        return ctx.Entities.Count(e => e.ExternalProvider == Provider && e.ExternalId == RacedId);
    }

    [Fact]
    public async Task TestAnEntityCreatedAfterTheScopeWasTakenIsFoundNotHidden()
    {
        // The other request created the entity after this one took its scope and before its lookup.
        var dal = Seed(nameof(TestAnEntityCreatedAfterTheScopeWasTakenIsFoundNotHidden), racedExists: true);
        var racing = new RacingDal(dal, call => call == 1 ? Before : After);

        var (status, error) = Read<SystemicError>(await Controller(racing).UpsertByExternal(Provider, RacedId, Body(NewApp)));

        Assert.Equal((428, "precondition_required"), (status, error.Error));
        Assert.Equal(await CurrentEtagAsync(dal), error.Etag);
        Assert.Equal(1, EntitiesWithThePair(dal));
    }

    [Fact]
    public async Task TestACreateThatLosesTheRaceAnswersAsTheReplayWould()
    {
        // The other request's create lands between this one's lookup (nothing held) and its own insert.
        var dal = Seed(nameof(TestACreateThatLosesTheRaceAnswersAsTheReplayWould), racedExists: false);
        var racing = new RacingDal(dal, call =>
        {
            if (call == 2) CreateRaced(dal);
            return call <= 2 ? Before : After;
        });

        var (status, error) = Read<SystemicError>(await Controller(racing).UpsertByExternal(Provider, RacedId, Body(NewApp)));

        Assert.Equal((428, "precondition_required"), (status, error.Error));
        Assert.Equal(await CurrentEtagAsync(dal), error.Etag);
        Assert.Equal(1, EntitiesWithThePair(dal));
    }

    [Fact]
    public async Task TestACreateOnlyCallThatLosesTheRaceNamesTheEntityItCanSee()
    {
        var dal = Seed(nameof(TestACreateOnlyCallThatLosesTheRaceNamesTheEntityItCanSee), racedExists: false);
        var racing = new RacingDal(dal, call =>
        {
            if (call == 2) CreateRaced(dal);
            return call <= 2 ? Before : After;
        });

        var (status, error) = Read<SystemicError>(await Controller(racing, ifNoneMatch: "*")
            .UpsertByExternal(Provider, RacedId, Body(NewApp)));

        Assert.Equal((409, "already_exists", (int?)Raced), (status, error.Error, error.Id));
        Assert.Equal(1, EntitiesWithThePair(dal));
    }

    [Fact]
    public async Task TestAnEntityOutsideTheScopeStaysNotFoundWhenTheScopeIsTakenAgain()
    {
        // Control: taking the scope again must not widen it — an entity the fresh scope does not hold is still 404.
        var dal = Seed(nameof(TestAnEntityOutsideTheScopeStaysNotFoundWhenTheScopeIsTakenAgain), racedExists: true);
        var racing = new RacingDal(dal, _ => Before);

        var (status, error) = Read<SystemicError>(await Controller(racing).UpsertByExternal(Provider, RacedId, Body(NewApp)));

        Assert.Equal((404, "not_found"), (status, error.Error));
        Assert.Null(error.Etag);
    }

    /// <summary>
    /// S82 review: a holder the cached tree already knows and the scope lacks is outside the scope, not a stale cache, so
    /// the scope is not read again from the database for it (a probe would otherwise cost one reload per such request).
    /// </summary>
    [Fact]
    public async Task TestAKnownHolderOutsideTheScopeDoesNotReloadTheScope()
    {
        var dal = Seed(nameof(TestAKnownHolderOutsideTheScopeDoesNotReloadTheScope), racedExists: true);
        var racing = new RacingDal(dal, _ => Before, cacheKnowsRaced: true);

        var (status, error) = Read<SystemicError>(await Controller(racing).UpsertByExternal(Provider, RacedId, Body(NewApp)));

        Assert.Equal((404, "not_found"), (status, error.Error));
        Assert.Equal(0, racing.UncachedCalls);
    }

    /// <summary>The counterpart: a holder the cached tree does not know yet is what the reload is for (T694).</summary>
    [Fact]
    public async Task TestAHolderTheCachedTreeDoesNotKnowReloadsTheScopeOnce()
    {
        var dal = Seed(nameof(TestAHolderTheCachedTreeDoesNotKnowReloadsTheScopeOnce), racedExists: true);
        var racing = new RacingDal(dal, call => call == 1 ? Before : After);

        var (status, _) = Read<SystemicError>(await Controller(racing).UpsertByExternal(Provider, RacedId, Body(NewApp)));

        Assert.Equal(428, status);
        Assert.Equal(1, racing.UncachedCalls);
    }
}
