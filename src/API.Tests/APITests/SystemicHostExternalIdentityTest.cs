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
/// T682 (S82 D1): a host's external identity on <c>/Systemic/v1/Hosts</c>, through the real service over an in-memory
/// database. The caller sees the organization (10), the portal (11) and its module (13); the host on another application
/// (12) exists but is outside the scope. The register is <c>ExampleCmdb</c>; host 4 came from the Jira import, host 7 from
/// a scanner that also recorded it in <c>host_external_ids</c>. Every name, address and id here is invented.
/// </summary>
[TestSubject(typeof(SystemicHostsController))]
public class SystemicHostExternalIdentityTest : BaseControllerTest
{
    private const int Org = 10, Portal = 11, Other = 12, Module = 13;
    private const int App01 = 1, Db01 = 2, Foreign = 3, Imported = 4, Web1 = 5, Web2 = 6, Scanned = 7;
    private const string Provider = "ExampleCmdb";

    private static InMemoryDalService Seed(string name)
    {
        var dal = new InMemoryDalService(nameof(SystemicHostExternalIdentityTest) + "." + name);
        using var ctx = dal.GetContext();
        foreach (var (id, parent) in new (int, int?)[] { (Org, null), (Portal, Org), (Other, Org), (Module, Portal) })
            ctx.Entities.Add(new Entity { Id = id, DefinitionName = "application", DefinitionVersion = "2.10", Status = "active", Parent = parent });
        ctx.Hosts.AddRange(
            new Host
            {
                Id = App01, HostName = "app01", Ip = "192.0.2.10", Fqdn = "app01.example.com", MacAddress = "00:00:5e:00:53:01",
                Status = 1, Source = "systemic-api", EntityId = Portal, ExternalProvider = Provider, ExternalId = "srv-0001"
            },
            new Host { Id = Db01, HostName = "db01", Ip = "192.0.2.11", Status = 1, Source = "manual", EntityId = Module },
            new Host
            {
                Id = Foreign, HostName = "other01", Ip = "192.0.2.20", Fqdn = "other.example.com", MacAddress = "00-00-5E-00-53-09",
                Status = 1, Source = "manual", EntityId = Other, ExternalProvider = Provider, ExternalId = "srv-0003"
            },
            new Host
            {
                Id = Imported, HostName = "jira01", Ip = "192.0.2.12", Status = 1, Source = "JiraAssets", EntityId = Portal,
                ExternalProvider = "JiraAssets", ExternalId = "OBJ-0004"
            },
            new Host { Id = Web1, HostName = "web", Ip = "192.0.2.30", Status = 1, Source = "manual", EntityId = Portal },
            new Host { Id = Web2, HostName = "web", Ip = "192.0.2.31", Status = 1, Source = "manual", EntityId = Portal },
            new Host
            {
                Id = Scanned, HostName = "vend01", Ip = "192.0.2.40", Status = 1, Source = "scanner", EntityId = Portal,
                ExternalProvider = "TenableVulnerabilityManagement", ExternalId = "asset-0007"
            });
        ctx.HostExternalIds.Add(new HostExternalId
        {
            Id = 1, HostId = Scanned, Provider = "ExampleScanner", ExternalId = "dev-0007", ConnectionId = null,
            FirstSeenAt = new DateTime(2026, 1, 1), LastSeenAt = new DateTime(2026, 1, 1), CreatedAt = new DateTime(2026, 1, 1)
        });
        ctx.SaveChanges();
        dal.Scope = EntityScope.ForEntities([Org, Portal, Module]);
        return dal;
    }

    private static SystemicHostsController Controller(InMemoryDalService dal, string? ifMatch = null,
        string? ifNoneMatch = null, IExternalIdentityLock? identityLock = null)
    {
        var service = new SystemicHostsService(dal, Substitute.For<IHostsService>(), identityLock);
        var controller = ResolveController<SystemicHostsController>(s => s.AddSingleton<ISystemicHostsService>(service));
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("Permission", "hosts"), new Claim("Permission", "hosts_create")], "Bearer"))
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

    private static (int Hosts, int Audits) Counts(InMemoryDalService dal)
    {
        using var ctx = dal.GetContext(bypassEntityScope: true);
        return (ctx.Hosts.Count(), ctx.Audits.Count());
    }

    private static List<int> Ids(IActionResult result) =>
        Read<SystemicPage<SystemicHostSummary>>(result).Value.Items.Select(h => h.Id).ToList();

    private static async Task<string> EtagOf(InMemoryDalService dal, int id) =>
        Read<SystemicHostDetail>(await Controller(dal).Get(id)).Value.Etag;

    private const string NewHost = """{"hostName":"new01","ip":"192.0.2.50","macAddress":"00:00:5e:00:53:50","entityId":11,"comment":"Made by a register"}""";

    // ---- read -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestTheIdentityIsReadInTheSummaryAndTheDetail()
    {
        var dal = Seed(nameof(TestTheIdentityIsReadInTheSummaryAndTheDetail));

        var (_, detail) = Read<SystemicHostDetail>(await Controller(dal).Get(App01));
        var (_, page) = Read<SystemicPage<SystemicHostSummary>>(await Controller(dal).List());

        Assert.Equal((Provider, "srv-0001"), (detail.Summary.ExternalProvider, detail.Summary.ExternalId));
        var plain = page.Items.Single(i => i.Id == Db01);
        Assert.Equal((null, null), (plain.ExternalProvider, plain.ExternalId));
        Assert.Equal(("JiraAssets", "OBJ-0004"), page.Items.Where(i => i.Id == Imported).Select(i => (i.ExternalProvider, i.ExternalId)).Single());
    }

    [Fact]
    public async Task TestTheEtagCoversTheIdentity()
    {
        var dal = Seed(nameof(TestTheEtagCoversTheIdentity));
        var before = await EtagOf(dal, App01);

        await using (var ctx = dal.GetContext(bypassEntityScope: true))
        {
            ctx.Hosts.Single(h => h.Id == App01).ExternalId = "srv-0009";
            await ctx.SaveChangesAsync();
        }

        Assert.NotEqual(before, await EtagOf(dal, App01));
    }

    /// <summary>
    /// Exact, within the scope, and over both stores: the host's own record (written by this API and by the Jira import)
    /// and <c>host_external_ids</c> (written by the scanner chain). A legacy imported host is found by its own pair.
    /// </summary>
    [Fact]
    public async Task TestTheListFiltersByTheExactPairWithinTheScopeOverBothStores()
    {
        var dal = Seed(nameof(TestTheListFiltersByTheExactPairWithinTheScopeOverBothStores));

        var (_, found) = Read<SystemicPage<SystemicHostSummary>>(await Controller(dal).List(externalProvider: Provider, externalId: "srv-0001"));
        var foreign = Read<SystemicPage<SystemicHostSummary>>(await Controller(dal).List(externalProvider: Provider, externalId: "srv-0003")).Value;
        var missing = Read<SystemicPage<SystemicHostSummary>>(await Controller(dal).List(externalProvider: Provider, externalId: "srv-0404")).Value;

        Assert.Equal([App01], found.Items.Select(i => i.Id));
        Assert.Equal(1, found.Total);
        Assert.Empty(foreign.Items);
        Assert.Equal(0, foreign.Total);
        Assert.Equal(missing, foreign with { Items = missing.Items });
        Assert.Empty(Ids(await Controller(dal).List(externalProvider: Provider, externalId: "SRV-0001")));
        Assert.Equal([Imported], Ids(await Controller(dal).List(externalProvider: "JiraAssets", externalId: "OBJ-0004")));
        Assert.Equal([Scanned], Ids(await Controller(dal).List(externalProvider: "ExampleScanner", externalId: "dev-0007")));
        Assert.Equal([Scanned], Ids(await Controller(dal).List(externalProvider: "TenableVulnerabilityManagement", externalId: "asset-0007")));
    }

    [Theory]
    [InlineData(Provider, null)]
    [InlineData(null, "srv-0001")]
    [InlineData("Example Cmdb", "srv-0001")]
    [InlineData(Provider, "srv-0001 ")]
    public async Task TestTheListFilterNeedsAValidPair(string? provider, string? externalId)
    {
        var dal = Seed(nameof(TestTheListFilterNeedsAValidPair) + provider + externalId);

        var (status, error) = Read<SystemicError>(await Controller(dal).List(externalProvider: provider, externalId: externalId));

        Assert.Equal((400, "invalid_parameter"), (status, error.Error));
    }

    // ---- POST -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestACreateMayCarryTheIdentity()
    {
        var dal = Seed(nameof(TestACreateMayCarryTheIdentity));

        var (status, detail) = Read<SystemicHostDetail>(await Controller(dal).Create(Body(
            """{"hostName":"new01","entityId":11,"externalProvider":"ExampleCmdb","externalId":"srv-0100"}""")));

        Assert.Equal(201, status);
        Assert.Equal((Provider, "srv-0100"), (detail.Summary.ExternalProvider, detail.Summary.ExternalId));
        using var check = dal.GetContext(bypassEntityScope: true);
        var stored = check.Hosts.Single(h => h.Id == detail.Summary.Id);
        Assert.Equal((Provider, "srv-0100", "systemic-api"), (stored.ExternalProvider, stored.ExternalId, stored.Source));
        Assert.Empty(check.HostExternalIds.Where(x => x.HostId == detail.Summary.Id));
    }

    [Theory]
    [InlineData("""{"externalProvider":"ExampleCmdb"}""")]
    [InlineData("""{"externalId":"srv-0100"}""")]
    [InlineData("""{"externalProvider":"ExampleCmdb","externalId":null}""")]
    [InlineData("""{"externalProvider":"Example Cmdb","externalId":"srv-0100"}""")]
    [InlineData("""{"externalProvider":"A123456789B123456789C123456789D12","externalId":"srv-0100"}""")]
    [InlineData("""{"externalProvider":7,"externalId":"srv-0100"}""")]
    [InlineData("""{"externalProvider":"ExampleCmdb","externalId":""}""")]
    [InlineData("""{"externalProvider":"ExampleCmdb","externalId":" srv-0100"}""")]
    [InlineData("""{"externalProvider":"ExampleCmdb","externalId":"srv\u00070100"}""")]
    [InlineData("""{"externalProvider":"ExampleCmdb","externalId":"x123456789x123456789x123456789x123456789x123456789x123456789x123456789x123456789x123456789x123456789x123456789x123456789x12345678"}""")]
    public async Task TestACreateRefusesAHalfOrMalformedIdentity(string identity)
    {
        var dal = Seed(nameof(TestACreateRefusesAHalfOrMalformedIdentity) + identity.GetHashCode());
        var before = Counts(dal);
        var body = """{"hostName":"new01","entityId":11,""" + identity.TrimStart('{');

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

        var (status, detail) = Read<SystemicHostDetail>(await Controller(dal).UpsertByExternal(provider, externalId,
            Body("""{"hostName":"new01","entityId":11}""")));

        Assert.Equal(201, status);
        Assert.Equal((provider, externalId), (detail.Summary.ExternalProvider, detail.Summary.ExternalId));
    }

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
            $$"""{"hostName":"new01","entityId":11,"externalProvider":"{{provider}}","externalId":"asset-1"}""")));
        var put = Read<SystemicError>(await Controller(dal).UpsertByExternal(provider, "asset-1", Body(NewHost)));
        var bind = Read<SystemicError>(await Controller(dal, await EtagOf(dal, Db01)).Update(Db01, Body(
            $$"""{"externalProvider":"{{provider}}","externalId":"asset-1"}""")));

        Assert.Equal((400, "provider_reserved"), (post.Status, post.Value.Error));
        Assert.Equal((400, "provider_reserved"), (put.Status, put.Value.Error));
        Assert.Equal((400, "provider_reserved"), (bind.Status, bind.Value.Error));
        Assert.Equal(before, Counts(dal));
    }

    /// <summary>A pair another host holds — on its record or in <c>host_external_ids</c> — is 409, naming only a visible host.</summary>
    [Fact]
    public async Task TestACreateWithATakenIdentityIsAConflictNamingOnlyAVisibleHost()
    {
        var dal = Seed(nameof(TestACreateWithATakenIdentityIsAConflictNamingOnlyAVisibleHost));
        var before = Counts(dal);

        var visible = Read<SystemicError>(await Controller(dal).Create(Body(
            """{"hostName":"copy","entityId":11,"externalProvider":"ExampleCmdb","externalId":"srv-0001"}""")));
        var hidden = Read<SystemicError>(await Controller(dal).Create(Body(
            """{"hostName":"copy","entityId":11,"externalProvider":"ExampleCmdb","externalId":"srv-0003"}""")));
        var scanned = Read<SystemicError>(await Controller(dal).Create(Body(
            """{"hostName":"copy","entityId":11,"externalProvider":"ExampleScanner","externalId":"dev-0007"}""")));

        Assert.Equal((409, "already_exists", App01), (visible.Status, visible.Value.Error, visible.Value.Id));
        Assert.Equal((409, "already_exists", (int?)null), (hidden.Status, hidden.Value.Error, hidden.Value.Id));
        Assert.Equal((409, "already_exists", Scanned), (scanned.Status, scanned.Value.Error, scanned.Value.Id));
        Assert.Equal(before, Counts(dal));
    }

    [Fact]
    public async Task TestAnUnknownFieldIsStillRefused()
    {
        var dal = Seed(nameof(TestAnUnknownFieldIsStillRefused));
        var before = Counts(dal);

        var post = Read<SystemicError>(await Controller(dal).Create(Body("""{"hostName":"new01","externalKey":"srv-0100"}""")));
        var put = Read<SystemicError>(await Controller(dal).UpsertByExternal(Provider, "srv-0100",
            Body("""{"hostName":"new01","criticality":5}""")));

        Assert.Equal((400, "unknown_field"), (post.Status, post.Value.Error));
        Assert.Equal((400, "unknown_field"), (put.Status, put.Value.Error));
        Assert.Equal(before, Counts(dal));
    }

    // ---- PATCH: bind once, then immutable -------------------------------------------------------------------------

    /// <summary>
    /// D1.3/D1.6: a host with no identity takes one through <c>PATCH</c> with <c>If-Match</c>, once. From then on the pair
    /// never changes or clears, the same pair is a no-op, and the upsert finds the host by it.
    /// </summary>
    [Fact]
    public async Task TestAPatchBindsAnEmptyPairOnceThenItIsImmutable()
    {
        var dal = Seed(nameof(TestAPatchBindsAnEmptyPairOnceThenItIsImmutable));
        var before = await EtagOf(dal, Db01);
        var pair = Body("""{"externalProvider":"ExampleCmdb","externalId":"srv-0002"}""");

        Assert.Equal(428, Read<SystemicError>(await Controller(dal).Update(Db01, pair)).Status);
        var (status, bound) = Read<SystemicHostDetail>(await Controller(dal, before).Update(Db01, pair));

        Assert.Equal(200, status);
        Assert.Equal((Provider, "srv-0002"), (bound.Summary.ExternalProvider, bound.Summary.ExternalId));
        Assert.NotEqual(before, bound.Etag);

        var changed = Read<SystemicError>(await Controller(dal, bound.Etag).Update(Db01,
            Body("""{"externalProvider":"ExampleCmdb","externalId":"srv-0009"}""")));
        var cleared = Read<SystemicError>(await Controller(dal, bound.Etag).Update(Db01,
            Body("""{"externalProvider":null,"externalId":null}""")));
        var (sameStatus, same) = Read<SystemicHostDetail>(await Controller(dal, bound.Etag).Update(Db01,
            Body("""{"comment":"Bound","externalProvider":"ExampleCmdb","externalId":"srv-0002"}""")));
        var found = Read<SystemicError>(await Controller(dal).UpsertByExternal(Provider, "srv-0002", Body("""{"hostName":"db01"}""")));

        Assert.Equal((400, "identity_immutable"), (changed.Status, changed.Value.Error));
        Assert.Equal((400, "identity_immutable"), (cleared.Status, cleared.Value.Error));
        Assert.Equal((200, "Bound", "srv-0002"), (sameStatus, same.Comment, same.Summary.ExternalId));
        Assert.Equal((428, same.Etag), (found.Status, found.Value.Etag));
        using var check = dal.GetContext(bypassEntityScope: true);
        var stored = check.Hosts.Single(h => h.Id == Db01);
        Assert.Equal((Provider, "srv-0002"), (stored.ExternalProvider, stored.ExternalId));
    }

    /// <summary>A host an importer identified keeps that pair: echoing it is a no-op, anything else is immutable.</summary>
    [Fact]
    public async Task TestAnImportedHostsPairIsEchoedButNeverReplaced()
    {
        var dal = Seed(nameof(TestAnImportedHostsPairIsEchoedButNeverReplaced));
        var etag = await EtagOf(dal, Imported);

        var replaced = Read<SystemicError>(await Controller(dal, etag).Update(Imported,
            Body("""{"externalProvider":"ExampleCmdb","externalId":"srv-0004"}""")));
        var (status, echoed) = Read<SystemicHostDetail>(await Controller(dal, etag).Update(Imported,
            Body("""{"comment":"Seen","externalProvider":"JiraAssets","externalId":"OBJ-0004"}""")));

        Assert.Equal((400, "identity_immutable"), (replaced.Status, replaced.Value.Error));
        Assert.Equal((200, "Seen", "JiraAssets"), (status, echoed.Comment, echoed.Summary.ExternalProvider));
    }

    [Fact]
    public async Task TestABindOfAPairAnotherHostHoldsIsAConflict()
    {
        var dal = Seed(nameof(TestABindOfAPairAnotherHostHoldsIsAConflict));
        var etag = await EtagOf(dal, Db01);
        var before = Counts(dal);

        var visible = Read<SystemicError>(await Controller(dal, etag).Update(Db01, Body("""{"externalProvider":"ExampleCmdb","externalId":"srv-0001"}""")));
        var hidden = Read<SystemicError>(await Controller(dal, etag).Update(Db01, Body("""{"externalProvider":"ExampleCmdb","externalId":"srv-0003"}""")));

        Assert.Equal((409, "already_exists", App01), (visible.Status, visible.Value.Error, visible.Value.Id));
        Assert.Equal((409, "already_exists", (int?)null), (hidden.Status, hidden.Value.Error, hidden.Value.Id));
        Assert.Equal(before, Counts(dal));
        Assert.Equal(etag, await EtagOf(dal, Db01));
    }

    // ---- PUT by-external ------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestAPutCreatesTheHostNoOneHasTheIdentityFor()
    {
        var dal = Seed(nameof(TestAPutCreatesTheHostNoOneHasTheIdentityFor));
        var controller = Controller(dal);

        var (status, detail) = Read<SystemicHostDetail>(await controller.UpsertByExternal(Provider, "srv-0100", Body(NewHost)));

        Assert.Equal(201, status);
        Assert.Equal(("new01", Portal, "00-00-5E-00-53-50"), (detail.Summary.HostName, detail.Summary.EntityId, detail.Summary.MacAddress));
        Assert.Equal((Provider, "srv-0100", "systemic-api"), (detail.Summary.ExternalProvider, detail.Summary.ExternalId, detail.Summary.Source));
        Assert.Equal($"/Systemic/v1/Hosts/{detail.Summary.Id}", controller.Response.Headers.Location.ToString());
        Assert.Equal(detail.Etag, controller.Response.Headers.ETag.ToString());
        Assert.Equal(detail.Etag, await EtagOf(dal, detail.Summary.Id));
    }

    /// <summary>
    /// The idempotence proof (S82 D1.5): the second of two equal PUTs finds the host, changes nothing, writes no audit row
    /// and answers the first one's ETag. One host holds the pair.
    /// </summary>
    [Fact]
    public async Task TestTwoEqualPutsWriteOneHostAndOneSetOfAuditRowsAndAnswerTheSameEtag()
    {
        var dal = Seed(nameof(TestTwoEqualPutsWriteOneHostAndOneSetOfAuditRowsAndAnswerTheSameEtag));
        var before = Counts(dal);

        var (firstStatus, first) = Read<SystemicHostDetail>(await Controller(dal).UpsertByExternal(Provider, "srv-0100", Body(NewHost)));
        var afterFirst = Counts(dal);
        var secondController = Controller(dal, first.Etag);
        var (secondStatus, second) = Read<SystemicHostDetail>(await secondController.UpsertByExternal(Provider, "srv-0100", Body(NewHost)));

        Assert.Equal((201, 200), (firstStatus, secondStatus));
        Assert.Equal(first.Etag, second.Etag);
        Assert.Equal(first.Etag, secondController.Response.Headers.ETag.ToString());
        Assert.Equal(first.Summary.Id, second.Summary.Id);
        Assert.Equal(before.Hosts + 1, afterFirst.Hosts);
        Assert.True(afterFirst.Audits > before.Audits, "the create writes its audit rows");
        Assert.Equal(afterFirst, Counts(dal));
        using var check = dal.GetContext(bypassEntityScope: true);
        Assert.Single(check.Hosts.Where(h => h.ExternalProvider == Provider && h.ExternalId == "srv-0100"));
    }

    [Fact]
    public async Task TestAPutThatFindsTheHostNeedsIfMatchAndAnswersTheCurrentEtag()
    {
        var dal = Seed(nameof(TestAPutThatFindsTheHostNeedsIfMatchAndAnswersTheCurrentEtag));
        var etag = await EtagOf(dal, App01);
        var before = Counts(dal);
        var body = Body("""{"hostName":"app01","comment":"Patched by the register"}""");

        var noneController = Controller(dal);
        var none = Read<SystemicError>(await noneController.UpsertByExternal(Provider, "srv-0001", body));
        var star = Read<SystemicError>(await Controller(dal, "*").UpsertByExternal(Provider, "srv-0001", body));
        var staleController = Controller(dal, "\"stale\"");
        var stale = Read<SystemicError>(await staleController.UpsertByExternal(Provider, "srv-0001", body));

        Assert.Equal((428, "precondition_required", etag), (none.Status, none.Value.Error, none.Value.Etag));
        Assert.Equal(etag, noneController.Response.Headers.ETag.ToString());
        Assert.Equal((428, etag), (star.Status, star.Value.Etag));
        Assert.Equal((412, "precondition_failed", etag), (stale.Status, stale.Value.Error, stale.Value.Etag));
        Assert.Equal(etag, staleController.Response.Headers.ETag.ToString());
        Assert.Equal(before, Counts(dal));

        var (status, updated) = Read<SystemicHostDetail>(await Controller(dal, none.Value.Etag).UpsertByExternal(Provider, "srv-0001", body));
        Assert.Equal((200, App01, "Patched by the register"), (status, updated.Summary.Id, updated.Comment));
        Assert.NotEqual(etag, updated.Etag);
        Assert.Equal(before.Hosts, Counts(dal).Hosts);
    }

    /// <summary>A pair the scanner chain recorded in <c>host_external_ids</c> finds its host too; the host's own pair is kept.</summary>
    [Fact]
    public async Task TestAPutFindsAHostByTheIdentityRowsOfTheScannerChain()
    {
        var dal = Seed(nameof(TestAPutFindsAHostByTheIdentityRowsOfTheScannerChain));
        var etag = await EtagOf(dal, Scanned);
        var body = Body("""{"comment":"Known to the scanner","externalProvider":"ExampleScanner","externalId":"dev-0007"}""");

        var found = Read<SystemicError>(await Controller(dal).UpsertByExternal("ExampleScanner", "dev-0007", body));
        var (status, updated) = Read<SystemicHostDetail>(await Controller(dal, etag).UpsertByExternal("ExampleScanner", "dev-0007", body));

        Assert.Equal((428, etag), (found.Status, found.Value.Etag));
        Assert.Equal((200, Scanned, "Known to the scanner"), (status, updated.Summary.Id, updated.Comment));
        Assert.Equal(("TenableVulnerabilityManagement", "asset-0007"), (updated.Summary.ExternalProvider, updated.Summary.ExternalId));
    }

    [Fact]
    public async Task TestAPutThatFindsAHostOutsideTheScopeIsNotFound()
    {
        var dal = Seed(nameof(TestAPutThatFindsAHostOutsideTheScopeIsNotFound));
        var before = Counts(dal);
        var missing = Read<SystemicError>(await Controller(dal).Get(999));

        var plain = Read<SystemicError>(await Controller(dal).UpsertByExternal(Provider, "srv-0003", Body(NewHost)));
        var withTag = Read<SystemicError>(await Controller(dal, "\"x\"").UpsertByExternal(Provider, "srv-0003", Body(NewHost)));
        var createOnly = Read<SystemicError>(await Controller(dal, ifNoneMatch: "*").UpsertByExternal(Provider, "srv-0003", Body(NewHost)));

        Assert.Equal(404, plain.Status);
        Assert.Equal(missing, plain);
        Assert.Equal(missing, withTag);
        Assert.Equal(missing, createOnly);
        Assert.Equal(before, Counts(dal));
    }

    [Fact]
    public async Task TestAPutCreateChecksTheEntitysScopeBeforeItsExistence()
    {
        var dal = Seed(nameof(TestAPutCreateChecksTheEntitysScopeBeforeItsExistence));
        var before = Counts(dal);

        var foreign = Read<SystemicError>(await Controller(dal).UpsertByExternal(Provider, "srv-0100", Body("""{"hostName":"new01","entityId":12}""")));
        var missing = Read<SystemicError>(await Controller(dal).UpsertByExternal(Provider, "srv-0100", Body("""{"hostName":"new01","entityId":999}""")));

        Assert.Equal((403, "entity_outside_scope"), (foreign.Status, foreign.Value.Error));
        Assert.Equal(foreign, missing);
        Assert.Equal(before, Counts(dal));
    }

    [Fact]
    public async Task TestIfNoneMatchStarMakesThePutCreateOnly()
    {
        var dal = Seed(nameof(TestIfNoneMatchStarMakesThePutCreateOnly));
        var before = Counts(dal);

        var taken = Read<SystemicError>(await Controller(dal, ifNoneMatch: "*").UpsertByExternal(Provider, "srv-0001", Body(NewHost)));
        Assert.Equal((409, "already_exists", App01), (taken.Status, taken.Value.Error, taken.Value.Id));
        Assert.Equal(before, Counts(dal));

        var (status, created) = Read<SystemicHostDetail>(await Controller(dal, ifNoneMatch: "*").UpsertByExternal(Provider, "srv-0100", Body(NewHost)));
        Assert.Equal((201, "srv-0100"), (status, created.Summary.ExternalId));
    }

    [Fact]
    public async Task TestIfMatchOnAPutThatFindsNothingIsRefused()
    {
        var dal = Seed(nameof(TestIfMatchOnAPutThatFindsNothingIsRefused));
        var before = Counts(dal);

        var (status, error) = Read<SystemicError>(await Controller(dal, "\"x\"").UpsertByExternal(Provider, "srv-0100", Body(NewHost)));

        Assert.Equal((412, "precondition_failed"), (status, error.Error));
        Assert.Equal(before, Counts(dal));
    }

    [Fact]
    public async Task TestTheHeadersAndTheBodysPairAreCheckedBeforeAnyLookup()
    {
        var dal = Seed(nameof(TestTheHeadersAndTheBodysPairAreCheckedBeforeAnyLookup));
        var before = Counts(dal);

        var tagged = Read<SystemicError>(await Controller(dal, ifNoneMatch: "\"x\"").UpsertByExternal(Provider, "srv-0100", Body(NewHost)));
        var both = Read<SystemicError>(await Controller(dal, "\"x\"", "*").UpsertByExternal(Provider, "srv-0100", Body(NewHost)));
        var mismatch = Read<SystemicError>(await Controller(dal).UpsertByExternal(Provider, "srv-0100",
            Body("""{"hostName":"new01","externalProvider":"ExampleCmdb","externalId":"srv-0101"}""")));

        Assert.Equal((400, "invalid_parameter"), (tagged.Status, tagged.Value.Error));
        Assert.Equal((400, "invalid_parameter"), (both.Status, both.Value.Error));
        Assert.Equal((400, "invalid_field"), (mismatch.Status, mismatch.Value.Error));
        Assert.Equal(before, Counts(dal));
    }

    [Theory]
    [InlineData("", "srv-0100")]
    [InlineData("Example Cmdb", "srv-0100")]
    [InlineData("A123456789B123456789C123456789D12", "srv-0100")]
    [InlineData(Provider, "")]
    [InlineData(Provider, "srv-\u200B0100")]
    [InlineData(Provider, "srv-0100 ")]
    [InlineData(Provider, "x123456789x123456789x123456789x123456789x123456789x123456789x123456789x123456789x123456789x123456789x123456789x123456789x12345678")]
    public async Task TestThePathIsValidatedBeforeAnyLookup(string provider, string externalId)
    {
        var dal = Seed(nameof(TestThePathIsValidatedBeforeAnyLookup) + (provider + externalId).GetHashCode());
        var before = Counts(dal);

        var (status, error) = Read<SystemicError>(await Controller(dal).UpsertByExternal(provider, externalId, Body(NewHost)));

        Assert.Equal((400, "invalid_parameter"), (status, error.Error));
        Assert.Equal(before, Counts(dal));
    }

    // ---- the identity chain on create (D1.6) ----------------------------------------------------------------------

    /// <summary>
    /// With no external match, a create looks among the caller's hosts for MAC, then FQDN, then a unique host name, then
    /// IP — the Jira import's order — and answers 409 <c>host_exists</c> with the host and the field that matched. Most
    /// rows name a body that matches two hosts by different keys, so the earlier key must win. POST and PUT alike; the PUT
    /// names another register, so the hosts <c>ExampleCmdb</c> knows stay candidates.
    /// </summary>
    [Theory]
    [InlineData("put", """{"hostName":"fresh","macAddress":"00-00-5E-00-53-01"}""", App01, "macAddress")]
    [InlineData("put", """{"hostName":"db01","macAddress":"00:00:5E:00:53:01"}""", App01, "macAddress")]
    [InlineData("put", """{"hostName":"db01","fqdn":"APP01.example.com"}""", App01, "fqdn")]
    [InlineData("put", """{"hostName":"DB01","ip":"192.0.2.10"}""", Db01, "hostName")]
    [InlineData("put", """{"hostName":"fresh","ip":"192.0.2.11"}""", Db01, "ip")]
    [InlineData("post", """{"hostName":"db01","macAddress":"00005e005301"}""", App01, "macAddress")]
    [InlineData("post", """{"hostName":"db01","fqdn":"app01.example.com"}""", App01, "fqdn")]
    [InlineData("post", """{"hostName":"db01","ip":"192.0.2.10"}""", Db01, "hostName")]
    [InlineData("post", """{"hostName":"fresh","ip":"192.0.2.10"}""", App01, "ip")]
    public async Task TestTheChainAnswersHostExistsByTheFirstKeyThatMatches(string verb, string json, int host, string key)
    {
        var dal = Seed(nameof(TestTheChainAnswersHostExistsByTheFirstKeyThatMatches) + verb + json.GetHashCode());
        var before = Counts(dal);

        var result = verb == "put"
            ? await Controller(dal).UpsertByExternal("OtherCmdb", "srv-0100", Body(json))
            : await Controller(dal).Create(Body(json));
        var (status, error) = Read<SystemicError>(result);

        Assert.Equal((409, "host_exists", host, key), (status, error.Error, error.Id, error.MatchedBy));
        Assert.Contains($" {host}", error.Message);
        Assert.Equal(before, Counts(dal));
    }

    /// <summary>A host name two hosts in the scope share is not a match: the chain cannot tell which one is meant.</summary>
    [Fact]
    public async Task TestAHostNameSharedByTwoHostsIsNotAMatch()
    {
        var dal = Seed(nameof(TestAHostNameSharedByTwoHostsIsNotAMatch));

        var (status, created) = Read<SystemicHostDetail>(await Controller(dal).UpsertByExternal(Provider, "srv-0100",
            Body("""{"hostName":"WEB","entityId":11}""")));
        var byIp = Read<SystemicError>(await Controller(dal).UpsertByExternal(Provider, "srv-0101",
            Body("""{"hostName":"web","ip":"192.0.2.31","entityId":11}""")));

        Assert.Equal((201, "WEB"), (status, created.Summary.HostName));
        Assert.Equal((409, Web2, "ip"), (byIp.Status, byIp.Value.Id, byIp.Value.MatchedBy));
    }

    /// <summary>A host outside the scope matches nothing, by any key: the answer reveals nothing beyond the scope.</summary>
    [Fact]
    public async Task TestAHostOutsideTheScopeNeverMatches()
    {
        var dal = Seed(nameof(TestAHostOutsideTheScopeNeverMatches));
        var forPost = Seed(nameof(TestAHostOutsideTheScopeNeverMatches) + "Post");

        var (status, created) = Read<SystemicHostDetail>(await Controller(dal).UpsertByExternal(Provider, "srv-0100", Body(
            """{"hostName":"other01","ip":"192.0.2.20","fqdn":"other.example.com","macAddress":"00-00-5E-00-53-09","entityId":11}""")));
        var (postStatus, _) = Read<SystemicHostDetail>(await Controller(forPost).Create(Body(
            """{"hostName":"other01","ip":"192.0.2.20","fqdn":"OTHER.example.com","entityId":13}""")));

        Assert.Equal((201, 201), (status, postStatus));
        Assert.Equal(Portal, created.Summary.EntityId);
    }

    /// <summary>
    /// A host the same register already knows by another id is another of its objects on a recycled address: it is never a
    /// match (the scanner chain's rule), so the register's new object gets a host of its own. A plain POST still matches.
    /// </summary>
    [Fact]
    public async Task TestAHostTheRegisterKnowsByAnotherIdIsNotAMatch()
    {
        var dal = Seed(nameof(TestAHostTheRegisterKnowsByAnotherIdIsNotAMatch));

        var (status, created) = Read<SystemicHostDetail>(await Controller(dal).UpsertByExternal(Provider, "srv-0099",
            Body("""{"hostName":"app01-new","ip":"192.0.2.10","entityId":11}""")));
        var plain = Read<SystemicError>(await Controller(dal).Create(Body("""{"hostName":"app01-other","ip":"192.0.2.10","entityId":11}""")));

        Assert.Equal((201, "srv-0099"), (status, created.Summary.ExternalId));
        Assert.Equal((409, "host_exists", App01), (plain.Status, plain.Value.Error, plain.Value.Id));
    }

    // ---- the named lock -------------------------------------------------------------------------------------------

    /// <summary>
    /// Every write naming a pair runs under the identity's lock: while another request holds it past the timeout, the
    /// upsert, a create naming the pair and a bind of it answer 409 <c>identity_busy</c> and write nothing.
    /// </summary>
    [Fact]
    public async Task TestAHeldIdentityLockAnswersIdentityBusy()
    {
        var dal = Seed(nameof(TestAHeldIdentityLockAnswersIdentityBusy));
        var shortLock = new ExternalIdentityLock(TimeSpan.FromMilliseconds(100));
        var before = Counts(dal);
        var etag = await EtagOf(dal, Db01);
        // A pair no other test names, so holding it cannot slow another test down.
        const string held = "srv-lock-test";

        await using (var ctx = dal.GetContext())
        await using (await shortLock.AcquireAsync(ctx, ExternalIdentityLock.Hosts, Provider, held))
        {
            var put = Read<SystemicError>(await Controller(dal, identityLock: shortLock).UpsertByExternal(Provider, held, Body(NewHost)));
            var post = Read<SystemicError>(await Controller(dal, identityLock: shortLock).Create(Body(
                $$"""{"hostName":"new01","entityId":11,"externalProvider":"ExampleCmdb","externalId":"{{held}}"}""")));
            var bind = Read<SystemicError>(await Controller(dal, etag, identityLock: shortLock).Update(Db01, Body(
                $$"""{"externalProvider":"ExampleCmdb","externalId":"{{held}}"}""")));

            Assert.Equal((409, "identity_busy"), (put.Status, put.Value.Error));
            Assert.Equal((409, "identity_busy"), (post.Status, post.Value.Error));
            Assert.Equal((409, "identity_busy"), (bind.Status, bind.Value.Error));
        }

        Assert.Equal(before, Counts(dal));
        var (status, _) = Read<SystemicHostDetail>(await Controller(dal, identityLock: shortLock).UpsertByExternal(Provider, held, Body(NewHost)));
        Assert.Equal(201, status);
    }
}
