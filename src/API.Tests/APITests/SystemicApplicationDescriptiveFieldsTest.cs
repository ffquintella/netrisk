using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text;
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
/// T692 (S82 D3, N5): the descriptive <c>application</c> properties a token writes within their own limits —
/// <c>description</c> (4000), <c>url</c>/<c>repository</c> (an absolute http/https URL up to 2000, one line, no user or
/// password), <c>version</c>/<c>origin</c>/<c>cloud</c> (one line up to 64) and <c>usesAI</c> (a JSON boolean). Real
/// configuration, in-memory store; the caller sees the organization (1), its unit (2), the portal (4) and a person (9).
/// Every name, id and URL is invented.
/// </summary>
[TestSubject(typeof(SystemicEntitiesService))]
public class SystemicApplicationDescriptiveFieldsTest : BaseControllerTest
{
    private const int Org = 1, Unit = 2, Portal = 4, Actor = 7, Person = 9;
    private const string Provider = "ExampleCmdb";
    private const string Site = "https://app.example.com/";

    private static InMemoryDalService Seed(string name)
    {
        var dal = new InMemoryDalService(nameof(SystemicApplicationDescriptiveFieldsTest) + "." + name);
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
        Add(Unit, "organizationUnit", Org, ("name", "Unit A"), ("mainOrganization", Org.ToString()));
        Add(Portal, "application", Org, ("name", "Portal"), ("technology", "Invented stack"));
        Add(Person, "person", Org, ("name", "Pat Example"));
        ctx.SaveChanges();
        dal.Scope = EntityScope.ForEntities([Org, Unit, Portal, Person]);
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

    /// <summary>A JSON string literal holding <paramref name="value"/>, escaped as a client would send it.</summary>
    private static string Json(string value) => JsonSerializer.Serialize(value);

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

    /// <summary>A refused PATCH: 400 <c>invalid_field</c> naming the field, nothing written, and the value never echoed.</summary>
    private static async Task<SystemicError> AssertRefused(InMemoryDalService dal, string field, string jsonValue,
        string? sent = null)
    {
        var before = Counts(dal);
        var etag = await EtagOf(dal, Portal);

        var (status, _, error) = await Patch(dal, Portal, $$"""{"{{field}}":{{jsonValue}}}""");

        Assert.Equal((400, "invalid_field"), (status, error!.Error));
        Assert.Contains(field, error.Message);
        if (!string.IsNullOrEmpty(sent)) Assert.DoesNotContain(sent, error.Message);
        Assert.Equal(before, Counts(dal));
        Assert.Equal(etag, await EtagOf(dal, Portal));
        return error;
    }

    /// <summary>An absolute https URL of exactly <paramref name="length"/> characters, letters only in its path.</summary>
    private static string UrlOfLength(int length)
    {
        var path = new StringBuilder();
        while (Site.Length + path.Length < length) path.Append("abcdefgh/");
        return (Site + path)[..length];
    }

    // ---- description -----------------------------------------------------------------------------------------------

    /// <summary><c>description</c> holds up to 4000 characters, line breaks included; 4001 is refused and nothing is written.</summary>
    [Fact]
    public async Task TestDescriptionAcceptsFourThousandCharactersAndRefusesOneMore()
    {
        var dal = Seed(nameof(TestDescriptionAcceptsFourThousandCharactersAndRefusesOneMore));
        var exact = "Line one\n" + new string('d', 3991);

        var (status, detail, _) = await Patch(dal, Portal, $$"""{"description":{{Json(exact)}}}""");
        var error = await AssertRefused(dal, "description", Json(exact + "d"));

        Assert.Equal(200, status);
        Assert.Equal(4000, exact.Length);
        Assert.Contains(detail!.Properties, p => p.Key == "description" && p.Value == exact);
        Assert.Equal(exact, Stored(dal, Portal, "description"));
        Assert.Contains("4000", error.Message);
    }

    // ---- version, origin, cloud ------------------------------------------------------------------------------------

    /// <summary>Each short text holds 64 characters; 65 is refused and the stored value stays.</summary>
    [Theory]
    [InlineData("version")]
    [InlineData("origin")]
    [InlineData("cloud")]
    public async Task TestShortTextAcceptsSixtyFourCharactersAndRefusesSixtyFive(string field)
    {
        var dal = Seed(nameof(TestShortTextAcceptsSixtyFourCharactersAndRefusesSixtyFive) + field);
        var exact = new string('v', 64);

        var (status, _, _) = await Patch(dal, Portal, $$"""{"{{field}}":"{{exact}}"}""");
        var error = await AssertRefused(dal, field, $"\"{exact}v\"");

        Assert.Equal(200, status);
        Assert.Equal(exact, Stored(dal, Portal, field));
        Assert.Contains("64", error.Message);
    }

    /// <summary>A short text is one line: a line break, a carriage return or a tab inside it is refused.</summary>
    [Theory]
    [InlineData("version", "1.0\n2")]
    [InlineData("origin", "Supplier A\rVendor")]
    [InlineData("cloud", "Region\tA")]
    public async Task TestShortTextIsASingleLine(string field, string value)
    {
        var error = await AssertRefused(Seed(nameof(TestShortTextIsASingleLine) + field), field, Json(value));

        Assert.Contains("single line", error.Message);
    }

    // ---- url, repository -------------------------------------------------------------------------------------------

    /// <summary>A URL holds up to 2000 characters; 2001 is refused and nothing is written.</summary>
    [Theory]
    [InlineData("url")]
    [InlineData("repository")]
    public async Task TestAUrlAcceptsTwoThousandCharactersAndRefusesOneMore(string field)
    {
        var dal = Seed(nameof(TestAUrlAcceptsTwoThousandCharactersAndRefusesOneMore) + field);
        var exact = UrlOfLength(2000);

        var (status, detail, _) = await Patch(dal, Portal, $$"""{"{{field}}":{{Json(exact)}}}""");
        var error = await AssertRefused(dal, field, Json(UrlOfLength(2001)));

        Assert.Equal(200, status);
        Assert.Equal(2000, exact.Length);
        Assert.Contains(detail!.Properties, p => p.Key == field && p.Value == exact);
        Assert.Contains("2000", error.Message);
    }

    /// <summary>http and https URLs are stored exactly as sent (only the surrounding white space every text loses is trimmed).</summary>
    [Theory]
    [InlineData("url", "https://app.example.com/portal?view=summary#top")]
    [InlineData("url", "HTTPS://APP.EXAMPLE.COM/")]
    [InlineData("repository", "http://git.example.test:8080/team/portal")]
    public async Task TestHttpAndHttpsUrlsAreStoredAsSent(string field, string url)
    {
        var dal = Seed(nameof(TestHttpAndHttpsUrlsAreStoredAsSent) + field + url.Length);

        var (status, _, _) = await Patch(dal, Portal, $$"""{"{{field}}":{{Json(" " + url + " ")}}}""");

        Assert.Equal(200, status);
        Assert.Equal(url, Stored(dal, Portal, field));
    }

    /// <summary>
    /// Only <c>http</c> and <c>https</c>: a script, file, data, ftp, ssh or mail URL, and anything that is not an absolute
    /// URL, is refused — a token never stores a link that runs something when a person opens it.
    /// </summary>
    [Theory]
    [InlineData("url", "javascript:alert(1)")]
    [InlineData("url", "JavaScript:void(0)")]
    [InlineData("url", "vbscript:msgbox(1)")]
    [InlineData("url", "file:///etc/hosts")]
    [InlineData("repository", "file://server.example.test/share/repo")]
    [InlineData("url", "data:text/html,<b>x</b>")]
    [InlineData("repository", "ftp://files.example.com/repo")]
    [InlineData("url", "mailto:team@example.com")]
    [InlineData("repository", "ssh://git.example.com/team/portal")]
    [InlineData("url", "app.example.com/portal")]
    [InlineData("url", "//app.example.com/portal")]
    [InlineData("url", "/portal/index")]
    [InlineData("repository", "https://")]
    public async Task TestAUrlOutsideHttpAndHttpsIsRefused(string field, string url)
    {
        var error = await AssertRefused(Seed(nameof(TestAUrlOutsideHttpAndHttpsIsRefused) + field + url),
            field, Json(url), url);

        Assert.Contains("http", error.Message);
    }

    /// <summary>A URL naming a user, with or without a password, is refused: a register's credentials never land in a field.</summary>
    [Theory]
    [InlineData("url", "https://reader:example@app.example.com/")]
    [InlineData("url", "https://reader@app.example.com/")]
    [InlineData("repository", "http://ci:changeme@git.example.test:8080/team/portal")]
    public async Task TestAUrlCarryingAUserOrPasswordIsRefused(string field, string url)
    {
        var error = await AssertRefused(Seed(nameof(TestAUrlCarryingAUserOrPasswordIsRefused) + field + url),
            field, Json(url), url);

        Assert.Contains("user", error.Message);
    }

    /// <summary>A URL is one line with no white space, control or formatting character anywhere in it.</summary>
    [Theory]
    [InlineData("https://app.example.com/a\nb")]
    [InlineData("https://app.example.com/a\tb")]
    [InlineData("https://app.example.com/a b")]
    [InlineData("https://app.example.com/a\u0001b")]
    [InlineData("https://app.example.com/a\u007fb")]
    [InlineData("https://app.example.com/a\u200bb")]
    [InlineData("https://app.example.com/a\u2028b")]
    public async Task TestAUrlWithWhiteSpaceOrControlCharactersIsRefused(string url)
    {
        await AssertRefused(Seed(nameof(TestAUrlWithWhiteSpaceOrControlCharactersIsRefused) + (int)url[25]), "url", Json(url));
    }

    /// <summary>A URL carrying what reads like a credential in its query is refused, as any text that reads like one is.</summary>
    [Fact]
    public async Task TestAUrlCarryingACredentialInItsQueryIsRefused()
    {
        var error = await AssertRefused(Seed(nameof(TestAUrlCarryingACredentialInItsQueryIsRefused)), "url",
            Json("https://app.example.com/feed?token=example"));

        Assert.Contains("credential", error.Message);
    }

    /// <summary>A URL is a JSON string: a number, a flag, null, an array or an object is refused.</summary>
    [Theory]
    [InlineData("7")]
    [InlineData("true")]
    [InlineData("null")]
    [InlineData("[\"https://app.example.com/\"]")]
    [InlineData("{\"href\":\"https://app.example.com/\"}")]
    public async Task TestAUrlAsAnythingButAStringIsRefused(string value)
    {
        await AssertRefused(Seed(nameof(TestAUrlAsAnythingButAStringIsRefused) + value), "url", value);
    }

    /// <summary>An empty URL clears it, as an empty nullable text does.</summary>
    [Fact]
    public async Task TestAnEmptyUrlClearsIt()
    {
        var dal = Seed(nameof(TestAnEmptyUrlClearsIt));
        await Patch(dal, Portal, $$"""{"url":"{{Site}}"}""");

        var (status, _, _) = await Patch(dal, Portal, """{"url":""}""");

        Assert.Equal(200, status);
        Assert.Equal("", Stored(dal, Portal, "url"));
    }

    // ---- usesAI ----------------------------------------------------------------------------------------------------

    /// <summary><c>usesAI</c> takes JSON booleans and stores them as the desktop's form saves a flag.</summary>
    [Fact]
    public async Task TestUsesAiTakesJsonTrueAndFalse()
    {
        var dal = Seed(nameof(TestUsesAiTakesJsonTrueAndFalse));

        var (onStatus, on, _) = await Patch(dal, Portal, """{"usesAI":true}""");
        var storedOn = Stored(dal, Portal, "usesAI");
        var (offStatus, _, _) = await Patch(dal, Portal, """{"usesAI":false}""");

        Assert.Equal((200, 200), (onStatus, offStatus));
        Assert.Equal(("true", "false"), (storedOn, Stored(dal, Portal, "usesAI")));
        Assert.Contains(on!.Properties, p => p is { Key: "usesAI", Value: "true" });
    }

    /// <summary>No coercion: a string, a number or null for <c>usesAI</c> is refused and nothing is written.</summary>
    [Theory]
    [InlineData("\"true\"")]
    [InlineData("\"yes\"")]
    [InlineData("1")]
    [InlineData("null")]
    public async Task TestUsesAiAsAnythingButAJsonBooleanIsRefused(string value)
    {
        var dal = Seed(nameof(TestUsesAiAsAnythingButAJsonBooleanIsRefused) + value);

        await AssertRefused(dal, "usesAI", value);

        Assert.Null(Stored(dal, Portal, "usesAI"));
    }

    // ---- other types, create, upsert, the tag ----------------------------------------------------------------------

    /// <summary>A type whose configuration does not declare the property refuses it, on a create and on an update.</summary>
    [Theory]
    [InlineData("url", "\"https://app.example.com/\"")]
    [InlineData("repository", "\"https://git.example.com/team/unit\"")]
    [InlineData("version", "\"1.0\"")]
    [InlineData("origin", "\"Supplier A\"")]
    [InlineData("cloud", "\"Region A\"")]
    [InlineData("usesAI", "true")]
    [InlineData("description", "\"A unit\"")]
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

    private const string Everything =
        """{"type":"application","parentId":1,"name":"Ledger","description":"Keeps the invented ledger","url":"https://ledger.example.com/","repository":"https://git.example.com/team/ledger","version":"2.4.1","origin":"Supplier A","cloud":"Region A","usesAI":true}""";

    /// <summary>A create takes every new property with the old ones and stores each as sent.</summary>
    [Fact]
    public async Task TestACreateStoresEveryNewProperty()
    {
        var dal = Seed(nameof(TestACreateStoresEveryNewProperty));

        var (status, detail) = Read<SystemicEntityDetail>(await Controller(dal).Create(Body(Everything)));

        Assert.Equal(201, status);
        Assert.Equal(
            [
                ("cloud", "Region A"), ("description", "Keeps the invented ledger"), ("name", "Ledger"), ("origin", "Supplier A"),
                ("repository", "https://git.example.com/team/ledger"), ("url", "https://ledger.example.com/"),
                ("usesAI", "true"), ("version", "2.4.1")
            ],
            detail.Properties.Select(p => (p.Key, p.Value)));
        Assert.Equal(new SystemicWithheldCounts(0, 0, 0, 0), detail.Withheld);
    }

    /// <summary>
    /// A register's daily run with every new field: the first PUT creates, the second — the same body with the answered
    /// ETag — finds it, writes nothing (no row, no audit) and answers the same ETag; a changed URL moves it.
    /// </summary>
    [Fact]
    public async Task TestAPutByExternalWithTheNewFieldsIsIdempotent()
    {
        var dal = Seed(nameof(TestAPutByExternalWithTheNewFieldsIsIdempotent));

        var (firstStatus, first) = Read<SystemicEntityDetail>(await Controller(dal).UpsertByExternal(Provider, "app-0001", Body(Everything)));
        var afterFirst = Counts(dal);
        dal.Scope = EntityScope.ForEntities([Org, Unit, Portal, Person, first.Summary.Id]);
        var (secondStatus, second) = Read<SystemicEntityDetail>(
            await Controller(dal, first.Etag).UpsertByExternal(Provider, "app-0001", Body(Everything)));
        var afterSecond = Counts(dal);
        var (thirdStatus, third) = Read<SystemicEntityDetail>(await Controller(dal, second.Etag).UpsertByExternal(
            Provider, "app-0001", Body(Everything.Replace("https://ledger.example.com/", "https://ledger.example.com/v2"))));

        Assert.Equal((201, 200, 200), (firstStatus, secondStatus, thirdStatus));
        Assert.Equal((first.Summary.Id, first.Etag), (second.Summary.Id, second.Etag));
        Assert.Equal(afterFirst, afterSecond);
        Assert.NotEqual(second.Etag, third.Etag);
        Assert.Equal(third.Etag, await EtagOf(dal, first.Summary.Id));
        Assert.Equal("https://ledger.example.com/v2", Stored(dal, first.Summary.Id, "url"));
    }

    /// <summary>Changing any new property moves the tag, and the answer's tag is what the next read returns.</summary>
    [Theory]
    [InlineData("""{"description":"Changed"}""")]
    [InlineData("""{"url":"https://portal.example.com/"}""")]
    [InlineData("""{"repository":"https://git.example.com/team/portal"}""")]
    [InlineData("""{"version":"3.0"}""")]
    [InlineData("""{"origin":"Supplier B"}""")]
    [InlineData("""{"cloud":"Region B"}""")]
    [InlineData("""{"usesAI":false}""")]
    public async Task TestTheEtagCoversEachNewProperty(string json)
    {
        var dal = Seed(nameof(TestTheEtagCoversEachNewProperty) + json);
        var etag = await EtagOf(dal, Portal);

        var (status, detail, _) = await Patch(dal, Portal, json);

        Assert.Equal(200, status);
        Assert.NotEqual(etag, detail!.Etag);
        Assert.Equal(detail.Etag, await EtagOf(dal, Portal));
    }

    /// <summary>
    /// The bodies a client sent before T692 still work and leave the new properties as they are; an application that
    /// holds none of them keeps the tag it had.
    /// </summary>
    [Fact]
    public async Task TestOldBodiesStillWorkAndLeaveTheNewPropertiesAlone()
    {
        var dal = Seed(nameof(TestOldBodiesStillWorkAndLeaveTheNewPropertiesAlone));
        var untouched = await EtagOf(dal, Portal);
        var (sameStatus, same, _) = await Patch(dal, Portal, """{"name":"Portal","technology":"Invented stack"}""");
        await Patch(dal, Portal, """{"url":"https://portal.example.com/","usesAI":true}""");

        var (status, detail, _) = await Patch(dal, Portal, """{"name":"Portal 2","environment":"Production"}""");

        Assert.Equal((200, untouched), (sameStatus, same!.Etag));
        Assert.Equal(200, status);
        Assert.Equal(("https://portal.example.com/", "true"), (Stored(dal, Portal, "url"), Stored(dal, Portal, "usesAI")));
        Assert.Contains(detail!.Properties, p => p is { Key: "url", Value: "https://portal.example.com/" });
    }

    // ---- Types -----------------------------------------------------------------------------------------------------

    /// <summary><c>Types</c> reports each application property with its kind (<c>url</c> for the two links), limit and one-line rule.</summary>
    [Fact]
    public async Task TestTypesReportTheNewPropertiesWithTheirKindAndLimit()
    {
        var (_, types) = Read<List<SystemicEntityType>>(
            await Controller(Seed(nameof(TestTypesReportTheNewPropertiesWithTheirKindAndLimit))).Types());
        var application = types.Single(t => t.Name == "application");

        Assert.Equal(
            [
                new SystemicWritableProperty("active", "boolean", null),
                new SystemicWritableProperty("cloud", "text", 64, SingleLine: true),
                new SystemicWritableProperty("description", "text", 4000),
                new SystemicWritableProperty("environment", "text", 64),
                new SystemicWritableProperty("name", "text", 250),
                new SystemicWritableProperty("origin", "text", 64, SingleLine: true),
                new SystemicWritableProperty("repository", "url", 2000, SingleLine: true),
                new SystemicWritableProperty("technology", "text", 250),
                new SystemicWritableProperty("url", "url", 2000, SingleLine: true),
                new SystemicWritableProperty("usesAI", "boolean", null),
                new SystemicWritableProperty("version", "text", 64, SingleLine: true)
            ],
            application.WritablePropertyDetails);
        Assert.Equal(application.WritablePropertyDetails.Select(p => p.Key), application.WritableProperties);
        Assert.All(new[] { "url", "repository", "version", "origin", "cloud", "usesAI", "description" },
            key => Assert.Contains(key, application.ExposedProperties));
        Assert.DoesNotContain(types.Where(t => t.Name != "application").SelectMany(t => t.WritablePropertyDetails),
            p => p.Type == "url");
    }
}
