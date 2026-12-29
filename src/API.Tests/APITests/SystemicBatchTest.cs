using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using API.Controllers.Systemic;
using API.Security;
using API.Tests.Mock;
using DAL.Context;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Model.Findings;
using Model.Systemic;
using NSubstitute;
using Serilog;
using ServerServices.Interfaces;
using ServerServices.Security;
using ServerServices.Services;
using ServerServices.Systemic;
using Xunit;
using Host = DAL.Entities.Host;

namespace API.Tests.APITests;

/// <summary>
/// T691 (S82 D7): <c>POST /Systemic/v1/Batch</c> through the controller and the real entity and host services over an
/// in-memory store and the real entity configuration. The caller sees organization A (1), its unit (2), the portal (3,
/// <c>ExampleCmdb/app-0001</c>) and the CRM (6, whose description reads like a credential); organization B (5) and its
/// billing application (4) are outside the scope, with host 2 under it. Host 1 is the register's, host 3 a scanner's.
/// Every name and id is invented.
/// </summary>
[TestSubject(typeof(SystemicBatchController))]
public class SystemicBatchTest : BaseControllerTest
{
    private const int Org = 1, Unit = 2, Portal = 3, Billing = 4, OtherOrg = 5, Crm = 6, Actor = 7;
    private const int Served = 1, Hidden = 2, Scanned = 3;
    private const string Provider = "ExampleCmdb", Login = "ana", KeyId = "0123456789abcdef";
    private const string HiddenSecret = "examplevalue1";

    private static InMemoryDalService Seed(string name)
    {
        var dal = new InMemoryDalService(nameof(SystemicBatchTest) + "." + name);
        using var ctx = dal.GetContext();
        void Add(int id, string type, int? parent, string? externalId, params (string Key, string Value)[] properties)
        {
            ctx.Entities.Add(new Entity
            {
                Id = id, DefinitionName = type, DefinitionVersion = "2.12", Status = "active", Parent = parent,
                CreatedBy = 1, UpdatedBy = 1, ExternalProvider = externalId is null ? null : Provider, ExternalId = externalId
            });
            foreach (var (key, value) in properties)
                ctx.EntitiesProperties.Add(new EntitiesProperty
                    { Entity = id, Type = key, Value = value, OldValue = "", Name = $"{key}-{id}" });
        }

        Add(Org, "organization", null, null, ("name", "Organization A"));
        Add(Unit, "organizationUnit", Org, null, ("name", "Unit A"), ("mainOrganization", Org.ToString()));
        Add(Portal, "application", Org, "app-0001", ("name", "Portal"));
        Add(Billing, "application", OtherOrg, "app-0002", ("name", "Billing"));
        Add(OtherOrg, "organization", null, null, ("name", "Organization B"));
        Add(Crm, "application", Org, null, ("name", "CRM"), ("description", "password=" + HiddenSecret));
        ctx.Hosts.AddRange(
            new Host { Id = Served, HostName = "app01", Ip = "192.0.2.10", Status = 1, Source = "systemic-api", EntityId = Portal,
                ExternalProvider = Provider, ExternalId = "srv-0001" },
            new Host { Id = Hidden, HostName = "hidden-db01", Ip = "192.0.2.20", Status = 1, Source = "manual", EntityId = Billing,
                ExternalProvider = Provider, ExternalId = "srv-0002" },
            new Host { Id = Scanned, HostName = "scan01", Ip = "192.0.2.30", Status = 1, Source = "scanner", EntityId = Portal });
        ctx.SaveChanges();
        dal.Scope = EntityScope.ForEntities([Org, Unit, Portal, Crm]);
        return dal;
    }

    /// <summary>
    /// The store as the API's DAL service opens it for a request: the audit actor resolved from the request's principal
    /// (<see cref="AgentAttribution.AuditActor"/>), and, when <paramref name="claimed"/> is given, the scope expanded from
    /// the current entity tree on every call, so an entity an earlier item created is inside it for the next.
    /// </summary>
    private sealed class RequestDal(InMemoryDalService store, HttpContext http, int? claimed = null) : IDalService
    {
        public EntityScope GetCurrentEntityScope()
        {
            if (claimed is not { } root) return store.Scope;
            using var ctx = store.GetContext(bypassEntityScope: true);
            return EntityTree.Build(ctx.Entities.AsNoTracking().Select(e => new EntityTreeRow(e.Id, e.Parent)).ToList(), 0)
                .ScopeFor([root]);
        }

        public AuditableContext GetContext(bool withIdentity = true, bool bypassEntityScope = false)
        {
            var ctx = store.GetContext(bypassEntityScope: true);
            ctx.EntityScope = bypassEntityScope ? EntityScope.Unrestricted : GetCurrentEntityScope();
            ctx.AuditActor = AgentAttribution.AuditActor(http);
            return ctx;
        }
    }

    private static readonly string[] EveryPermission = ["asset", Model.Entities.EntityPermissions.Manage, "hosts", "hosts_create"];

    private static ClaimsPrincipal Token(string[] scopes, string[]? permissions = null)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.Name, Login), new(ClaimTypes.Sid, Actor.ToString()),
            new(ApiTokenClaims.KeyIdClaimType, KeyId), new(ApiTokenAuthenticationHandler.TokenIdClaimType, "12")
        };
        claims.AddRange(scopes.Select(s => new Claim(ApiTokenAuthenticationHandler.ScopeClaimType, s)));
        claims.AddRange((permissions ?? EveryPermission).Select(p => new Claim("Permission", p)));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, ApiTokenAuthenticationHandler.SchemeName));
    }

    private static ClaimsPrincipal Synchroniser() => Token([ApiTokenScopes.EntitiesWrite, ApiTokenScopes.HostsWrite]);

    private static ClaimsPrincipal Person(params string[] permissions) =>
        new(new ClaimsIdentity(
            new[] { new Claim(ClaimTypes.Name, "pat"), new Claim(ClaimTypes.Sid, Actor.ToString()) }
                .Concat(permissions.Select(p => new Claim("Permission", p))), "Bearer"));

    private static SystemicBatchController Controller(InMemoryDalService store, ClaimsPrincipal user, byte[] body,
        string contentType = "application/json", int? claimed = null)
    {
        var http = new DefaultHttpContext { User = user };
        http.Request.Method = "POST";
        http.Request.ContentType = contentType;
        http.Request.ContentLength = body.Length;
        http.Request.Body = new MemoryStream(body);
        var dal = new RequestDal(store, http, claimed);
        var batch = new SystemicBatchService(new SystemicEntitiesService(dal, new EntitiesService(Substitute.For<ILogger>(), dal)),
            new SystemicHostsService(dal, Substitute.For<IHostsService>()));
        var controller = ResolveController<SystemicBatchController>(s =>
        {
            s.AddSingleton<ISystemicBatchService>(batch);
            s.AddLogging();
            s.AddAuthorization();
            s.AddSingleton<IAuthorizationHandler, PermissionAuthorizationHandler>();
        });
        controller.ControllerContext = new ControllerContext { HttpContext = http };
        return controller;
    }

    private static async Task<IActionResult> Send(InMemoryDalService store, string json, ClaimsPrincipal? user = null,
        int? claimed = null) =>
        await Controller(store, user ?? Synchroniser(), Encoding.UTF8.GetBytes(json), claimed: claimed).Run();

    private static async Task<IReadOnlyList<SystemicBatchResult>> Results(InMemoryDalService store, string json,
        ClaimsPrincipal? user = null, int? claimed = null)
    {
        var answer = Assert.IsAssignableFrom<ObjectResult>(await Send(store, json, user, claimed));
        Assert.Equal(StatusCodes.Status200OK, answer.StatusCode ?? StatusCodes.Status200OK);
        return Assert.IsType<SystemicBatchResponse>(answer.Value).Results;
    }

    private static (int Status, SystemicError Error) Refusal(IActionResult result)
    {
        var answer = Assert.IsAssignableFrom<ObjectResult>(result);
        return (answer.StatusCode ?? StatusCodes.Status200OK, Assert.IsType<SystemicError>(answer.Value));
    }

    private static string Items(params string[] items) => """{"items":[""" + string.Join(",", items) + "]}";

    private static string Quote(string etag) => JsonSerializer.Serialize(etag);

    private static (int Entities, int Properties, int Hosts, int Audits, int Trail) Counts(InMemoryDalService store)
    {
        using var ctx = store.GetContext(bypassEntityScope: true);
        return (ctx.Entities.Count(), ctx.EntitiesProperties.Count(), ctx.Hosts.Count(), ctx.Audits.Count(), ctx.AuditLogs.Count());
    }

    private static async Task<string> EntityEtag(InMemoryDalService store, int id) =>
        (await new SystemicEntitiesService(store, new EntitiesService(Substitute.For<ILogger>(), store)).GetAsync(id)).Etag;

    private static async Task<string> HostEtag(InMemoryDalService store, int id) =>
        (await new SystemicHostsService(store, Substitute.For<IHostsService>()).GetAsync(id, false)).Etag;

    private static string NewApplication(string externalId, int parent, string name) =>
        $$"""{"op":"put-entity","provider":"{{Provider}}","externalId":"{{externalId}}","body":{"type":"application","parentId":{{parent}},"name":"{{name}}"} }""";

    private static string NewHost(string externalId, string hostName, string ip) =>
        $$"""{"op":"put-host","provider":"{{Provider}}","externalId":"{{externalId}}","body":{"hostName":"{{hostName}}","ip":"{{ip}}","entityId":{{Portal}} } }""";

    // ---- the mixed answer -------------------------------------------------------------------------------------------

    /// <summary>
    /// One batch, nine items, each answered with the status its single route would give — created, an idempotent update,
    /// a host the chain matches, a stale and a missing <c>If-Match</c>, a host outside the scope, a parent outside it, a
    /// malformed field — and only the two creates written.
    /// </summary>
    [Fact]
    public async Task TestEachItemIsAnsweredAsItsSingleRouteWouldBeAndOnlyItsOwnWriteHappens()
    {
        var store = Seed(nameof(TestEachItemIsAnsweredAsItsSingleRouteWouldBeAndOnlyItsOwnWriteHappens));
        var portal = await EntityEtag(store, Portal);
        var crm = await EntityEtag(store, Crm);
        var before = Counts(store);

        var results = await Results(store, Items(
            NewApplication("app-0100", Org, "Inventory"),
            $$"""{"op":"put-entity","provider":"{{Provider}}","externalId":"app-0001","ifMatch":{{Quote(portal)}},"body":{"type":"application","parentId":{{Org}},"name":"Portal"} }""",
            NewHost("srv-0100", "app99", "192.0.2.30"),
            $$"""{"op":"patch-entity","id":{{Crm}},"ifMatch":"\"stale\"","body":{"name":"CRM 2"} }""",
            $$"""{"op":"put-entity","provider":"{{Provider}}","externalId":"app-0001","body":{"type":"application","parentId":{{Org}},"name":"Portal"} }""",
            $$"""{"op":"patch-host","id":{{Hidden}},"ifMatch":"\"any\"","body":{"comment":"Reviewed"} }""",
            NewApplication("app-0101", OtherOrg, "Ledger"),
            $$"""{"op":"patch-entity","id":{{Portal}},"ifMatch":{{Quote(portal)}},"body":{"name":7} }""",
            NewHost("srv-0101", "app100", "192.0.2.100")));

        Assert.Equal(Enumerable.Range(0, 9), results.Select(r => r.Index));
        Assert.Equal([201, 200, 409, 412, 428, 404, 403, 400, 201], results.Select(r => r.Status));
        Assert.Equal([null, null, "host_exists", "precondition_failed", "precondition_required", "not_found",
            "entity_outside_scope", "invalid_field", null], results.Select(r => r.Error?.Error));

        var created = Assert.IsType<SystemicEntityDetail>(results[0].Body);
        Assert.Equal((created.Summary.Id, created.Etag, "Inventory"), (results[0].Id!.Value, results[0].Etag!, created.Summary.Name));
        Assert.Equal((Portal, portal), (results[1].Id!.Value, results[1].Etag!));
        Assert.Equal((Scanned, "ip"), (results[2].Error!.Id!.Value, results[2].Error!.MatchedBy!));
        Assert.Equal(crm, results[3].Error!.Etag);
        Assert.Equal(portal, results[4].Error!.Etag);
        var host = Assert.IsType<SystemicHostDetail>(results[8].Body);
        Assert.Equal(("app100", ISystemicHostsService.Source), (host.Summary.HostName, host.Summary.Source));
        Assert.All(results.Where(r => r.Error is not null), r => Assert.Null(r.Body));

        var after = Counts(store);
        Assert.Equal((before.Entities + 1, before.Hosts + 1), (after.Entities, after.Hosts));
        Assert.Equal(portal, await EntityEtag(store, Portal));
        Assert.Equal(crm, await EntityEtag(store, Crm));
    }

    // ---- idempotence --------------------------------------------------------------------------------------------------

    /// <summary>
    /// The register's daily run: the same batch, sent again with the ETags the first one answered, is all 200 with the
    /// same ETags and writes nothing — no row, no audit, no second record. Sent again without them, every item is 428
    /// carrying the current ETag, and nothing is written either.
    /// </summary>
    [Fact]
    public async Task TestTheSameBatchSentAgainWithItsEtagsIsAll200AndWritesNothing()
    {
        var store = Seed(nameof(TestTheSameBatchSentAgainWithItsEtagsIsAll200AndWritesNothing));
        string[] items =
        [
            $$"""{"op":"put-entity","provider":"{{Provider}}","externalId":"unit-0001","body":{"type":"organizationUnit","parentId":{{Org}},"name":"Unit B","tags":["tier.1"]} }""",
            NewApplication("app-0100", Org, "Inventory"),
            NewHost("srv-0100", "app98", "192.0.2.98"),
            NewHost("srv-0101", "app99", "192.0.2.99")
        ];

        var first = await Results(store, Items(items), claimed: Org);
        var afterFirst = Counts(store);
        var again = items.Select((item, i) => item.Replace("\"body\":", $"\"ifMatch\":{Quote(first[i].Etag!)},\"body\":")).ToArray();
        var second = await Results(store, Items(again), claimed: Org);
        var bare = await Results(store, Items(items), claimed: Org);

        Assert.All(first, r => Assert.Equal(201, r.Status));
        Assert.All(second, r => Assert.Equal(200, r.Status));
        Assert.Equal(first.Select(r => (r.Id, r.Etag)), second.Select(r => (r.Id, r.Etag)));
        Assert.All(bare, r => Assert.Equal((428, "precondition_required"), (r.Status, r.Error!.Error)));
        Assert.Equal(first.Select(r => r.Etag), bare.Select(r => r.Error!.Etag));
        Assert.Equal(afterFirst, Counts(store));
        using var ctx = store.GetContext(bypassEntityScope: true);
        Assert.Equal(1, ctx.Entities.Count(e => e.ExternalId == "unit-0001"));
        Assert.Equal(1, ctx.Hosts.Count(h => h.ExternalId == "srv-0100"));
    }

    /// <summary>T702: a person travels in a batch as any entity does: created, updated by its identity, then edited by id.</summary>
    [Fact]
    public async Task TestAPersonIsCreatedAndEditedInABatch()
    {
        var store = Seed(nameof(TestAPersonIsCreatedAndEditedInABatch));
        string Put(string name, string? etag = null) =>
            $$"""{"op":"put-entity","provider":"{{Provider}}","externalId":"person-0001",{{(etag is null ? "" : $"\"ifMatch\":{Quote(etag)},")}}"body":{"type":"person","parentId":{{Unit}},"name":"{{name}}"} }""";

        var created = Assert.Single(await Results(store, Items(Put("Sam Example")), claimed: Org));
        var updated = Assert.Single(await Results(store, Items(Put("Sam Renamed", created.Etag)), claimed: Org));
        var edited = Assert.Single(await Results(store, Items(
            $$"""{"op":"patch-entity","id":{{created.Id}},"ifMatch":{{Quote(updated.Etag!)}},"body":{"name":"Sam Again"} }"""), claimed: Org));

        Assert.Equal((201, 200, 200), (created.Status, updated.Status, edited.Status));
        Assert.Equal((created.Id, created.Id), (updated.Id, edited.Id));
        Assert.Equal("Sam Again", Assert.IsType<SystemicEntityDetail>(edited.Body).Summary.Name);
    }

    // ---- order --------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Items run in array order and each sees what the earlier ones wrote: a token scoped to organization A creates a unit,
    /// and the next item places an application under it — the unit is inside the scope by then. The unit's id is the
    /// store's next one, written in by the test only to show the dependence; a client reads it from the first result.
    /// </summary>
    [Fact]
    public async Task TestAUnitCreatedByAnEarlierItemTakesTheApplicationOfALaterOne()
    {
        var store = Seed(nameof(TestAUnitCreatedByAnEarlierItemTakesTheApplicationOfALaterOne));
        int next;
        using (var ctx = store.GetContext(bypassEntityScope: true)) next = ctx.Entities.Max(e => e.Id) + 1;

        var results = await Results(store, Items(
            $$"""{"op":"put-entity","provider":"{{Provider}}","externalId":"unit-0002","body":{"type":"organizationUnit","parentId":{{Org}},"name":"Unit C"} }""",
            NewApplication("app-0200", next, "Ledger")), claimed: Org);

        Assert.Equal([201, 201], results.Select(r => r.Status));
        Assert.Equal(next, results[0].Id);
        Assert.Equal(next, Assert.IsType<SystemicEntityDetail>(results[1].Body).Summary.ParentId);
    }

    /// <summary>The same two items the other way round: the application names a unit that does not exist yet, so it is refused.</summary>
    [Fact]
    public async Task TestTheApplicationBeforeItsUnitIsRefusedAndTheUnitIsStillCreated()
    {
        var store = Seed(nameof(TestTheApplicationBeforeItsUnitIsRefusedAndTheUnitIsStillCreated));
        int next;
        using (var ctx = store.GetContext(bypassEntityScope: true)) next = ctx.Entities.Max(e => e.Id) + 1;

        var results = await Results(store, Items(
            NewApplication("app-0200", next, "Ledger"),
            $$"""{"op":"put-entity","provider":"{{Provider}}","externalId":"unit-0002","body":{"type":"organizationUnit","parentId":{{Org}},"name":"Unit C"} }"""),
            claimed: Org);

        Assert.Equal([(403, "entity_outside_scope"), (201, null)], results.Select(r => (r.Status, r.Error?.Error)));
        using var check = store.GetContext(bypassEntityScope: true);
        Assert.Equal(0, check.Entities.Count(e => e.ExternalId == "app-0200"));
    }

    // ---- who may run which item ---------------------------------------------------------------------------------------

    /// <summary>
    /// Each item is checked against its own single route's declarations. Called directly (the filters that would refuse the
    /// whole request do not run here), a token holding only <c>entities:write</c> gets 403 <c>scope_missing</c> on its host
    /// items alone, and its entity item runs.
    /// </summary>
    [Fact]
    public async Task TestAnItemWhoseScopeTheTokenLacksIs403ScopeMissingAlone()
    {
        var store = Seed(nameof(TestAnItemWhoseScopeTheTokenLacksIs403ScopeMissingAlone));
        var before = Counts(store);

        var results = await Results(store, Items(NewHost("srv-0100", "app98", "192.0.2.98"),
            NewApplication("app-0100", Org, "Inventory"),
            $$"""{"op":"patch-host","id":{{Served}},"ifMatch":"\"any\"","body":{"comment":"Reviewed"} }"""),
            Token([ApiTokenScopes.EntitiesWrite]));

        Assert.Equal([(403, "scope_missing"), (201, null), (403, "scope_missing")], results.Select(r => (r.Status, r.Error?.Error)));
        Assert.Equal(before.Hosts, Counts(store).Hosts);
    }

    /// <summary>
    /// T719 (S82 D10): an item that moves an entity needs <c>entities:move</c>, as its single route does. The synchroniser's
    /// token (both write scopes) gets 403 <c>insufficient_scope</c> on each moving item and writes nothing; with the move
    /// scope the same kinds of item move the entities, by a <c>put-entity</c> naming another parent and by a
    /// <c>patch-entity</c>.
    /// </summary>
    [Fact]
    public async Task TestAMovingItemNeedsTheMoveScopeAsItsSingleRouteDoes()
    {
        var store = Seed(nameof(TestAMovingItemNeedsTheMoveScopeAsItsSingleRouteDoes));
        var portal = await EntityEtag(store, Portal);
        var crm = await EntityEtag(store, Crm);
        var before = Counts(store);
        var putPortal = $$"""{"op":"put-entity","provider":"{{Provider}}","externalId":"app-0001","ifMatch":{{Quote(portal)}},"body":{"type":"application","parentId":{{Unit}},"name":"Portal"} }""";
        var patchCrm = $$"""{"op":"patch-entity","id":{{Crm}},"ifMatch":{{Quote(crm)}},"body":{"parentId":{{Unit}}} }""";

        var refused = await Results(store, Items(putPortal, patchCrm));
        Assert.Equal([(403, "insufficient_scope"), (403, "insufficient_scope")], refused.Select(r => (r.Status, r.Error?.Error)));
        Assert.Equal(before, Counts(store));

        var moved = await Results(store, Items(putPortal, patchCrm),
            Token([ApiTokenScopes.EntitiesWrite, ApiTokenScopes.HostsWrite, "entities:move"]));
        Assert.Equal([200, 200], moved.Select(r => r.Status));
        using var check = store.GetContext(bypassEntityScope: true);
        Assert.Equal([(int?)Unit, Unit], check.Entities.Where(e => e.Id == Portal || e.Id == Crm).OrderBy(e => e.Id).Select(e => e.Parent).ToList());
    }

    /// <summary>A person is held to the single routes' permissions the same way: no <c>hosts_create</c>, no host item.</summary>
    [Theory]
    [InlineData("hosts_create", 201, 403)]
    [InlineData(Model.Entities.EntityPermissions.Manage, 403, 201)]
    [InlineData("asset", 403, 201)]
    public async Task TestAPersonLackingASingleRoutesPermissionGetsScopeMissingOnThoseItems(string lacking, int entity, int host)
    {
        var store = Seed(nameof(TestAPersonLackingASingleRoutesPermissionGetsScopeMissingOnThoseItems) + lacking);

        var results = await Results(store, Items(NewApplication("app-0100", Org, "Inventory"), NewHost("srv-0100", "app98", "192.0.2.98")),
            Person(EveryPermission.Where(p => p != lacking).ToArray()));

        Assert.Equal([entity, host], results.Select(r => r.Status));
    }

    [Fact]
    public async Task TestATokenLackingAPermissionGetsScopeMissingOnThoseItems()
    {
        var store = Seed(nameof(TestATokenLackingAPermissionGetsScopeMissingOnThoseItems));

        var results = await Results(store, Items(NewApplication("app-0100", Org, "Inventory"), NewHost("srv-0100", "app98", "192.0.2.98")),
            Token([ApiTokenScopes.EntitiesWrite, ApiTokenScopes.HostsWrite], ["asset", Model.Entities.EntityPermissions.Manage, "hosts"]));

        Assert.Equal([(201, null), (403, "scope_missing")], results.Select(r => (r.Status, r.Error?.Error)));
    }

    // ---- audit --------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Every item that writes is in the trail under "<c>&lt;login&gt; via api token &lt;keyId&gt;</c>", as the single route's
    /// write is; the items that write nothing — an unchanged upsert, a stale precondition — add no row.
    /// </summary>
    [Fact]
    public async Task TestEachWrittenItemIsAuditedUnderTheTokensActorAndNoOtherIs()
    {
        var store = Seed(nameof(TestEachWrittenItemIsAuditedUnderTheTokensActorAndNoOtherIs));
        var portal = await EntityEtag(store, Portal);
        var served = await HostEtag(store, Served);
        int trailBefore;
        using (var ctx = store.GetContext(bypassEntityScope: true)) trailBefore = ctx.AuditLogs.Max(a => (int?)a.Id) ?? 0;

        var results = await Results(store, Items(
            NewApplication("app-0100", Org, "Inventory"),
            $$"""{"op":"patch-host","id":{{Served}},"ifMatch":{{Quote(served)}},"body":{"comment":"Reviewed"} }""",
            $$"""{"op":"put-entity","provider":"{{Provider}}","externalId":"app-0001","ifMatch":{{Quote(portal)}},"body":{"name":"Portal"} }""",
            $$"""{"op":"patch-entity","id":{{Crm}},"ifMatch":"\"stale\"","body":{"name":"CRM 2"} }"""));

        Assert.Equal([201, 200, 200, 412], results.Select(r => r.Status));
        using var check = store.GetContext(bypassEntityScope: true);
        var trail = check.AuditLogs.Where(a => a.Id > trailBefore).ToList();
        Assert.NotEmpty(trail);
        Assert.All(trail, a => Assert.Equal($"{Login} via api token {KeyId}", a.Actor));
        var created = results[0].Id!.Value;
        var createdRows = check.EntitiesProperties.Where(p => p.Entity == created).Select(p => p.Id).ToList();
        Assert.NotEmpty(createdRows);
        Assert.Equal(createdRows.Select(id => (nameof(EntitiesProperty), id)).Append((nameof(Entity), created))
                .Append((nameof(Host), Served)).Order().ToList(),
            trail.Select(a => (a.EntityType, a.EntityId)).Distinct().Order().ToList());
    }

    // ---- what is never answered ---------------------------------------------------------------------------------------

    /// <summary>
    /// The answer carries only what a single route would: a withheld value is counted, never shown; a record outside the
    /// scope is 404 without its name, its id or its identity; and nothing of it appears anywhere in the serialized answer.
    /// </summary>
    [Fact]
    public async Task TestTheAnswerNeverCarriesWithheldOrOutOfScopeData()
    {
        var store = Seed(nameof(TestTheAnswerNeverCarriesWithheldOrOutOfScopeData));
        var crm = await EntityEtag(store, Crm);

        var results = await Results(store, Items(
            $$"""{"op":"patch-entity","id":{{Crm}},"ifMatch":{{Quote(crm)}},"body":{"name":"CRM 2"} }""",
            $$"""{"op":"put-entity","provider":"{{Provider}}","externalId":"app-0002","ifMatch":"\"any\"","body":{"name":"Billing 2"} }""",
            $$"""{"op":"put-host","provider":"{{Provider}}","externalId":"srv-0002","ifMatch":"\"any\"","body":{"comment":"x"} }""",
            $$"""{"op":"patch-entity","id":{{Billing}},"ifMatch":"\"any\"","body":{"name":"Billing 2"} }""",
            $$"""{"op":"patch-host","id":{{Hidden}},"ifMatch":"\"any\"","body":{"comment":"x"} }"""));

        Assert.Equal([200, 404, 404, 404, 404], results.Select(r => r.Status));
        var patched = Assert.IsType<SystemicEntityDetail>(results[0].Body);
        Assert.Equal(1, patched.Withheld.Secret);
        Assert.DoesNotContain(patched.Properties, p => p.Key == "description");
        Assert.All(results.Skip(1), r => Assert.Equal((null, null, null), (r.Error!.Id, r.Error.Etag, r.Body)));
        var wire = JsonSerializer.Serialize(new SystemicBatchResponse(results), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        foreach (var hidden in new[] { HiddenSecret, "hidden-db01", "192.0.2.20", "Billing", "Organization B" })
            Assert.DoesNotContain(hidden, wire);
    }

    // ---- the envelope -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestTwoHundredItemsRunInOneRequest()
    {
        var store = Seed(nameof(TestTwoHundredItemsRunInOneRequest));
        var before = Counts(store);

        var results = await Results(store, Items(Enumerable.Range(1, 100)
            .SelectMany(i => new[] { NewApplication($"app-{i:D4}x", Org, $"Application {i}"), NewHost($"srv-{i:D4}x", $"node{i}", $"198.51.100.{i}") })
            .ToArray()));

        Assert.Equal(200, results.Count);
        Assert.All(results, r => Assert.Equal(201, r.Status));
        var after = Counts(store);
        Assert.Equal((before.Entities + 100, before.Hosts + 100), (after.Entities, after.Hosts));
    }

    /// <summary>A malformed envelope is a 400 for the whole request and nothing runs — not even the valid items before the bad one.</summary>
    [Theory]
    [InlineData("""{"op":"delete-entity","id":3,"body":{}}""", "unknown_op")]
    [InlineData("""{"op":"patch-entity","id":3,"ifMatch":"\"x\"","body":{},"atomic":true}""", "unknown_field")]
    [InlineData("""{"op":"patch-entity","id":3,"ifMatch":"\"x\""}""", "invalid_field")]
    public async Task TestAMalformedEnvelopeRunsNothing(string bad, string error)
    {
        var store = Seed(nameof(TestAMalformedEnvelopeRunsNothing) + error);
        var before = Counts(store);

        var (status, refusal) = Refusal(await Send(store, Items(NewApplication("app-0100", Org, "Inventory"), bad)));

        Assert.Equal((400, error), (status, refusal.Error));
        Assert.Equal(before, Counts(store));
    }

    [Fact]
    public async Task TestTwoHundredAndOneItemsAreRefusedWhole()
    {
        var store = Seed(nameof(TestTwoHundredAndOneItemsAreRefusedWhole));
        var before = Counts(store);

        var (status, refusal) = Refusal(await Send(store,
            Items(Enumerable.Range(1, 201).Select(i => NewApplication($"app-{i:D4}x", Org, $"Application {i}")).ToArray())));

        Assert.Equal((400, "batch_too_large"), (status, refusal.Error));
        Assert.Equal(before, Counts(store));
    }

    [Fact]
    public async Task TestABodyOverTwoMebibytesIs413AndRunsNothing()
    {
        var store = Seed(nameof(TestABodyOverTwoMebibytesIs413AndRunsNothing));
        var before = Counts(store);
        var padding = new string('a', SystemicBatchService.MaxBodyBytes);

        var (status, refusal) = Refusal(await Send(store, Items(NewApplication("app-0100", Org, "Inventory"),
            $$"""{"op":"patch-entity","id":{{Crm}},"ifMatch":"\"x\"","body":{"name":"{{padding}}"} }""")));

        Assert.Equal((413, "batch_too_large"), (status, refusal.Error));
        Assert.Equal(before, Counts(store));
    }

    [Theory]
    [InlineData("{\"items\":[", "application/json", 400, "invalid_body")]
    [InlineData("not json", "application/json", 400, "invalid_body")]
    [InlineData("""{"items":[{"op":"patch-entity","id":3,"ifMatch":"\"x\"","body":{"name":"A"}}]}""", "text/plain", 415, "unsupported_media_type")]
    [InlineData("", "application/json", 400, "invalid_body")]
    public async Task TestABodyThatIsNotAJsonEnvelopeIsRefused(string body, string contentType, int expected, string error)
    {
        var store = Seed(nameof(TestABodyThatIsNotAJsonEnvelopeIsRefused) + expected + body.Length);
        var before = Counts(store);

        var (status, refusal) = Refusal(await Controller(store, Synchroniser(), Encoding.UTF8.GetBytes(body), contentType).Run());

        Assert.Equal((expected, error), (status, refusal.Error));
        Assert.Equal(before, Counts(store));
    }

    // ---- the rate limiter ---------------------------------------------------------------------------------------------

    /// <summary>
    /// A batch is one request for the token's limiter, however many items it holds: with a limit of one a minute, a batch
    /// of three runs whole, and the next request is 429 with <c>Retry-After</c> before anything of it runs.
    /// </summary>
    [Fact]
    public async Task TestABatchIsOneRequestForTheLimiterAndTheNextIs429()
    {
        var store = Seed(nameof(TestABatchIsOneRequestForTheLimiterAndTheNextIs429));
        var services = new ServiceCollection().AddLogging().AddSingleton<ApiTokenRateLimiter>().BuildServiceProvider();
        var app = new ApplicationBuilder(services);
        app.Use(async (http, next) =>
        {
            ((ClaimsIdentity)http.User.Identity!).AddClaim(new Claim(ApiTokenAuthenticationHandler.RateLimitClaimType, "1"));
            await next(http);
        });
        app.UseMiddleware<ApiTokenRateLimitMiddleware>();
        app.Run(async http =>
        {
            using var buffer = new MemoryStream();
            await http.Request.Body.CopyToAsync(buffer);
            var result = await Controller(store, http.User, buffer.ToArray()).Run();
            http.Response.StatusCode = (result as ObjectResult)?.StatusCode ?? StatusCodes.Status200OK;
        });
        var pipeline = app.Build();
        var json = Encoding.UTF8.GetBytes(Items(NewApplication("app-0100", Org, "A"), NewApplication("app-0101", Org, "B"),
            NewHost("srv-0100", "app98", "192.0.2.98")));
        async Task<HttpContext> Post()
        {
            var http = new DefaultHttpContext { User = Synchroniser(), RequestServices = services };
            http.Request.Method = "POST";
            http.Request.Path = "/Systemic/v1/Batch";
            http.Request.Body = new MemoryStream(json);
            http.Response.Body = new MemoryStream();
            await pipeline(http);
            return http;
        }
        var before = Counts(store);

        var first = await Post();
        var afterFirst = Counts(store);
        var second = await Post();

        Assert.Equal(StatusCodes.Status200OK, first.Response.StatusCode);
        Assert.Equal((before.Entities + 2, before.Hosts + 1), (afterFirst.Entities, afterFirst.Hosts));
        Assert.Equal(StatusCodes.Status429TooManyRequests, second.Response.StatusCode);
        Assert.InRange(int.Parse(second.Response.Headers.RetryAfter.ToString()), 1, 60);
        Assert.Equal(afterFirst, Counts(store));
    }

    // ---- T692: the application's descriptive properties ---------------------------------------------------------------

    /// <summary>
    /// The batch carries T692's application properties with the single routes' rules: a <c>put-entity</c> stores them all,
    /// a <c>patch-entity</c> with a script URL is that item's own 400 and writes nothing, and the item after it still runs.
    /// </summary>
    [Fact]
    public async Task TestTheApplicationsDescriptivePropertiesTravelInABatch()
    {
        var store = Seed(nameof(TestTheApplicationsDescriptivePropertiesTravelInABatch));
        var portal = await EntityEtag(store, Portal);

        var results = await Results(store, Items(
            $$"""{"op":"put-entity","provider":"{{Provider}}","externalId":"app-0100","body":{"type":"application","parentId":{{Org}},"name":"Ledger","description":"Keeps the invented ledger","url":"https://ledger.example.com/","repository":"https://git.example.com/team/ledger","version":"2.4.1","origin":"Supplier A","cloud":"Region A","usesAI":true} }""",
            $$"""{"op":"patch-entity","id":{{Portal}},"ifMatch":{{Quote(portal)}},"body":{"url":"javascript:alert(1)"} }""",
            $$"""{"op":"patch-entity","id":{{Portal}},"ifMatch":{{Quote(portal)}},"body":{"repository":"https://git.example.com/team/portal","usesAI":false} }"""));

        Assert.Equal([201, 400, 200], results.Select(r => r.Status));
        Assert.Equal(("invalid_field", true), (results[1].Error!.Error, results[1].Error!.Message.Contains("url")));
        var created = Assert.IsType<SystemicEntityDetail>(results[0].Body);
        Assert.Equal(
            [
                ("cloud", "Region A"), ("description", "Keeps the invented ledger"), ("name", "Ledger"), ("origin", "Supplier A"),
                ("repository", "https://git.example.com/team/ledger"), ("url", "https://ledger.example.com/"),
                ("usesAI", "true"), ("version", "2.4.1")
            ],
            created.Properties.Select(p => (p.Key, p.Value)));
        var patched = Assert.IsType<SystemicEntityDetail>(results[2].Body);
        Assert.Contains(patched.Properties, p => p is { Key: "repository", Value: "https://git.example.com/team/portal" });
        Assert.DoesNotContain(patched.Properties, p => p.Key == "url");
        Assert.Equal(results[2].Etag, await EntityEtag(store, Portal));
    }
}
