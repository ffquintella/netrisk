using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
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
using Model.DTO;
using Model.Findings;
using Model.Systemic;
using NSubstitute;
using ServerServices.Interfaces;
using ServerServices.Systemic;
using Xunit;
using Host = DAL.Entities.Host;

namespace API.Tests.APITests;

/// <summary>
/// T589 (S77 D6 rows 7-11): <c>/Systemic/v1/Hosts</c> through the real service over an in-memory database. The caller
/// sees the organization (10), the portal (11) and its module (13); the host on another application (12) exists but is
/// outside the scope. Finding counts come from a substituted hosts service.
/// </summary>
[TestSubject(typeof(SystemicHostsController))]
public class SystemicHostsControllerTest : BaseControllerTest
{
    private const int Org = 10, Portal = 11, Other = 12, Module = 13;
    private const int App01 = 1, Db01 = 2, Foreign = 3;
    private const string HiddenProperties = "{\"owner\":\"someone-private\"}";

    private static InMemoryDalService Seed(string name)
    {
        var dal = new InMemoryDalService(nameof(SystemicHostsControllerTest) + "." + name);
        using var ctx = dal.GetContext();
        foreach (var (id, parent) in new (int, int?)[] { (Org, null), (Portal, Org), (Other, Org), (Module, Portal) })
            ctx.Entities.Add(new Entity { Id = id, DefinitionName = "application", DefinitionVersion = "2.10", Status = "active", Parent = parent });
        ctx.Hosts.AddRange(
            new Host
            {
                Id = App01, HostName = "app01", Ip = "192.0.2.10", Fqdn = "app01.example.com", Os = "Linux", Status = 1,
                Source = "scanner", EntityId = Portal, Comment = "Front end", Properties = HiddenProperties,
                HostsServices = { new DAL.Entities.HostsService { Id = 1, Name = "http", Protocol = "tcp", Port = 80 } }
            },
            new Host { Id = Db01, HostName = "aa-db01", Ip = "192.0.2.11", Status = 1, Source = "manual", EntityId = Module },
            new Host
            {
                Id = Foreign, HostName = "other01", Ip = "192.0.2.20", Fqdn = "other.example.com", Status = 1,
                Source = "manual", EntityId = Other
            });
        ctx.SaveChanges();
        dal.Scope = EntityScope.ForEntities([Org, Portal, Module]);
        return dal;
    }

    private static ClaimsPrincipal Person(params string[] permissions) =>
        new(new ClaimsIdentity(permissions.Select(p => new Claim("Permission", p)), "Bearer"));

    private static ClaimsPrincipal Token(string[] scopes, params string[] permissions) =>
        new(new ClaimsIdentity(permissions.Select(p => new Claim("Permission", p))
            .Concat(scopes.Select(s => new Claim(ApiTokenAuthenticationHandler.ScopeClaimType, s))),
            ApiTokenAuthenticationHandler.SchemeName));

    private static SystemicHostsController Controller(InMemoryDalService dal, string? ifMatch = null, ClaimsPrincipal? user = null)
    {
        var hosts = Substitute.For<IHostsService>();
        hosts.GetVulnerabilitySummaryAsync(Arg.Any<int>()).Returns(call => new HostVulnerabilitySummaryDto
        {
            HostId = call.Arg<int>(), Open = new SeverityCountsDto { Critical = 2, High = 1 }, Total = 4
        });
        var service = new SystemicHostsService(dal, hosts);
        var controller = ResolveController<SystemicHostsController>(s => s.AddSingleton<ISystemicHostsService>(service));
        var http = new DefaultHttpContext { User = user ?? Person("hosts", "hosts_create") };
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

    private static List<int> Ids(IActionResult result) =>
        Read<SystemicPage<SystemicHostSummary>>(result).Value.Items.Select(h => h.Id).ToList();

    [Fact]
    public async Task TestTheListIsScopedFilteredAndPaged()
    {
        var dal = Seed(nameof(TestTheListIsScopedFilteredAndPaged));
        var controller = Controller(dal);

        var (_, all) = Read<SystemicPage<SystemicHostSummary>>(await controller.List(pageSize: 500));
        Assert.Equal([App01, Db01], all.Items.Select(h => h.Id));
        Assert.Equal((2, SystemicPaging.MaxPageSize, false), (all.Total, all.PageSize, all.HasMore));
        Assert.Equal("2", controller.Response.Headers["X-Total-Count"].ToString());

        var (_, first) = Read<SystemicPage<SystemicHostSummary>>(await Controller(dal).List(pageSize: 1));
        Assert.Equal((1, 2, true), (first.Items.Count, first.Total, first.HasMore));
        Assert.Equal([App01], Ids(await Controller(dal).List(ip: "192.0.2.10")));
        Assert.Equal([App01], Ids(await Controller(dal).List(fqdn: "app01.example.com")));
        Assert.Equal([Db01], Ids(await Controller(dal).List(q: "DB")));
        Assert.Equal([App01], Ids(await Controller(dal).List(entityId: Portal)));
        Assert.Equal([App01, Db01], Ids(await Controller(dal).List(entityId: Portal, includeDescendants: true)));
        Assert.Empty(Ids(await Controller(dal).List(ip: "192.0.2.20")));
        Assert.Equal([Db01, App01], Ids(await Controller(dal).List(sort: "hostName")));
        Assert.Equal(400, Read<SystemicError>(await Controller(dal).List(sort: "properties")).Status);
    }

    [Fact]
    public async Task TestPropertiesAreNeverOnTheWire()
    {
        var dal = Seed(nameof(TestPropertiesAreNeverOnTheWire));
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        var list = JsonSerializer.Serialize(((ObjectResult)await Controller(dal).List()).Value, options);
        var detail = JsonSerializer.Serialize(((ObjectResult)await Controller(dal).Get(App01)).Value, options);

        foreach (var json in new[] { list, detail })
        {
            Assert.DoesNotContain("someone-private", json);
            Assert.DoesNotContain("\"properties\"", json, StringComparison.OrdinalIgnoreCase);
        }

        // No host shape has the member at all, and the only `Properties` in the contract is the screened entity list.
        var shapes = typeof(SystemicPage<>).Assembly.GetTypes().Where(t => t.Namespace == "Model.Systemic").ToList();
        Assert.Contains(shapes, t => t.Name.StartsWith("SystemicHost", StringComparison.Ordinal));
        foreach (var shape in shapes)
        {
            var member = shape.GetProperty("Properties", BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (member is null) continue;
            Assert.Equal(typeof(SystemicEntityDetail), shape);
            Assert.Equal(typeof(IReadOnlyList<SystemicEntityProperty>), member.PropertyType);
        }
    }

    [Fact]
    public async Task TestAHostOutsideTheScopeIsNotFoundLikeAMissingOne()
    {
        var dal = Seed(nameof(TestAHostOutsideTheScopeIsNotFoundLikeAMissingOne));

        var foreign = Read<SystemicError>(await Controller(dal).Get(Foreign));
        var missing = Read<SystemicError>(await Controller(dal).Get(999));
        var patch = Read<SystemicError>(await Controller(dal, "\"x\"").Update(Foreign, Body("""{"comment":"x"}""")));
        var service = Read<SystemicError>(await Controller(dal, "\"x\"").AddService(Foreign, Body("""{"name":"ssh","protocol":"tcp"}""")));

        Assert.Equal(404, foreign.Status);
        Assert.Equal(missing, foreign);
        Assert.Equal(missing, patch);
        Assert.Equal(missing, service);
    }

    [Fact]
    public async Task TestFindingCountsAreWithheldWithoutVulnerabilitiesRead()
    {
        var dal = Seed(nameof(TestFindingCountsAreWithheldWithoutVulnerabilitiesRead));

        var hostsOnly = Read<SystemicHostDetail>(await Controller(dal, user: Token([ApiTokenScopes.HostsRead], "hosts", "vulnerabilities")).Get(App01)).Value;
        var both = Read<SystemicHostDetail>(await Controller(dal,
            user: Token([ApiTokenScopes.HostsRead, ApiTokenScopes.VulnerabilitiesRead], "hosts", "vulnerabilities")).Get(App01)).Value;
        var scopeOnly = Read<SystemicHostDetail>(await Controller(dal,
            user: Token([ApiTokenScopes.HostsRead, ApiTokenScopes.VulnerabilitiesRead], "hosts")).Get(App01)).Value;
        var analyst = Read<SystemicHostDetail>(await Controller(dal, user: Person("hosts", "vulnerabilities")).Get(App01)).Value;
        var hostsPerson = Read<SystemicHostDetail>(await Controller(dal, user: Person("hosts")).Get(App01)).Value;

        Assert.Null(hostsOnly.OpenFindings);
        Assert.True(hostsOnly.FindingsWithheld);
        Assert.Null(scopeOnly.OpenFindings);
        Assert.Null(hostsPerson.OpenFindings);
        Assert.Equal(new SystemicFindingCounts(2, 1, 0, 0, 0), both.OpenFindings);
        Assert.False(both.FindingsWithheld);
        Assert.Equal(both.OpenFindings, analyst.OpenFindings);
        Assert.Equal(both.Etag, hostsOnly.Etag);
        Assert.Equal("Front end", both.Comment);
        Assert.Equal([new SystemicHostService(1, "http", "tcp", 80)], both.Services);
    }

    [Fact]
    public async Task TestCreateStampsTheSourceNormalisesTheMacAndFilesUnderTheSoleClaim()
    {
        var dal = Seed(nameof(TestCreateStampsTheSourceNormalisesTheMacAndFilesUnderTheSoleClaim));
        dal.Scope = EntityScope.ForEntities([Portal]);
        var controller = Controller(dal);

        var (status, created) = Read<SystemicHostDetail>(await controller.Create(
            Body("""{"hostName":"new01","ip":"2001:db8::1","macAddress":"00:00:5e:00:53:01","comment":"Made by a system"}""")));

        Assert.Equal(201, status);
        Assert.Equal((ISystemicHostsService.Source, Portal, "00-00-5E-00-53-01"),
            (created.Summary.Source, created.Summary.EntityId, created.Summary.MacAddress));
        Assert.Equal($"/Systemic/v1/Hosts/{created.Summary.Id}", controller.Response.Headers.Location.ToString());
        using var check = dal.GetContext(bypassEntityScope: true);
        var stored = check.Hosts.Single(h => h.Id == created.Summary.Id);
        Assert.Equal((EntitySources.Manual, (string?)null), (stored.EntitySource, stored.Properties));
    }

    [Fact]
    public async Task TestCreateChecksTheEntitysScopeBeforeItsExistence()
    {
        var dal = Seed(nameof(TestCreateChecksTheEntitysScopeBeforeItsExistence));

        var foreign = Read<SystemicError>(await Controller(dal).Create(Body("""{"hostName":"x","entityId":12}""")));
        var missing = Read<SystemicError>(await Controller(dal).Create(Body("""{"hostName":"x","entityId":999}""")));
        dal.Scope = EntityScope.Unrestricted;
        var unknown = Read<SystemicError>(await Controller(dal).Create(Body("""{"hostName":"x","entityId":999}""")));

        Assert.Equal((403, "entity_outside_scope"), (foreign.Status, foreign.Value.Error));
        Assert.Equal(foreign, missing);
        Assert.Equal((400, "invalid_field"), (unknown.Status, unknown.Value.Error));
        using var check = dal.GetContext(bypassEntityScope: true);
        Assert.Equal(3, check.Hosts.Count());
    }

    [Fact]
    public async Task TestADuplicateInTheScopeIsAConflictAndOneOutsideItIsNot()
    {
        var dal = Seed(nameof(TestADuplicateInTheScopeIsAConflictAndOneOutsideItIsNot));

        var byIp = Read<SystemicError>(await Controller(dal).Create(Body("""{"hostName":"copy","ip":"192.0.2.10","entityId":11}""")));
        var byFqdn = Read<SystemicError>(await Controller(dal).Create(Body("""{"hostName":"copy","fqdn":"APP01.example.com","entityId":11}""")));
        var outside = Read<SystemicHostDetail>(await Controller(dal).Create(Body("""{"hostName":"other02","fqdn":"other.example.com","entityId":11}""")));

        Assert.Equal((409, "host_exists"), (byIp.Status, byIp.Value.Error));
        Assert.Contains($" {App01}", byIp.Value.Message);
        Assert.Equal(409, byFqdn.Status);
        Assert.Equal(201, outside.Status);
    }

    [Theory]
    [InlineData("""{"hostName":"x","ip":"not-an-ip"}""", "invalid_field")]
    [InlineData("""{"hostName":"x","macAddress":"zz"}""", "invalid_field")]
    [InlineData("""{"hostName":"x","status":70000}""", "invalid_field")]
    [InlineData("""{"hostName":"x","source":"scanner"}""", "unknown_field")]
    [InlineData("""{"hostName":"x","properties":"{}"}""", "unknown_field")]
    [InlineData("""{"ip":"192.0.2.99"}""", "invalid_field")]
    [InlineData("[]", "invalid_body")]
    public async Task TestACreateBodyIsReadStrictly(string json, string error)
    {
        var dal = Seed(nameof(TestACreateBodyIsReadStrictly) + Guid.NewGuid());

        var (status, refusal) = Read<SystemicError>(await Controller(dal).Create(Body(json)));

        Assert.Equal((400, error), (status, refusal.Error));
        using var check = dal.GetContext(bypassEntityScope: true);
        Assert.Equal(3, check.Hosts.Count());
    }

    [Fact]
    public async Task TestLongTextIsRefusedNotCut()
    {
        var dal = Seed(nameof(TestLongTextIsRefusedNotCut));

        var name = Read<SystemicError>(await Controller(dal).Create(Body($$"""{"hostName":"{{new string('h', 256)}}"}""")));
        var comment = Read<SystemicError>(await Controller(dal).Create(Body($$"""{"hostName":"x","comment":"{{new string('c', 2001)}}"}""")));

        Assert.Equal((400, 400), (name.Status, comment.Status));
    }

    [Fact]
    public async Task TestAPatchNeedsTheCurrentEtagAndStampsAnEntityChange()
    {
        var dal = Seed(nameof(TestAPatchNeedsTheCurrentEtagAndStampsAnEntityChange));
        var (_, before) = Read<SystemicHostDetail>(await Controller(dal).Get(App01));
        var body = Body("""{"entityId":13,"comment":"Moved","os":"Linux 6"}""");

        Assert.Equal(428, Read<SystemicError>(await Controller(dal).Update(App01, body)).Status);
        var staleController = Controller(dal, "\"stale\"");
        Assert.Equal(412, Read<SystemicError>(await staleController.Update(App01, body)).Status);
        Assert.Equal(before.Etag, staleController.Response.Headers.ETag.ToString());
        var foreign = Read<SystemicError>(await Controller(dal, before.Etag).Update(App01, Body("""{"entityId":12}""")));
        Assert.Equal((403, "entity_outside_scope"), (foreign.Status, foreign.Value.Error));

        var (status, after) = Read<SystemicHostDetail>(await Controller(dal, before.Etag).Update(App01, body));

        Assert.Equal(200, status);
        Assert.Equal((Module, "Moved", "Linux 6"), (after.Summary.EntityId, after.Comment, after.Summary.Os));
        Assert.NotEqual(before.Etag, after.Etag);
        using var check = dal.GetContext(bypassEntityScope: true);
        var stored = check.Hosts.Single(h => h.Id == App01);
        Assert.Equal((EntitySources.Manual, HiddenProperties, "scanner"), (stored.EntitySource, stored.Properties, stored.Source));
    }

    [Fact]
    public async Task TestAddingAServiceNeedsTheHostsEtagAndRefusesADuplicate()
    {
        var dal = Seed(nameof(TestAddingAServiceNeedsTheHostsEtagAndRefusesADuplicate));
        var (_, before) = Read<SystemicHostDetail>(await Controller(dal).Get(App01));
        var body = Body("""{"name":"https","protocol":"tcp","port":443}""");

        Assert.Equal(428, Read<SystemicError>(await Controller(dal).AddService(App01, body)).Status);
        Assert.Equal(400, Read<SystemicError>(await Controller(dal, before.Etag).AddService(App01, Body("""{"name":"x","protocol":"tcp","hostId":2}"""))).Status);
        var controller = Controller(dal, before.Etag);
        var (status, service) = Read<SystemicHostService>(await controller.AddService(App01, body));
        var newEtag = controller.Response.Headers.ETag.ToString();
        var duplicate = Read<SystemicError>(await Controller(dal, newEtag).AddService(App01, body));
        var stale = Read<SystemicError>(await Controller(dal, before.Etag).AddService(App01, Body("""{"name":"ssh","protocol":"tcp","port":22}""")));

        Assert.Equal(201, status);
        Assert.Equal(("https", "tcp", (int?)443), (service.Name, service.Protocol, service.Port));
        Assert.NotEqual(before.Etag, newEtag);
        Assert.Equal(newEtag, Read<SystemicHostDetail>(await Controller(dal).Get(App01)).Value.Etag);
        Assert.Equal((409, "service_exists"), (duplicate.Status, duplicate.Value.Error));
        Assert.Equal(412, stale.Status);
        using var check = dal.GetContext(bypassEntityScope: true);
        Assert.Equal(2, check.HostsServices.Count(s => s.HostId == App01));
    }
}
