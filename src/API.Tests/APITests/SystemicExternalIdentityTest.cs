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

    /// <summary>
    /// Deliberately changed with the bind-once rule (T681): this test used to assert that a PATCH naming a pair on an
    /// entity with an EMPTY pair was 400 <c>identity_immutable</c>. That case is now a bind (see the "bind once" tests
    /// below); what stays here is the rule for an entity that already holds a pair.
    /// </summary>
    [Fact]
    public async Task TestAPatchNeverChangesABoundIdentityAndTheSameValueIsANoOp()
    {
        var dal = Seed(nameof(TestAPatchNeverChangesABoundIdentityAndTheSameValueIsANoOp));
        var (_, portal) = Read<SystemicEntityDetail>(await Controller(dal).Get(Portal));

        var changed = Read<SystemicError>(await Controller(dal, portal.Etag).Update(Portal,
            Body("""{"externalProvider":"ExampleCmdb","externalId":"app-0999"}""")));
        var cleared = Read<SystemicError>(await Controller(dal, portal.Etag).Update(Portal,
            Body("""{"externalProvider":null,"externalId":null}""")));
        var (status, same) = Read<SystemicEntityDetail>(await Controller(dal, portal.Etag).Update(Portal,
            Body("""{"name":"Portal 2","externalProvider":"ExampleCmdb","externalId":"app-0001"}""")));

        Assert.Equal((400, "identity_immutable"), (changed.Status, changed.Value.Error));
        Assert.Equal((400, "identity_immutable"), (cleared.Status, cleared.Value.Error));
        Assert.Equal(200, status);
        Assert.Equal(("Portal 2", "app-0001"), (same.Summary.Name, same.Summary.ExternalId));
    }

    // ---- PATCH: bind once, then immutable (T681, S82 D1.3) ----------------------------------------------------------

    private const string BindPlain = """{"externalProvider":"ExampleCmdb","externalId":"app-0003"}""";

    private static async Task<string> EtagOf(InMemoryDalService dal, int id) =>
        Read<SystemicEntityDetail>(await Controller(dal).Get(id)).Value.Etag;

    /// <summary>
    /// An entity with no identity takes one through PATCH with <c>If-Match</c>: 200, a new ETag, one audit row. Afterwards
    /// the upsert finds it by the pair, and a repeated PUT is idempotent (nothing written, the same ETag).
    /// </summary>
    [Fact]
    public async Task TestAPatchBindsAnEmptyPairOnceAndThePutThenFindsIt()
    {
        var dal = Seed(nameof(TestAPatchBindsAnEmptyPairOnceAndThePutThenFindsIt));
        var before = await EtagOf(dal, Plain);
        var counts = Counts(dal);

        var (status, bound) = Read<SystemicEntityDetail>(await Controller(dal, before).Update(Plain, Body(BindPlain)));

        Assert.Equal(200, status);
        Assert.Equal((Provider, "app-0003"), (bound.Summary.ExternalProvider, bound.Summary.ExternalId));
        Assert.NotEqual(before, bound.Etag);
        Assert.Equal(bound.Etag, await EtagOf(dal, Plain));
        var after = Counts(dal);
        Assert.Equal((counts.Entities, counts.Properties, counts.Audits + 1), after);
        using (var check = dal.GetContext(bypassEntityScope: true))
        {
            var stored = check.Entities.Single(e => e.Id == Plain);
            Assert.Equal((Provider, "app-0003"), (stored.ExternalProvider, stored.ExternalId));
        }

        // The upsert now finds it (428 with the current tag), and a PUT carrying that tag changes nothing.
        var found = Read<SystemicError>(await Controller(dal).UpsertByExternal(Provider, "app-0003", Body(NewApp)));
        Assert.Equal((428, bound.Etag), (found.Status, found.Value.Etag));
        var (putStatus, put) = Read<SystemicEntityDetail>(await Controller(dal, bound.Etag)
            .UpsertByExternal(Provider, "app-0003", Body("""{"name":"Plain"}""")));
        Assert.Equal((200, Plain, bound.Etag), (putStatus, put.Summary.Id, put.Etag));
        Assert.Equal(after, Counts(dal));
    }

    /// <summary>Once bound, the pair is immutable: another pair, or clearing it, is 400 and nothing is written.</summary>
    [Fact]
    public async Task TestASecondBindWithADifferentPairIsImmutable()
    {
        var dal = Seed(nameof(TestASecondBindWithADifferentPairIsImmutable));
        var (_, bound) = Read<SystemicEntityDetail>(await Controller(dal, await EtagOf(dal, Plain)).Update(Plain, Body(BindPlain)));
        var counts = Counts(dal);

        var changed = Read<SystemicError>(await Controller(dal, bound.Etag).Update(Plain,
            Body("""{"externalProvider":"ExampleCmdb","externalId":"app-0004"}""")));
        var otherProvider = Read<SystemicError>(await Controller(dal, bound.Etag).Update(Plain,
            Body("""{"externalProvider":"OtherCmdb","externalId":"app-0003"}""")));
        var cleared = Read<SystemicError>(await Controller(dal, bound.Etag).Update(Plain,
            Body("""{"externalProvider":null,"externalId":null}""")));

        Assert.Equal((400, "identity_immutable"), (changed.Status, changed.Value.Error));
        Assert.Equal((400, "identity_immutable"), (otherProvider.Status, otherProvider.Value.Error));
        Assert.Equal((400, "identity_immutable"), (cleared.Status, cleared.Value.Error));
        Assert.Equal(counts, Counts(dal));
        Assert.Equal(bound.Etag, await EtagOf(dal, Plain));
    }

    /// <summary>Echoing the bound pair is a no-op: 200, the same ETag, no row, no audit.</summary>
    [Fact]
    public async Task TestEchoingTheBoundPairIsANoOp()
    {
        var dal = Seed(nameof(TestEchoingTheBoundPairIsANoOp));
        var (_, bound) = Read<SystemicEntityDetail>(await Controller(dal, await EtagOf(dal, Plain)).Update(Plain, Body(BindPlain)));
        var counts = Counts(dal);

        var (status, same) = Read<SystemicEntityDetail>(await Controller(dal, bound.Etag).Update(Plain, Body(BindPlain)));

        Assert.Equal((200, bound.Etag), (status, same.Etag));
        Assert.Equal(counts, Counts(dal));
    }

    /// <summary>An empty pair asked to stay empty (explicit nulls) is no change; it is not a bind and not a refusal.</summary>
    [Fact]
    public async Task TestExplicitNullsOnAnEmptyPairAreANoOp()
    {
        var dal = Seed(nameof(TestExplicitNullsOnAnEmptyPairAreANoOp));
        var etag = await EtagOf(dal, Plain);
        var counts = Counts(dal);

        var (status, same) = Read<SystemicEntityDetail>(await Controller(dal, etag).Update(Plain,
            Body("""{"externalProvider":null,"externalId":null}""")));

        Assert.Equal((200, etag), (status, same.Etag));
        Assert.Equal(counts, Counts(dal));
    }

    /// <summary>A provider an importer writes is refused (400 <c>provider_reserved</c>) when a pair would be written.</summary>
    [Theory]
    [InlineData("JiraAssets")]
    [InlineData("jiraassets")]
    [InlineData("TrendMicroVisionOne")]
    public async Task TestBindingAReservedProviderIsRefused(string provider)
    {
        var dal = Seed(nameof(TestBindingAReservedProviderIsRefused) + provider);
        var etag = await EtagOf(dal, Plain);
        var counts = Counts(dal);

        var (status, error) = Read<SystemicError>(await Controller(dal, etag).Update(Plain,
            Body($$"""{"externalProvider":"{{provider}}","externalId":"obj-1"}""")));

        Assert.Equal((400, "provider_reserved"), (status, error.Error));
        Assert.Equal(counts, Counts(dal));
        Assert.Equal(etag, await EtagOf(dal, Plain));
    }

    /// <summary>A pair another entity holds is 409 <c>already_exists</c>, naming the holder only when the caller can see it.</summary>
    [Fact]
    public async Task TestBindingAPairAnotherEntityHoldsIsAConflictNamingOnlyAVisibleHolder()
    {
        var dal = Seed(nameof(TestBindingAPairAnotherEntityHoldsIsAConflictNamingOnlyAVisibleHolder));
        var etag = await EtagOf(dal, Plain);
        var counts = Counts(dal);

        var visible = Read<SystemicError>(await Controller(dal, etag).Update(Plain,
            Body("""{"externalProvider":"ExampleCmdb","externalId":"app-0001"}""")));
        var hidden = Read<SystemicError>(await Controller(dal, etag).Update(Plain,
            Body("""{"externalProvider":"ExampleCmdb","externalId":"app-0002"}""")));

        Assert.Equal((409, "already_exists", Portal), (visible.Status, visible.Value.Error, visible.Value.Id));
        Assert.Equal((409, "already_exists", (int?)null), (hidden.Status, hidden.Value.Error, hidden.Value.Id));
        Assert.Equal(counts, Counts(dal));
        Assert.Equal(etag, await EtagOf(dal, Plain));
    }

    [Fact]
    public async Task TestABindWithoutIfMatchIsPreconditionRequiredAndAStaleOneIsPreconditionFailed()
    {
        var dal = Seed(nameof(TestABindWithoutIfMatchIsPreconditionRequiredAndAStaleOneIsPreconditionFailed));
        var etag = await EtagOf(dal, Plain);
        var counts = Counts(dal);

        var missing = Read<SystemicError>(await Controller(dal).Update(Plain, Body(BindPlain)));
        var stale = Read<SystemicError>(await Controller(dal, "\"stale\"").Update(Plain, Body(BindPlain)));

        Assert.Equal(428, missing.Status);
        Assert.Equal(412, stale.Status);
        Assert.Equal(counts, Counts(dal));
        Assert.Equal(etag, await EtagOf(dal, Plain));
    }

    [Theory]
    [InlineData("""{"externalProvider":"ExampleCmdb"}""")]
    [InlineData("""{"externalId":"app-0003"}""")]
    [InlineData("""{"externalProvider":"ExampleCmdb","externalId":null}""")]
    [InlineData("""{"externalProvider":"bad provider","externalId":"app-0003"}""")]
    public async Task TestABindNeedsBothHalvesAndValidValues(string body)
    {
        var dal = Seed(nameof(TestABindNeedsBothHalvesAndValidValues) + body.Length);
        var etag = await EtagOf(dal, Plain);
        var counts = Counts(dal);

        var (status, error) = Read<SystemicError>(await Controller(dal, etag).Update(Plain, Body(body)));

        Assert.Equal((400, "invalid_field"), (status, error.Error));
        Assert.Equal(counts, Counts(dal));
    }

    /// <summary>An entity outside the scope is 404 on a bind, exactly as on any other write, whether or not it has a pair.</summary>
    [Fact]
    public async Task TestABindOnAnEntityOutsideTheScopeIsNotFound()
    {
        var dal = Seed(nameof(TestABindOnAnEntityOutsideTheScopeIsNotFound));
        var counts = Counts(dal);

        var (status, error) = Read<SystemicError>(await Controller(dal, "\"any\"").Update(OtherOrg, Body(BindPlain)));

        Assert.Equal((404, "not_found"), (status, error.Error));
        Assert.Equal(counts, Counts(dal));
        using var check = dal.GetContext(bypassEntityScope: true);
        Assert.Null(check.Entities.Single(e => e.Id == OtherOrg).ExternalId);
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
    /// when they match, the type never as a change, and a parent outside the scope is refused before it is compared.
    /// Since T719 (S82 D10) another <c>parentId</c> is a move rather than a flat 400, so it meets the placement rules:
    /// an application under an application is <c>type_not_allowed_here</c>, and nothing is written.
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
        Assert.Equal((400, "type_not_allowed_here"), (moved.Status, moved.Value.Error));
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
