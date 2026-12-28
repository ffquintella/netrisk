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
using Serilog;
using ServerServices.Services;
using ServerServices.Systemic;
using Xunit;

namespace API.Tests.APITests;

/// <summary>
/// T684 (S82 D3): the properties a token writes come from the entity configuration (2.12, <c>tokenWritable</c> per
/// property, within the property's own type and <c>maxSize</c>), and <c>application</c> gains <c>environment</c> (text up
/// to 64) and <c>active</c> (JSON <c>true</c>/<c>false</c> only). Over the real configuration and an in-memory database.
/// The caller sees the organization (1), its unit (2), a business process (3), the portal application (4, holding
/// <c>active</c> as the desktop's default stores it, <c>True</c>) and a person (9). Every name and id is invented.
/// </summary>
[TestSubject(typeof(SystemicEntitiesService))]
public class SystemicEntityTokenWritableTest : BaseControllerTest
{
    private const int Org = 1, Unit = 2, Process = 3, Portal = 4, Actor = 7, Person = 9;
    private const string Provider = "ExampleCmdb";

    private static InMemoryDalService Seed(string name)
    {
        var dal = new InMemoryDalService(nameof(SystemicEntityTokenWritableTest) + "." + name);
        using var ctx = dal.GetContext();
        void Add(int id, string type, int? parent, params (string Key, string Value)[] properties)
        {
            ctx.Entities.Add(new Entity
            {
                Id = id, DefinitionName = type, DefinitionVersion = "2.11", Status = "active", Parent = parent,
                CreatedBy = 1, UpdatedBy = 1
            });
            foreach (var (key, value) in properties)
                ctx.EntitiesProperties.Add(new EntitiesProperty
                    { Entity = id, Type = key, Value = value, OldValue = "", Name = $"{key}-{id}" });
        }

        Add(Org, "organization", null, ("name", "Organization A"));
        Add(Unit, "organizationUnit", Org, ("name", "Unit A"), ("mainOrganization", Org.ToString()));
        Add(Process, "businessProcess", null, ("name", "Billing"), ("description", "Invented process"),
            ("objective", "Invented objective"), ("isActive", "True"));
        Add(Portal, "application", Org, ("name", "Portal"), ("active", "True"));
        Add(Person, "person", Org, ("name", "Pat Example"));
        ctx.SaveChanges();
        dal.Scope = EntityScope.ForEntities([Org, Unit, Process, Portal, Person]);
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

    private static string? Stored(InMemoryDalService dal, int id, string key)
    {
        using var ctx = dal.GetContext(bypassEntityScope: true);
        return ctx.EntitiesProperties.Where(p => p.Entity == id && p.Type == key).Select(p => p.Value).SingleOrDefault();
    }

    private static async Task<string> EtagOf(InMemoryDalService dal, int id) =>
        Read<SystemicEntityDetail>(await Controller(dal).Get(id)).Value.Etag;

    private static async Task<(int Status, SystemicEntityDetail? Detail, SystemicError? Error)> Patch(InMemoryDalService dal,
        int id, string json)
    {
        var answer = Assert.IsAssignableFrom<ObjectResult>(await Controller(dal, await EtagOf(dal, id)).Update(id, Body(json)));
        return (answer.StatusCode ?? 200, answer.Value as SystemicEntityDetail, answer.Value as SystemicError);
    }

    // ---- environment -----------------------------------------------------------------------------------------------

    /// <summary><c>environment</c> is text up to its configured 64 characters: 64 is stored, 65 is refused and nothing is written.</summary>
    [Fact]
    public async Task TestEnvironmentAcceptsSixtyFourCharactersAndRefusesSixtyFive()
    {
        var dal = Seed(nameof(TestEnvironmentAcceptsSixtyFourCharactersAndRefusesSixtyFive));
        var exact = new string('p', 64);

        var (status, detail, _) = await Patch(dal, Portal, $$"""{"environment":"{{exact}}"}""");
        var before = Counts(dal);
        var (overStatus, _, over) = await Patch(dal, Portal, $$"""{"environment":"{{exact}}q"}""");

        Assert.Equal(200, status);
        Assert.Contains(detail!.Properties, p => p.Key == "environment" && p.Value == exact);
        Assert.Equal(exact, Stored(dal, Portal, "environment"));
        Assert.Equal((400, "invalid_field"), (overStatus, over!.Error));
        Assert.Contains("environment", over.Message);
        Assert.Contains("64", over.Message);
        Assert.Equal(before, Counts(dal));
        Assert.Equal(exact, Stored(dal, Portal, "environment"));
    }

    /// <summary>An empty <c>environment</c> on a <c>PATCH</c> is stored empty, as an empty nullable text property always was.</summary>
    [Fact]
    public async Task TestAnEmptyEnvironmentIsStoredEmptyAsANullableTextProperty()
    {
        var dal = Seed(nameof(TestAnEmptyEnvironmentIsStoredEmptyAsANullableTextProperty));
        await Patch(dal, Portal, """{"environment":"Production"}""");

        var (status, _, _) = await Patch(dal, Portal, """{"environment":"  "}""");

        Assert.Equal(200, status);
        Assert.Equal("", Stored(dal, Portal, "environment"));
    }

    // ---- active ----------------------------------------------------------------------------------------------------

    /// <summary><c>active</c> takes JSON booleans and stores them as the desktop's form saves them, <c>true</c> or <c>false</c>.</summary>
    [Fact]
    public async Task TestActiveTakesJsonTrueAndFalse()
    {
        var dal = Seed(nameof(TestActiveTakesJsonTrueAndFalse));

        var (offStatus, off, _) = await Patch(dal, Portal, """{"active":false}""");
        var storedOff = Stored(dal, Portal, "active");
        var (onStatus, on, _) = await Patch(dal, Portal, """{"active":true}""");

        Assert.Equal((200, 200), (offStatus, onStatus));
        Assert.Equal(("false", "true"), (storedOff, Stored(dal, Portal, "active")));
        Assert.Contains(off!.Properties, p => p is { Key: "active", Value: "false" });
        Assert.Contains(on!.Properties, p => p is { Key: "active", Value: "true" });
    }

    /// <summary>No coercion: a string, a number or null for <c>active</c> is 400 <c>invalid_field</c> and nothing is written.</summary>
    [Theory]
    [InlineData("\"true\"")]
    [InlineData("\"false\"")]
    [InlineData("1")]
    [InlineData("0")]
    [InlineData("null")]
    [InlineData("\"\"")]
    public async Task TestActiveAsAnythingButAJsonBooleanIsRefused(string value)
    {
        var dal = Seed(nameof(TestActiveAsAnythingButAJsonBooleanIsRefused) + value);
        var before = Counts(dal);

        var (status, _, error) = await Patch(dal, Portal, $$"""{"active":{{value}}}""");

        Assert.Equal((400, "invalid_field"), (status, error!.Error));
        Assert.Contains("active", error.Message);
        Assert.Equal(before, Counts(dal));
        Assert.Equal("True", Stored(dal, Portal, "active"));
    }

    /// <summary>
    /// A flag the desktop stored as its default (<c>True</c>) holds the value a token sends as <c>true</c>: nothing is
    /// written and the tag stays, so a register's run does not rewrite every record once.
    /// </summary>
    [Fact]
    public async Task TestAFlagStoredAsTheDesktopWritesItIsTheSameValue()
    {
        var dal = Seed(nameof(TestAFlagStoredAsTheDesktopWritesItIsTheSameValue));
        var etag = await EtagOf(dal, Portal);
        var before = Counts(dal);

        var (status, detail, _) = await Patch(dal, Portal, """{"active":true}""");

        Assert.Equal(200, status);
        Assert.Equal(etag, detail!.Etag);
        Assert.Equal(before, Counts(dal));
        Assert.Equal("True", Stored(dal, Portal, "active"));
    }

    // ---- what stays out --------------------------------------------------------------------------------------------

    /// <summary>The application's classification, criticality, exposure and responsible stay outside the token's reach.</summary>
    [Theory]
    [InlineData("criticality", "3")]
    [InlineData("internetFacing", "true")]
    [InlineData("securityClassification", "\"1\"")]
    [InlineData("responsible", "\"9\"")]
    [InlineData("isActive", "true")]
    public async Task TestTheRiskAndPersonPropertiesStayUnknownFields(string field, string value)
    {
        var dal = Seed(nameof(TestTheRiskAndPersonPropertiesStayUnknownFields) + field);
        var before = Counts(dal);

        var (patchStatus, _, patch) = await Patch(dal, Portal, $$"""{"{{field}}":{{value}}}""");
        var (postStatus, post) = Read<SystemicError>(await Controller(dal).Create(Body(
            $$"""{"type":"application","parentId":1,"name":"New app","{{field}}":{{value}}}""")));

        Assert.Equal((400, "unknown_field"), (patchStatus, patch!.Error));
        Assert.Equal((400, "unknown_field"), (postStatus, post.Error));
        Assert.Contains(field, post.Message);
        Assert.Equal(before, Counts(dal));
    }

    /// <summary>A type whose configuration does not declare the property refuses it, on a create and on an update.</summary>
    [Theory]
    [InlineData("environment", "\"Production\"")]
    [InlineData("active", "true")]
    public async Task TestATypeWithoutThePropertyRefusesIt(string field, string value)
    {
        var dal = Seed(nameof(TestATypeWithoutThePropertyRefusesIt) + field);
        var before = Counts(dal);

        var (patchStatus, _, patch) = await Patch(dal, Unit, $$"""{"{{field}}":{{value}}}""");
        var (postStatus, post) = Read<SystemicError>(await Controller(dal).Create(Body(
            $$"""{"type":"organizationUnit","parentId":1,"name":"New unit","{{field}}":{{value}}}""")));

        Assert.Equal((400, "invalid_field"), (patchStatus, patch!.Error));
        Assert.Equal((400, "invalid_field"), (postStatus, post.Error));
        Assert.Contains(field, post.Message);
        Assert.Contains("organizationUnit", post.Message);
        Assert.Equal(before, Counts(dal));
    }

    // ---- create, upsert and the tag --------------------------------------------------------------------------------

    /// <summary>A create takes the new properties with the old ones and stores them as sent.</summary>
    [Fact]
    public async Task TestACreateStoresEnvironmentAndActive()
    {
        var dal = Seed(nameof(TestACreateStoresEnvironmentAndActive));

        var (status, detail) = Read<SystemicEntityDetail>(await Controller(dal).Create(Body(
            """{"type":"application","parentId":1,"name":"Inventory","technology":"Invented stack","environment":"Staging","active":false}""")));

        Assert.Equal(201, status);
        Assert.Equal(
            [("active", "false"), ("environment", "Staging"), ("name", "Inventory"), ("technology", "Invented stack")],
            detail.Properties.Select(p => (p.Key, p.Value)));
    }

    /// <summary>The bodies a client sent before 2.12 still work: an application without the new fields, a process's text.</summary>
    [Fact]
    public async Task TestBodiesWithoutTheNewFieldsStillWork()
    {
        var dal = Seed(nameof(TestBodiesWithoutTheNewFieldsStillWork));

        var (created, detail) = Read<SystemicEntityDetail>(await Controller(dal).Create(Body(
            """{"type":"application","parentId":1,"name":"Legacy","technology":"Invented stack"}""")));
        var (patched, process, _) = await Patch(dal, Process,
            """{"name":"Billing 2","description":"Changed process","objective":"Changed objective"}""");

        Assert.Equal((201, 200), (created, patched));
        Assert.Equal([("name", "Legacy"), ("technology", "Invented stack")], detail.Properties.Select(p => (p.Key, p.Value)));
        Assert.Equal(("Billing 2", "Changed process", "Changed objective"),
            (Stored(dal, Process, "name"), Stored(dal, Process, "description"), Stored(dal, Process, "objective")));
        Assert.Equal("Billing 2", process!.Summary.Name);
    }

    /// <summary>Changing either new property moves the tag, and the answer's tag is what the next read returns.</summary>
    [Theory]
    [InlineData("""{"environment":"Production"}""")]
    [InlineData("""{"active":false}""")]
    public async Task TestTheEtagCoversTheNewProperties(string json)
    {
        var dal = Seed(nameof(TestTheEtagCoversTheNewProperties) + json.Length);
        var etag = await EtagOf(dal, Portal);

        var (status, detail, _) = await Patch(dal, Portal, json);

        Assert.Equal(200, status);
        Assert.NotEqual(etag, detail!.Etag);
        Assert.Equal(detail.Etag, await EtagOf(dal, Portal));
    }

    /// <summary>A register's daily run with the new fields: the first PUT creates, the second finds it and writes nothing.</summary>
    [Fact]
    public async Task TestAPutByExternalWithTheNewFieldsIsIdempotent()
    {
        var dal = Seed(nameof(TestAPutByExternalWithTheNewFieldsIsIdempotent));
        const string body = """{"type":"application","parentId":1,"name":"Ledger","environment":"Production","active":true}""";

        var (firstStatus, first) = Read<SystemicEntityDetail>(await Controller(dal).UpsertByExternal(Provider, "app-0001", Body(body)));
        var afterFirst = Counts(dal);
        dal.Scope = EntityScope.ForEntities([Org, Unit, Process, Portal, Person, first.Summary.Id]);
        var (secondStatus, second) = Read<SystemicEntityDetail>(
            await Controller(dal, first.Etag).UpsertByExternal(Provider, "app-0001", Body(body)));
        var afterSecond = Counts(dal);
        var (thirdStatus, third) = Read<SystemicEntityDetail>(await Controller(dal, second.Etag).UpsertByExternal(
            Provider, "app-0001", Body(body.Replace("\"active\":true", "\"active\":false"))));

        Assert.Equal((201, 200, 200), (firstStatus, secondStatus, thirdStatus));
        Assert.Equal((first.Summary.Id, first.Etag), (second.Summary.Id, second.Etag));
        Assert.Equal(afterFirst, afterSecond);
        Assert.Contains(second.Properties, p => p is { Key: "environment", Value: "Production" });
        Assert.NotEqual(second.Etag, third.Etag);
        Assert.Equal("false", Stored(dal, first.Summary.Id, "active"));
    }

    // ---- Types -----------------------------------------------------------------------------------------------------

    /// <summary><c>Types</c> lists, per type, each property a token writes with its value type and limit.</summary>
    [Fact]
    public async Task TestTypesReportEachWritablePropertyWithItsTypeAndLimit()
    {
        var (_, types) = Read<List<SystemicEntityType>>(await Controller(Seed(nameof(TestTypesReportEachWritablePropertyWithItsTypeAndLimit))).Types());
        var byName = types.ToDictionary(t => t.Name);

        // T692 added the application's descriptive properties; SystemicApplicationDescriptiveFieldsTest asserts their details.
        Assert.Equal(
            [
                new SystemicWritableProperty("active", "boolean", null),
                new SystemicWritableProperty("environment", "text", 64),
                new SystemicWritableProperty("name", "text", 250),
                new SystemicWritableProperty("technology", "text", 250)
            ],
            byName["application"].WritablePropertyDetails.Where(p => p.Key is "active" or "environment" or "name" or "technology"));
        Assert.Equal(byName["application"].WritablePropertyDetails.Select(p => p.Key), byName["application"].WritableProperties);
        Assert.Equal([new SystemicWritableProperty("name", "text", 250)], byName["organizationUnit"].WritablePropertyDetails);
        Assert.Equal(
            [
                new SystemicWritableProperty("description", "text", 250),
                new SystemicWritableProperty("name", "text", 250),
                new SystemicWritableProperty("objective", "text", 250)
            ],
            byName["businessProcess"].WritablePropertyDetails);
        Assert.Equal([new SystemicWritableProperty("name", "text", 250)], byName["person"].WritablePropertyDetails); // T702
        Assert.All(types, t => Assert.Equal(t.WritableProperties, t.WritablePropertyDetails.Select(p => p.Key)));
    }
}
