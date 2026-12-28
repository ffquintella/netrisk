using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using API.Controllers.Systemic;
using API.Tests.Mock;
using DAL.Context;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Model.Systemic;
using NSubstitute;
using Serilog;
using ServerServices.Services;
using ServerServices.Systemic;
using Xunit;

namespace API.Tests.APITests;

/// <summary>
/// T689 (S82 D6): an entity's tags on <c>/Systemic/v1/Entities</c> — at most 10 lower-case one-line names up to 64, a
/// replace-the-set field on <c>POST</c>, <c>PATCH</c> and <c>PUT by-external</c>, part of the ETag, read in the summary and
/// the detail, the <c>?tag=</c> filter, and the daily cap on new tags — through the real service over an in-memory database
/// and the real entity configuration. The caller sees the organization, the portal, the person and the plain application
/// (1, 2, 4, 6); the billing application (3) and the second organization (5) exist but are outside it. Every name is invented.
/// </summary>
[TestSubject(typeof(SystemicEntitiesController))]
public class SystemicEntityTagsTest : BaseControllerTest
{
    private const int Org = 1, Portal = 2, Billing = 3, Person = 4, OtherOrg = 5, Plain = 6, Actor = 7;
    private const int Prod = 101, Pci = 102, Unused = 103, BillingOnly = 104, RiskLabel = 105;
    private const string Provider = "ExampleCmdb";
    private const string CapSetting = "systemic_api_max_new_tags_per_day";

    private static readonly DateTime LongAgo = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static InMemoryDalService Seed(string name, Action<NRDbContext>? more = null)
    {
        var dal = new InMemoryDalService(nameof(SystemicEntityTagsTest) + "." + name);
        using var ctx = dal.GetContext();
        void Add(int id, string type, int? parent, string label, string? externalId = null)
        {
            ctx.Entities.Add(new Entity
            {
                Id = id, DefinitionName = type, DefinitionVersion = "2.12", Status = "active", Parent = parent,
                CreatedBy = 1, UpdatedBy = 1, ExternalProvider = externalId is null ? null : Provider, ExternalId = externalId
            });
            ctx.EntitiesProperties.Add(new EntitiesProperty
                { Entity = id, Type = "name", Value = label, OldValue = "", Name = $"name-{id}" });
        }

        Add(Org, "organization", null, "Organization A");
        Add(Portal, "application", Org, "Portal", "app-0001");
        Add(Billing, "application", OtherOrg, "Billing");
        Add(Person, "person", Org, "Pat Example", "person-0001");
        Add(OtherOrg, "organization", null, "Organization B");
        Add(Plain, "application", Org, "Plain");

        // A tag created long ago, a legacy one with no creation time, and one only an entity outside the scope carries.
        ctx.Tags.AddRange(
            new Tag { Id = Prod, Tag1 = "prod", CreatedAt = LongAgo }, new Tag { Id = Pci, Tag1 = "pci", CreatedAt = LongAgo },
            new Tag { Id = Unused, Tag1 = "unused" }, new Tag { Id = BillingOnly, Tag1 = "billing-only", CreatedAt = LongAgo },
            new Tag { Id = RiskLabel, Tag1 = "risk-label" });
        void Tagged(int tag, int taggee, string type = TagsTaggee.EntityTaggee) =>
            ctx.TagsTaggees.Add(new TagsTaggee { TagId = tag, TaggeeId = taggee, Type = type });
        Tagged(Pci, Portal);
        Tagged(Prod, Portal);
        Tagged(Prod, Billing);
        Tagged(BillingOnly, Billing);
        // A person's record never shows one, even one written outside this API; and another module's row on the same id
        // is not an entity tag.
        Tagged(Prod, Person);
        Tagged(RiskLabel, Plain, "risk");
        more?.Invoke(ctx);
        ctx.SaveChanges();
        dal.Scope = EntityScope.ForEntities([Org, Portal, Person, Plain]);
        return dal;
    }

    private static SystemicEntitiesController Controller(IDalService dal, string? ifMatch = null,
        string? ifNoneMatch = null)
    {
        var service = new SystemicEntitiesService(dal, new EntitiesService(Substitute.For<ILogger>(), dal));
        var controller = ResolveController<SystemicEntitiesController>(s => s.AddSingleton<ISystemicEntitiesService>(service));
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Sid, Actor.ToString())], "test"))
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

    private static (int Tags, int Taggees, int Entities, int Audits) Counts(InMemoryDalService dal)
    {
        using var ctx = dal.GetContext(bypassEntityScope: true);
        return (ctx.Tags.Count(), ctx.TagsTaggees.Count(), ctx.Entities.Count(), ctx.Audits.Count());
    }

    /// <summary>The names on an entity's tag rows, as stored, in ordinal order.</summary>
    private static List<string> Stored(InMemoryDalService dal, int id)
    {
        using var ctx = dal.GetContext(bypassEntityScope: true);
        return (from link in ctx.TagsTaggees
                join tag in ctx.Tags on link.TagId equals tag.Id
                where link.TaggeeId == id && link.Type == TagsTaggee.EntityTaggee
                select tag.Tag1).AsEnumerable().Order(StringComparer.Ordinal).ToList();
    }

    private static async Task<SystemicEntityDetail> Detail(InMemoryDalService dal, int id) =>
        Read<SystemicEntityDetail>(await Controller(dal).Get(id)).Value;

    private static async Task<(int Status, SystemicError Error)> Refused(InMemoryDalService dal, int id, string json)
    {
        var etag = (await Detail(dal, id)).Etag;
        return Read<SystemicError>(await Controller(dal, etag).Update(id, Body(json)));
    }

    private static string Names(int count, int length = 8) =>
        "[" + string.Join(",", Enumerable.Range(0, count).Select(i => $"\"{i.ToString().PadLeft(length, 't')}\"")) + "]";

    private const string NewApp = """{"type":"application","parentId":1,"name":"Inventory","tags":["web","prod","web"]}""";

    // ---- read -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestTheSummaryAndTheDetailCarryTheEntitysOwnTagsInOrdinalOrder()
    {
        var dal = Seed(nameof(TestTheSummaryAndTheDetailCarryTheEntitysOwnTagsInOrdinalOrder));

        var detail = await Detail(dal, Portal);
        var (_, page) = Read<SystemicPage<SystemicEntitySummary>>(await Controller(dal).List(type: "application"));

        Assert.Equal(["pci", "prod"], detail.Summary.Tags);
        Assert.Equal(["pci", "prod"], page.Items.Single(i => i.Id == Portal).Tags);
        // Another module's row on the same id is not an entity's tag, and an entity without any reads an empty list.
        Assert.Empty(page.Items.Single(i => i.Id == Plain).Tags);
    }

    /// <summary>The person floor (S82 D2, D6): a person's record never shows a tag, even one stored outside this API.</summary>
    [Fact]
    public async Task TestAPersonsRecordNeverShowsATag()
    {
        var dal = Seed(nameof(TestAPersonsRecordNeverShowsATag));

        Assert.Empty((await Detail(dal, Person)).Summary.Tags);
        var (_, people) = Read<SystemicPage<SystemicEntitySummary>>(await Controller(dal).List(type: "person"));
        Assert.Empty(Assert.Single(people.Items).Tags);
        var (_, tagged) = Read<SystemicPage<SystemicEntitySummary>>(await Controller(dal).List(tags: ["prod"]));
        Assert.DoesNotContain(Person, tagged.Items.Select(i => i.Id));
    }

    /// <summary>
    /// The tag is part of the ETag (S82 D6), and an entity without tags hashes exactly as it did before them: removing the
    /// last one gives back the tag the entity had with none.
    /// </summary>
    [Fact]
    public async Task TestTheEtagCoversTheTagsAndAnEntityWithoutThemKeepsItsTag()
    {
        var dal = Seed(nameof(TestTheEtagCoversTheTagsAndAnEntityWithoutThemKeepsItsTag));
        var bare = await Detail(dal, Plain);

        var (tagStatus, tagged) = Read<SystemicEntityDetail>(await Controller(dal, bare.Etag).Update(Plain, Body("""{"tags":["web"]}""")));
        var (retagStatus, retagged) = Read<SystemicEntityDetail>(await Controller(dal, tagged.Etag).Update(Plain, Body("""{"tags":["api"]}""")));
        var (clearStatus, cleared) = Read<SystemicEntityDetail>(await Controller(dal, retagged.Etag).Update(Plain, Body("""{"tags":[]}""")));

        Assert.Equal((200, 200, 200), (tagStatus, retagStatus, clearStatus));
        Assert.NotEqual(bare.Etag, tagged.Etag);
        Assert.NotEqual(tagged.Etag, retagged.Etag);
        Assert.Equal(bare.Etag, cleared.Etag);
        Assert.Equal(cleared.Etag, (await Detail(dal, Plain)).Etag);
    }

    // ---- filter ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestTheFilterIsExactAndEveryTagNamedMustBeCarried()
    {
        var dal = Seed(nameof(TestTheFilterIsExactAndEveryTagNamedMustBeCarried), ctx =>
            ctx.TagsTaggees.Add(new TagsTaggee { TagId = Prod, TaggeeId = Plain, Type = TagsTaggee.EntityTaggee }));

        var (_, prod) = Read<SystemicPage<SystemicEntitySummary>>(await Controller(dal).List(tags: ["prod"]));
        var (_, both) = Read<SystemicPage<SystemicEntitySummary>>(await Controller(dal).List(tags: ["prod", "pci"]));
        var (_, twice) = Read<SystemicPage<SystemicEntitySummary>>(await Controller(dal).List(tags: ["pci", "pci"]));
        var (_, prefix) = Read<SystemicPage<SystemicEntitySummary>>(await Controller(dal).List(tags: ["pro"]));

        // Billing carries prod too, outside the scope; the person carries it, and never matches.
        Assert.Equal([Portal, Plain], prod.Items.Select(i => i.Id));
        Assert.Equal(2, prod.Total);
        Assert.Equal([Portal], both.Items.Select(i => i.Id));
        Assert.Equal([Portal], twice.Items.Select(i => i.Id));
        Assert.Empty(prefix.Items);
    }

    /// <summary>
    /// The filter reads nothing an entity in the scope does not carry (S82 D6): a tag only an entity outside the scope
    /// carries, one nobody carries and one that does not exist answer the same empty page.
    /// </summary>
    [Fact]
    public async Task TestATagCarriedOnlyOutsideTheScopeAnswersLikeOneThatDoesNotExist()
    {
        var dal = Seed(nameof(TestATagCarriedOnlyOutsideTheScopeAnswersLikeOneThatDoesNotExist));

        var answers = new List<SystemicPage<SystemicEntitySummary>>();
        foreach (var tag in new[] { "billing-only", "unused", "no-such-tag", "risk-label" })
            answers.Add(Read<SystemicPage<SystemicEntitySummary>>(await Controller(dal).List(tags: [tag])).Value);

        Assert.All(answers, page => Assert.Equal((0, 0), (page.Items.Count, page.Total)));
    }

    [Theory]
    [InlineData(5, 200)]
    [InlineData(6, 400)]
    public async Task TestTheFilterTakesUpToFiveTags(int count, int expected)
    {
        var dal = Seed(nameof(TestTheFilterTakesUpToFiveTags) + count);

        var result = await Controller(dal).List(tags: Enumerable.Range(0, count).Select(i => $"t{i}").ToArray());

        var status = Assert.IsAssignableFrom<ObjectResult>(result).StatusCode ?? 200;
        Assert.Equal(expected, status);
        if (expected == 400) Assert.Equal("invalid_parameter", Read<SystemicError>(result).Value.Error);
    }

    [Theory]
    [InlineData("Prod")]
    [InlineData("-prod")]
    [InlineData("prod env")]
    [InlineData("")]
    [InlineData("prod\n")]
    [InlineData("prõd")]
    public async Task TestAFilterTagOutsideThePatternIsRefused(string tag)
    {
        var dal = Seed(nameof(TestAFilterTagOutsideThePatternIsRefused) + tag.GetHashCode());

        var (status, error) = Read<SystemicError>(await Controller(dal).List(tags: [tag]));

        Assert.Equal((400, "invalid_parameter"), (status, error.Error));
    }

    [Fact]
    public async Task TestAFilterTagOf64CharactersIsAcceptedAnd65Refused()
    {
        var dal = Seed(nameof(TestAFilterTagOf64CharactersIsAcceptedAnd65Refused));

        Assert.Equal(200, Assert.IsAssignableFrom<ObjectResult>(await Controller(dal).List(tags: [new string('a', 64)])).StatusCode ?? 200);
        Assert.Equal(400, Read<SystemicError>(await Controller(dal).List(tags: [new string('a', 65)])).Status);
    }

    // ---- write: the set -----------------------------------------------------------------------------------------------

    /// <summary>A create takes the tags, duplicates collapsed; a missing name becomes a tag row stamped now, an existing one is reused.</summary>
    [Fact]
    public async Task TestACreateTakesTheTagsReusingExistingOnesAndCreatingTheRest()
    {
        var dal = Seed(nameof(TestACreateTakesTheTagsReusingExistingOnesAndCreatingTheRest));
        var before = Counts(dal);

        var (status, created) = Read<SystemicEntityDetail>(await Controller(dal).Create(Body(NewApp)));

        Assert.Equal(201, status);
        Assert.Equal(["prod", "web"], created.Summary.Tags);
        Assert.Equal(["prod", "web"], Stored(dal, created.Summary.Id));
        Assert.Equal((before.Tags + 1, before.Taggees + 2), (Counts(dal).Tags, Counts(dal).Taggees));
        using var ctx = dal.GetContext(bypassEntityScope: true);
        var web = ctx.Tags.Single(t => t.Tag1 == "web");
        Assert.NotNull(web.CreatedAt);
        Assert.True(DateTime.UtcNow - web.CreatedAt!.Value < TimeSpan.FromMinutes(1), $"created at {web.CreatedAt:O}");
        Assert.Single(ctx.Tags.Where(t => t.Tag1 == "prod"));
    }

    /// <summary>A body without <c>tags</c> works as before T689: no tag is written and none is read.</summary>
    [Fact]
    public async Task TestABodyWithoutTagsStillWorksAndWritesNoTag()
    {
        var dal = Seed(nameof(TestABodyWithoutTagsStillWorksAndWritesNoTag));
        var before = Counts(dal);

        var (createStatus, created) = Read<SystemicEntityDetail>(await Controller(dal).Create(Body(
            """{"type":"application","parentId":1,"name":"Untagged"}""")));
        var portal = await Detail(dal, Portal);
        var (patchStatus, patched) = Read<SystemicEntityDetail>(await Controller(dal, portal.Etag).Update(Portal,
            Body("""{"name":"Portal renamed"}""")));

        Assert.Equal((201, 200), (createStatus, patchStatus));
        Assert.Empty(created.Summary.Tags);
        Assert.Equal(["pci", "prod"], patched.Summary.Tags);
        Assert.Equal((before.Tags, before.Taggees), (Counts(dal).Tags, Counts(dal).Taggees));
    }

    /// <summary><c>tags</c> replaces the set: what the body leaves out goes, what it adds comes, the shared tag row stays.</summary>
    [Fact]
    public async Task TestAPatchReplacesTheSetAndLeavesTheSharedTagRows()
    {
        var dal = Seed(nameof(TestAPatchReplacesTheSetAndLeavesTheSharedTagRows));
        var before = Counts(dal);

        var (status, patched) = Read<SystemicEntityDetail>(await Controller(dal, (await Detail(dal, Portal)).Etag)
            .Update(Portal, Body("""{"tags":["prod","web"]}""")));

        Assert.Equal(200, status);
        Assert.Equal(["prod", "web"], patched.Summary.Tags);
        Assert.Equal(["prod", "web"], Stored(dal, Portal));
        Assert.Equal((before.Tags + 1, before.Taggees), (Counts(dal).Tags, Counts(dal).Taggees));
        using var ctx = dal.GetContext(bypassEntityScope: true);
        Assert.Single(ctx.Tags.Where(t => t.Tag1 == "pci"));
        Assert.Equal(Actor, ctx.Entities.Single(e => e.Id == Portal).UpdatedBy);
    }

    [Fact]
    public async Task TestAnEmptyListClearsTheEntitysTagsOnly()
    {
        var dal = Seed(nameof(TestAnEmptyListClearsTheEntitysTagsOnly));
        var before = Counts(dal);

        var (status, cleared) = Read<SystemicEntityDetail>(await Controller(dal, (await Detail(dal, Portal)).Etag)
            .Update(Portal, Body("""{"tags":[]}""")));

        Assert.Equal(200, status);
        Assert.Empty(cleared.Summary.Tags);
        Assert.Empty(Stored(dal, Portal));
        // Billing's, the person's and the other module's rows are untouched, and no tag row is deleted.
        Assert.Equal((before.Tags, before.Taggees - 2), (Counts(dal).Tags, Counts(dal).Taggees));
        Assert.Equal(["billing-only", "prod"], Stored(dal, Billing));
    }

    /// <summary>The same set in another order, or with a duplicate, changes nothing: 200, the same ETag, no row, no audit.</summary>
    [Fact]
    public async Task TestTheSameSetIsANoOp()
    {
        var dal = Seed(nameof(TestTheSameSetIsANoOp));
        var portal = await Detail(dal, Portal);
        var before = Counts(dal);

        var (status, same) = Read<SystemicEntityDetail>(await Controller(dal, portal.Etag)
            .Update(Portal, Body("""{"tags":["prod","pci","prod"]}""")));

        Assert.Equal(200, status);
        Assert.Equal(portal.Etag, same.Etag);
        Assert.Equal(before, Counts(dal));
    }

    /// <summary>A change of tags alone is an audited write of the entity: the link rows' trail and the entity's last writer.</summary>
    [Fact]
    public async Task TestAChangeOfTagsIsAudited()
    {
        var dal = Seed(nameof(TestAChangeOfTagsIsAudited));
        var before = Counts(dal);

        await Controller(dal, (await Detail(dal, Plain)).Etag).Update(Plain, Body("""{"tags":["prod"]}"""));

        using var ctx = dal.GetContext(bypassEntityScope: true);
        Assert.True(Counts(dal).Audits > before.Audits, "a tag change writes an audit row");
        Assert.Contains(ctx.Audits.ToList(), a => a.TableName == nameof(TagsTaggee));
        Assert.Equal(Actor, ctx.Entities.Single(e => e.Id == Plain).UpdatedBy);
    }

    // ---- write: limits --------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(10, 200)]
    [InlineData(11, 400)]
    public async Task TestATagListHoldsAtMostTen(int count, int expected)
    {
        var dal = Seed(nameof(TestATagListHoldsAtMostTen) + count);
        var before = Counts(dal);
        var etag = (await Detail(dal, Plain)).Etag;

        var result = await Controller(dal, etag).Update(Plain, Body($$"""{"tags":{{Names(count)}}}"""));

        Assert.Equal(expected, Assert.IsAssignableFrom<ObjectResult>(result).StatusCode ?? 200);
        if (expected == 200)
        {
            Assert.Equal(10, Read<SystemicEntityDetail>(result).Value.Summary.Tags.Count);
            return;
        }
        Assert.Equal("invalid_field", Read<SystemicError>(result).Value.Error);
        Assert.Equal(before, Counts(dal));
    }

    /// <summary>Counted as sent (T686's rule): eleven names of which two repeat are still refused.</summary>
    [Fact]
    public async Task TestElevenNamesWithADuplicateAreStillRefused()
    {
        var dal = Seed(nameof(TestElevenNamesWithADuplicateAreStillRefused));
        var before = Counts(dal);

        var (status, error) = await Refused(dal, Plain,
            """{"tags":["a","b","c","d","e","f","g","h","i","j","a"]}""");

        Assert.Equal((400, "invalid_field"), (status, error.Error));
        Assert.Equal(before, Counts(dal));
    }

    [Theory]
    [InlineData(64, 200)]
    [InlineData(65, 400)]
    public async Task TestATagHoldsAtMost64Characters(int length, int expected)
    {
        var dal = Seed(nameof(TestATagHoldsAtMost64Characters) + length);
        var etag = (await Detail(dal, Plain)).Etag;

        var result = await Controller(dal, etag).Update(Plain, Body($$"""{"tags":["{{new string('a', length)}}"]}"""));

        Assert.Equal(expected, Assert.IsAssignableFrom<ObjectResult>(result).StatusCode ?? 200);
        if (expected == 200) Assert.Equal([new string('a', 64)], Stored(dal, Plain));
    }

    [Theory]
    [InlineData("""{"tags":["Prod"]}""")]
    [InlineData("""{"tags":["-prod"]}""")]
    [InlineData("""{"tags":[".prod"]}""")]
    [InlineData("""{"tags":["prod env"]}""")]
    [InlineData("""{"tags":[" prod"]}""")]
    [InlineData("""{"tags":["prod\n"]}""")]
    [InlineData("""{"tags":["prod\tx"]}""")]
    [InlineData("""{"tags":["prõd"]}""")]
    [InlineData("""{"tags":["pro/d"]}""")]
    [InlineData("""{"tags":[""]}""")]
    [InlineData("""{"tags":[7]}""")]
    [InlineData("""{"tags":[null]}""")]
    [InlineData("""{"tags":null}""")]
    [InlineData("""{"tags":"prod"}""")]
    [InlineData("""{"tags":{"name":"prod"}}""")]
    public async Task TestATagOutsideThePatternOrAMalformedListIsRefused(string body)
    {
        var dal = Seed(nameof(TestATagOutsideThePatternOrAMalformedListIsRefused) + body.GetHashCode());
        var before = Counts(dal);

        var (status, error) = await Refused(dal, Plain, body);

        Assert.Equal((400, "invalid_field"), (status, error.Error));
        Assert.Contains("'tags'", error.Message);
        Assert.Equal(before, Counts(dal));
    }

    /// <summary>The body stays strict: a near-miss field name is unknown, not a tag.</summary>
    [Fact]
    public async Task TestTheBodyIsStillStrict()
    {
        var dal = Seed(nameof(TestTheBodyIsStillStrict));

        var (status, error) = await Refused(dal, Plain, """{"tag":["prod"]}""");

        Assert.Equal((400, "unknown_field"), (status, error.Error));
    }

    // ---- write: scope and the person floor --------------------------------------------------------------------------------

    [Fact]
    public async Task TestTaggingAnEntityOutsideTheScopeIsNotFoundAndWritesNothing()
    {
        var dal = Seed(nameof(TestTaggingAnEntityOutsideTheScopeIsNotFoundAndWritesNothing));
        var before = Counts(dal);

        var foreign = Read<SystemicError>(await Controller(dal, "\"x\"").Update(Billing, Body("""{"tags":["web"]}""")));
        var missing = Read<SystemicError>(await Controller(dal, "\"x\"").Update(999, Body("""{"tags":["web"]}""")));

        Assert.Equal(404, foreign.Status);
        Assert.Equal(missing, foreign);
        Assert.Equal(before, Counts(dal));
    }

    /// <summary>
    /// T702: a person's tags are written by <c>PATCH</c> and by the upsert as any entity's are — replaced, and left alone when
    /// they are already the ones named — while a person is still answered by id and name only, so they read back empty.
    /// </summary>
    [Fact]
    public async Task TestAPersonsTagsAreWrittenAndStillReadEmpty()
    {
        var dal = Seed(nameof(TestAPersonsTagsAreWrittenAndStillReadEmpty));
        var etag = (await Detail(dal, Person)).Etag;

        var (patched, detail) = Read<SystemicEntityDetail>(await Controller(dal, etag).Update(Person, Body("""{"tags":["pci"]}""")));
        var afterPatch = Counts(dal);
        var (repeated, _) = Read<SystemicEntityDetail>(await Controller(dal, detail.Etag)
            .UpsertByExternal(Provider, "person-0001", Body("""{"tags":["pci"]}""")));

        Assert.Equal((200, 200), (patched, repeated));
        Assert.Empty(detail.Summary.Tags);
        Assert.Equal(["pci"], Stored(dal, Person));
        Assert.Equal(afterPatch, Counts(dal));
    }

    // ---- upsert ------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The idempotence proof with tags (S82 D1.5, D6): the second of two equal PUTs answers 200 with the first one's ETag,
    /// writes no row and no audit, and the tags are read back as sent, sorted.
    /// </summary>
    [Fact]
    public async Task TestTwoEqualPutsWithTagsWriteOnceAndAnswerTheSameEtag()
    {
        var dal = Seed(nameof(TestTwoEqualPutsWithTagsWriteOnceAndAnswerTheSameEtag));
        const string body = """{"type":"application","parentId":1,"name":"Inventory","tags":["web","prod"]}""";

        var (firstStatus, first) = Read<SystemicEntityDetail>(await Controller(dal).UpsertByExternal(Provider, "app-0100", Body(body)));
        var afterFirst = Counts(dal);
        dal.Scope = EntityScope.ForEntities([Org, Portal, Person, Plain, first.Summary.Id]);
        var (secondStatus, second) = Read<SystemicEntityDetail>(await Controller(dal, first.Etag)
            .UpsertByExternal(Provider, "app-0100", Body(body)));

        Assert.Equal((201, 200), (firstStatus, secondStatus));
        Assert.Equal(["prod", "web"], first.Summary.Tags);
        Assert.Equal(first.Etag, second.Etag);
        Assert.Equal(afterFirst, Counts(dal));
    }

    [Fact]
    public async Task TestAPutThatFindsTheEntityReplacesItsTags()
    {
        var dal = Seed(nameof(TestAPutThatFindsTheEntityReplacesItsTags));
        var portal = await Detail(dal, Portal);

        var (status, updated) = Read<SystemicEntityDetail>(await Controller(dal, portal.Etag)
            .UpsertByExternal(Provider, "app-0001", Body("""{"tags":["web"]}""")));

        Assert.Equal(200, status);
        Assert.Equal(["web"], updated.Summary.Tags);
        Assert.NotEqual(portal.Etag, updated.Etag);
        Assert.Equal(updated.Etag, (await Detail(dal, Portal)).Etag);
    }

    // ---- the daily cap on new tags ------------------------------------------------------------------------------------------

    /// <summary>
    /// The cap counts the tags created in the last 24 hours across every caller (S82 D6): two new ones fit under a cap of 3
    /// with one made an hour ago, three do not — 409 <c>tag_quota_exceeded</c>, nothing written — and a tag made 25 hours
    /// ago, an existing one reused, or a legacy one without a creation time is not counted.
    /// </summary>
    [Fact]
    public async Task TestTheDailyCapCountsOnlyNewTagsOfTheLast24Hours()
    {
        var dal = Seed(nameof(TestTheDailyCapCountsOnlyNewTagsOfTheLast24Hours), ctx =>
        {
            ctx.Settings.Add(new Setting { Name = CapSetting, Value = "3" });
            ctx.Tags.Add(new Tag { Id = 201, Tag1 = "made-an-hour-ago", CreatedAt = DateTime.UtcNow.AddHours(-1) });
            ctx.Tags.Add(new Tag { Id = 202, Tag1 = "made-yesterday", CreatedAt = DateTime.UtcNow.AddHours(-25) });
        });
        var before = Counts(dal);

        var (overStatus, over) = await Refused(dal, Plain, """{"tags":["new-1","new-2","new-3","prod","unused"]}""");
        Assert.Equal((409, "tag_quota_exceeded"), (overStatus, over.Error));
        Assert.Equal(before, Counts(dal));

        var etag = (await Detail(dal, Plain)).Etag;
        var (status, tagged) = Read<SystemicEntityDetail>(await Controller(dal, etag).Update(Plain,
            Body("""{"tags":["new-1","new-2","prod","unused","made-yesterday"]}""")));
        Assert.Equal(200, status);
        Assert.Equal(["made-yesterday", "new-1", "new-2", "prod", "unused"], tagged.Summary.Tags);
        Assert.Equal(before.Tags + 2, Counts(dal).Tags);

        // The cap is now reached: any further new tag is refused, an existing one is still taken.
        var (fullStatus, full) = await Refused(dal, Portal, """{"tags":["new-4"]}""");
        Assert.Equal((409, "tag_quota_exceeded"), (fullStatus, full.Error));
        var (reuseStatus, _) = Read<SystemicEntityDetail>(await Controller(dal, (await Detail(dal, Portal)).Etag)
            .Update(Portal, Body("""{"tags":["new-1"]}""")));
        Assert.Equal(200, reuseStatus);
    }

    /// <summary>Without the setting the cap is 100: the 101st tag of the last 24 hours is refused, on create as well.</summary>
    [Fact]
    public async Task TestTheDefaultCapIs100()
    {
        var dal = Seed(nameof(TestTheDefaultCapIs100), ctx =>
        {
            for (var i = 0; i < 99; i++)
                ctx.Tags.Add(new Tag { Id = 300 + i, Tag1 = $"recent-{i}", CreatedAt = DateTime.UtcNow.AddMinutes(-5) });
        });
        var before = Counts(dal);

        var (overStatus, over) = Read<SystemicError>(await Controller(dal).Create(Body(
            """{"type":"application","parentId":1,"name":"Inventory","tags":["new-a","new-b"]}""")));
        Assert.Equal((409, "tag_quota_exceeded"), (overStatus, over.Error));
        Assert.Equal(before, Counts(dal));

        var (status, _) = Read<SystemicEntityDetail>(await Controller(dal).Create(Body(
            """{"type":"application","parentId":1,"name":"Inventory","tags":["new-a"]}""")));
        Assert.Equal(201, status);
    }

    /// <summary>A cap of 0 stops every new tag and still lets a caller use the existing ones.</summary>
    [Fact]
    public async Task TestACapOfZeroAllowsOnlyExistingTags()
    {
        var dal = Seed(nameof(TestACapOfZeroAllowsOnlyExistingTags), ctx =>
            ctx.Settings.Add(new Setting { Name = CapSetting, Value = "0" }));

        var (overStatus, over) = await Refused(dal, Plain, """{"tags":["web"]}""");
        var (status, _) = Read<SystemicEntityDetail>(await Controller(dal, (await Detail(dal, Plain)).Etag)
            .Update(Plain, Body("""{"tags":["prod"]}""")));

        Assert.Equal((409, "tag_quota_exceeded"), (overStatus, over.Error));
        Assert.Equal(200, status);
    }

    /// <summary>
    /// A double over the seeded database whose contexts lose the race on <c>tags_taggees</c>' unique key: a save that adds a
    /// link throws what MariaDB's 1062 on <c>tag_taggee_unique</c> becomes, as when another write added the same link first.
    /// </summary>
    private sealed class LosingTheLinkRaceDal(string databaseName, EntityScope scope) : IDalService
    {
        private sealed class LosingContext(DbContextOptions<NRDbContext> options) : AuditableContext(options)
        {
            public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
                ChangeTracker.Entries<TagsTaggee>().Any(e => e.State == EntityState.Added)
                    ? throw new DbUpdateException("An error occurred while saving the entity changes.",
                        new InvalidOperationException("Duplicate entry '102-2-entity' for key 'tag_taggee_unique'"))
                    : base.SaveChangesAsync(cancellationToken);
        }

        public AuditableContext GetContext(bool withIdentity = true, bool bypassEntityScope = false) =>
            new LosingContext(new DbContextOptionsBuilder<NRDbContext>().UseInMemoryDatabase(databaseName).EnableSensitiveDataLogging().Options)
                { EntityScope = bypassEntityScope ? EntityScope.Unrestricted : scope };

        public EntityScope GetCurrentEntityScope() => scope;
    }

    /// <summary>
    /// S82 review: two writes adding the same tag to one entity together — the unique key lets one in — answered 500 to the
    /// other. It is a lost race on the entity's version, so it answers as a stale If-Match does: 412 with the current tag,
    /// and nothing of the loser's is left on the entity.
    /// </summary>
    [Fact]
    public async Task TestALostRaceOnTheSameTagAnswers412WithTheCurrentEtag()
    {
        var dal = Seed(nameof(TestALostRaceOnTheSameTagAnswers412WithTheCurrentEtag));
        var etag = (await Detail(dal, Plain)).Etag;
        var racing = new LosingTheLinkRaceDal(nameof(SystemicEntityTagsTest) + "." + nameof(TestALostRaceOnTheSameTagAnswers412WithTheCurrentEtag),
            dal.Scope);

        var (status, error) = Read<SystemicError>(await Controller(racing, etag).Update(Plain, Body("""{"tags":["prod"]}""")));

        Assert.Equal((412, "precondition_failed"), (status, error.Error));
        Assert.Equal(etag, error.Etag);
        Assert.Empty(Stored(dal, Plain));
    }
}
