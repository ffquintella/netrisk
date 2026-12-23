using System;
using System.Collections.Generic;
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
using ServerServices.Interfaces;
using ServerServices.Systemic;
using Xunit;
using Host = DAL.Entities.Host;

namespace API.Tests.APITests;

/// <summary>
/// T688 (S82 D5): a host with several applications on <c>/Systemic/v1/Hosts</c>, through the real service over an
/// in-memory database. <c>hosts.entity_id</c> stays the primary link; the others are <c>host_application_links</c> rows.
/// The caller sees the organization (10), the portal (11), its module (13), the CRM (14), the billing application (15)
/// and a unit (16); another application (12) and a hidden one (17) exist outside the scope. Host 1 is the register's,
/// host 2 is filed under the application outside the scope, host 3 under the unit. Every name, address and id is invented.
/// </summary>
[TestSubject(typeof(SystemicHostsController))]
public class SystemicHostEntityLinksTest : BaseControllerTest
{
    private const int Org = 10, Portal = 11, Other = 12, Module = 13, Crm = 14, Billing = 15, Unit = 16, Hidden = 17;
    private const int App01 = 1, Foreign = 2, Office = 3;
    private const string Provider = "ExampleCmdb";

    private static readonly int[] Wide = [Org, Portal, Module, Crm, Billing, Unit];
    private static readonly DateTime LongAgo = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static InMemoryDalService Seed(string name)
    {
        var dal = new InMemoryDalService(nameof(SystemicHostEntityLinksTest) + "." + name);
        using var ctx = dal.GetContext();
        foreach (var (id, type, parent) in new (int, string, int?)[]
                 {
                     (Org, "organization", null), (Portal, "application", Org), (Other, "application", Org),
                     (Module, "application", Portal), (Crm, "application", Org), (Billing, "application", Org),
                     (Unit, "organizationUnit", Org), (Hidden, "application", Org)
                 })
            ctx.Entities.Add(new Entity { Id = id, DefinitionName = type, DefinitionVersion = "2.12", Status = "active", Parent = parent });
        ctx.Hosts.AddRange(
            new Host
            {
                Id = App01, HostName = "app01", Ip = "192.0.2.10", Status = 1, Source = "systemic-api", EntityId = Portal,
                ExternalProvider = Provider, ExternalId = "srv-0001"
            },
            new Host
            {
                Id = Foreign, HostName = "other01", Ip = "192.0.2.20", Status = 1, Source = "manual", EntityId = Other,
                ExternalProvider = Provider, ExternalId = "srv-0003"
            },
            new Host { Id = Office, HostName = "office01", Ip = "192.0.2.30", Status = 1, Source = "manual", EntityId = Unit });
        ctx.SaveChanges();
        dal.Scope = EntityScope.ForEntities(Wide);
        return dal;
    }

    private static void Link(InMemoryDalService dal, int hostId, int entityId, string source, DateTime? lastSeen = null,
        int? connection = null)
    {
        using var ctx = dal.GetContext(bypassEntityScope: true);
        ctx.HostApplicationLinks.Add(new HostApplicationLink
        {
            HostId = hostId, EntityId = entityId, Source = source, ConnectionId = connection, CreatedAt = LongAgo,
            LastSeenAt = lastSeen
        });
        ctx.SaveChanges();
    }

    private static List<HostApplicationLink> Rows(InMemoryDalService dal, int hostId)
    {
        using var ctx = dal.GetContext(bypassEntityScope: true);
        return ctx.HostApplicationLinks.AsQueryable().Where(l => l.HostId == hostId).OrderBy(l => l.EntityId).ToList();
    }

    private static (int Hosts, int Audits, int Links) Counts(InMemoryDalService dal)
    {
        using var ctx = dal.GetContext(bypassEntityScope: true);
        return (ctx.Hosts.Count(), ctx.Audits.Count(), ctx.HostApplicationLinks.Count());
    }

    private static SystemicHostsController Controller(InMemoryDalService dal, string? ifMatch = null)
    {
        var service = new SystemicHostsService(dal, Substitute.For<IHostsService>());
        var controller = ResolveController<SystemicHostsController>(s => s.AddSingleton<ISystemicHostsService>(service));
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("Permission", "hosts"), new Claim("Permission", "hosts_create")], "Bearer"))
        };
        if (ifMatch is not null) http.Request.Headers.IfMatch = ifMatch;
        controller.ControllerContext = new ControllerContext { HttpContext = http };
        return controller;
    }

    private static (int Status, T Value) Read<T>(IActionResult result)
    {
        var answer = Assert.IsAssignableFrom<ObjectResult>(result);
        return (answer.StatusCode ?? StatusCodes.Status200OK, Assert.IsType<T>(answer.Value));
    }

    private static JsonElement Body(string json) => JsonDocument.Parse(json).RootElement;

    private static async Task<SystemicHostDetail> GetAsync(InMemoryDalService dal, int id) =>
        Read<SystemicHostDetail>(await Controller(dal).Get(id)).Value;

    private static async Task<(int Status, SystemicHostDetail Detail)> PatchAsync(InMemoryDalService dal, int id, string json)
    {
        var etag = (await GetAsync(dal, id)).Etag;
        return Read<SystemicHostDetail>(await Controller(dal, etag).Update(id, Body(json)));
    }

    private static async Task<SystemicError> RefusedPatchAsync(InMemoryDalService dal, int id, string json)
    {
        var etag = (await GetAsync(dal, id)).Etag;
        return Read<SystemicError>(await Controller(dal, etag).Update(id, Body(json))).Value;
    }

    private static IEnumerable<(int, string)> Pairs(IEnumerable<HostApplicationLink> rows) =>
        rows.Select(r => (r.EntityId, r.Source));

    /// <summary>The primary, then the set as read: <c>11 [11,14]</c>.</summary>
    private static string Shape(SystemicHostSummary summary) => $"{summary.EntityId} [{string.Join(",", summary.EntityIds)}]";

    private static string Shape(SystemicHostDetail detail) => Shape(detail.Summary);

    private static bool Recent(DateTime? at) => at is { } value && value > DateTime.UtcNow.AddHours(-1);

    // ---- create -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestACreateTakesTheFirstIdAsThePrimaryAndLinksTheOthersAsTheRegisters()
    {
        var dal = Seed(nameof(TestACreateTakesTheFirstIdAsThePrimaryAndLinksTheOthersAsTheRegisters));

        var (status, detail) = Read<SystemicHostDetail>(await Controller(dal).Create(Body(
            """{"hostName":"new01","ip":"192.0.2.50","entityIds":[11,15,14]}""")));

        Assert.Equal(201, status);
        Assert.Equal(Portal, detail.Summary.EntityId);
        Assert.Equal([Portal, Crm, Billing], detail.Summary.EntityIds);
        Assert.Equal(detail.Etag, (await GetAsync(dal, detail.Summary.Id)).Etag);
        var rows = Rows(dal, detail.Summary.Id);
        Assert.Equal([(Crm, "systemic-api"), (Billing, "systemic-api")], Pairs(rows));
        Assert.All(rows, r => Assert.Null(r.ConnectionId));
        Assert.All(rows, r => Assert.True(Recent(r.LastSeenAt), "a token's link is confirmed when written"));
    }

    [Fact]
    public async Task TestACreateNamingThePrimaryListsItFirstAndLinksEveryOtherId()
    {
        var dal = Seed(nameof(TestACreateNamingThePrimaryListsItFirstAndLinksEveryOtherId));

        var (status, detail) = Read<SystemicHostDetail>(await Controller(dal).Create(Body(
            """{"hostName":"new02","entityId":14,"entityIds":[15,11]}""")));

        Assert.Equal(201, status);
        Assert.Equal("14 [14,11,15]", Shape(detail));
        Assert.Equal([(Portal, "systemic-api"), (Billing, "systemic-api")], Pairs(Rows(dal, detail.Summary.Id)));
    }

    // ---- PATCH ------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The set is replaced: a listed application is added and the token's own link it no longer lists goes. An import's
    /// (<c>cmdb</c>, a rank-equal peer) is kept — S82 review: a token never removes what another register still states.
    /// The pre-review version of this test pinned the import's row going; that was the defect, not the contract.
    /// </summary>
    [Fact]
    public async Task TestAPatchReplacesTheSetTheCallerSees()
    {
        var dal = Seed(nameof(TestAPatchReplacesTheSetTheCallerSees));
        Link(dal, App01, Crm, "systemic-api", LongAgo);
        Link(dal, App01, Billing, "cmdb", LongAgo, connection: 5);
        var before = await GetAsync(dal, App01);

        var (status, detail) = await PatchAsync(dal, App01, """{"entityIds":[11,13]}""");

        Assert.Equal([Portal, Crm, Billing], before.Summary.EntityIds);
        Assert.Equal(200, status);
        Assert.Equal("11 [11,13,15]", Shape(detail));
        Assert.NotEqual(before.Etag, detail.Etag);
        Assert.Equal(detail.Etag, (await GetAsync(dal, App01)).Etag);
        Assert.Equal([(Module, "systemic-api"), (Billing, "cmdb")], Pairs(Rows(dal, App01)));
    }

    /// <summary>An import's row the set leaves out is kept untouched: its source, connection and last-seen stay.</summary>
    [Fact]
    public async Task TestAPatchLeavingOutAnImportsLinkKeepsItUntouched()
    {
        var dal = Seed(nameof(TestAPatchLeavingOutAnImportsLinkKeepsItUntouched));
        Link(dal, App01, Billing, "cmdb", LongAgo, connection: 5);

        var (status, detail) = await PatchAsync(dal, App01, """{"entityIds":[11]}""");

        Assert.Equal((200, "11 [11,15]"), (status, Shape(detail)));
        var kept = Assert.Single(Rows(dal, App01));
        Assert.Equal((Billing, "cmdb", (int?)5, (DateTime?)LongAgo), (kept.EntityId, kept.Source, kept.ConnectionId, kept.LastSeenAt));
    }

    /// <summary>The token's own row the set leaves out goes, while a person's and an import's rows beside it stay.</summary>
    [Fact]
    public async Task TestAPatchRemovesOnlyItsOwnLinkBesideAnImportsAndAPersons()
    {
        var dal = Seed(nameof(TestAPatchRemovesOnlyItsOwnLinkBesideAnImportsAndAPersons));
        Link(dal, App01, Crm, "systemic-api", LongAgo);
        Link(dal, App01, Billing, "cmdb", LongAgo, connection: 5);
        Link(dal, App01, Module, "manual", LongAgo);

        var (status, detail) = await PatchAsync(dal, App01, """{"entityIds":[11]}""");

        Assert.Equal((200, "11 [11,13,15]"), (status, Shape(detail)));
        Assert.Equal([(Module, "manual"), (Billing, "cmdb")], Pairs(Rows(dal, App01)));
    }

    /// <summary>A set that leaves the current primary out keeps it: the primary is always part of the set.</summary>
    [Fact]
    public async Task TestAPatchWhoseSetLeavesThePrimaryOutKeepsItAndAddsTheRest()
    {
        var dal = Seed(nameof(TestAPatchWhoseSetLeavesThePrimaryOutKeepsItAndAddsTheRest));

        var (status, detail) = await PatchAsync(dal, App01, """{"entityIds":[14]}""");

        Assert.Equal(200, status);
        Assert.Equal("11 [11,14]", Shape(detail));
        Assert.Equal([(Crm, "systemic-api")], Pairs(Rows(dal, App01)));
    }

    [Fact]
    public async Task TestAPatchNamingANewPrimaryMovesItAndLinksTheOldOneWhenListed()
    {
        var dal = Seed(nameof(TestAPatchNamingANewPrimaryMovesItAndLinksTheOldOneWhenListed));

        var (status, detail) = await PatchAsync(dal, App01, """{"entityId":14,"entityIds":[11]}""");

        Assert.Equal(200, status);
        Assert.Equal("14 [14,11]", Shape(detail));
        Assert.Equal([(Portal, "systemic-api")], Pairs(Rows(dal, App01)));
    }

    /// <summary>A link to an entity outside the scope is neither listed, nor hashed, nor removed by a set that leaves it out.</summary>
    [Fact]
    public async Task TestALinkOutsideTheScopeIsKeptAndHidden()
    {
        var dal = Seed(nameof(TestALinkOutsideTheScopeIsKeptAndHidden));
        Link(dal, App01, Hidden, "cmdb", LongAgo, connection: 5);
        Link(dal, App01, Crm, "systemic-api", LongAgo);

        var read = await GetAsync(dal, App01);
        var (status, detail) = await PatchAsync(dal, App01, """{"entityIds":[11]}""");

        Assert.Equal([Portal, Crm], read.Summary.EntityIds);
        Assert.Equal((200, "11 [11]"), (status, Shape(detail)));
        var kept = Assert.Single(Rows(dal, App01));
        Assert.Equal((Hidden, "cmdb", (int?)5, (DateTime?)LongAgo), (kept.EntityId, kept.Source, kept.ConnectionId, kept.LastSeenAt));
        dal.Scope = EntityScope.Unrestricted;
        Assert.Equal([Portal, Hidden], (await GetAsync(dal, App01)).Summary.EntityIds);
    }

    [Theory]
    [InlineData("""{"entityIds":[]}""")]
    [InlineData("""{"entityIds":null}""")]
    [InlineData("""{"entityIds":14}""")]
    [InlineData("""{"entityIds":["14"]}""")]
    [InlineData("""{"entityIds":[0]}""")]
    [InlineData("""{"entityIds":[14,14,14,14,14,14,14,14,14,14,14,14,14,14,14,14,14,14,14,14,11]}""")]
    public async Task TestASetOtherThanOneToTwentyIdsIsRefused(string json)
    {
        var dal = Seed(nameof(TestASetOtherThanOneToTwentyIdsIsRefused) + Guid.NewGuid());
        var before = Counts(dal);

        var error = await RefusedPatchAsync(dal, App01, json);

        Assert.Equal("invalid_field", error.Error);
        Assert.Contains("entityIds", error.Message);
        Assert.Equal(before, Counts(dal));
    }

    /// <summary>The bound counts the ids as sent (T686's rule): twenty entries, duplicates included, are accepted.</summary>
    [Fact]
    public async Task TestTwentyIdsAreAccepted()
    {
        var dal = Seed(nameof(TestTwentyIdsAreAccepted));

        var (status, detail) = await PatchAsync(dal, App01,
            """{"entityIds":[14,14,14,14,14,14,14,14,14,14,14,14,14,14,14,14,14,14,14,11]}""");

        Assert.Equal((200, "11 [11,14]"), (status, Shape(detail)));
    }

    [Fact]
    public async Task TestTwentyOneIdsAreRefusedOnCreateAndUpsertBeforeAnythingIsRead()
    {
        var dal = Seed(nameof(TestTwentyOneIdsAreRefusedOnCreateAndUpsertBeforeAnythingIsRead));
        var before = Counts(dal);
        const string tooMany = """{"hostName":"new03","entityIds":[1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,21]}""";

        var create = Read<SystemicError>(await Controller(dal).Create(Body(tooMany)));
        var put = Read<SystemicError>(await Controller(dal).UpsertByExternal(Provider, "srv-0001", Body(tooMany)));

        Assert.Equal((400, "invalid_field"), (create.Status, create.Value.Error));
        Assert.Equal((400, "invalid_field"), (put.Status, put.Value.Error));
        Assert.Equal(before, Counts(dal));
    }

    [Fact]
    public async Task TestAnIdThatNamesNoApplicationIsTheWrongType()
    {
        var dal = Seed(nameof(TestAnIdThatNamesNoApplicationIsTheWrongType));
        var before = Counts(dal);

        var unit = await RefusedPatchAsync(dal, App01, """{"entityIds":[11,16]}""");
        var created = Read<SystemicError>(await Controller(dal).Create(Body("""{"hostName":"new04","entityIds":[11,16]}""")));
        dal.Scope = EntityScope.Unrestricted;
        var nothing = await RefusedPatchAsync(dal, App01, """{"entityIds":[11,999]}""");

        Assert.Equal("wrong_type", unit.Error);
        Assert.Equal((400, "wrong_type"), (created.Status, created.Value.Error));
        Assert.Equal("wrong_type", nothing.Error);
        Assert.Equal(before, Counts(dal));
    }

    /// <summary>
    /// The primary keeps the rule <c>entityId</c> always had (any entity in the scope), so a caller may send back the set it
    /// read for a host filed under a unit; every other id must be an application.
    /// </summary>
    [Fact]
    public async Task TestAPrimaryThatIsNotAnApplicationCanBeEchoedInTheSet()
    {
        var dal = Seed(nameof(TestAPrimaryThatIsNotAnApplicationCanBeEchoedInTheSet));

        var read = await GetAsync(dal, Office);
        var (status, detail) = await PatchAsync(dal, Office, """{"entityIds":[16,14]}""");

        Assert.Equal([Unit], read.Summary.EntityIds);
        Assert.Equal((200, "16 [16,14]"), (status, Shape(detail)));
    }

    /// <summary>Scope before existence (S77 D6): an id outside the scope is refused alike whether or not it exists, and before any type.</summary>
    [Fact]
    public async Task TestAnIdOutsideTheScopeIsForbiddenBeforeItsExistenceOrType()
    {
        var dal = Seed(nameof(TestAnIdOutsideTheScopeIsForbiddenBeforeItsExistenceOrType));
        var before = Counts(dal);

        var existing = await RefusedPatchAsync(dal, App01, """{"entityIds":[11,12]}""");
        var missing = await RefusedPatchAsync(dal, App01, """{"entityIds":[11,999]}""");
        var typedFirst = await RefusedPatchAsync(dal, App01, """{"entityIds":[16,12]}""");
        var created = Read<SystemicError>(await Controller(dal).Create(Body("""{"hostName":"new05","entityIds":[11,999]}""")));
        dal.Scope = EntityScope.ForEntities([.. Wide, 998]);
        var inScopeMissing = await RefusedPatchAsync(dal, App01, """{"entityIds":[11,998]}""");

        Assert.Equal("entity_outside_scope", existing.Error);
        Assert.Equal(existing, missing);
        Assert.Equal(existing, typedFirst);
        Assert.Equal(403, created.Status);
        Assert.Equal(existing, created.Value);
        Assert.Equal("wrong_type", inScopeMissing.Error);
        Assert.Equal(before, Counts(dal));
    }

    [Fact]
    public async Task TestAManualLinkIsNeitherRemovedNorClaimedByAToken()
    {
        var dal = Seed(nameof(TestAManualLinkIsNeitherRemovedNorClaimedByAToken));
        Link(dal, App01, Billing, "manual");

        var (leftOutStatus, leftOut) = await PatchAsync(dal, App01, """{"entityIds":[11]}""");
        var (listedStatus, listed) = await PatchAsync(dal, App01, """{"entityIds":[11,15]}""");

        Assert.Equal((200, "11 [11,15]"), (leftOutStatus, Shape(leftOut)));
        Assert.Equal((200, leftOut.Etag), (listedStatus, listed.Etag));
        var row = Assert.Single(Rows(dal, App01));
        Assert.Equal((Billing, "manual", (int?)null, (DateTime?)null), (row.EntityId, row.Source, row.ConnectionId, row.LastSeenAt));
    }

    /// <summary>
    /// An import's link the token lists becomes the token's (same rank, S82 D5): it is confirmed by the token from now on,
    /// so it does not age out of the risk index when the import stops. Nothing the caller reads changes, so neither does the tag.
    /// </summary>
    [Fact]
    public async Task TestAnImportsLinkTheTokenListsBecomesTheTokensWithoutANewEtag()
    {
        var dal = Seed(nameof(TestAnImportsLinkTheTokenListsBecomesTheTokensWithoutANewEtag));
        Link(dal, App01, Billing, "cmdb", LongAgo, connection: 5);
        var before = await GetAsync(dal, App01);

        var (status, detail) = await PatchAsync(dal, App01, """{"entityIds":[11,15]}""");

        Assert.Equal((200, before.Etag), (status, detail.Etag));
        var row = Assert.Single(Rows(dal, App01));
        Assert.Equal((Billing, "systemic-api", (int?)null), (row.EntityId, row.Source, row.ConnectionId));
        Assert.True(Recent(row.LastSeenAt));
    }

    /// <summary>
    /// A set naming the token's own links again confirms them (their last-seen stamp, which the CMDB-REL window reads) and
    /// writes no audit row: the stamp is churn, as the governance trail already treats it.
    /// </summary>
    [Fact]
    public async Task TestAListedLinkIsConfirmedWithoutAnAuditRowOrANewEtag()
    {
        var dal = Seed(nameof(TestAListedLinkIsConfirmedWithoutAnAuditRowOrANewEtag));
        Link(dal, App01, Crm, "systemic-api", LongAgo);
        var before = await GetAsync(dal, App01);
        var counts = Counts(dal);

        var (status, detail) = await PatchAsync(dal, App01, """{"entityIds":[11,14]}""");

        Assert.Equal((200, before.Etag), (status, detail.Etag));
        Assert.Equal(counts, Counts(dal));
        Assert.True(Recent(Assert.Single(Rows(dal, App01)).LastSeenAt));
    }

    // ---- PUT by-external --------------------------------------------------------------------------------------------

    /// <summary>The idempotence proof with links (S82 D1.5): two equal PUTs, one host, one link row, one tag, no audit row on the second.</summary>
    [Fact]
    public async Task TestTwoEqualPutsWithASetWriteOneHostAndOneLinkAndAnswerTheSameEtag()
    {
        var dal = Seed(nameof(TestTwoEqualPutsWithASetWriteOneHostAndOneLinkAndAnswerTheSameEtag));
        var before = Counts(dal);
        const string json = """{"hostName":"new06","ip":"192.0.2.60","entityIds":[11,14]}""";

        var (firstStatus, first) = Read<SystemicHostDetail>(await Controller(dal).UpsertByExternal(Provider, "srv-0100", Body(json)));
        var afterFirst = Counts(dal);
        var (secondStatus, second) = Read<SystemicHostDetail>(await Controller(dal, first.Etag)
            .UpsertByExternal(Provider, "srv-0100", Body(json)));

        Assert.Equal((201, 200), (firstStatus, secondStatus));
        Assert.Equal(first.Etag, second.Etag);
        Assert.Equal([Portal, Crm], second.Summary.EntityIds);
        Assert.Equal((before.Hosts + 1, before.Links + 1), (afterFirst.Hosts, afterFirst.Links));
        Assert.Equal(afterFirst, Counts(dal));
        Assert.Equal([(Crm, "systemic-api")], Pairs(Rows(dal, first.Summary.Id)));
    }

    [Fact]
    public async Task TestAPutThatFindsTheHostReplacesItsSet()
    {
        var dal = Seed(nameof(TestAPutThatFindsTheHostReplacesItsSet));
        Link(dal, App01, Crm, "systemic-api", LongAgo);
        var etag = (await GetAsync(dal, App01)).Etag;

        var (status, detail) = Read<SystemicHostDetail>(await Controller(dal, etag)
            .UpsertByExternal(Provider, "srv-0001", Body("""{"hostName":"app01","entityIds":[11,15]}""")));

        Assert.Equal((200, "11 [11,15]"), (status, Shape(detail)));
        Assert.Equal([(Billing, "systemic-api")], Pairs(Rows(dal, App01)));
    }

    // ---- ETag -------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Each caller's tag covers the set it reads: a narrower token's tag ignores a link it cannot see — before and after —
    /// and stays good for its writes, while the wider token's moves with the link.
    /// </summary>
    [Fact]
    public async Task TestTheEtagCoversTheLinksEachCallerSeesAndNoOther()
    {
        var dal = Seed(nameof(TestTheEtagCoversTheLinksEachCallerSeesAndNoOther));
        int[] narrow = [Org, Portal, Module];
        dal.Scope = EntityScope.ForEntities(narrow);
        var narrowBefore = await GetAsync(dal, App01);
        dal.Scope = EntityScope.ForEntities(Wide);
        var wideBefore = await GetAsync(dal, App01);

        Link(dal, App01, Crm, "systemic-api", LongAgo);
        var wideLinked = await GetAsync(dal, App01);
        Link(dal, App01, Hidden, "cmdb", LongAgo);
        var wideHidden = await GetAsync(dal, App01);
        dal.Scope = EntityScope.ForEntities(narrow);
        var narrowAfter = await GetAsync(dal, App01);
        var (status, _) = Read<SystemicHostDetail>(await Controller(dal, narrowAfter.Etag)
            .Update(App01, Body("""{"comment":"Seen by a narrower token"}""")));

        Assert.Equal(wideBefore.Etag, narrowBefore.Etag);
        Assert.Equal([Portal, Crm], wideLinked.Summary.EntityIds);
        Assert.NotEqual(wideBefore.Etag, wideLinked.Etag);
        Assert.Equal(wideLinked.Etag, wideHidden.Etag);
        Assert.Equal([Portal], narrowAfter.Summary.EntityIds);
        Assert.Equal(narrowBefore.Etag, narrowAfter.Etag);
        Assert.Equal(200, status);
    }

    // ---- compatibility and visibility ---------------------------------------------------------------------------------

    /// <summary>A body without <c>entityIds</c> works as before T688 and leaves every link exactly as it was.</summary>
    [Fact]
    public async Task TestABodyWithoutTheSetLeavesTheLinksAlone()
    {
        var dal = Seed(nameof(TestABodyWithoutTheSetLeavesTheLinksAlone));
        Link(dal, App01, Crm, "systemic-api", LongAgo);
        Link(dal, App01, Billing, "cmdb", LongAgo, connection: 5);

        var (commentStatus, commented) = await PatchAsync(dal, App01, """{"comment":"An older client"}""");
        var (movedStatus, moved) = await PatchAsync(dal, App01, """{"entityId":13}""");
        var (createdStatus, created) = Read<SystemicHostDetail>(await Controller(dal).Create(Body(
            """{"hostName":"old01","entityId":11}""")));

        Assert.Equal((200, "11 [11,14,15]"), (commentStatus, Shape(commented)));
        Assert.Equal((200, "13 [13,14,15]"), (movedStatus, Shape(moved)));
        Assert.Equal((201, "11 [11]"), (createdStatus, Shape(created)));
        Assert.Equal(
            [(Crm, "systemic-api", (DateTime?)LongAgo), (Billing, "cmdb", (DateTime?)LongAgo)],
            Rows(dal, App01).Select(r => (r.EntityId, r.Source, r.LastSeenAt)));
        Assert.Empty(Rows(dal, created.Summary.Id));
    }

    /// <summary>Visibility still follows the primary (S82 Q3, pending): a link to an entity in the scope reveals nothing.</summary>
    [Fact]
    public async Task TestAHostWhosePrimaryIsOutsideTheScopeStaysNotFoundWhateverItLinks()
    {
        var dal = Seed(nameof(TestAHostWhosePrimaryIsOutsideTheScopeStaysNotFoundWhateverItLinks));
        Link(dal, Foreign, Portal, "systemic-api", LongAgo);
        var missing = Read<SystemicError>(await Controller(dal).Get(999));

        var read = Read<SystemicError>(await Controller(dal).Get(Foreign));
        var patch = Read<SystemicError>(await Controller(dal, "\"x\"").Update(Foreign, Body("""{"entityIds":[11]}""")));
        var put = Read<SystemicError>(await Controller(dal, "\"x\"").UpsertByExternal(Provider, "srv-0003", Body("""{"entityIds":[11]}""")));
        var all = Read<SystemicPage<SystemicHostSummary>>(await Controller(dal).List()).Value;
        var byPortal = Read<SystemicPage<SystemicHostSummary>>(await Controller(dal).List(entityId: Portal)).Value;

        Assert.Equal(404, read.Status);
        Assert.Equal(missing, read);
        Assert.Equal(missing, patch);
        Assert.Equal(missing, put);
        Assert.DoesNotContain(Foreign, all.Items.Select(h => h.Id));
        Assert.Equal([App01], byPortal.Items.Select(h => h.Id));
        Assert.Equal([(Portal, "systemic-api")], Pairs(Rows(dal, Foreign)));
    }

    [Fact]
    public async Task TestTheListCarriesEachHostsVisibleSet()
    {
        var dal = Seed(nameof(TestTheListCarriesEachHostsVisibleSet));
        Link(dal, App01, Crm, "systemic-api", LongAgo);
        Link(dal, App01, Hidden, "cmdb", LongAgo);
        Link(dal, Office, Billing, "manual");

        var page = Read<SystemicPage<SystemicHostSummary>>(await Controller(dal).List()).Value;

        Assert.Equal(["1: 11 [11,14]", "3: 16 [16,15]"], page.Items.Select(h => h.Id + ": " + Shape(h)));
        Assert.Equal((await GetAsync(dal, App01)).Etag, page.Items.Single(h => h.Id == App01).Etag);
    }

    /// <summary>The primary cannot be cleared while a set is given: the set always holds it.</summary>
    [Fact]
    public async Task TestClearingThePrimaryWhileGivingASetIsRefused()
    {
        var dal = Seed(nameof(TestClearingThePrimaryWhileGivingASetIsRefused));
        dal.Scope = EntityScope.Unrestricted;
        var before = Counts(dal);

        var error = await RefusedPatchAsync(dal, App01, """{"entityId":null,"entityIds":[11]}""");

        Assert.Equal("invalid_field", error.Error);
        Assert.Contains("entityId", error.Message);
        Assert.Equal(before, Counts(dal));
        Assert.Equal(Portal, (await GetAsync(dal, App01)).Summary.EntityId);
    }
}
