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
using Model.Entities;
using Model.Systemic;
using NSubstitute;
using Serilog;
using ServerServices.Interfaces;
using ServerServices.Services;
using ServerServices.Systemic;
using Xunit;

namespace API.Tests.APITests;

/// <summary>
/// T686, T687 (S82 D4): the <c>…/Responsible</c> and <c>…/Applications</c> link routes, over the shipped configuration
/// (2.12) and an in-memory database, through the rules the agent tools read (T685, <c>EntityLinkRules</c>). The fixture
/// is described at <see cref="Seed"/>; every name, address and id is invented.
/// </summary>
[TestSubject(typeof(SystemicEntitiesService))]
public class SystemicEntityLinksTest : BaseControllerTest
{
    private const int Org = 1, UnitA = 2, UnitB = 3, Portal = 4, Billing = 5, Service = 6, Ledger = 7, Sub = 8;
    private const int Pat = 10, Sam = 11, AnaA = 12, AnaB = 13, P4 = 14, P5 = 15, P6 = 16, P7 = 17;
    private const int ForeignUnit = 30, Lee = 31, ForeignApp = 32, FirstApp = 40, Actor = 77;

    // The caller sees an organization, two units, the portal and ledger applications, a process, an IT service, a
    // sub-process, eight people (two of them namesakes under different units) and 21 applications (40-60); a unit, a
    // person and an application are outside its scope.
    private static InMemoryDalService Seed(string name, bool unrestricted = false)
    {
        var dal = new InMemoryDalService(nameof(SystemicEntityLinksTest) + "." + name);
        using var ctx = dal.GetContext();
        void Add(int id, string type, int? parent, params (string Key, string Value)[] properties)
        {
            ctx.Entities.Add(new Entity
            {
                Id = id, DefinitionName = type, DefinitionVersion = "2.12", Status = "active", Parent = parent,
                CreatedBy = 1, UpdatedBy = 1
            });
            foreach (var (key, value) in properties)
                ctx.EntitiesProperties.Add(new EntitiesProperty
                    { Entity = id, Type = key, Value = value, OldValue = "", Name = $"{key}-{id}" });
        }

        Add(Org, "organization", null, ("name", "Organization A"));
        Add(UnitA, "organizationUnit", Org, ("name", "Unit A"), ("mainOrganization", "1"));
        Add(UnitB, "organizationUnit", Org, ("name", "Unit B"), ("mainOrganization", "1"));
        Add(Portal, "application", Org, ("name", "Portal"), ("active", "True"));
        Add(Billing, "businessProcess", null, ("name", "Billing"), ("isActive", "True"));
        Add(Service, "itService", Org, ("name", "Mail service"), ("isActive", "True"));
        Add(Ledger, "application", Org, ("name", "Ledger"));
        Add(Sub, "subProcess", Billing, ("name", "Invoicing"));
        Add(Pat, "person", UnitA, ("name", "Pat Example"), ("email", "pat@example.invalid"), ("phoneNumber", "555-0100"));
        Add(Sam, "person", UnitA, ("name", "Sam Example"));
        Add(AnaA, "person", UnitA, ("name", "Ana Example"));
        Add(AnaB, "person", UnitB, ("name", "ana  EXAMPLE"));
        foreach (var id in new[] { P4, P5, P6, P7 }) Add(id, "person", UnitA, ("name", $"Person {id}"));
        for (var i = 0; i < 21; i++) Add(FirstApp + i, "application", Org, ("name", $"Application {i + 1:00}"));
        Add(ForeignUnit, "organizationUnit", Org, ("name", "Unit Outside"));
        Add(Lee, "person", ForeignUnit, ("name", "Lee Outside"));
        Add(ForeignApp, "application", ForeignUnit, ("name", "Outside app"));
        ctx.SaveChanges();

        dal.Scope = unrestricted
            ? EntityScope.Unrestricted
            : EntityScope.ForEntities(new[] { Org, UnitA, UnitB, Portal, Billing, Service, Ledger, Sub, Pat, Sam, AnaA, AnaB, P4, P5, P6, P7 }
                .Concat(Enumerable.Range(FirstApp, 21)));
        return dal;
    }

    /// <summary>Stores <paramref name="ids"/> in <paramref name="key"/> of <paramref name="entity"/>, as the screen saves a multi-select.</summary>
    private static void Hold(InMemoryDalService dal, int entity, string key, params int[] ids)
    {
        using var ctx = dal.GetContext(bypassEntityScope: true);
        foreach (var id in ids)
            ctx.EntitiesProperties.Add(new EntitiesProperty
                { Entity = entity, Type = key, Value = id.ToString(), OldValue = "", Name = $"{key}-{entity}-{id}" });
        ctx.SaveChanges();
    }

    private static SystemicEntitiesController Controller(InMemoryDalService dal, string? ifMatch = null,
        IEntitiesService? configuration = null)
    {
        var service = new SystemicEntitiesService(dal, configuration ?? new EntitiesService(Substitute.For<ILogger>(), dal));
        var controller = ResolveController<SystemicEntitiesController>(s => s.AddSingleton<ISystemicEntitiesService>(service));
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Sid, Actor.ToString())], "test"))
        };
        if (ifMatch is not null) http.Request.Headers.IfMatch = ifMatch;
        controller.ControllerContext = new ControllerContext { HttpContext = http };
        return controller;
    }

    private static JsonElement Body(string json) => JsonDocument.Parse(json).RootElement;

    private static async Task<string> EtagOf(InMemoryDalService dal, int id) =>
        Assert.IsType<SystemicEntityDetail>(Assert.IsAssignableFrom<ObjectResult>(await Controller(dal).Get(id)).Value).Etag;

    private sealed record Answer(int Status, SystemicEntityDetail? Detail, SystemicError? Error, string? EtagHeader, object? Value);

    private static Answer Read(IActionResult result, HttpContext http)
    {
        var answer = Assert.IsAssignableFrom<ObjectResult>(result);
        return new Answer(answer.StatusCode ?? 200, answer.Value as SystemicEntityDetail, answer.Value as SystemicError,
            http.Response.Headers.ETag.ToString(), answer.Value);
    }

    /// <summary>A link call; <paramref name="ifMatch"/> "fresh" sends the entity's current tag, null sends none.</summary>
    private static async Task<Answer> Post(InMemoryDalService dal, SystemicLinkKind kind, int id, string json,
        string? ifMatch = "fresh", IEntitiesService? configuration = null)
    {
        var controller = Controller(dal, ifMatch == "fresh" ? await EtagOf(dal, id) : ifMatch, configuration);
        var result = kind == SystemicLinkKind.Responsible
            ? await controller.AddResponsible(id, Body(json))
            : await controller.AddApplications(id, Body(json));
        return Read(result, controller.HttpContext);
    }

    private static async Task<Answer> Delete(InMemoryDalService dal, SystemicLinkKind kind, int id, string[]? ids,
        string? ifMatch = "fresh", IEntitiesService? configuration = null)
    {
        var controller = Controller(dal, ifMatch == "fresh" ? await EtagOf(dal, id) : ifMatch, configuration);
        var result = kind == SystemicLinkKind.Responsible
            ? await controller.RemoveResponsible(id, ids)
            : await controller.RemoveApplications(id, ids);
        return Read(result, controller.HttpContext);
    }

    private static Task<Answer> Assign(InMemoryDalService dal, int id, params int[] people) =>
        Post(dal, SystemicLinkKind.Responsible, id, Ids("personIds", people));

    private static Task<Answer> Unassign(InMemoryDalService dal, int id, params int[] people) =>
        Delete(dal, SystemicLinkKind.Responsible, id, people.Select(p => p.ToString()).ToArray());

    private static Task<Answer> Link(InMemoryDalService dal, int id, params int[] applications) =>
        Post(dal, SystemicLinkKind.Applications, id, Ids("applicationIds", applications));

    private static Task<Answer> Unlink(InMemoryDalService dal, int id, params int[] applications) =>
        Delete(dal, SystemicLinkKind.Applications, id, applications.Select(a => a.ToString()).ToArray());

    private static string Ids(string field, IEnumerable<int> ids) => $$"""{"{{field}}":[{{string.Join(",", ids)}}]}""";

    private static (int Entities, int Properties, int Audits) Counts(InMemoryDalService dal)
    {
        using var ctx = dal.GetContext(bypassEntityScope: true);
        return (ctx.Entities.Count(), ctx.EntitiesProperties.Count(), ctx.Audits.Count());
    }

    private static List<string> Stored(InMemoryDalService dal, int id, string key)
    {
        using var ctx = dal.GetContext(bypassEntityScope: true);
        return ctx.EntitiesProperties.Where(p => p.Entity == id && p.Type == key).OrderBy(p => p.Id).Select(p => p.Value).ToList();
    }

    private static void Refused(Answer answer, int status, string error)
    {
        Assert.Equal((status, error), (answer.Status, answer.Error?.Error));
        Assert.Contains("Nothing was written", answer.Error!.Message, StringComparison.Ordinal);
    }

    // ---- responsible: what lands -----------------------------------------------------------------------------------

    /// <summary>A new person is added as the screen stores one, the tag moves, and the answer names the person by id and name.</summary>
    [Fact]
    public async Task TestAssigningAPersonAddsTheReferenceAndMovesTheTag()
    {
        var dal = Seed(nameof(TestAssigningAPersonAddsTheReferenceAndMovesTheTag));
        var before = await EtagOf(dal, Portal);
        var counts = Counts(dal);

        var answer = await Assign(dal, Portal, Pat);

        Assert.Equal(200, answer.Status);
        Assert.NotEqual(before, answer.Detail!.Etag);
        Assert.Equal(answer.Detail.Etag, answer.EtagHeader);
        Assert.Equal(answer.Detail.Etag, await EtagOf(dal, Portal));
        Assert.Contains(answer.Detail.Properties, p => p is { Key: "responsible", Value: "10" });
        Assert.Equal(["10"], Stored(dal, Portal, "responsible"));
        Assert.Equal("responsible", answer.Detail.Links!.Property);
        Assert.Equal([new SystemicLinkItem(Pat, "Pat Example", "added")], answer.Detail.Links.Items);
        Assert.True(Counts(dal).Audits > counts.Audits);
        using var ctx = dal.GetContext(bypassEntityScope: true);
        Assert.Equal("responsible-4-10", ctx.EntitiesProperties.Single(p => p.Entity == Portal && p.Type == "responsible").Name);
        Assert.Equal(Actor, ctx.Entities.Single(e => e.Id == Portal).UpdatedBy);
    }

    /// <summary>Idempotent: a person already responsible is answered <c>already_linked</c>, nothing is written, the tag stays.</summary>
    [Fact]
    public async Task TestAssigningAPersonAlreadyResponsibleWritesNothingAndKeepsTheTag()
    {
        var dal = Seed(nameof(TestAssigningAPersonAlreadyResponsibleWritesNothingAndKeepsTheTag));
        Hold(dal, Portal, "responsible", Pat);
        var before = await EtagOf(dal, Portal);
        var counts = Counts(dal);

        var answer = await Assign(dal, Portal, Pat);

        Assert.Equal(200, answer.Status);
        Assert.Equal(before, answer.Detail!.Etag);
        Assert.Equal(counts, Counts(dal));
        Assert.Equal("already_linked", Assert.Single(answer.Detail.Links!.Items).Status);
    }

    /// <summary>Only the missing people are added; an id named twice is one item, and the order named is kept.</summary>
    [Fact]
    public async Task TestOnlyTheMissingPeopleAreAddedAndADuplicateIsANoOp()
    {
        var dal = Seed(nameof(TestOnlyTheMissingPeopleAreAddedAndADuplicateIsANoOp));
        Hold(dal, Portal, "responsible", Sam);

        var answer = await Post(dal, SystemicLinkKind.Responsible, Portal, """{"personIds":[10,11,10]}""");

        Assert.Equal(200, answer.Status);
        Assert.Equal(["11", "10"], Stored(dal, Portal, "responsible"));
        Assert.Equal([(Pat, "added"), (Sam, "already_linked")],
            answer.Detail!.Links!.Items.Select(i => (i.Id, i.Status)).ToList());
    }

    /// <summary>1 to 5 people per call: 0 and 6 are 400 <c>invalid_field</c> before anything is read; 1 and 5 land.</summary>
    [Theory]
    [InlineData(0, 400)]
    [InlineData(1, 200)]
    [InlineData(5, 200)]
    [InlineData(6, 400)]
    public async Task TestACallNamesOneToFivePeople(int count, int status)
    {
        var dal = Seed(nameof(TestACallNamesOneToFivePeople) + count);
        var counts = Counts(dal);

        var answer = await Assign(dal, UnitA, new[] { Pat, Sam, P4, P5, P6, P7 }.Take(count).ToArray());

        Assert.Equal(status, answer.Status);
        if (status == 400)
        {
            Refused(answer, 400, "invalid_field");
            Assert.Contains("personIds", answer.Error!.Message);
            Assert.Equal(counts, Counts(dal));
        }
        else Assert.Equal(count, Stored(dal, UnitA, "responsible").Count);
    }

    /// <summary>At most 5 responsible in total: the sixth is 409 <c>limit_exceeded</c>, a no-op at five still answers 200.</summary>
    [Fact]
    public async Task TestTheSixthResponsibleIsRefusedAsLimitExceeded()
    {
        var dal = Seed(nameof(TestTheSixthResponsibleIsRefusedAsLimitExceeded));
        Hold(dal, Portal, "responsible", P4, P5, P6, P7);

        var two = await Assign(dal, Portal, Pat, Sam);
        var countsAtFour = Counts(dal);
        var fifth = await Assign(dal, Portal, Pat);
        var again = await Assign(dal, Portal, P4);
        var sixth = await Assign(dal, Portal, Sam);

        Refused(two, 409, "limit_exceeded");
        Assert.Contains("5", two.Error!.Message);
        Assert.Equal((200, 200), (fifth.Status, again.Status));
        Assert.Equal(countsAtFour.Properties + 1, Counts(dal).Properties);
        Refused(sixth, 409, "limit_exceeded");
        Assert.Equal(["14", "15", "16", "17", "10"], Stored(dal, Portal, "responsible"));
    }

    /// <summary>A reference the caller cannot see still counts toward the total, is never removed, and is never shown.</summary>
    [Fact]
    public async Task TestAHiddenReferenceCountsTowardTheTotalAndIsKept()
    {
        var dal = Seed(nameof(TestAHiddenReferenceCountsTowardTheTotalAndIsKept));
        Hold(dal, Portal, "responsible", Lee, P4, P5, P6);

        var fifth = await Assign(dal, Portal, Pat);
        var sixth = await Assign(dal, Portal, Sam);
        var removed = await Unassign(dal, Portal, P4, P5, P6, Pat);

        Assert.Equal(200, fifth.Status);
        Refused(sixth, 409, "limit_exceeded");
        Assert.Equal(200, removed.Status);
        Assert.Equal(["31"], Stored(dal, Portal, "responsible"));
        Assert.Equal(1, removed.Detail!.Withheld.OutOfScopeReference);
        Assert.DoesNotContain(removed.Detail.Properties, p => p.Key == "responsible");
    }

    // ---- responsible: what is refused ------------------------------------------------------------------------------

    /// <summary>An id that is not a person is 400 <c>wrong_type</c>; one outside the scope is 403 before its existence.</summary>
    [Theory]
    [InlineData(UnitA, 400, "wrong_type")]
    [InlineData(Ledger, 400, "wrong_type")]
    [InlineData(Lee, 403, "entity_outside_scope")]
    [InlineData(999, 403, "entity_outside_scope")]
    public async Task TestEachPersonMustBeAPersonInsideTheScope(int id, int status, string error)
    {
        var dal = Seed(nameof(TestEachPersonMustBeAPersonInsideTheScope) + id);
        var counts = Counts(dal);

        var answer = await Assign(dal, Portal, Pat, id);

        Refused(answer, status, error);
        Assert.Equal(counts, Counts(dal));
    }

    /// <summary>With global scope, an id that names no entity is answered as one of another type: 400 <c>wrong_type</c>.</summary>
    [Fact]
    public async Task TestAMissingIdUnderGlobalScopeIsWrongType()
    {
        var dal = Seed(nameof(TestAMissingIdUnderGlobalScopeIsWrongType), unrestricted: true);

        Refused(await Assign(dal, Portal, 999), 400, "wrong_type");
    }

    /// <summary>An entity outside the scope is 404, as a missing one, whatever the headers say.</summary>
    [Theory]
    [InlineData(ForeignUnit)]
    [InlineData(999)]
    public async Task TestAnEntityOutsideTheScopeIsNotFound(int id)
    {
        var dal = Seed(nameof(TestAnEntityOutsideTheScopeIsNotFound) + id);

        var post = await Post(dal, SystemicLinkKind.Responsible, id, Ids("personIds", [Pat]), ifMatch: null);
        var delete = await Delete(dal, SystemicLinkKind.Applications, id, ["40"], ifMatch: "\"x\"");

        Assert.Equal((404, "not_found"), (post.Status, post.Error!.Error));
        Assert.Equal((404, "not_found"), (delete.Status, delete.Error!.Error));
    }

    /// <summary>If-Match is required (428 without it or with *) and must be current (412 carrying the current tag).</summary>
    [Theory]
    [InlineData(null, 428)]
    [InlineData("*", 428)]
    [InlineData("\"stale\"", 412)]
    public async Task TestIfMatchIsRequiredAndCurrent(string? ifMatch, int status)
    {
        var dal = Seed(nameof(TestIfMatchIsRequiredAndCurrent) + status + ifMatch);
        var current = await EtagOf(dal, Portal);
        var counts = Counts(dal);

        var post = await Post(dal, SystemicLinkKind.Responsible, Portal, Ids("personIds", [Pat]), ifMatch);
        var delete = await Delete(dal, SystemicLinkKind.Responsible, Portal, ["10"], ifMatch);

        foreach (var answer in new[] { post, delete })
        {
            Assert.Equal(status, answer.Status);
            Assert.Equal(status == 412 ? current : null, answer.Error!.Etag);
        }
        Assert.Equal(counts, Counts(dal));
    }

    /// <summary>The body is strict: an unknown field, a wrong shape or a value that is not a positive whole number is 400.</summary>
    [Theory]
    [InlineData("""{"personIds":[10],"name":"x"}""", "unknown_field")]
    [InlineData("""{"applicationIds":[7]}""", "unknown_field")]
    [InlineData("""[10]""", "invalid_body")]
    [InlineData("""{}""", "invalid_field")]
    [InlineData("""{"personIds":null}""", "invalid_field")]
    [InlineData("""{"personIds":"10"}""", "invalid_field")]
    [InlineData("""{"personIds":["10"]}""", "invalid_field")]
    [InlineData("""{"personIds":[0]}""", "invalid_field")]
    [InlineData("""{"personIds":[-1]}""", "invalid_field")]
    [InlineData("""{"personIds":[10.5]}""", "invalid_field")]
    [InlineData("""{"personIds":[2147483648]}""", "invalid_field")]
    public async Task TestTheBodyIsStrict(string json, string error)
    {
        var dal = Seed(nameof(TestTheBodyIsStrict) + json);
        var counts = Counts(dal);

        var answer = await Post(dal, SystemicLinkKind.Responsible, Portal, json);

        Assert.Equal((400, error), (answer.Status, answer.Error!.Error));
        Assert.Equal(counts, Counts(dal));
    }

    /// <summary>A type whose configuration gives no <c>responsible</c> is 400 <c>links_not_supported</c>.</summary>
    [Theory]
    [InlineData(Billing)]
    [InlineData(Service)]
    [InlineData(Org)]
    public async Task TestATypeWithoutResponsibleIsRefused(int id)
    {
        var dal = Seed(nameof(TestATypeWithoutResponsibleIsRefused) + id);

        Refused(await Assign(dal, id, Pat), 400, "links_not_supported");
        Refused(await Unassign(dal, id, Pat), 400, "links_not_supported");
    }

    /// <summary>T702: a person is a type without that link like any other, so its record is refused by the same rule.</summary>
    [Fact]
    public async Task TestAPersonsRecordIsNeverLinked()
    {
        var dal = Seed(nameof(TestAPersonsRecordIsNeverLinked));

        Refused(await Assign(dal, Pat, Sam), 400, "links_not_supported");
        Refused(await Unassign(dal, Pat, Sam), 400, "links_not_supported");
    }

    // ---- responsible: removal --------------------------------------------------------------------------------------

    /// <summary>Removal takes only the named people present; one not responsible is <c>not_linked</c>, every other row stays.</summary>
    [Fact]
    public async Task TestUnassigningRemovesOnlyThePeopleNamed()
    {
        var dal = Seed(nameof(TestUnassigningRemovesOnlyThePeopleNamed));
        Hold(dal, UnitA, "responsible", Pat, Sam);
        var before = await EtagOf(dal, UnitA);

        var answer = await Unassign(dal, UnitA, Pat, P4);

        Assert.Equal(200, answer.Status);
        Assert.NotEqual(before, answer.Detail!.Etag);
        Assert.Equal(answer.Detail.Etag, await EtagOf(dal, UnitA));
        Assert.Equal(["11"], Stored(dal, UnitA, "responsible"));
        Assert.Equal(["Unit A"], Stored(dal, UnitA, "name"));
        Assert.Equal([(Pat, "removed"), (P4, "not_linked")],
            answer.Detail.Links!.Items.Select(i => (i.Id, i.Status)).ToList());
    }

    /// <summary>Idempotent: removing a person who is not responsible writes nothing and keeps the tag.</summary>
    [Fact]
    public async Task TestUnassigningSomeoneNotResponsibleWritesNothing()
    {
        var dal = Seed(nameof(TestUnassigningSomeoneNotResponsibleWritesNothing));
        Hold(dal, UnitA, "responsible", Sam);
        var before = await EtagOf(dal, UnitA);
        var counts = Counts(dal);

        var answer = await Unassign(dal, UnitA, Pat);

        Assert.Equal((200, before), (answer.Status, answer.Detail!.Etag));
        Assert.Equal(counts, Counts(dal));
    }

    /// <summary>1 to 5 repeated <c>personId</c> values: 0 and 6 are 400 <c>invalid_parameter</c>, 1 and 5 land.</summary>
    [Theory]
    [InlineData(0, 400)]
    [InlineData(1, 200)]
    [InlineData(5, 200)]
    [InlineData(6, 400)]
    public async Task TestARemovalNamesOneToFivePeople(int count, int status)
    {
        var dal = Seed(nameof(TestARemovalNamesOneToFivePeople) + count);
        Hold(dal, UnitA, "responsible", Pat, Sam, P4, P5, P6);
        var ids = new[] { Pat, Sam, P4, P5, P6, P7 }.Take(count).Select(i => i.ToString()).ToArray();

        var answer = await Delete(dal, SystemicLinkKind.Responsible, UnitA, count == 0 ? null : ids);

        Assert.Equal(status, answer.Status);
        if (status == 400)
        {
            Assert.Equal("invalid_parameter", answer.Error!.Error);
            Assert.Contains("personId", answer.Error.Message);
            Assert.Equal(5, Stored(dal, UnitA, "responsible").Count);
        }
        else Assert.Equal(5 - count, Stored(dal, UnitA, "responsible").Count);
    }

    /// <summary>A query value that is not a positive whole number is 400 <c>invalid_parameter</c>; a person outside is 403.</summary>
    [Theory]
    [InlineData("abc", 400, "invalid_parameter")]
    [InlineData("0", 400, "invalid_parameter")]
    [InlineData("-10", 400, "invalid_parameter")]
    [InlineData("+10", 400, "invalid_parameter")]
    [InlineData(" 10", 400, "invalid_parameter")]
    [InlineData("99999999999", 400, "invalid_parameter")]
    [InlineData("31", 403, "entity_outside_scope")]
    [InlineData("2", 400, "wrong_type")]
    public async Task TestARemovalValueMustBeAPersonIdInsideTheScope(string value, int status, string error)
    {
        var dal = Seed(nameof(TestARemovalValueMustBeAPersonIdInsideTheScope) + value.Trim() + value.Length);
        Hold(dal, UnitA, "responsible", Pat);
        var counts = Counts(dal);

        var answer = await Delete(dal, SystemicLinkKind.Responsible, UnitA, ["10", value]);

        Assert.Equal((status, error), (answer.Status, answer.Error!.Error));
        Assert.Equal(counts, Counts(dal));
    }

    /// <summary>Where the configuration requires a responsible, removing the last one is 409 <c>required_property</c>.</summary>
    [Fact]
    public async Task TestTheLastResponsibleOfARequiredPropertyIsKept()
    {
        var dal = Seed(nameof(TestTheLastResponsibleOfARequiredPropertyIsKept));
        Hold(dal, Portal, "responsible", P4, P5);
        var configuration = await RequiredResponsible(dal);

        var one = await Delete(dal, SystemicLinkKind.Responsible, Portal, ["14"], configuration: configuration);
        var last = await Delete(dal, SystemicLinkKind.Responsible, Portal, ["15"], configuration: configuration);

        Assert.Equal(200, one.Status);
        Refused(last, 409, "required_property");
        Assert.Equal(["15"], Stored(dal, Portal, "responsible"));
    }

    /// <summary>The shipped configuration with the application's <c>responsible</c> required, built without touching its cache.</summary>
    private static async Task<IEntitiesService> RequiredResponsible(InMemoryDalService dal)
    {
        var shipped = await new EntitiesService(Substitute.For<ILogger>(), dal).GetEntitiesConfigurationAsync();
        var application = shipped.Definitions["application"];
        var properties = new Dictionary<string, EntityType>(application.Properties)
        {
            ["responsible"] = new() { Type = "Definition(person)", Multiple = true, Nullable = false, MaxSize = 250 }
        };
        var copy = new EntitiesConfiguration
        {
            Version = shipped.Version,
            Definitions = new Dictionary<string, EntityDefinition>(shipped.Definitions)
            {
                ["application"] = new()
                {
                    IsRoot = application.IsRoot, AllowedChildren = application.AllowedChildren, Properties = properties
                }
            }
        };
        var service = Substitute.For<IEntitiesService>();
        service.GetEntitiesConfigurationAsync().Returns(copy);
        return service;
    }

    // ---- responsible: what the answer shows ------------------------------------------------------------------------

    /// <summary>The person floor: a person by id and name only, never an e-mail or a phone; a read carries no <c>links</c>.</summary>
    [Fact]
    public async Task TestTheAnswerShowsAPersonByIdAndNameOnly()
    {
        var dal = Seed(nameof(TestTheAnswerShowsAPersonByIdAndNameOnly));
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        var answer = await Assign(dal, Portal, Pat);
        var json = JsonSerializer.Serialize(answer.Value, options);
        var read = JsonSerializer.Serialize(((ObjectResult)await Controller(dal).Get(Portal)).Value, options);

        Assert.Contains("\"links\":{\"property\":\"responsible\",\"items\":[{\"id\":10,\"name\":\"Pat Example\",\"status\":\"added\"}]}",
            json, StringComparison.Ordinal);
        foreach (var hidden in new[] { "pat@example.invalid", "555-0100", "email", "phoneNumber", "homonymHint" })
            Assert.DoesNotContain(hidden, json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"links\"", read, StringComparison.Ordinal);
    }

    /// <summary>Two visible namesakes (other spacing and case) each carry their unit as a hint; a unique name carries none.</summary>
    [Fact]
    public async Task TestNamesakesCarryTheirUnitAsAHomonymHint()
    {
        var dal = Seed(nameof(TestNamesakesCarryTheirUnitAsAHomonymHint));

        var answer = await Assign(dal, Portal, AnaA, AnaB, Pat);

        var items = answer.Detail!.Links!.Items.ToDictionary(i => i.Id);
        Assert.Equal(("Ana Example", "Unit A"), (items[AnaA].Name, items[AnaA].HomonymHint));
        Assert.Equal(("ana  EXAMPLE", "Unit B"), (items[AnaB].Name, items[AnaB].HomonymHint));
        Assert.Null(items[Pat].HomonymHint);
    }

    // ---- applications ----------------------------------------------------------------------------------------------

    /// <summary>A process, a sub-process and an IT service each take application links in their one <c>applications</c>.</summary>
    [Theory]
    [InlineData(Billing)]
    [InlineData(Sub)]
    [InlineData(Service)]
    public async Task TestLinkingAnApplicationAddsItToTheTypesApplicationLink(int id)
    {
        var dal = Seed(nameof(TestLinkingAnApplicationAddsItToTheTypesApplicationLink) + id);
        var before = await EtagOf(dal, id);

        var answer = await Link(dal, id, Ledger);

        Assert.Equal(200, answer.Status);
        Assert.NotEqual(before, answer.Detail!.Etag);
        Assert.Equal(["7"], Stored(dal, id, "applications"));
        Assert.Equal("applications", answer.Detail.Links!.Property);
        Assert.Equal([new SystemicLinkItem(Ledger, "Ledger", "added")], answer.Detail.Links.Items);
    }

    /// <summary>1 to 20 applications per call: 0 and 21 are 400 <c>invalid_field</c>; 1 and 20 land.</summary>
    [Theory]
    [InlineData(0, 400)]
    [InlineData(1, 200)]
    [InlineData(20, 200)]
    [InlineData(21, 400)]
    public async Task TestACallNamesOneToTwentyApplications(int count, int status)
    {
        var dal = Seed(nameof(TestACallNamesOneToTwentyApplications) + count);
        var counts = Counts(dal);

        var answer = await Link(dal, Billing, Enumerable.Range(FirstApp, count).ToArray());

        Assert.Equal(status, answer.Status);
        if (status == 400)
        {
            Refused(answer, 400, "invalid_field");
            Assert.Contains("applicationIds", answer.Error!.Message);
            Assert.Equal(counts, Counts(dal));
        }
        else Assert.Equal(count, Stored(dal, Billing, "applications").Count);
    }

    /// <summary>1 to 20 repeated <c>applicationId</c> values on removal: 0 and 21 are 400 <c>invalid_parameter</c>.</summary>
    [Theory]
    [InlineData(0, 400)]
    [InlineData(1, 200)]
    [InlineData(20, 200)]
    [InlineData(21, 400)]
    public async Task TestARemovalNamesOneToTwentyApplications(int count, int status)
    {
        var dal = Seed(nameof(TestARemovalNamesOneToTwentyApplications) + count);
        Hold(dal, Billing, "applications", Enumerable.Range(FirstApp, 21).ToArray());
        var ids = Enumerable.Range(FirstApp, count).Select(i => i.ToString()).ToArray();

        var answer = await Delete(dal, SystemicLinkKind.Applications, Billing, ids);

        Assert.Equal(status, answer.Status);
        Assert.Equal(status == 400 ? 21 : 21 - count, Stored(dal, Billing, "applications").Count);
        if (status == 400) Assert.Equal("invalid_parameter", answer.Error!.Error);
    }

    /// <summary>Applications have no total: a process holding 21 takes a 22nd.</summary>
    [Fact]
    public async Task TestApplicationLinksHaveNoTotal()
    {
        var dal = Seed(nameof(TestApplicationLinksHaveNoTotal));
        Hold(dal, Billing, "applications", Enumerable.Range(FirstApp, 21).ToArray());

        var answer = await Link(dal, Billing, Ledger);

        Assert.Equal(200, answer.Status);
        Assert.Equal(22, Stored(dal, Billing, "applications").Count);
    }

    /// <summary>A type without one application link is 400 <c>links_not_supported</c>, whatever the ids.</summary>
    [Theory]
    [InlineData(UnitA)]
    [InlineData(Portal)]
    [InlineData(Org)]
    public async Task TestATypeWithoutAnApplicationLinkIsRefused(int id)
    {
        var dal = Seed(nameof(TestATypeWithoutAnApplicationLinkIsRefused) + id);

        Refused(await Link(dal, id, Ledger), 400, "links_not_supported");
        Refused(await Unlink(dal, id, Ledger), 400, "links_not_supported");
    }

    /// <summary>Each target is an application inside the scope; an entity is never linked to itself.</summary>
    [Theory]
    [InlineData(Pat, 400, "wrong_type")]
    [InlineData(UnitA, 400, "wrong_type")]
    [InlineData(ForeignApp, 403, "entity_outside_scope")]
    [InlineData(Billing, 400, "invalid_field")]
    public async Task TestEachApplicationMustBeAnApplicationInsideTheScope(int id, int status, string error)
    {
        var dal = Seed(nameof(TestEachApplicationMustBeAnApplicationInsideTheScope) + id);
        var counts = Counts(dal);

        var post = await Link(dal, Billing, Ledger, id);
        var delete = await Unlink(dal, Billing, id);

        Refused(post, status, error);
        Assert.Equal((status, error == "invalid_field" ? "invalid_parameter" : error), (delete.Status, delete.Error!.Error));
        Assert.Equal(counts, Counts(dal));
    }

    /// <summary>Unlinking removes only the named applications present; one not linked is <c>not_linked</c> and changes nothing.</summary>
    [Fact]
    public async Task TestUnlinkingRemovesOnlyTheApplicationsNamed()
    {
        var dal = Seed(nameof(TestUnlinkingRemovesOnlyTheApplicationsNamed));
        Hold(dal, Service, "applications", Ledger, FirstApp);
        var before = await EtagOf(dal, Service);

        var answer = await Unlink(dal, Service, Ledger);
        var again = await Unlink(dal, Service, Ledger);

        Assert.Equal(200, answer.Status);
        Assert.NotEqual(before, answer.Detail!.Etag);
        Assert.Equal(["40"], Stored(dal, Service, "applications"));
        Assert.Equal((200, answer.Detail.Etag, "not_linked"),
            (again.Status, again.Detail!.Etag, Assert.Single(again.Detail.Links!.Items).Status));
    }

    /// <summary>Linking an application already linked is a no-op with the same tag.</summary>
    [Fact]
    public async Task TestLinkingAnApplicationAlreadyLinkedWritesNothing()
    {
        var dal = Seed(nameof(TestLinkingAnApplicationAlreadyLinkedWritesNothing));
        Hold(dal, Billing, "applications", Ledger);
        var before = await EtagOf(dal, Billing);
        var counts = Counts(dal);

        var answer = await Link(dal, Billing, Ledger);

        Assert.Equal((200, before), (answer.Status, answer.Detail!.Etag));
        Assert.Equal(counts, Counts(dal));
        Assert.Equal("already_linked", Assert.Single(answer.Detail.Links!.Items).Status);
    }
}
