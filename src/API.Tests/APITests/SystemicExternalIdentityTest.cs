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
/// T681 (S82 D1): an entity's external identity on <c>/Systemic/v1/Entities</c>, through the real service over an
/// in-memory database and the real entity configuration. The caller sees the organization and the portal (1, 2), which
/// the register knows as <c>ExampleCmdb/app-0001</c>; the billing application (3, <c>ExampleCmdb/app-0002</c>) and the
/// second organization (5) exist but are outside the scope. Every name and id here is invented.
/// </summary>
[TestSubject(typeof(SystemicEntitiesController))]
public class SystemicExternalIdentityTest : BaseControllerTest
{
    private const int Org = 1, Portal = 2, Billing = 3, Plain = 4, OtherOrg = 5, Actor = 7;
    private const string Provider = "ExampleCmdb";

    private static InMemoryDalService Seed(string name)
    {
        var dal = new InMemoryDalService(nameof(SystemicExternalIdentityTest) + "." + name);
        using var ctx = dal.GetContext();
        void Add(int id, string type, int? parent, string label, string? externalId = null)
        {
            ctx.Entities.Add(new Entity
            {
                Id = id, DefinitionName = type, DefinitionVersion = "2.10", Status = "active", Parent = parent,
                CreatedBy = 1, UpdatedBy = 1, ExternalProvider = externalId is null ? null : Provider,
                ExternalId = externalId
            });
            ctx.EntitiesProperties.Add(new EntitiesProperty
                { Entity = id, Type = "name", Value = label, OldValue = "", Name = $"name-{id}" });
        }

        Add(Org, "organization", null, "Organization A");
        Add(Portal, "application", Org, "Portal", "app-0001");
        Add(Billing, "application", OtherOrg, "Billing", "app-0002");
        Add(Plain, "application", Org, "Plain");
        Add(OtherOrg, "organization", null, "Organization B");
        ctx.SaveChanges();
        dal.Scope = EntityScope.ForEntities([Org, Portal, Plain]);
        return dal;
    }

    private static SystemicEntitiesController Controller(InMemoryDalService dal, string? ifMatch = null,
        string? ifNoneMatch = null)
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

    private static (int Entities, int Properties, int Audits) Counts(InMemoryDalService dal)
    {
        using var ctx = dal.GetContext(bypassEntityScope: true);
        return (ctx.Entities.Count(), ctx.EntitiesProperties.Count(), ctx.Audits.Count());
    }

    private const string NewApp = """{"type":"application","parentId":1,"name":"Inventory","technology":"Invented stack"}""";

    // ---- read -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestTheIdentityIsReadInTheSummaryAndTheDetail()
    {
        var dal = Seed(nameof(TestTheIdentityIsReadInTheSummaryAndTheDetail));

        var (_, detail) = Read<SystemicEntityDetail>(await Controller(dal).Get(Portal));
        var (_, page) = Read<SystemicPage<SystemicEntitySummary>>(await Controller(dal).List());

        Assert.Equal(("ExampleCmdb", "app-0001"), (detail.Summary.ExternalProvider, detail.Summary.ExternalId));
        var plain = page.Items.Single(i => i.Id == Plain);
        Assert.Equal((null, null), (plain.ExternalProvider, plain.ExternalId));
        Assert.Equal("app-0001", page.Items.Single(i => i.Id == Portal).ExternalId);
    }

    [Fact]
    public async Task TestTheEtagCoversTheIdentity()
    {
        var dal = Seed(nameof(TestTheEtagCoversTheIdentity));
        var (_, before) = Read<SystemicEntityDetail>(await Controller(dal).Get(Portal));

        await using (var ctx = dal.GetContext(bypassEntityScope: true))
        {
            ctx.Entities.Single(e => e.Id == Portal).ExternalId = "app-0009";
            await ctx.SaveChangesAsync();
        }

        var (_, after) = Read<SystemicEntityDetail>(await Controller(dal).Get(Portal));
        Assert.NotEqual(before.Etag, after.Etag);
    }

    [Fact]
    public async Task TestTheListFiltersByTheExactPairWithinTheScope()
    {
        var dal = Seed(nameof(TestTheListFiltersByTheExactPairWithinTheScope));

        var (_, found) = Read<SystemicPage<SystemicEntitySummary>>(
            await Controller(dal).List(externalProvider: Provider, externalId: "app-0001"));
        var (_, foreign) = Read<SystemicPage<SystemicEntitySummary>>(
            await Controller(dal).List(externalProvider: Provider, externalId: "app-0002"));
        var (_, missing) = Read<SystemicPage<SystemicEntitySummary>>(
            await Controller(dal).List(externalProvider: Provider, externalId: "app-0404"));
        var (_, otherCase) = Read<SystemicPage<SystemicEntitySummary>>(
            await Controller(dal).List(externalProvider: Provider, externalId: "APP-0001"));

        Assert.Equal([Portal], found.Items.Select(i => i.Id));
        Assert.Equal(1, found.Total);
        Assert.Empty(foreign.Items);
        Assert.Equal(0, foreign.Total);
        Assert.Equal(missing, foreign with { Items = missing.Items });
        Assert.Empty(otherCase.Items);
    }

    [Theory]
    [InlineData(Provider, null)]
    [InlineData(null, "app-0001")]
    [InlineData("Example Cmdb", "app-0001")]
    [InlineData(Provider, " app-0001")]
    public async Task TestTheListFilterNeedsAValidPair(string? provider, string? externalId)
    {
        var dal = Seed(nameof(TestTheListFilterNeedsAValidPair) + provider + externalId);

        var (status, error) = Read<SystemicError>(await Controller(dal).List(externalProvider: provider, externalId: externalId));

        Assert.Equal((400, "invalid_parameter"), (status, error.Error));
    }

    // ---- POST and PATCH -------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestACreateMayCarryTheIdentity()
    {
        var dal = Seed(nameof(TestACreateMayCarryTheIdentity));

        var (status, detail) = Read<SystemicEntityDetail>(await Controller(dal).Create(Body(
            """{"type":"application","parentId":1,"name":"Inventory","externalProvider":"ExampleCmdb","externalId":"app-0100"}""")));

        Assert.Equal(201, status);
        Assert.Equal((Provider, "app-0100"), (detail.Summary.ExternalProvider, detail.Summary.ExternalId));
        using var check = dal.GetContext(bypassEntityScope: true);
        var stored = check.Entities.Single(e => e.Id == detail.Summary.Id);
        Assert.Equal((Provider, "app-0100"), (stored.ExternalProvider, stored.ExternalId));
    }

    [Theory]
    [InlineData("""{"externalProvider":"ExampleCmdb"}""")]
    [InlineData("""{"externalId":"app-0100"}""")]
    [InlineData("""{"externalProvider":"ExampleCmdb","externalId":null}""")]
    [InlineData("""{"externalProvider":"Example Cmdb","externalId":"app-0100"}""")]
    [InlineData("""{"externalProvider":"Example/Cmdb","externalId":"app-0100"}""")]
    [InlineData("""{"externalProvider":"","externalId":"app-0100"}""")]
    [InlineData("""{"externalProvider":"A123456789B123456789C123456789D12","externalId":"app-0100"}""")]
    [InlineData("""{"externalProvider":7,"externalId":"app-0100"}""")]
    [InlineData("""{"externalProvider":"ExampleCmdb","externalId":""}""")]
    [InlineData("""{"externalProvider":"ExampleCmdb","externalId":" app-0100"}""")]
    [InlineData("""{"externalProvider":"ExampleCmdb","externalId":"app\u0007100"}""")]
    [InlineData("""{"externalProvider":"ExampleCmdb","externalId":"app\n0100"}""")]
    [InlineData("""{"externalProvider":"ExampleCmdb","externalId":"x123456789x123456789x123456789x123456789x123456789x123456789x123456789x123456789x123456789x123456789x123456789x123456789x12345678"}""")]
    public async Task TestACreateRefusesAHalfOrMalformedIdentity(string identity)
    {
        var dal = Seed(nameof(TestACreateRefusesAHalfOrMalformedIdentity) + identity.GetHashCode());
        var before = Counts(dal);
        var body = """{"type":"application","parentId":1,"name":"Inventory",""" + identity.TrimStart('{');

        var (status, error) = Read<SystemicError>(await Controller(dal).Create(Body(body)));

        Assert.Equal((400, "invalid_field"), (status, error.Error));
        Assert.Equal(before, Counts(dal));
    }

    /// <summary>The limits are inclusive: a 32-character provider and a 128-character id are accepted.</summary>
    [Fact]
    public async Task TestTheIdentityLimitsAreInclusive()
    {
        var dal = Seed(nameof(TestTheIdentityLimitsAreInclusive));
        var provider = new string('p', 32);
        var externalId = "id " + new string('9', 125);

        var (status, detail) = Read<SystemicEntityDetail>(await Controller(dal).Create(Body(
            $$"""{"type":"application","parentId":1,"name":"Inventory","externalProvider":"{{provider}}","externalId":"{{externalId}}"}""")));

        Assert.Equal(201, status);
        Assert.Equal((provider, externalId), (detail.Summary.ExternalProvider, detail.Summary.ExternalId));
    }

    /// <summary>A provider NetRisk's own importers write is never claimed by a caller, whatever its case.</summary>
    [Theory]
    [InlineData("JiraAssets")]
    [InlineData("jiraassets")]
    [InlineData("TenableVulnerabilityManagement")]
    [InlineData("TrendMicroVisionOne")]
    [InlineData("SecurityScorecard")]
    public async Task TestAReservedProviderIsRefused(string provider)
    {
        var dal = Seed(nameof(TestAReservedProviderIsRefused) + provider);
        var before = Counts(dal);

        var post = Read<SystemicError>(await Controller(dal).Create(Body(
            $$"""{"type":"application","parentId":1,"name":"Inventory","externalProvider":"{{provider}}","externalId":"asset-1"}""")));
        var put = Read<SystemicError>(await Controller(dal).UpsertByExternal(provider, "asset-1", Body(NewApp)));

        Assert.Equal((400, "provider_reserved"), (post.Status, post.Value.Error));
        Assert.Equal((400, "provider_reserved"), (put.Status, put.Value.Error));
        Assert.Equal(before, Counts(dal));
    }

    [Fact]
    public async Task TestACreateWithATakenIdentityIsAConflictNamingOnlyAVisibleEntity()
    {
        var dal = Seed(nameof(TestACreateWithATakenIdentityIsAConflictNamingOnlyAVisibleEntity));
        var before = Counts(dal);

        var visible = Read<SystemicError>(await Controller(dal).Create(Body(
            """{"type":"application","parentId":1,"name":"Copy","externalProvider":"ExampleCmdb","externalId":"app-0001"}""")));
        var hidden = Read<SystemicError>(await Controller(dal).Create(Body(
            """{"type":"application","parentId":1,"name":"Copy","externalProvider":"ExampleCmdb","externalId":"app-0002"}""")));

        Assert.Equal((409, "already_exists", Portal), (visible.Status, visible.Value.Error, visible.Value.Id));
        Assert.Equal((409, "already_exists", (int?)null), (hidden.Status, hidden.Value.Error, hidden.Value.Id));
        Assert.Equal(before, Counts(dal));
    }

    [Fact]
    public async Task TestAPatchNeverChangesTheIdentityAndTheSameValueIsANoOp()
    {
        var dal = Seed(nameof(TestAPatchNeverChangesTheIdentityAndTheSameValueIsANoOp));
        var (_, portal) = Read<SystemicEntityDetail>(await Controller(dal).Get(Portal));
        var (_, plain) = Read<SystemicEntityDetail>(await Controller(dal).Get(Plain));

        var changed = Read<SystemicError>(await Controller(dal, portal.Etag).Update(Portal,
            Body("""{"externalProvider":"ExampleCmdb","externalId":"app-0999"}""")));
        var cleared = Read<SystemicError>(await Controller(dal, portal.Etag).Update(Portal,
            Body("""{"externalProvider":null,"externalId":null}""")));
        var bound = Read<SystemicError>(await Controller(dal, plain.Etag).Update(Plain,
            Body("""{"externalProvider":"ExampleCmdb","externalId":"app-0003"}""")));
        var (status, same) = Read<SystemicEntityDetail>(await Controller(dal, portal.Etag).Update(Portal,
            Body("""{"name":"Portal 2","externalProvider":"ExampleCmdb","externalId":"app-0001"}""")));

        Assert.Equal((400, "identity_immutable"), (changed.Status, changed.Value.Error));
        Assert.Equal((400, "identity_immutable"), (cleared.Status, cleared.Value.Error));
        Assert.Equal((400, "identity_immutable"), (bound.Status, bound.Value.Error));
        Assert.Equal(200, status);
        Assert.Equal(("Portal 2", "app-0001"), (same.Summary.Name, same.Summary.ExternalId));
        using var check = dal.GetContext(bypassEntityScope: true);
        Assert.Null(check.Entities.Single(e => e.Id == Plain).ExternalId);
    }

    [Fact]
    public async Task TestAnUnknownFieldIsStillRefused()
    {
        var dal = Seed(nameof(TestAnUnknownFieldIsStillRefused));
        var before = Counts(dal);

        var post = Read<SystemicError>(await Controller(dal).Create(Body(
            """{"type":"application","parentId":1,"name":"Inventory","externalKey":"app-0100"}""")));
        var put = Read<SystemicError>(await Controller(dal).UpsertByExternal(Provider, "app-0100",
            Body("""{"type":"application","parentId":1,"name":"Inventory","criticality":5}""")));

        Assert.Equal((400, "unknown_field"), (post.Status, post.Value.Error));
        Assert.Equal((400, "unknown_field"), (put.Status, put.Value.Error));
        Assert.Equal(before, Counts(dal));
    }

    // ---- PUT by-external ------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestAPutCreatesTheEntityNoOneHasTheIdentityFor()
    {
        var dal = Seed(nameof(TestAPutCreatesTheEntityNoOneHasTheIdentityFor));
        var controller = Controller(dal);

        var (status, detail) = Read<SystemicEntityDetail>(await controller.UpsertByExternal(Provider, "app-0100", Body(NewApp)));

        Assert.Equal(201, status);
        Assert.Equal(("Inventory", Org), (detail.Summary.Name, detail.Summary.ParentId));
        Assert.Equal((Provider, "app-0100"), (detail.Summary.ExternalProvider, detail.Summary.ExternalId));
        Assert.Equal($"/Systemic/v1/Entities/{detail.Summary.Id}", controller.Response.Headers.Location.ToString());
        Assert.Equal(detail.Etag, controller.Response.Headers.ETag.ToString());
        using var check = dal.GetContext(bypassEntityScope: true);
        var stored = check.Entities.Single(e => e.Id == detail.Summary.Id);
        Assert.Equal((Provider, "app-0100", Actor), (stored.ExternalProvider, stored.ExternalId, stored.CreatedBy));
    }

    /// <summary>
    /// The idempotence proof (S82 D1.5): the second of two equal PUTs finds the entity, changes nothing, writes no audit
    /// row and answers the first one's ETag. One entity exists for the pair.
    /// </summary>
    [Fact]
    public async Task TestTwoEqualPutsWriteOneEntityAndOneSetOfAuditRowsAndAnswerTheSameEtag()
    {
        var dal = Seed(nameof(TestTwoEqualPutsWriteOneEntityAndOneSetOfAuditRowsAndAnswerTheSameEtag));
        var before = Counts(dal);

        var (firstStatus, first) = Read<SystemicEntityDetail>(await Controller(dal).UpsertByExternal(Provider, "app-0100", Body(NewApp)));
        var afterFirst = Counts(dal);
        // In the API the new child of an entity in scope is in scope on the next request (the tree cache drops on the
        // create, T292); this in-memory scope is a fixed list, so it is told.
        dal.Scope = EntityScope.ForEntities([Org, Portal, Plain, first.Summary.Id]);
        var secondController = Controller(dal, first.Etag);
        var (secondStatus, second) = Read<SystemicEntityDetail>(await secondController.UpsertByExternal(Provider, "app-0100", Body(NewApp)));

        Assert.Equal((201, 200), (firstStatus, secondStatus));
        Assert.Equal(first.Etag, second.Etag);
        Assert.Equal(first.Etag, secondController.Response.Headers.ETag.ToString());
        Assert.Equal(first.Summary.Id, second.Summary.Id);
        Assert.Equal(before.Entities + 1, afterFirst.Entities);
        Assert.True(afterFirst.Audits > before.Audits, "the create writes its audit rows");
        Assert.Equal(afterFirst, Counts(dal));
        using var check = dal.GetContext(bypassEntityScope: true);
        Assert.Single(check.Entities.Where(e => e.ExternalProvider == Provider && e.ExternalId == "app-0100"));
    }

    [Fact]
    public async Task TestAPutThatFindsTheEntityNeedsIfMatchAndAnswersTheCurrentEtag()
    {
        var dal = Seed(nameof(TestAPutThatFindsTheEntityNeedsIfMatchAndAnswersTheCurrentEtag));
        var (_, portal) = Read<SystemicEntityDetail>(await Controller(dal).Get(Portal));
        var before = Counts(dal);
        var body = Body("""{"name":"Portal 2"}""");

        var noneController = Controller(dal);
        var none = Read<SystemicError>(await noneController.UpsertByExternal(Provider, "app-0001", body));
        var star = Read<SystemicError>(await Controller(dal, "*").UpsertByExternal(Provider, "app-0001", body));
        var staleController = Controller(dal, "\"stale\"");
        var stale = Read<SystemicError>(await staleController.UpsertByExternal(Provider, "app-0001", body));

        Assert.Equal((428, "precondition_required", portal.Etag), (none.Status, none.Value.Error, none.Value.Etag));
        Assert.Equal(portal.Etag, noneController.Response.Headers.ETag.ToString());
        Assert.Equal((428, portal.Etag), (star.Status, star.Value.Etag));
        Assert.Equal((412, "precondition_failed", portal.Etag), (stale.Status, stale.Value.Error, stale.Value.Etag));
        Assert.Equal(portal.Etag, staleController.Response.Headers.ETag.ToString());
        Assert.Equal(before, Counts(dal));

        var (status, updated) = Read<SystemicEntityDetail>(await Controller(dal, none.Value.Etag).UpsertByExternal(Provider, "app-0001", body));
        Assert.Equal(200, status);
        Assert.Equal((Portal, "Portal 2"), (updated.Summary.Id, updated.Summary.Name));
        Assert.NotEqual(portal.Etag, updated.Etag);
        using var check = dal.GetContext(bypassEntityScope: true);
        Assert.Equal(Actor, check.Entities.Single(e => e.Id == Portal).UpdatedBy);
    }

    /// <summary>
    /// The POST body a collector sends every day carries <c>type</c> and <c>parentId</c>: on an update they are accepted
    /// when they match, never as a change, and a parent outside the scope is refused before it is compared.
    /// </summary>
    [Fact]
    public async Task TestAPutUpdateAcceptsTheCreateFieldsOnlyWhenTheyMatch()
    {
        var dal = Seed(nameof(TestAPutUpdateAcceptsTheCreateFieldsOnlyWhenTheyMatch));
        var (_, portal) = Read<SystemicEntityDetail>(await Controller(dal).Get(Portal));
        var before = Counts(dal);

        var type = Read<SystemicError>(await Controller(dal, portal.Etag).UpsertByExternal(Provider, "app-0001",
            Body("""{"type":"applicationModule","parentId":1,"name":"Portal"}""")));
        var moved = Read<SystemicError>(await Controller(dal, portal.Etag).UpsertByExternal(Provider, "app-0001",
            Body("""{"type":"application","parentId":4,"name":"Portal"}""")));
        var foreign = Read<SystemicError>(await Controller(dal, portal.Etag).UpsertByExternal(Provider, "app-0001",
            Body("""{"type":"application","parentId":5,"name":"Portal"}""")));
        var mismatch = Read<SystemicError>(await Controller(dal, portal.Etag).UpsertByExternal(Provider, "app-0001",
            Body("""{"name":"Portal","externalId":"app-0002"}""")));

        Assert.Equal((400, "invalid_field"), (type.Status, type.Value.Error));
        Assert.Equal((400, "invalid_field"), (moved.Status, moved.Value.Error));
        Assert.Equal((403, "entity_outside_scope"), (foreign.Status, foreign.Value.Error));
        Assert.Equal((400, "invalid_field"), (mismatch.Status, mismatch.Value.Error));
        Assert.Equal(before, Counts(dal));

        var (status, same) = Read<SystemicEntityDetail>(await Controller(dal, portal.Etag).UpsertByExternal(Provider, "app-0001",
            Body("""{"type":"application","parentId":1,"name":"Portal","externalProvider":"ExampleCmdb","externalId":"app-0001"}""")));
        Assert.Equal((200, portal.Etag), (status, same.Etag));
        Assert.Equal(before, Counts(dal));
    }

    [Fact]
    public async Task TestAPutThatFindsAnEntityOutsideTheScopeIsNotFound()
    {
        var dal = Seed(nameof(TestAPutThatFindsAnEntityOutsideTheScopeIsNotFound));
        var before = Counts(dal);
        var missing = Read<SystemicError>(await Controller(dal).Get(999));

        var plain = Read<SystemicError>(await Controller(dal).UpsertByExternal(Provider, "app-0002", Body(NewApp)));
        var withTag = Read<SystemicError>(await Controller(dal, "\"x\"").UpsertByExternal(Provider, "app-0002", Body(NewApp)));
        var createOnly = Read<SystemicError>(await Controller(dal, ifNoneMatch: "*").UpsertByExternal(Provider, "app-0002", Body(NewApp)));

        Assert.Equal(404, plain.Status);
        Assert.Equal(missing, plain);
        Assert.Equal(missing, withTag);
        Assert.Equal(missing, createOnly);
        Assert.Equal(before, Counts(dal));
    }

    [Fact]
    public async Task TestAPutCreateChecksTheParentsScopeBeforeItsExistence()
    {
        var dal = Seed(nameof(TestAPutCreateChecksTheParentsScopeBeforeItsExistence));
        var before = Counts(dal);

        var foreign = Read<SystemicError>(await Controller(dal).UpsertByExternal(Provider, "app-0100",
            Body("""{"type":"application","parentId":5,"name":"Inventory"}""")));
        var missing = Read<SystemicError>(await Controller(dal).UpsertByExternal(Provider, "app-0100",
            Body("""{"type":"application","parentId":999,"name":"Inventory"}""")));

        Assert.Equal(403, foreign.Status);
        Assert.Equal("entity_outside_scope", foreign.Value.Error);
        Assert.Equal(foreign, missing);
        Assert.Equal(before, Counts(dal));
    }

    [Fact]
    public async Task TestIfNoneMatchStarMakesThePutCreateOnly()
    {
        var dal = Seed(nameof(TestIfNoneMatchStarMakesThePutCreateOnly));
        var before = Counts(dal);

        var taken = Read<SystemicError>(await Controller(dal, ifNoneMatch: "*").UpsertByExternal(Provider, "app-0001", Body(NewApp)));
        Assert.Equal((409, "already_exists", Portal), (taken.Status, taken.Value.Error, taken.Value.Id));
        Assert.Equal(before, Counts(dal));

        var (status, created) = Read<SystemicEntityDetail>(await Controller(dal, ifNoneMatch: "*").UpsertByExternal(Provider, "app-0100", Body(NewApp)));
        Assert.Equal(201, status);
        Assert.Equal("app-0100", created.Summary.ExternalId);
    }

    /// <summary>An <c>If-Match</c> names a version of something that exists: on a PUT that finds nothing it is 412, and nothing is created.</summary>
    [Fact]
    public async Task TestIfMatchOnAPutThatFindsNothingIsRefused()
    {
        var dal = Seed(nameof(TestIfMatchOnAPutThatFindsNothingIsRefused));
        var before = Counts(dal);

        var (status, error) = Read<SystemicError>(await Controller(dal, "\"x\"").UpsertByExternal(Provider, "app-0100", Body(NewApp)));

        Assert.Equal((412, "precondition_failed"), (status, error.Error));
        Assert.Equal(before, Counts(dal));
    }

    [Theory]
    [InlineData("", "app-0100")]
    [InlineData("Example Cmdb", "app-0100")]
    [InlineData("A123456789B123456789C123456789D12", "app-0100")]
    [InlineData("ExampleCmdb\n", "app-0100")]
    [InlineData(Provider, "")]
    [InlineData(Provider, "app-\u200B0100")]
    [InlineData(Provider, "app\u00070100")]
    [InlineData(Provider, "app-0100 ")]
    [InlineData(Provider, "x123456789x123456789x123456789x123456789x123456789x123456789x123456789x123456789x123456789x123456789x123456789x123456789x12345678")]
    public async Task TestThePathIsValidatedBeforeAnyLookup(string provider, string externalId)
    {
        var dal = Seed(nameof(TestThePathIsValidatedBeforeAnyLookup) + (provider + externalId).GetHashCode());
        var before = Counts(dal);

        var (status, error) = Read<SystemicError>(await Controller(dal).UpsertByExternal(provider, externalId, Body(NewApp)));

        Assert.Equal((400, "invalid_parameter"), (status, error.Error));
        Assert.Equal(before, Counts(dal));
    }

    /// <summary>A lone surrogate is no character at all (utf8mb4 cannot hold it). Built here: theory data would re-encode it.</summary>
    [Fact]
    public async Task TestAnIdThatIsNotValidTextIsRefused()
    {
        var dal = Seed(nameof(TestAnIdThatIsNotValidTextIsRefused));
        var before = Counts(dal);

        var (status, error) = Read<SystemicError>(await Controller(dal).UpsertByExternal(Provider, "app-" + (char)0xD800, Body(NewApp)));

        Assert.Equal((400, "invalid_parameter"), (status, error.Error));
        Assert.Equal(before, Counts(dal));
    }

    [Fact]
    public async Task TestAnIfNoneMatchOtherThanStarIsRefused()
    {
        var dal = Seed(nameof(TestAnIfNoneMatchOtherThanStarIsRefused));

        var tagged = Read<SystemicError>(await Controller(dal, ifNoneMatch: "\"x\"").UpsertByExternal(Provider, "app-0100", Body(NewApp)));
        var both = Read<SystemicError>(await Controller(dal, "\"x\"", "*").UpsertByExternal(Provider, "app-0100", Body(NewApp)));

        Assert.Equal((400, "invalid_parameter"), (tagged.Status, tagged.Value.Error));
        Assert.Equal((400, "invalid_parameter"), (both.Status, both.Value.Error));
    }
}
