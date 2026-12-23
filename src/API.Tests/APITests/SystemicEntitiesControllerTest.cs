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
using Serilog;
using ServerServices.Services;
using ServerServices.Systemic;
using Xunit;

namespace API.Tests.APITests;

/// <summary>
/// T588 (S77 D5, D6): <c>/Systemic/v1/Entities</c> through the real service over an in-memory database and the real
/// entity configuration. Scope: the caller sees the organization, the portal and the person (1, 2, 4); the billing
/// application (3) and the second organization (5) exist but are outside it.
/// </summary>
[TestSubject(typeof(SystemicEntitiesController))]
public class SystemicEntitiesControllerTest : BaseControllerTest
{
    private const int Org = 1, Portal = 2, Billing = 3, Person = 4, OtherOrg = 5, Leaky = 6, Actor = 7;

    private static InMemoryDalService Seed(string name)
    {
        var dal = new InMemoryDalService(nameof(SystemicEntitiesControllerTest) + "." + name);
        using var ctx = dal.GetContext();
        void Add(int id, string type, int? parent, params (string Key, string Value)[] properties)
        {
            ctx.Entities.Add(new Entity
            {
                Id = id, DefinitionName = type, DefinitionVersion = "2.10", Status = "active", Parent = parent,
                CreatedBy = 1, UpdatedBy = 1
            });
            foreach (var (key, value) in properties)
                ctx.EntitiesProperties.Add(new EntitiesProperty
                    { Entity = id, Type = key, Value = value, OldValue = "", Name = $"{key}-{id}" });
        }

        Add(Org, "organization", null, ("name", "Organization A"));
        Add(Portal, "application", Org, ("name", "Portal"), ("description", "Customer portal"),
            ("technology", "Web"), ("apiKey", "not-shown"), ("email", "someone@example.com"), ("notes", "free text"),
            ("technicalOwner", OtherOrg.ToString()), ("mainOrganization", Org.ToString()));
        Add(Billing, "application", Org, ("name", "Billing"));
        Add(Person, "person", Org, ("name", "Pat Example"), ("phoneNumber", "000"), ("linkType", "employee"));
        Add(OtherOrg, "organization", null, ("name", "Organization B"));
        Add(Leaky, "organizationData", Org, ("name", "Leaky"), ("name", "Leaky copy"),
            ("description", "password=examplevalue1"));
        ctx.SaveChanges();
        dal.Scope = EntityScope.ForEntities([Org, Portal, Person, Leaky]);
        return dal;
    }

    private static SystemicEntitiesController Controller(InMemoryDalService dal, string? ifMatch = null)
    {
        var service = new SystemicEntitiesService(dal, new EntitiesService(Substitute.For<ILogger>(), dal));
        var controller = ResolveController<SystemicEntitiesController>(s => s.AddSingleton<ISystemicEntitiesService>(service));
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Sid, Actor.ToString())], "test"))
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

    [Fact]
    public async Task TestTheListIsScopedPagedAndClamped()
    {
        var controller = Controller(Seed(nameof(TestTheListIsScopedPagedAndClamped)));

        var (_, all) = Read<SystemicPage<SystemicEntitySummary>>(await controller.List(pageSize: 500));
        Assert.Equal(SystemicPaging.MaxPageSize, all.PageSize);
        Assert.Equal(4, all.Total);
        Assert.Equal([Org, Portal, Person, Leaky], all.Items.Select(i => i.Id));
        Assert.Equal("4", controller.Response.Headers["X-Total-Count"].ToString());

        var (_, first) = Read<SystemicPage<SystemicEntitySummary>>(await controller.List(page: 1, pageSize: 3));
        var (_, second) = Read<SystemicPage<SystemicEntitySummary>>(await controller.List(page: 2, pageSize: 3));
        Assert.True(first.HasMore);
        Assert.Equal([Leaky], second.Items.Select(i => i.Id));
        Assert.False(second.HasMore);
        Assert.Equal(4, second.Total);

        var (_, apps) = Read<SystemicPage<SystemicEntitySummary>>(await controller.List(type: "application", q: "port"));
        Assert.Equal([Portal], apps.Items.Select(i => i.Id));
        Assert.Equal(1, apps.Total);
    }

    [Fact]
    public async Task TestAFilterOverTheTextLimitOrAnUnknownSortIsRefused()
    {
        var controller = Controller(Seed(nameof(TestAFilterOverTheTextLimitOrAnUnknownSortIsRefused)));

        var (status, error) = Read<SystemicError>(await controller.List(q: new string('a', 101)));
        Assert.Equal(400, status);
        Assert.Equal("invalid_parameter", error.Error);
        Assert.Equal(400, Read<SystemicError>(await controller.List(sort: "secret")).Status);
    }

    [Fact]
    public async Task TestAnEntityOutsideTheScopeIsNotFoundLikeAMissingOne()
    {
        var dal = Seed(nameof(TestAnEntityOutsideTheScopeIsNotFoundLikeAMissingOne));
        var foreign = Read<SystemicError>(await Controller(dal).Get(Billing));
        var missing = Read<SystemicError>(await Controller(dal).Get(999));
        var foreignPatch = Read<SystemicError>(await Controller(dal, "\"x\"").Update(Billing, Body("""{"name":"x"}""")));

        Assert.Equal(404, foreign.Status);
        Assert.Equal(missing, foreign);
        Assert.Equal(missing, foreignPatch);
    }

    [Fact]
    public async Task TestTheDetailScreensPropertiesAndCountsWhatItWithholds()
    {
        var controller = Controller(Seed(nameof(TestTheDetailScreensPropertiesAndCountsWhatItWithholds)));

        var (status, detail) = Read<SystemicEntityDetail>(await controller.Get(Portal));

        Assert.Equal(200, status);
        Assert.Equal(["description", "mainOrganization", "name", "technology"], detail.Properties.Select(p => p.Key));
        Assert.Equal(new SystemicWithheldCounts(Personal: 1, Secret: 1, Undeclared: 1, OutOfScopeReference: 1), detail.Withheld);
        Assert.DoesNotContain(detail.Properties, p => p.Value is "not-shown" or "someone@example.com" or "free text");
        Assert.Equal(Org, detail.Summary.ParentId);
        Assert.Equal(detail.Etag, detail.Summary.Etag);
        Assert.Equal(detail.Etag, controller.Response.Headers.ETag.ToString());
    }

    [Fact]
    public async Task TestEveryPropertyOfAPersonIsWithheld()
    {
        var controller = Controller(Seed(nameof(TestEveryPropertyOfAPersonIsWithheld)));

        var (_, detail) = Read<SystemicEntityDetail>(await controller.Get(Person));

        Assert.Empty(detail.Properties);
        Assert.Equal("Pat Example", detail.Summary.Name);
        Assert.Equal(new SystemicWithheldCounts(2, 0, 0, 0), detail.Withheld);
    }

    [Fact]
    public async Task TestChildrenAndParentsOutsideTheScopeAreHidden()
    {
        var dal = Seed(nameof(TestChildrenAndParentsOutsideTheScopeAreHidden));

        var (_, children) = Read<SystemicPage<SystemicEntitySummary>>(await Controller(dal).Children(Org));
        Assert.Equal([Portal, Person, Leaky], children.Items.Select(i => i.Id));
        Assert.Equal(3, children.Total);
        Assert.Equal(404, Read<SystemicError>(await Controller(dal).Children(OtherOrg)).Status);

        dal.Scope = EntityScope.ForEntities([Portal]);
        var (_, portal) = Read<SystemicEntityDetail>(await Controller(dal).Get(Portal));
        Assert.Null(portal.Summary.ParentId);
        Assert.Equal(2, portal.Withheld.OutOfScopeReference);
    }

    private const int Hidden = 8, HiddenToo = 9, Module = 10;

    /// <summary>Adds an entity outside the scope check (the test plants it), with its name rows in that order.</summary>
    private static void AddEntity(InMemoryDalService dal, int id, string type, int? parent, params string[] names)
    {
        using var ctx = dal.GetContext(bypassEntityScope: true);
        ctx.Entities.Add(new Entity
        {
            Id = id, DefinitionName = type, DefinitionVersion = "2.10", Status = "active", Parent = parent, CreatedBy = 1,
            UpdatedBy = 1
        });
        foreach (var name in names)
            ctx.EntitiesProperties.Add(new EntitiesProperty
                { Entity = id, Type = "name", Value = name, OldValue = "", Name = $"name-{id}" });
        ctx.SaveChanges();
    }

    /// <summary>
    /// [R] T588 review: <c>parentId</c> naming an entity outside the scope answers exactly as a missing one does (an
    /// empty page), so listing by it cannot confirm that an in-scope entity hangs under a hidden parent.
    /// </summary>
    [Fact]
    public async Task TestAParentOutsideTheScopeIsAnsweredLikeAMissingOne()
    {
        var dal = Seed(nameof(TestAParentOutsideTheScopeIsAnsweredLikeAMissingOne));
        AddEntity(dal, Module, "applicationModule", Billing, "Module A");
        dal.Scope = EntityScope.ForEntities([Org, Portal, Person, Leaky, Module]);

        var (_, foreign) = Read<SystemicPage<SystemicEntitySummary>>(await Controller(dal).List(parentId: Billing));
        var (_, missing) = Read<SystemicPage<SystemicEntitySummary>>(await Controller(dal).List(parentId: 999));
        var (_, visible) = Read<SystemicPage<SystemicEntitySummary>>(await Controller(dal).List(parentId: Org));

        Assert.Empty(foreign.Items);
        Assert.Equal(missing, foreign with { Items = missing.Items });
        Assert.Equal(0, foreign.Total);
        Assert.Equal([Portal, Person, Leaky], visible.Items.Select(i => i.Id));
        var (_, module) = Read<SystemicEntityDetail>(await Controller(dal).Get(Module));
        Assert.Null(module.Summary.ParentId);
    }

    /// <summary>
    /// [R] T588 review: <c>q</c> matches only the name the answer shows. An entity whose name reads like a secret is
    /// listed with its name withheld, and probing that name with <c>q</c> finds nothing, so it cannot be recovered.
    /// </summary>
    [Fact]
    public async Task TestQDoesNotMatchAWithheldName()
    {
        var dal = Seed(nameof(TestQDoesNotMatchAWithheldName));
        AddEntity(dal, Hidden, "application", Org, "password=quietvalue1");
        dal.Scope = EntityScope.ForEntities([Org, Portal, Person, Leaky, Hidden]);

        foreach (var probe in new[] { "quiet", "password=", "value1" })
        {
            var (_, page) = Read<SystemicPage<SystemicEntitySummary>>(await Controller(dal).List(q: probe));
            Assert.Empty(page.Items);
            Assert.Equal(0, page.Total);
        }

        var (_, shown) = Read<SystemicPage<SystemicEntitySummary>>(await Controller(dal).List(q: "PORT"));
        Assert.Equal([Portal], shown.Items.Select(i => i.Id));
        var (_, all) = Read<SystemicPage<SystemicEntitySummary>>(await Controller(dal).List(pageSize: 100));
        Assert.Null(all.Items.Single(i => i.Id == Hidden).Name);
    }

    /// <summary>
    /// [R] T588 review: <c>sort=name</c> does not order by a withheld name. Such entities sort as if they had no name —
    /// first, by id — whatever their names say, and the pages follow that order; the others sort by the name shown.
    /// </summary>
    [Fact]
    public async Task TestSortByNameDoesNotOrderByAWithheldName()
    {
        var dal = Seed(nameof(TestSortByNameDoesNotOrderByAWithheldName));
        AddEntity(dal, Hidden, "application", Org, "password=zzzzvalue1");
        AddEntity(dal, HiddenToo, "application", Org, "password=aaaavalue1");
        dal.Scope = EntityScope.ForEntities([Org, Portal, Person, Leaky, Hidden, HiddenToo]);

        var (_, page) = Read<SystemicPage<SystemicEntitySummary>>(await Controller(dal).List(sort: "name", pageSize: 100));
        var (_, first) = Read<SystemicPage<SystemicEntitySummary>>(await Controller(dal).List(sort: "name", page: 1, pageSize: 3));
        var (_, second) = Read<SystemicPage<SystemicEntitySummary>>(await Controller(dal).List(sort: "name", page: 2, pageSize: 3));

        Assert.Equal([Hidden, HiddenToo, Leaky, Org, Person, Portal], page.Items.Select(i => i.Id));
        Assert.Equal(6, page.Total);
        Assert.Equal([Hidden, HiddenToo, Leaky], first.Items.Select(i => i.Id));
        Assert.True(first.HasMore);
        Assert.Equal([Org, Person, Portal], second.Items.Select(i => i.Id));
        Assert.Equal((6, false), (second.Total, second.HasMore));
    }

    [Fact]
    public async Task TestTypesSayWhatIsExposedWritableAndCreatable()
    {
        var (_, types) = Read<List<SystemicEntityType>>(await Controller(Seed(nameof(TestTypesSayWhatIsExposedWritableAndCreatable))).Types());
        var byName = types.ToDictionary(t => t.Name);

        Assert.True(byName["application"].Creatable);
        // T684: the configuration's tokenWritable, with the application's environment and active added in 2.12, and its
        // descriptive properties (T692).
        Assert.Equal(
            ["active", "cloud", "description", "environment", "name", "origin", "repository", "technology", "url", "usesAI",
                "version"],
            byName["application"].WritableProperties);
        Assert.True(byName["organizationData"].Creatable);
        Assert.Contains("criticality", byName["application"].ExposedProperties);
        Assert.False(byName["organization"].Creatable);
        Assert.False(byName["securityClassificationLevel"].Creatable);
        Assert.False(byName["businessProcess"].Creatable);
        Assert.False(byName["person"].Creatable);
        Assert.Empty(byName["person"].ExposedProperties);
        Assert.Empty(byName["person"].WritableProperties);
    }

    [Fact]
    public async Task TestCreateChecksTheParentsScopeBeforeItsExistence()
    {
        var dal = Seed(nameof(TestCreateChecksTheParentsScopeBeforeItsExistence));

        var foreign = Read<SystemicError>(await Controller(dal).Create(Body("""{"type":"application","parentId":5,"name":"New"}""")));
        var missing = Read<SystemicError>(await Controller(dal).Create(Body("""{"type":"application","parentId":999,"name":"New"}""")));
        var root = Read<SystemicError>(await Controller(dal).Create(Body("""{"type":"application","name":"New"}""")));

        Assert.Equal(403, foreign.Status);
        Assert.Equal("entity_outside_scope", foreign.Value.Error);
        Assert.Equal(foreign, missing);
        Assert.Equal(403, root.Status);
        using var check = dal.GetContext(bypassEntityScope: true);
        Assert.Equal(6, check.Entities.Count());
    }

    [Fact]
    public async Task TestCreateEnforcesTheTypeRules()
    {
        var dal = Seed(nameof(TestCreateEnforcesTheTypeRules));

        var person = Read<SystemicError>(await Controller(dal).Create(Body("""{"type":"person","parentId":1,"name":"Someone"}""")));
        var misplaced = Read<SystemicError>(await Controller(dal).Create(Body("""{"type":"applicationModule","parentId":1,"name":"Module"}""")));
        var unknown = Read<SystemicError>(await Controller(dal).Create(Body("""{"type":"spaceship","parentId":1,"name":"X"}""")));
        dal.Scope = EntityScope.Unrestricted;
        var notRoot = Read<SystemicError>(await Controller(dal).Create(Body("""{"type":"application","name":"Orphan"}""")));
        var missingParent = Read<SystemicError>(await Controller(dal).Create(Body("""{"type":"application","parentId":999,"name":"X"}""")));

        Assert.Equal((400, "type_not_creatable"), (person.Status, person.Value.Error));
        Assert.Equal((400, "type_not_allowed_here"), (misplaced.Status, misplaced.Value.Error));
        Assert.Equal((400, "invalid_field"), (unknown.Status, unknown.Value.Error));
        Assert.Equal((400, "type_not_allowed_here"), (notRoot.Status, notRoot.Value.Error));
        Assert.Equal((400, "parent_not_found"), (missingParent.Status, missingParent.Value.Error));
        using var check = dal.GetContext();
        Assert.Equal(6, check.Entities.Count());
    }

    [Fact]
    public async Task TestCreateWritesTheEntityAndAnswersWithItsDetail()
    {
        var dal = Seed(nameof(TestCreateWritesTheEntityAndAnswersWithItsDetail));
        var controller = Controller(dal);

        var (status, detail) = Read<SystemicEntityDetail>(await controller.Create(
            Body("""{"type":"application","parentId":1,"name":"  New app ","technology":"Made by a system"}""")));

        Assert.Equal(201, status);
        Assert.Equal("New app", detail.Summary.Name);
        Assert.Equal(Org, detail.Summary.ParentId);
        Assert.Equal(["name", "technology"], detail.Properties.Select(p => p.Key));
        Assert.Equal($"/Systemic/v1/Entities/{detail.Summary.Id}", controller.Response.Headers.Location.ToString());
        using var check = dal.GetContext();
        var stored = check.Entities.Single(e => e.Id == detail.Summary.Id);
        Assert.Equal((Actor, Actor, "application", "2.12"), (stored.CreatedBy, stored.UpdatedBy, stored.DefinitionName, stored.DefinitionVersion));
    }

    [Fact]
    public async Task TestAnUnknownOrRiskContextFieldIsRefusedAndNothingIsWritten()
    {
        var dal = Seed(nameof(TestAnUnknownOrRiskContextFieldIsRefusedAndNothingIsWritten));
        var (_, portal) = Read<SystemicEntityDetail>(await Controller(dal).Get(Portal));

        var create = Read<SystemicError>(await Controller(dal).Create(
            Body("""{"type":"application","parentId":1,"name":"New","criticality":5}""")));
        var patch = Read<SystemicError>(await Controller(dal, portal.Etag).Update(Portal, Body("""{"name":"Renamed","status":"retired"}""")));
        var secret = Read<SystemicError>(await Controller(dal, portal.Etag).Update(Portal, Body("""{"technology":"token: abc"}""")));
        var absent = Read<SystemicError>(await Controller(dal, portal.Etag).Update(Portal, Body("""{"objective":"Not an application's"}""")));

        Assert.Equal((400, "unknown_field"), (create.Status, create.Value.Error));
        Assert.Contains("criticality", create.Value.Message);
        Assert.Equal((400, "unknown_field"), (patch.Status, patch.Value.Error));
        Assert.Equal((400, "invalid_field"), (secret.Status, secret.Value.Error));
        Assert.Equal((400, "invalid_field"), (absent.Status, absent.Value.Error));
        Assert.Contains("objective", absent.Value.Message);
        using var check = dal.GetContext();
        Assert.Equal(6, check.Entities.Count());
        Assert.Equal("Portal", check.EntitiesProperties.Single(p => p.Entity == Portal && p.Type == "name").Value);
    }

    [Fact]
    public async Task TestAPatchNeedsTheCurrentEtag()
    {
        var dal = Seed(nameof(TestAPatchNeedsTheCurrentEtag));
        var (_, before) = Read<SystemicEntityDetail>(await Controller(dal).Get(Portal));
        var body = Body("""{"name":"Portal 2","technology":"Web 2"}""");

        var none = Read<SystemicError>(await Controller(dal).Update(Portal, body));
        var star = Read<SystemicError>(await Controller(dal, "*").Update(Portal, body));
        var staleController = Controller(dal, "\"stale\"");
        var stale = Read<SystemicError>(await staleController.Update(Portal, body));

        Assert.Equal((428, "precondition_required"), (none.Status, none.Value.Error));
        Assert.Equal(428, star.Status);
        Assert.Equal((412, "precondition_failed"), (stale.Status, stale.Value.Error));
        Assert.Equal(before.Etag, staleController.Response.Headers.ETag.ToString());

        var (status, after) = Read<SystemicEntityDetail>(await Controller(dal, before.Etag).Update(Portal, body));
        Assert.Equal(200, status);
        Assert.Equal("Portal 2", after.Summary.Name);
        Assert.Contains(after.Properties, p => p is { Key: "technology", Value: "Web 2" });
        Assert.NotEqual(before.Etag, after.Etag);
        using var check = dal.GetContext();
        var name = check.EntitiesProperties.Single(p => p.Entity == Portal && p.Type == "name");
        Assert.Equal(("Portal 2", "Portal"), (name.Value, name.OldValue));
        Assert.Equal(Actor, check.Entities.Single(e => e.Id == Portal).UpdatedBy);

        var again = Read<SystemicError>(await Controller(dal, before.Etag).Update(Portal, body));
        Assert.Equal(412, again.Status);
    }

    [Fact]
    public async Task TestAPatchOfAPersonAWithheldOrAMultiValuedValueIsRefused()
    {
        var dal = Seed(nameof(TestAPatchOfAPersonAWithheldOrAMultiValuedValueIsRefused));
        var (_, person) = Read<SystemicEntityDetail>(await Controller(dal).Get(Person));
        var (_, leaky) = Read<SystemicEntityDetail>(await Controller(dal).Get(Leaky));

        var protectedPatch = Read<SystemicError>(await Controller(dal, person.Etag).Update(Person, Body("""{"name":"Renamed"}""")));
        var withheld = Read<SystemicError>(await Controller(dal, leaky.Etag).Update(Leaky, Body("""{"description":"Plain"}""")));
        var several = Read<SystemicError>(await Controller(dal, leaky.Etag).Update(Leaky, Body("""{"name":"Three"}""")));
        var empty = Read<SystemicError>(await Controller(dal, leaky.Etag).Update(Leaky, Body("{}")));

        Assert.Equal((403, "entity_protected"), (protectedPatch.Status, protectedPatch.Value.Error));
        Assert.Equal((400, "value_withheld"), (withheld.Status, withheld.Value.Error));
        Assert.Equal((400, "multi_valued"), (several.Status, several.Value.Error));
        Assert.Equal((400, "invalid_body"), (empty.Status, empty.Value.Error));
        using var check = dal.GetContext();
        Assert.Equal("password=examplevalue1", check.EntitiesProperties.Single(p => p.Entity == Leaky && p.Type == "description").Value);
    }
}
