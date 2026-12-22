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
/// T683 (S82 D2): organisational units, sub-units and IT services created by a token through
/// <c>/Systemic/v1/Entities</c>, over the real entity configuration (2.11) and an in-memory database. The caller sees
/// the organization (1), its unit (2) and sub-unit (3), the portal application (4), an IT service with an owner (8) and a
/// person (9); the second organization (5) and its unit (6) exist outside the scope. Every name and id is invented.
/// </summary>
[TestSubject(typeof(SystemicEntitiesService))]
public class SystemicEntityTokenCreationTest : BaseControllerTest
{
    private const int Org = 1, Unit = 2, Sub = 3, Portal = 4, OtherOrg = 5, OtherUnit = 6, Actor = 7, Service = 8, Person = 9;
    private const string Provider = "ExampleCmdb";

    private static InMemoryDalService Seed(string name)
    {
        var dal = new InMemoryDalService(nameof(SystemicEntityTokenCreationTest) + "." + name);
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
        Add(Unit, "organizationUnit", Org, ("name", "Unit A"), ("mainOrganization", Org.ToString()));
        Add(Sub, "subOrganizationUnit", Unit, ("name", "Sub-unit A"), ("parentOrganizationUnit", Unit.ToString()));
        Add(Portal, "application", Org, ("name", "Portal"));
        Add(OtherOrg, "organization", null, ("name", "Organization B"));
        Add(OtherUnit, "organizationUnit", OtherOrg, ("name", "Unit B"), ("mainOrganization", OtherOrg.ToString()));
        Add(Service, "itService", Org, ("name", "Mail"), ("technicalOwner", Person.ToString()), ("isActive", "True"));
        Add(Person, "person", Org, ("name", "Pat Example"));
        ctx.SaveChanges();
        dal.Scope = EntityScope.ForEntities([Org, Unit, Sub, Portal, Service, Person]);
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

    private static (int Entities, int Properties, int Audits) Counts(InMemoryDalService dal)
    {
        using var ctx = dal.GetContext(bypassEntityScope: true);
        return (ctx.Entities.Count(), ctx.EntitiesProperties.Count(), ctx.Audits.Count());
    }

    private static string Create(string type, int? parentId, string name = "New item") =>
        parentId is { } p
            ? $$"""{"type":"{{type}}","parentId":{{p}},"name":"{{name}}"}"""
            : $$"""{"type":"{{type}}","name":"{{name}}"}""";

    // ---- the three new types ---------------------------------------------------------------------------------------

    /// <summary>
    /// Each type under a parent its configuration allows, inside the scope: 201 with the detail. The property that mirrors
    /// the parent holds the parent's id (as the desktop's <c>"Parent"</c> default stores it), and a required flag with a
    /// default holds the default.
    /// </summary>
    [Theory]
    [InlineData("organizationUnit", Org, "isActive:-|mainOrganization:1|name:New item")]
    [InlineData("subOrganizationUnit", Unit, "isActive:-|name:New item|parentOrganizationUnit:2")]
    [InlineData("subOrganizationUnit", Sub, "isActive:-|name:New item|parentOrganizationUnit:3")]
    [InlineData("itService", Org, "isActive:True|name:New item")]
    [InlineData("itService", Unit, "isActive:True|name:New item")]
    [InlineData("itService", Sub, "isActive:True|name:New item")]
    public async Task TestEachNewTypeIsCreatedUnderAnAllowedParentInScope(string type, int parent, string expected)
    {
        var dal = Seed(nameof(TestEachNewTypeIsCreatedUnderAnAllowedParentInScope) + type + parent);
        var controller = Controller(dal);

        var (status, detail) = Read<SystemicEntityDetail>(await controller.Create(Body(Create(type, parent))));

        Assert.Equal(201, status);
        Assert.Equal((type, "New item", (int?)parent), (detail.Summary.Type, detail.Summary.Name, detail.Summary.ParentId));
        Assert.Equal($"/Systemic/v1/Entities/{detail.Summary.Id}", controller.Response.Headers.Location.ToString());
        using var check = dal.GetContext(bypassEntityScope: true);
        var stored = check.Entities.Single(e => e.Id == detail.Summary.Id);
        Assert.Equal((type, (int?)parent, Actor, "2.11"), (stored.DefinitionName, stored.Parent, stored.CreatedBy, stored.DefinitionVersion));
        var rows = check.EntitiesProperties.Where(p => p.Entity == stored.Id).ToList()
            .ToDictionary(p => p.Type, p => p.Value);
        foreach (var pair in expected.Split('|'))
        {
            var (key, value) = (pair[..pair.IndexOf(':')], pair[(pair.IndexOf(':') + 1)..]);
            if (value == "-") Assert.False(rows.ContainsKey(key), $"'{key}' is not stored");
            else Assert.Equal(value, rows[key]);
        }
        Assert.DoesNotContain("technicalOwner", rows.Keys);
    }

    /// <summary>The configuration's <c>allowedChildren</c>, on the systemic route even though T518 has not landed for <c>/Entities</c>.</summary>
    [Theory]
    [InlineData("organizationUnit", Unit)]
    [InlineData("organizationUnit", Portal)]
    [InlineData("subOrganizationUnit", Org)]
    [InlineData("subOrganizationUnit", Portal)]
    [InlineData("itService", Portal)]
    [InlineData("itService", Service)]
    public async Task TestAParentWhoseTypeDoesNotAllowTheChildIsRefusedAndNothingIsWritten(string type, int parent)
    {
        var dal = Seed(nameof(TestAParentWhoseTypeDoesNotAllowTheChildIsRefusedAndNothingIsWritten) + type + parent);
        var before = Counts(dal);

        var (status, error) = Read<SystemicError>(await Controller(dal).Create(Body(Create(type, parent))));

        Assert.Equal((400, "type_not_allowed_here"), (status, error.Error));
        Assert.Equal(before, Counts(dal));
    }

    /// <summary>
    /// A root needs global scope (403 before anything else, as before), and then the type's <c>isRoot</c>: a unit or a
    /// sub-unit is never a root, an IT service may be.
    /// </summary>
    [Fact]
    public async Task TestARootIsCreatedOnlyForATypeTheConfigurationMarksIsRoot()
    {
        var dal = Seed(nameof(TestARootIsCreatedOnlyForATypeTheConfigurationMarksIsRoot));
        var scoped = Read<SystemicError>(await Controller(dal).Create(Body(Create("itService", null))));
        var before = Counts(dal);
        dal.Scope = EntityScope.Unrestricted;

        var unit = Read<SystemicError>(await Controller(dal).Create(Body(Create("organizationUnit", null))));
        var sub = Read<SystemicError>(await Controller(dal).Create(Body(Create("subOrganizationUnit", null))));
        Assert.Equal(before, Counts(dal));
        var (status, service) = Read<SystemicEntityDetail>(await Controller(dal).Create(Body(Create("itService", null))));

        Assert.Equal((403, "entity_outside_scope"), (scoped.Status, scoped.Value.Error));
        Assert.Equal((400, "type_not_allowed_here"), (unit.Status, unit.Value.Error));
        Assert.Equal((400, "type_not_allowed_here"), (sub.Status, sub.Value.Error));
        Assert.Equal((201, (int?)null), (status, service.Summary.ParentId));
    }

    /// <summary>A parent outside the scope is refused exactly as a missing one, before its existence or its type is read.</summary>
    [Theory]
    [InlineData("organizationUnit", OtherOrg)]
    [InlineData("subOrganizationUnit", OtherUnit)]
    [InlineData("itService", OtherUnit)]
    public async Task TestAParentOutsideTheScopeIsRefusedBeforeItsExistence(string type, int foreignParent)
    {
        var dal = Seed(nameof(TestAParentOutsideTheScopeIsRefusedBeforeItsExistence) + type);
        var before = Counts(dal);

        var foreign = Read<SystemicError>(await Controller(dal).Create(Body(Create(type, foreignParent))));
        var missing = Read<SystemicError>(await Controller(dal).Create(Body(Create(type, 999))));

        Assert.Equal((403, "entity_outside_scope"), (foreign.Status, foreign.Value.Error));
        Assert.Equal(foreign, missing);
        Assert.Equal(before, Counts(dal));
    }

    /// <summary>The server fills the parent mirror; a body naming it, or naming the person reference a token never sets, is refused.</summary>
    [Theory]
    [InlineData("""{"type":"organizationUnit","parentId":1,"name":"X","mainOrganization":"5"}""", "mainOrganization")]
    [InlineData("""{"type":"subOrganizationUnit","parentId":2,"name":"X","parentOrganizationUnit":"6"}""", "parentOrganizationUnit")]
    [InlineData("""{"type":"itService","parentId":1,"name":"X","technicalOwner":"9"}""", "technicalOwner")]
    [InlineData("""{"type":"itService","parentId":1,"name":"X","isActive":"False"}""", "isActive")]
    public async Task TestABodyNamingADerivedOrPersonPropertyIsAnUnknownField(string body, string field)
    {
        var dal = Seed(nameof(TestABodyNamingADerivedOrPersonPropertyIsAnUnknownField) + field);
        var before = Counts(dal);

        var (status, error) = Read<SystemicError>(await Controller(dal).Create(Body(body)));

        Assert.Equal((400, "unknown_field"), (status, error.Error));
        Assert.Contains(field, error.Message);
        Assert.Equal(before, Counts(dal));
    }

    /// <summary>
    /// Q2: a token-created IT service exists without its technical owner, and its detail says the owner is pending until a
    /// person assigns one. A service with an owner, and a type that requires no person, are not pending.
    /// </summary>
    [Fact]
    public async Task TestAnItServiceCreatedByATokenIsMarkedOwnerPending()
    {
        var dal = Seed(nameof(TestAnItServiceCreatedByATokenIsMarkedOwnerPending));

        var (_, created) = Read<SystemicEntityDetail>(await Controller(dal).Create(Body(
            """{"type":"itService","parentId":2,"name":"Directory","description":"Invented directory service"}""")));
        dal.Scope = EntityScope.ForEntities([Org, Unit, Sub, Portal, Service, Person, created.Summary.Id]);
        var (_, read) = Read<SystemicEntityDetail>(await Controller(dal).Get(created.Summary.Id));
        var (_, owned) = Read<SystemicEntityDetail>(await Controller(dal).Get(Service));
        var (_, unit) = Read<SystemicEntityDetail>(await Controller(dal).Create(Body(Create("organizationUnit", Org))));
        var (_, application) = Read<SystemicEntityDetail>(await Controller(dal).Get(Portal));

        Assert.True(created.OwnerPending);
        Assert.True(read.OwnerPending);
        Assert.Equal(created.Etag, read.Etag);
        Assert.Equal(["description", "isActive", "name"], read.Properties.Select(p => p.Key));
        Assert.False(owned.OwnerPending);
        Assert.False(unit.OwnerPending);
        Assert.False(application.OwnerPending);
    }

    /// <summary>
    /// When a person assigns the owner (here written directly, as the desktop's save stores it), the flag clears and the tag
    /// moves, so a token holding the old tag must read again.
    /// </summary>
    [Fact]
    public async Task TestAssigningTheOwnerClearsTheFlagAndMovesTheTag()
    {
        var dal = Seed(nameof(TestAssigningTheOwnerClearsTheFlagAndMovesTheTag));
        var (_, created) = Read<SystemicEntityDetail>(await Controller(dal).Create(Body(Create("itService", Org))));
        dal.Scope = EntityScope.ForEntities([Org, Unit, Sub, Portal, Service, Person, created.Summary.Id]);

        await using (var ctx = dal.GetContext(bypassEntityScope: true))
        {
            ctx.EntitiesProperties.Add(new EntitiesProperty
            {
                Entity = created.Summary.Id, Type = "technicalOwner", Value = Person.ToString(), OldValue = "",
                Name = $"technicalOwner-{created.Summary.Id}"
            });
            await ctx.SaveChangesAsync();
        }
        var (_, assigned) = Read<SystemicEntityDetail>(await Controller(dal).Get(created.Summary.Id));

        Assert.True(created.OwnerPending);
        Assert.False(assigned.OwnerPending);
        Assert.NotEqual(created.Etag, assigned.Etag);
    }

    /// <summary>The types a token must never create stay refused, under a parent their configuration allows.</summary>
    [Theory]
    [InlineData("person", Org)]
    [InlineData("securityClassificationLevel", Org)]
    [InlineData("organization", null)]
    public async Task TestAPersonTheOrganizationAndItsClassificationLevelsAreStillNotCreatable(string type, int? parent)
    {
        var dal = Seed(nameof(TestAPersonTheOrganizationAndItsClassificationLevelsAreStillNotCreatable) + type);
        dal.Scope = EntityScope.Unrestricted;
        var before = Counts(dal);

        var (status, error) = Read<SystemicError>(await Controller(dal).Create(Body(Create(type, parent))));

        Assert.Equal((400, "type_not_creatable"), (status, error.Error));
        Assert.Equal(before, Counts(dal));
    }

    /// <summary><c>Types</c> reports <c>creatable</c> from the configuration: the three an old client created, and T683's three.</summary>
    [Fact]
    public async Task TestTypesReportCreatableFromTheConfiguration()
    {
        var (_, types) = Read<System.Collections.Generic.List<SystemicEntityType>>(
            await Controller(Seed(nameof(TestTypesReportCreatableFromTheConfiguration))).Types());

        Assert.Equal(
            ["application", "applicationModule", "itService", "organizationData", "organizationUnit", "subOrganizationUnit"],
            types.Where(t => t.Creatable).Select(t => t.Name).Order(StringComparer.Ordinal));
        var unit = types.Single(t => t.Name == "organizationUnit");
        Assert.Equal(["name"], unit.WritableProperties);
        Assert.DoesNotContain("mainOrganization", unit.WritableProperties);
        Assert.Equal(["description", "name"], types.Single(t => t.Name == "itService").WritableProperties);
    }

    // ---- the upsert ------------------------------------------------------------------------------------------------

    /// <summary>A register's daily run over a unit: the first PUT creates it, the second finds it and writes nothing.</summary>
    [Fact]
    public async Task TestAPutByExternalCreatesAUnitAndARepeatIsIdempotent()
    {
        var dal = Seed(nameof(TestAPutByExternalCreatesAUnitAndARepeatIsIdempotent));
        const string body = """{"type":"organizationUnit","parentId":1,"name":"Finance"}""";

        var (firstStatus, first) = Read<SystemicEntityDetail>(await Controller(dal).UpsertByExternal(Provider, "ou-0001", Body(body)));
        var afterFirst = Counts(dal);
        dal.Scope = EntityScope.ForEntities([Org, Unit, Sub, Portal, Service, Person, first.Summary.Id]);
        var (secondStatus, second) = Read<SystemicEntityDetail>(
            await Controller(dal, first.Etag).UpsertByExternal(Provider, "ou-0001", Body(body)));

        Assert.Equal((201, 200), (firstStatus, secondStatus));
        Assert.Equal((first.Summary.Id, first.Etag), (second.Summary.Id, second.Etag));
        Assert.Equal((Provider, "ou-0001"), (second.Summary.ExternalProvider, second.Summary.ExternalId));
        Assert.Contains(second.Properties, p => p is { Key: "mainOrganization", Value: "1" });
        Assert.Equal(afterFirst, Counts(dal));
        using var check = dal.GetContext(bypassEntityScope: true);
        Assert.Single(check.Entities.Where(e => e.ExternalProvider == Provider && e.ExternalId == "ou-0001"));
    }

    /// <summary>An upsert's create checks the same rules as a POST: the parent's type, then the derived field.</summary>
    [Fact]
    public async Task TestAPutByExternalCreateEnforcesTheSameRules()
    {
        var dal = Seed(nameof(TestAPutByExternalCreateEnforcesTheSameRules));
        var before = Counts(dal);

        var misplaced = Read<SystemicError>(await Controller(dal).UpsertByExternal(Provider, "ou-0002",
            Body("""{"type":"subOrganizationUnit","parentId":1,"name":"Misplaced"}""")));
        var derived = Read<SystemicError>(await Controller(dal).UpsertByExternal(Provider, "ou-0003",
            Body("""{"type":"subOrganizationUnit","parentId":2,"name":"X","parentOrganizationUnit":"2"}""")));
        var foreign = Read<SystemicError>(await Controller(dal).UpsertByExternal(Provider, "ou-0004",
            Body("""{"type":"subOrganizationUnit","parentId":6,"name":"X"}""")));

        Assert.Equal((400, "type_not_allowed_here"), (misplaced.Status, misplaced.Value.Error));
        Assert.Equal((400, "unknown_field"), (derived.Status, derived.Value.Error));
        Assert.Equal((403, "entity_outside_scope"), (foreign.Status, foreign.Value.Error));
        Assert.Equal(before, Counts(dal));
    }
}
