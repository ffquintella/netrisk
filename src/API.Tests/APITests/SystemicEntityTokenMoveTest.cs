using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using API.Controllers.Systemic;
using API.Security;
using API.Tests.Mock;
using DAL.Context;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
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

namespace API.Tests.APITests;

/// <summary>
/// T719 (S82 D10): a token holding <c>entities:move</c> as well as <c>entities:write</c> changes an entity's parent through
/// <c>PATCH /Systemic/v1/Entities/{id}</c> and the by-external <c>PUT</c>, over the real entity configuration (2.13) and an
/// in-memory store, inside its scope, under the create's type rules and the person's cycle rule. The caller sees the organization (1), units A
/// (2) and B (3), a sub-unit (4) under A with its own sub-unit (11), an IT service (5, no technical owner yet) and the
/// portal (6, with its module 7) under A, a business process (10) and an IT service at the root (12). The second
/// organization (8), its unit (9) and its application (13) exist outside the scope. Every name and id is invented.
/// </summary>
[TestSubject(typeof(SystemicEntitiesService))]
public class SystemicEntityTokenMoveTest : BaseControllerTest
{
    private const int Org = 1, UnitA = 2, UnitB = 3, Sub = 4, Service = 5, Portal = 6, Module = 7, OtherOrg = 8,
        OtherUnit = 9, Process = 10, SubChild = 11, RootService = 12, OtherApp = 13, Actor = 70;

    private const string Provider = "ExampleCmdb", Login = "svc-sync", KeyId = "0123456789abcdef";

    // The wire name, as an integrator writes it: the scope is a contract, not only a constant.
    private const string MoveScope = "entities:move";

    private static readonly int[] Visible = [Org, UnitA, UnitB, Sub, Service, Portal, Module, Process, SubChild, RootService];

    private static InMemoryDalService Seed(string name)
    {
        var dal = new InMemoryDalService(nameof(SystemicEntityTokenMoveTest) + "." + name);
        using var ctx = dal.GetContext();
        void Add(int id, string type, int? parent, string? externalId, params (string Key, string Value)[] properties)
        {
            ctx.Entities.Add(new Entity
            {
                Id = id, DefinitionName = type, DefinitionVersion = "2.13", Status = "active", Parent = parent,
                CreatedBy = 1, UpdatedBy = 1, ExternalProvider = externalId is null ? null : Provider,
                ExternalId = externalId
            });
            foreach (var (key, value) in properties)
                ctx.EntitiesProperties.Add(new EntitiesProperty
                    { Entity = id, Type = key, Value = value, OldValue = "", Name = $"{key}-{id}" });
        }

        Add(Org, "organization", null, null, ("name", "Organization A"));
        Add(UnitA, "organizationUnit", Org, "unit-a", ("name", "Unit A"), ("mainOrganization", Org.ToString()));
        Add(UnitB, "organizationUnit", Org, "unit-b", ("name", "Unit B"), ("mainOrganization", Org.ToString()));
        Add(Sub, "subOrganizationUnit", UnitA, "sub-a", ("name", "Sub-unit A"), ("parentOrganizationUnit", UnitA.ToString()));
        Add(Service, "itService", UnitA, "svc-0001", ("name", "Mail"), ("isActive", "True"));
        Add(Portal, "application", UnitA, "app-0001", ("name", "Portal"));
        Add(Module, "applicationModule", Portal, null, ("name", "Portal module"));
        Add(OtherOrg, "organization", null, null, ("name", "Organization B"));
        Add(OtherUnit, "organizationUnit", OtherOrg, null, ("name", "Unit C"), ("mainOrganization", OtherOrg.ToString()));
        Add(Process, "businessProcess", UnitA, null, ("name", "Billing"), ("isActive", "True"));
        Add(SubChild, "subOrganizationUnit", Sub, null, ("name", "Sub-unit A1"), ("parentOrganizationUnit", Sub.ToString()));
        Add(RootService, "itService", null, "svc-0002", ("name", "Directory"), ("isActive", "True"));
        Add(OtherApp, "application", OtherUnit, "app-0002", ("name", "Billing app"));
        ctx.SaveChanges();
        dal.Scope = EntityScope.ForEntities(Visible);
        return dal;
    }

    /// <summary>The store as the API opens it for a request: the audit actor taken from the request's principal.</summary>
    private sealed class RequestDal(InMemoryDalService store, HttpContext http) : IDalService
    {
        public EntityScope GetCurrentEntityScope() => store.Scope;

        public AuditableContext GetContext(bool withIdentity = true, bool bypassEntityScope = false)
        {
            var ctx = store.GetContext(bypassEntityScope);
            ctx.AuditActor = AgentAttribution.AuditActor(http);
            return ctx;
        }
    }

    private static ClaimsPrincipal Token(params string[] scopes)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.Name, Login), new(ClaimTypes.Sid, Actor.ToString()),
            new(ApiTokenClaims.KeyIdClaimType, KeyId), new(ApiTokenAuthenticationHandler.TokenIdClaimType, "12")
        };
        claims.AddRange(scopes.Select(s => new Claim(ApiTokenAuthenticationHandler.ScopeClaimType, s)));
        claims.AddRange(new[] { "asset", Model.Entities.EntityPermissions.Manage }.Select(p => new Claim("Permission", p)));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, ApiTokenAuthenticationHandler.SchemeName));
    }

    private static ClaimsPrincipal Mover() => Token(ApiTokenScopes.EntitiesRead, ApiTokenScopes.EntitiesWrite, MoveScope);

    private static ClaimsPrincipal Writer() => Token(ApiTokenScopes.EntitiesRead, ApiTokenScopes.EntitiesWrite);

    private static SystemicEntitiesController Controller(InMemoryDalService store, ClaimsPrincipal? user = null,
        string? ifMatch = null)
    {
        var http = new DefaultHttpContext { User = user ?? Mover() };
        if (ifMatch is not null) http.Request.Headers.IfMatch = ifMatch;
        var dal = new RequestDal(store, http);
        var service = new SystemicEntitiesService(dal, new EntitiesService(Substitute.For<ILogger>(), dal));
        var controller = ResolveController<SystemicEntitiesController>(s => s.AddSingleton<ISystemicEntitiesService>(service));
        controller.ControllerContext = new ControllerContext { HttpContext = http };
        return controller;
    }

    private static (int Status, T Value) Read<T>(IActionResult result)
    {
        var answer = Assert.IsAssignableFrom<ObjectResult>(result);
        return (answer.StatusCode ?? StatusCodes.Status200OK, Assert.IsType<T>(answer.Value));
    }

    private static JsonElement Body(string json) => JsonDocument.Parse(json).RootElement;

    private static async Task<string> EtagOf(InMemoryDalService store, int id) =>
        Read<SystemicEntityDetail>(await Controller(store).Get(id)).Value.Etag;

    private static (int Entities, int Properties, int Audits, int Trail) Counts(InMemoryDalService store)
    {
        using var ctx = store.GetContext(bypassEntityScope: true);
        return (ctx.Entities.Count(), ctx.EntitiesProperties.Count(), ctx.Audits.Count(), ctx.AuditLogs.Count());
    }

    private static int? ParentOf(InMemoryDalService store, int id)
    {
        using var ctx = store.GetContext(bypassEntityScope: true);
        return ctx.Entities.Single(e => e.Id == id).Parent;
    }

    private static string? Stored(InMemoryDalService store, int id, string key)
    {
        using var ctx = store.GetContext(bypassEntityScope: true);
        return ctx.EntitiesProperties.Where(p => p.Entity == id && p.Type == key).Select(p => p.Value).SingleOrDefault();
    }

    private static async Task<(int Status, SystemicEntityDetail? Detail, SystemicError? Error, string? Header)> Patch(
        InMemoryDalService store, int id, string json, ClaimsPrincipal? user = null)
    {
        var controller = Controller(store, user, await EtagOf(store, id));
        var answer = Assert.IsAssignableFrom<ObjectResult>(await controller.Update(id, Body(json)));
        return (answer.StatusCode ?? 200, answer.Value as SystemicEntityDetail, answer.Value as SystemicError,
            controller.Response.Headers.ETag.ToString());
    }

    private static string ServicePut(int parent) =>
        $$"""{"type":"itService","parentId":{{parent}},"name":"Mail"}""";

    // ---- a move ------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The case that prompted the task: an IT service a register filed under the wrong unit, still without its technical
    /// owner, is moved to the right one. 200 with the new parent; a new ETag in the header and the body, which the next read
    /// computes too; the service still reports <c>ownerPending</c>; the store holds the new parent and the token's user as
    /// the last writer; and the trail records the parent before and after, under the token.
    /// </summary>
    [Fact]
    public async Task TestAPatchMovesAnItServiceStillOwnerPendingAndAuditsTheParentBeforeAndAfter()
    {
        var store = Seed(nameof(TestAPatchMovesAnItServiceStillOwnerPendingAndAuditsTheParentBeforeAndAfter));
        var before = Read<SystemicEntityDetail>(await Controller(store).Get(Service)).Value;
        int audits, trail;
        using (var ctx = store.GetContext(bypassEntityScope: true))
            (audits, trail) = (ctx.Audits.Max(a => (int?)a.Id) ?? 0, ctx.AuditLogs.Max(a => (int?)a.Id) ?? 0);

        var (status, detail, _, header) = await Patch(store, Service, $$"""{"parentId":{{UnitB}}}""");

        Assert.Equal(200, status);
        Assert.True(before.OwnerPending);
        Assert.Equal((int?)UnitB, detail!.Summary.ParentId);
        Assert.True(detail.OwnerPending);
        Assert.NotEqual(before.Etag, detail.Etag);
        Assert.Equal(detail.Etag, header);
        Assert.Equal(detail.Etag, await EtagOf(store, Service));

        using var check = store.GetContext(bypassEntityScope: true);
        var stored = check.Entities.Single(e => e.Id == Service);
        Assert.Equal(((int?)UnitB, Actor), (stored.Parent, stored.UpdatedBy));
        var row = Assert.Single(check.Audits.Where(a => a.Id > audits).ToList(), a => a.TableName == nameof(Entity));
        Assert.Equal(Service.ToString(), JsonDocument.Parse(row.PrimaryKey!).RootElement.EnumerateObject().Single().Value.ToString());
        Assert.Contains("Parent", JsonSerializer.Deserialize<List<string>>(row.AffectedColumns)!);
        Assert.Equal(UnitA, JsonDocument.Parse(row.OldValues!).RootElement.GetProperty("Parent").GetInt32());
        Assert.Equal(UnitB, JsonDocument.Parse(row.NewValues!).RootElement.GetProperty("Parent").GetInt32());
        var written = check.AuditLogs.Where(a => a.Id > trail).ToList();
        Assert.NotEmpty(written);
        Assert.All(written, a => Assert.Equal($"{Login} via api token {KeyId}", a.Actor));
        Assert.Contains(written, a => a.EntityType == nameof(Entity) && a.EntityId == Service);
    }

    /// <summary>The daily by-external <c>PUT</c> whose register now names another unit moves the entity, as the <c>PATCH</c> does.</summary>
    [Fact]
    public async Task TestAPutByExternalNamingAnotherParentMovesTheEntity()
    {
        var store = Seed(nameof(TestAPutByExternalNamingAnotherParentMovesTheEntity));
        var etag = await EtagOf(store, Service);

        var (status, detail) = Read<SystemicEntityDetail>(await Controller(store, ifMatch: etag)
            .UpsertByExternal(Provider, "svc-0001", Body(ServicePut(UnitB))));

        Assert.Equal(200, status);
        Assert.Equal((int?)UnitB, detail.Summary.ParentId);
        Assert.NotEqual(etag, detail.Etag);
        Assert.Equal(UnitB, ParentOf(store, Service));
    }

    /// <summary>
    /// The parent already stored is a no-op on both routes, for a token with or without <c>entities:move</c>: 200, the same
    /// ETag, and no row, property or audit line written — so a daily <c>PUT</c> with the same body keeps writing nothing.
    /// </summary>
    [Fact]
    public async Task TestTheStoredParentIsANoOpThatWritesNothing()
    {
        var store = Seed(nameof(TestTheStoredParentIsANoOpThatWritesNothing));
        var etag = await EtagOf(store, Service);
        var before = Counts(store);

        var (moverStatus, moverDetail, _, _) = await Patch(store, Service, $$"""{"parentId":{{UnitA}}}""");
        var (writerStatus, writerDetail, _, _) = await Patch(store, Service, $$"""{"parentId":{{UnitA}}}""", Writer());
        var (firstPut, first) = Read<SystemicEntityDetail>(await Controller(store, Writer(), etag)
            .UpsertByExternal(Provider, "svc-0001", Body(ServicePut(UnitA))));
        var (secondPut, second) = Read<SystemicEntityDetail>(await Controller(store, Mover(), etag)
            .UpsertByExternal(Provider, "svc-0001", Body(ServicePut(UnitA))));

        Assert.Equal(new[] { 200, 200, 200, 200 }, new[] { moverStatus, writerStatus, firstPut, secondPut });
        Assert.All(new[] { moverDetail!.Etag, writerDetail!.Etag, first.Etag, second.Etag }, e => Assert.Equal(etag, e));
        Assert.Equal(before, Counts(store));
    }

    // ---- what a move needs ------------------------------------------------------------------------------------------

    /// <summary>No <c>If-Match</c> (or <c>*</c>) is 428; a stale one is 412 with the current ETag; nothing moves.</summary>
    [Fact]
    public async Task TestAMoveNeedsTheCurrentEtag()
    {
        var store = Seed(nameof(TestAMoveNeedsTheCurrentEtag));
        var current = await EtagOf(store, Service);
        var body = $$"""{"parentId":{{UnitB}}}""";

        var missing = Read<SystemicError>(await Controller(store).Update(Service, Body(body)));
        var star = Read<SystemicError>(await Controller(store, ifMatch: "*").Update(Service, Body(body)));
        var staleController = Controller(store, ifMatch: "\"stale\"");
        var stale = Read<SystemicError>(await staleController.Update(Service, Body(body)));

        Assert.Equal((428, "precondition_required"), (missing.Status, missing.Value.Error));
        Assert.Equal((428, "precondition_required"), (star.Status, star.Value.Error));
        Assert.Equal((412, "precondition_failed", current), (stale.Status, stale.Value.Error, stale.Value.Etag));
        Assert.Equal(current, staleController.Response.Headers.ETag.ToString());
        Assert.Equal(UnitA, ParentOf(store, Service));
    }

    /// <summary>
    /// A token with <c>entities:write</c> alone is refused a move, on both routes, with 403 <c>insufficient_scope</c> naming
    /// the scope it lacks; nothing is written.
    /// </summary>
    [Fact]
    public async Task TestATokenWithoutTheMoveScopeIsRefused()
    {
        var store = Seed(nameof(TestATokenWithoutTheMoveScopeIsRefused));
        var etag = await EtagOf(store, Service);
        var before = Counts(store);

        var (patchStatus, _, patch, _) = await Patch(store, Service, $$"""{"parentId":{{UnitB}}}""", Writer());
        var put = Read<SystemicError>(await Controller(store, Writer(), etag)
            .UpsertByExternal(Provider, "svc-0001", Body(ServicePut(UnitB))));

        Assert.Equal((403, "insufficient_scope"), (patchStatus, patch!.Error));
        Assert.Contains(MoveScope, patch.Message);
        Assert.Equal((403, "insufficient_scope"), (put.Status, put.Value.Error));
        Assert.Equal(before, Counts(store));
        Assert.Equal(UnitA, ParentOf(store, Service));
    }

    /// <summary>
    /// A new parent outside the scope is 403 <c>entity_outside_scope</c>, decided before its existence: a foreign unit and
    /// an id naming nothing get the same answer, so ids cannot be probed. Nothing is written.
    /// </summary>
    [Fact]
    public async Task TestANewParentOutsideTheScopeIsRefusedBeforeItsExistence()
    {
        var store = Seed(nameof(TestANewParentOutsideTheScopeIsRefusedBeforeItsExistence));
        var before = Counts(store);

        var (foreignStatus, _, foreign, _) = await Patch(store, Service, $$"""{"parentId":{{OtherUnit}}}""");
        var (missingStatus, _, missing, _) = await Patch(store, Service, """{"parentId":999}""");

        Assert.Equal((403, "entity_outside_scope"), (foreignStatus, foreign!.Error));
        Assert.Equal(403, missingStatus);
        Assert.Equal(foreign, missing);
        Assert.Equal(before, Counts(store));
    }

    /// <summary>
    /// The old parent must be in the scope too: a caller who sees a sub-unit and unit B but not unit A, the sub-unit's
    /// parent, cannot take it out of unit A (that would empty a scope it does not hold). 403, nothing written.
    /// </summary>
    [Fact]
    public async Task TestAnOldParentOutsideTheScopeIsRefused()
    {
        var store = Seed(nameof(TestAnOldParentOutsideTheScopeIsRefused));
        store.Scope = EntityScope.ForEntities([Sub, SubChild, UnitB]);
        var before = Counts(store);

        var (status, _, error, _) = await Patch(store, Sub, $$"""{"parentId":{{UnitB}}}""");

        Assert.Equal((403, "entity_outside_scope"), (status, error!.Error));
        Assert.Equal(before, Counts(store));
        Assert.Equal(UnitA, ParentOf(store, Sub));
    }

    /// <summary>An entity outside the scope is 404, exactly as one that does not exist, whatever the body asks.</summary>
    [Fact]
    public async Task TestAnEntityOutsideTheScopeIsNotFound()
    {
        var store = Seed(nameof(TestAnEntityOutsideTheScopeIsNotFound));
        var before = Counts(store);

        var foreign = Read<SystemicError>(await Controller(store, ifMatch: "\"any\"").Update(OtherApp, Body($$"""{"parentId":{{UnitA}}}""")));
        var missing = Read<SystemicError>(await Controller(store, ifMatch: "\"any\"").Update(999, Body($$"""{"parentId":{{UnitA}}}""")));
        var put = Read<SystemicError>(await Controller(store, ifMatch: "\"any\"")
            .UpsertByExternal(Provider, "app-0002", Body($$"""{"type":"application","parentId":{{UnitA}},"name":"Billing app"}""")));

        Assert.Equal(404, foreign.Status);
        Assert.Equal(missing, foreign);
        Assert.Equal(missing, put);
        Assert.Equal(before, Counts(store));
    }

    /// <summary>For a global caller an id naming nothing is in the scope, so it reaches the existence check: 400 <c>parent_not_found</c>.</summary>
    [Fact]
    public async Task TestAMissingParentIsRefusedForAGlobalCaller()
    {
        var store = Seed(nameof(TestAMissingParentIsRefusedForAGlobalCaller));
        store.Scope = EntityScope.Unrestricted;
        var before = Counts(store);

        var (status, _, error, _) = await Patch(store, Service, """{"parentId":999}""");

        Assert.Equal((400, "parent_not_found"), (status, error!.Error));
        Assert.Equal(before, Counts(store));
    }

    /// <summary>
    /// The new parent's type must allow the entity's (the create's <c>allowedChildren</c> check): an IT service under an
    /// application, an application under an application module and a sub-unit under an IT service are 400
    /// <c>type_not_allowed_here</c>, and nothing moves.
    /// </summary>
    [Theory]
    [InlineData(Service, Portal)]
    [InlineData(Portal, Module)]
    [InlineData(Sub, Service)]
    public async Task TestATypeTheNewParentDoesNotAllowIsRefused(int entity, int parent)
    {
        var store = Seed(nameof(TestATypeTheNewParentDoesNotAllowIsRefused) + entity + parent);
        var stored = ParentOf(store, entity);
        var before = Counts(store);

        var (status, _, error, _) = await Patch(store, entity, $$"""{"parentId":{{parent}}}""");

        Assert.Equal((400, "type_not_allowed_here"), (status, error!.Error));
        Assert.Equal(before, Counts(store));
        Assert.Equal(stored, ParentOf(store, entity));
    }

    /// <summary>
    /// A move never closes a cycle: the entity itself, or one of its descendants, as its own parent is 400
    /// <c>parent_cycle</c> (a sub-unit's type allows sub-units, so only the cycle refuses it).
    /// </summary>
    [Theory]
    [InlineData(Sub, Sub)]
    [InlineData(Sub, SubChild)]
    public async Task TestAParentThatIsTheEntityOrADescendantIsACycle(int entity, int parent)
    {
        var store = Seed(nameof(TestAParentThatIsTheEntityOrADescendantIsACycle) + entity + parent);
        var before = Counts(store);

        var (status, _, error, _) = await Patch(store, entity, $$"""{"parentId":{{parent}}}""");

        Assert.Equal((400, "parent_cycle"), (status, error!.Error));
        Assert.Equal(before, Counts(store));
        Assert.Equal(UnitA, ParentOf(store, Sub));
    }

    /// <summary>
    /// The root belongs to no subtree, so only a global caller moves an entity there, or takes one from it (403 for a scoped
    /// caller, as <c>RootRequiresGlobalScope</c> in the person's flow). A global caller moves an IT service (a type that may
    /// stand at the root) there and back; an application, which may not, is 400 <c>type_not_allowed_here</c>. An entity
    /// already at the root, sent <c>"parentId": null</c> again by a scoped token without <c>entities:move</c>, is the
    /// stored parent: a no-op, as before T719, not a 403.
    /// </summary>
    [Fact]
    public async Task TestTheRootIsReachedAndLeftOnlyWithGlobalScope()
    {
        var store = Seed(nameof(TestTheRootIsReachedAndLeftOnlyWithGlobalScope));
        var before = Counts(store);

        var (toRoot, _, toRootError, _) = await Patch(store, Service, """{"parentId":null}""");
        var (fromRoot, _, fromRootError, _) = await Patch(store, RootService, $$"""{"parentId":{{UnitA}}}""");
        Assert.Equal((403, "entity_outside_scope"), (toRoot, toRootError!.Error));
        Assert.Equal((403, "entity_outside_scope"), (fromRoot, fromRootError!.Error));
        Assert.Equal(before, Counts(store));

        var rootEtag = await EtagOf(store, RootService);
        var (stays, staysDetail, _, _) = await Patch(store, RootService, """{"parentId":null}""", Writer());
        Assert.Equal((200, rootEtag), (stays, staysDetail?.Etag));
        Assert.Equal(before, Counts(store));

        store.Scope = EntityScope.Unrestricted;
        var (rooted, rootedDetail, _, _) = await Patch(store, Service, """{"parentId":null}""");
        var (filed, filedDetail, _, _) = await Patch(store, RootService, $$"""{"parentId":{{UnitB}}}""");
        var (application, _, applicationError, _) = await Patch(store, Portal, """{"parentId":null}""");

        Assert.Equal((200, (int?)null), (rooted, rootedDetail!.Summary.ParentId));
        Assert.Null(ParentOf(store, Service));
        Assert.Equal((200, (int?)UnitB), (filed, filedDetail!.Summary.ParentId));
        Assert.Equal((400, "type_not_allowed_here"), (application, applicationError!.Error));
        Assert.Equal(UnitA, ParentOf(store, Portal));
    }

    /// <summary>
    /// A token bound to unit A does not see the organization above it, so the unit reads <c>parentId: null</c>, as a root
    /// entity does. Sending that back — the daily <c>PUT</c> of the bound unit, or a <c>PATCH</c> — is the parent the caller
    /// sees: a no-op for a token with or without <c>entities:move</c> (200, the same ETag, nothing written), exactly as for
    /// an entity really at the root. A 403 here would tell a hidden parent from the root.
    /// </summary>
    [Fact]
    public async Task TestNullForAnEntityWhoseParentIsHiddenIsTheParentTheCallerSees()
    {
        var store = Seed(nameof(TestNullForAnEntityWhoseParentIsHiddenIsTheParentTheCallerSees));
        store.Scope = EntityScope.ForEntities([UnitA, Sub, Service, Portal, Module, Process, SubChild]);
        var read = Read<SystemicEntityDetail>(await Controller(store).Get(UnitA)).Value;
        var before = Counts(store);

        var (writer, writerDetail, writerError, _) = await Patch(store, UnitA, """{"parentId":null}""", Writer());
        var (mover, moverDetail, moverError, _) = await Patch(store, UnitA, """{"parentId":null}""", Mover());
        var put = Read<SystemicEntityDetail>(await Controller(store, Writer(), read.Etag).UpsertByExternal(Provider, "unit-a",
            Body("""{"type":"organizationUnit","parentId":null,"name":"Unit A"}""")));

        Assert.Null(read.Summary.ParentId);
        Assert.Equal((200, read.Etag, null), (writer, writerDetail?.Etag, writerError?.Error));
        Assert.Equal((200, read.Etag, null), (mover, moverDetail?.Etag, moverError?.Error));
        Assert.Equal((200, read.Etag), (put.Status, put.Value.Etag));
        Assert.Equal(before, Counts(store));
        Assert.Equal(Org, ParentOf(store, UnitA));
    }

    /// <summary>
    /// A token moves only the types it may create (<c>tokenCreatable</c>); any other — a business process here — stays with
    /// a person: 400 <c>type_not_movable</c>, nothing written. Its stored parent is still a no-op.
    /// </summary>
    [Fact]
    public async Task TestATypeATokenDoesNotCreateIsNotMoved()
    {
        var store = Seed(nameof(TestATypeATokenDoesNotCreateIsNotMoved));
        var before = Counts(store);

        var (status, _, error, _) = await Patch(store, Process, $$"""{"parentId":{{UnitB}}}""");
        var (same, _, _, _) = await Patch(store, Process, $$"""{"parentId":{{UnitA}}}""");

        Assert.Equal((400, "type_not_movable"), (status, error!.Error));
        Assert.Equal(200, same);
        Assert.Equal(before, Counts(store));
    }

    // ---- the subtree and the derived property --------------------------------------------------------------------------

    /// <summary>
    /// Moving a sub-unit takes its subtree with it: its own sub-unit keeps its parent (the moved one) and its
    /// <c>parentOrganizationUnit</c>, which still names that direct parent. The moved sub-unit's
    /// <c>parentOrganizationUnit</c> — the property that mirrors the parent (<c>derivedFromParent</c>) — follows to the new
    /// unit, its previous value kept as the old value, in the same write. The descendant is not rewritten, so its ETag
    /// does not change.
    /// </summary>
    [Fact]
    public async Task TestMovingASubUnitTakesItsSubtreeAndItsDerivedPropertyFollows()
    {
        var store = Seed(nameof(TestMovingASubUnitTakesItsSubtreeAndItsDerivedPropertyFollows));
        var childEtag = await EtagOf(store, SubChild);

        var (status, detail, _, _) = await Patch(store, Sub, $$"""{"parentId":{{UnitB}}}""");

        Assert.Equal(200, status);
        Assert.Equal((int?)UnitB, detail!.Summary.ParentId);
        Assert.Contains(new SystemicEntityProperty("parentOrganizationUnit", UnitB.ToString()), detail.Properties);
        Assert.Equal(UnitB.ToString(), Stored(store, Sub, "parentOrganizationUnit"));
        using (var check = store.GetContext(bypassEntityScope: true))
            Assert.Equal(UnitA.ToString(), check.EntitiesProperties.Single(p => p.Entity == Sub && p.Type == "parentOrganizationUnit").OldValue);
        Assert.Equal(Sub, ParentOf(store, SubChild));
        Assert.Equal(Sub.ToString(), Stored(store, SubChild, "parentOrganizationUnit"));
        Assert.Equal(childEtag, await EtagOf(store, SubChild));
        Assert.Equal([Sub, SubChild], Read<SystemicPage<SystemicEntitySummary>>(await Controller(store).List(parentId: UnitB))
            .Value.Items.Select(i => i.Id).Concat(
                Read<SystemicPage<SystemicEntitySummary>>(await Controller(store).List(parentId: Sub)).Value.Items.Select(i => i.Id)));
    }

    /// <summary>A unit moved to another organization (global caller) gets that organization in <c>mainOrganization</c>.</summary>
    [Fact]
    public async Task TestAUnitMovedToAnotherOrganizationMirrorsItInMainOrganization()
    {
        var store = Seed(nameof(TestAUnitMovedToAnotherOrganizationMirrorsItInMainOrganization));
        store.Scope = EntityScope.Unrestricted;

        var (status, detail, _, _) = await Patch(store, UnitA, $$"""{"parentId":{{OtherOrg}}}""");

        Assert.Equal((200, (int?)OtherOrg), (status, detail!.Summary.ParentId));
        Assert.Equal(OtherOrg.ToString(), Stored(store, UnitA, "mainOrganization"));
        Assert.Equal(UnitA, ParentOf(store, Sub));
    }

    /// <summary>A move and a property change in one body are one write: both land, one new ETag.</summary>
    [Fact]
    public async Task TestAMoveAndARenameInOneBodyLandTogether()
    {
        var store = Seed(nameof(TestAMoveAndARenameInOneBodyLandTogether));

        var (status, detail, _, _) = await Patch(store, Portal, $$"""{"parentId":{{UnitB}},"name":"Portal 2"}""");

        Assert.Equal(200, status);
        Assert.Equal(("Portal 2", (int?)UnitB), (detail!.Summary.Name, detail.Summary.ParentId));
        Assert.Equal(Portal, ParentOf(store, Module));
    }

    // ---- what stays as it was -----------------------------------------------------------------------------------------

    /// <summary>
    /// <c>type</c> stays immutable: a <c>PATCH</c> naming it is 400 <c>unknown_field</c>, as before, and a <c>PUT</c> naming
    /// another type is 400 <c>invalid_field</c>, also when it names another parent; <c>parentId</c> must be a whole number
    /// from 1 or null. Nothing is written.
    /// </summary>
    [Fact]
    public async Task TestTheTypeStaysImmutableAndTheParentIdIsValidated()
    {
        var store = Seed(nameof(TestTheTypeStaysImmutableAndTheParentIdIsValidated));
        var etag = await EtagOf(store, Service);
        var before = Counts(store);

        var (patchType, _, patchTypeError, _) = await Patch(store, Service, """{"type":"application"}""");
        var putType = Read<SystemicError>(await Controller(store, ifMatch: etag)
            .UpsertByExternal(Provider, "svc-0001", Body($$"""{"type":"application","parentId":{{UnitB}},"name":"Mail"}""")));
        var (zero, _, zeroError, _) = await Patch(store, Service, """{"parentId":0}""");
        var (text, _, textError, _) = await Patch(store, Service, """{"parentId":"3"}""");

        Assert.Equal((400, "unknown_field"), (patchType, patchTypeError!.Error));
        Assert.Equal((400, "invalid_field"), (putType.Status, putType.Value.Error));
        Assert.Equal((400, "invalid_field"), (zero, zeroError!.Error));
        Assert.Equal((400, "invalid_field"), (text, textError!.Error));
        Assert.Equal(before, Counts(store));
    }

    /// <summary>A person (not a token) on the systemic routes is governed by its permissions, as on the Entities screen: the move lands.</summary>
    [Fact]
    public async Task TestAPersonIsNotAskedForATokenScope()
    {
        var store = Seed(nameof(TestAPersonIsNotAskedForATokenScope));
        var person = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Sid, Actor.ToString())], "Bearer"));

        var (status, detail, _, _) = await Patch(store, Service, $$"""{"parentId":{{UnitB}}}""", person);

        Assert.Equal((200, (int?)UnitB), (status, detail!.Summary.ParentId));
    }

    // ---- detection by the client --------------------------------------------------------------------------------------

    /// <summary>
    /// <c>GET /Systemic/v1/Entities/Types</c> says, per type, whether a token moves it (<c>movable</c>, the configuration's
    /// <c>tokenCreatable</c>), so an integrator detects the feature before trying: an API without it sends no such field.
    /// </summary>
    [Fact]
    public async Task TestTheTypesCatalogSaysWhichTypesATokenMoves()
    {
        var store = Seed(nameof(TestTheTypesCatalogSaysWhichTypesATokenMoves));

        var answer = Assert.IsAssignableFrom<ObjectResult>(await Controller(store).Types());
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(answer.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var movable = json.RootElement.EnumerateArray()
            .ToDictionary(t => t.GetProperty("name").GetString()!, t => t.GetProperty("movable").GetBoolean());

        Assert.True(movable["itService"]);
        Assert.True(movable["application"]);
        Assert.True(movable["organizationUnit"]);
        Assert.True(movable["subOrganizationUnit"]);
        Assert.False(movable["businessProcess"]);
        Assert.False(movable["team"]);
    }
}
