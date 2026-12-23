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
/// T690 (S82 D7): a host's <c>environment</c> (at most 64) and <c>owner</c> (at most 255, the column's length) on the
/// systemic host bodies, reads and ETag, through the real service over an in-memory database. The caller sees the
/// organization and the portal (10, 11); host 3 sits under an application outside the scope. Host 4 came from the Jira
/// Assets import, which writes both fields on every run, so a token never changes them there. Every value is invented.
/// </summary>
[TestSubject(typeof(SystemicHostsController))]
public class SystemicHostContextFieldsTest : BaseControllerTest
{
    private const int Org = 10, Portal = 11, Other = 12;
    private const int Bare = 1, Described = 2, Foreign = 3, Imported = 4, Scanned = 5;
    private const string Provider = "ExampleCmdb";

    private static InMemoryDalService Seed(string name)
    {
        var dal = new InMemoryDalService(nameof(SystemicHostContextFieldsTest) + "." + name);
        using var ctx = dal.GetContext();
        foreach (var (id, parent) in new (int, int?)[] { (Org, null), (Portal, Org), (Other, Org) })
            ctx.Entities.Add(new Entity { Id = id, DefinitionName = "application", DefinitionVersion = "2.12", Status = "active", Parent = parent });
        ctx.Hosts.AddRange(
            new Host { Id = Bare, HostName = "app01", Ip = "192.0.2.10", Status = 1, Source = "systemic-api", EntityId = Portal,
                ExternalProvider = Provider, ExternalId = "srv-0001" },
            new Host { Id = Described, HostName = "app02", Ip = "192.0.2.11", Status = 1, Source = "manual", EntityId = Portal,
                Environment = "Production", Owner = "Platform team" },
            new Host { Id = Foreign, HostName = "other01", Ip = "192.0.2.20", Status = 1, Source = "manual", EntityId = Other },
            new Host { Id = Imported, HostName = "jira01", Ip = "192.0.2.12", Status = 1, Source = "JiraAssets", EntityId = Portal,
                ExternalProvider = "JiraAssets", ExternalId = "OBJ-0004", Environment = "Homolog", Owner = "Team A" },
            new Host { Id = Scanned, HostName = "scan01", Ip = "192.0.2.13", Status = 1, Source = "scanner", EntityId = Portal });
        ctx.SaveChanges();
        dal.Scope = EntityScope.ForEntities([Org, Portal]);
        return dal;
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

    private static (int Hosts, int Audits) Counts(InMemoryDalService dal)
    {
        using var ctx = dal.GetContext(bypassEntityScope: true);
        return (ctx.Hosts.Count(), ctx.Audits.Count());
    }

    private static Host Stored(InMemoryDalService dal, int id)
    {
        using var ctx = dal.GetContext(bypassEntityScope: true);
        return ctx.Hosts.Single(h => h.Id == id);
    }

    private static async Task<SystemicHostDetail> Detail(InMemoryDalService dal, int id) =>
        Read<SystemicHostDetail>(await Controller(dal).Get(id)).Value;

    private static async Task<IActionResult> Patch(InMemoryDalService dal, int id, string json) =>
        await Controller(dal, (await Detail(dal, id)).Etag).Update(id, Body(json));

    // ---- read -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestTheSummaryAndTheDetailCarryEnvironmentAndOwner()
    {
        var dal = Seed(nameof(TestTheSummaryAndTheDetailCarryEnvironmentAndOwner));

        var described = await Detail(dal, Described);
        var (_, page) = Read<SystemicPage<SystemicHostSummary>>(await Controller(dal).List());

        Assert.Equal(("Production", "Platform team"), (described.Summary.Environment, described.Summary.Owner));
        Assert.Equal(("Homolog", "Team A"), (page.Items.Single(h => h.Id == Imported).Environment, page.Items.Single(h => h.Id == Imported).Owner));
        Assert.Equal((null, null), (page.Items.Single(h => h.Id == Bare).Environment, page.Items.Single(h => h.Id == Bare).Owner));
    }

    /// <summary>Both are part of the ETag, and a host with neither hashes as it did before T690: clearing them gives the old tag back.</summary>
    [Fact]
    public async Task TestTheEtagCoversBothAndAHostWithNeitherKeepsItsTag()
    {
        var dal = Seed(nameof(TestTheEtagCoversBothAndAHostWithNeitherKeepsItsTag));
        var bare = await Detail(dal, Bare);

        var (_, withEnvironment) = Read<SystemicHostDetail>(await Controller(dal, bare.Etag).Update(Bare, Body("""{"environment":"Production"}""")));
        var (_, withOwner) = Read<SystemicHostDetail>(await Controller(dal, withEnvironment.Etag).Update(Bare, Body("""{"owner":"Platform team"}""")));
        var (_, cleared) = Read<SystemicHostDetail>(await Controller(dal, withOwner.Etag).Update(Bare, Body("""{"environment":"","owner":""}""")));

        Assert.NotEqual(bare.Etag, withEnvironment.Etag);
        Assert.NotEqual(withEnvironment.Etag, withOwner.Etag);
        Assert.Equal(bare.Etag, cleared.Etag);
        Assert.Equal(cleared.Etag, (await Detail(dal, Bare)).Etag);
    }

    // ---- write ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestACreateStoresBothAndKeepsTheSystemicSource()
    {
        var dal = Seed(nameof(TestACreateStoresBothAndKeepsTheSystemicSource));

        var (status, created) = Read<SystemicHostDetail>(await Controller(dal).Create(Body(
            """{"hostName":"new01","ip":"192.0.2.50","entityId":11,"environment":"Production","owner":"Platform team"}""")));

        Assert.Equal(201, status);
        Assert.Equal(("Production", "Platform team", "systemic-api"),
            (created.Summary.Environment, created.Summary.Owner, created.Summary.Source));
        var stored = Stored(dal, created.Summary.Id);
        Assert.Equal(("Production", "Platform team"), (stored.Environment, stored.Owner));
    }

    /// <summary>A token's write of its own fields never changes who created the host.</summary>
    [Fact]
    public async Task TestAPatchSetsBothAndLeavesTheSourceAlone()
    {
        var dal = Seed(nameof(TestAPatchSetsBothAndLeavesTheSourceAlone));

        var (status, patched) = Read<SystemicHostDetail>(await Patch(dal, Scanned, """{"environment":"Dev","owner":"Team B"}"""));

        Assert.Equal(200, status);
        Assert.Equal(("Dev", "Team B", "scanner"), (patched.Summary.Environment, patched.Summary.Owner, patched.Summary.Source));
        Assert.Equal(("Dev", "Team B", "scanner"), (Stored(dal, Scanned).Environment, Stored(dal, Scanned).Owner, Stored(dal, Scanned).Source));
    }

    [Fact]
    public async Task TestAnEmptyStringClearsAndAnAbsentFieldIsLeftAlone()
    {
        var dal = Seed(nameof(TestAnEmptyStringClearsAndAnAbsentFieldIsLeftAlone));

        var (status, patched) = Read<SystemicHostDetail>(await Patch(dal, Described, """{"environment":"  "}"""));

        Assert.Equal(200, status);
        Assert.Equal((null, "Platform team"), (patched.Summary.Environment, patched.Summary.Owner));
        Assert.Equal((null, "Platform team"), (Stored(dal, Described).Environment, Stored(dal, Described).Owner));
    }

    [Theory]
    [InlineData("environment", 64, 200)]
    [InlineData("environment", 65, 400)]
    [InlineData("owner", 255, 200)]
    [InlineData("owner", 256, 400)]
    public async Task TestEachFieldHasItsLimit(string field, int length, int expected)
    {
        var dal = Seed(nameof(TestEachFieldHasItsLimit) + field + length);
        var before = Counts(dal);
        var value = new string('e', length);

        var result = await Patch(dal, Bare, $$"""{"{{field}}":"{{value}}"}""");

        Assert.Equal(expected, Assert.IsAssignableFrom<ObjectResult>(result).StatusCode ?? 200);
        var stored = Stored(dal, Bare);
        if (expected == 200)
        {
            Assert.Equal(value, field == "environment" ? stored.Environment : stored.Owner);
            return;
        }
        var error = Read<SystemicError>(result).Value;
        Assert.Equal("invalid_field", error.Error);
        Assert.Contains($"'{field}'", error.Message);
        Assert.Equal(before, Counts(dal));
        Assert.Equal((null, null), (stored.Environment, stored.Owner));
    }

    [Theory]
    [InlineData("""{"environment":"Prod\nuction"}""")]
    [InlineData("""{"environment":"Prod\tuction"}""")]
    [InlineData("""{"owner":"Team\rA"}""")]
    [InlineData("""{"owner":"Team\u0007A"}""")]
    [InlineData("""{"owner":"Team\u200BA"}""")]
    [InlineData("""{"environment":null}""")]
    [InlineData("""{"owner":7}""")]
    [InlineData("""{"owner":"password=examplevalue1"}""")]
    public async Task TestOnlySingleLineTextIsAccepted(string body)
    {
        var dal = Seed(nameof(TestOnlySingleLineTextIsAccepted) + body.GetHashCode());
        var before = Counts(dal);

        var (status, error) = Read<SystemicError>(await Patch(dal, Bare, body));

        Assert.Equal((400, "invalid_field"), (status, error.Error));
        Assert.Equal(before, Counts(dal));
    }

    /// <summary>
    /// The Jira Assets import writes both fields on every run, so it owns them on a host it holds (S82 D7): a token's
    /// different value is 409 <c>field_owned_by_import</c> and nothing is written; echoing the stored value is a no-op,
    /// and the host's other fields stay writable as before.
    /// </summary>
    [Theory]
    [InlineData("""{"environment":"Production"}""")]
    [InlineData("""{"owner":"Team B"}""")]
    [InlineData("""{"owner":""}""")]
    public async Task TestAFieldTheImportOwnsIsNotChanged(string body)
    {
        var dal = Seed(nameof(TestAFieldTheImportOwnsIsNotChanged) + body.GetHashCode());
        var before = Counts(dal);

        var (status, error) = Read<SystemicError>(await Patch(dal, Imported, body));

        Assert.Equal((409, "field_owned_by_import"), (status, error.Error));
        Assert.Equal(before, Counts(dal));
        Assert.Equal(("Homolog", "Team A"), (Stored(dal, Imported).Environment, Stored(dal, Imported).Owner));
    }

    [Fact]
    public async Task TestEchoingAnImportedValueIsANoOpAndOtherFieldsStayWritable()
    {
        var dal = Seed(nameof(TestEchoingAnImportedValueIsANoOpAndOtherFieldsStayWritable));
        var imported = await Detail(dal, Imported);
        var before = Counts(dal);

        var (echoStatus, echoed) = Read<SystemicHostDetail>(await Controller(dal, imported.Etag).Update(Imported,
            Body("""{"environment":"Homolog","owner":"Team A"}""")));
        Assert.Equal((200, imported.Etag), (echoStatus, echoed.Etag));
        Assert.Equal(before, Counts(dal));

        var (commentStatus, commented) = Read<SystemicHostDetail>(await Controller(dal, imported.Etag).Update(Imported,
            Body("""{"comment":"Reviewed","environment":"Homolog"}""")));
        Assert.Equal((200, "Reviewed", "Homolog"), (commentStatus, commented.Comment, commented.Summary.Environment));
    }

    [Fact]
    public async Task TestAHostOutsideTheScopeIsNotFoundAndKeepsItsValues()
    {
        var dal = Seed(nameof(TestAHostOutsideTheScopeIsNotFoundAndKeepsItsValues));
        var before = Counts(dal);

        var (status, error) = Read<SystemicError>(await Controller(dal, "\"x\"").Update(Foreign, Body("""{"environment":"Dev"}""")));

        Assert.Equal((404, "not_found"), (status, error.Error));
        Assert.Equal(before, Counts(dal));
        Assert.Null(Stored(dal, Foreign).Environment);
    }

    // ---- upsert -----------------------------------------------------------------------------------------------------

    /// <summary>The idempotence proof with both fields: the second equal PUT answers 200, the first one's ETag, and writes no audit row.</summary>
    [Fact]
    public async Task TestTwoEqualPutsWithBothFieldsWriteOnceAndAnswerTheSameEtag()
    {
        var dal = Seed(nameof(TestTwoEqualPutsWithBothFieldsWriteOnceAndAnswerTheSameEtag));
        const string body = """{"hostName":"new02","ip":"192.0.2.60","entityId":11,"environment":"Production","owner":"Platform team"}""";

        var (firstStatus, first) = Read<SystemicHostDetail>(await Controller(dal).UpsertByExternal(Provider, "srv-0100", Body(body)));
        var afterFirst = Counts(dal);
        var (secondStatus, second) = Read<SystemicHostDetail>(await Controller(dal, first.Etag)
            .UpsertByExternal(Provider, "srv-0100", Body(body)));

        Assert.Equal((201, 200), (firstStatus, secondStatus));
        Assert.Equal(("Production", "Platform team"), (first.Summary.Environment, first.Summary.Owner));
        Assert.Equal(first.Etag, second.Etag);
        Assert.Equal(afterFirst, Counts(dal));
    }

    [Fact]
    public async Task TestAPutThatFindsTheHostUpdatesBoth()
    {
        var dal = Seed(nameof(TestAPutThatFindsTheHostUpdatesBoth));
        var bare = await Detail(dal, Bare);

        var (status, updated) = Read<SystemicHostDetail>(await Controller(dal, bare.Etag).UpsertByExternal(Provider, "srv-0001",
            Body("""{"environment":"Dev","owner":"Team C"}""")));

        Assert.Equal(200, status);
        Assert.Equal(("Dev", "Team C"), (updated.Summary.Environment, updated.Summary.Owner));
        Assert.Equal(updated.Etag, (await Detail(dal, Bare)).Etag);
    }
}
