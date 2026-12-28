using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using ClientServices.Http;
using ClientServices.Interfaces;
using ClientServices.Services;
using ClientServices.Tests.DI;
using ClientServices.Tests.Mock;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Model.Entities;
using Model.Exceptions;
using NSubstitute;
using RestSharp;
using Xunit;

namespace ClientServices.Tests.Services;

/// <summary>
/// T676 (S81 §4, §5): <c>GetSkeletonFromServerAsync</c> — null only when the server has no such route, every other failure
/// thrown so the caller fails closed, nothing read from or written to the client's cache, and one request at a time per
/// agent and query, never one sent before the call.
/// </summary>
[TestSubject(typeof(EntitiesRestService))]
public class EntitySkeletonRestServiceTest
{
    private const string Route = "/Entities/Skeleton/v1";
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private readonly StubRestBackend _backend = new() { ThrowsOnErrorResponses = true }; // as the production client is built
    private readonly IMemoryCacheService _cache = Substitute.For<IMemoryCacheService>();
    private readonly IAuthenticationService _authentication = Substitute.For<IAuthenticationService>();
    private readonly IEntitiesService _service;

    public EntitySkeletonRestServiceTest() => _service = ServiceRegistration.GetServiceProvider(s =>
    {
        s.AddSingleton<IRestService>(_backend);
        s.AddSingleton(_cache);
        s.AddSingleton(_authentication);
    }).GetRequiredService<IEntitiesService>();

    private static EntitySkeletonDto Skeleton(string type = "application") => new()
    {
        SchemaVersion = EntitySkeletonDto.CurrentSchemaVersion, CatalogueIncluded = true,
        Rows =
        [
            new EntitySkeletonRow { Id = 1, ParentId = null, Type = type, Classification = ["2", ""] },
            new EntitySkeletonRow
            {
                Id = 3, ParentId = 1, Type = "organizationData",
                Catalogue = new EntitySkeletonCatalogue { Catalogued = true, PersonalData = PersonalDataCategory.Personal, InvolvesMinors = false }
            }
        ]
    };

    [Fact]
    public async Task TestReadsTheSkeletonFromTheServerAndNeverTouchesTheCache()
    {
        _backend.OnGet(Route, Skeleton());

        var read = await _service.GetSkeletonFromServerAsync(EntitySkeletonQuery.Complete());

        Assert.True(read!.Answers(EntitySkeletonQuery.Complete()));
        Assert.Equal([1, 3], read.Rows.Select(r => r.Id));
        Assert.Equal(["2", ""], read.Rows[0].Classification);
        Assert.Equal((true, PersonalDataCategory.Personal, false, null), (read.Rows[1].Catalogue!.Catalogued,
            read.Rows[1].Catalogue!.PersonalData, read.Rows[1].Catalogue!.InvolvesMinors, read.Rows[1].Catalogue!.LargeVolume));
        Assert.Equal($"GET {Route}?fields=classification", Assert.Single(_backend.Requests).ToString());
        Assert.Empty(_cache.ReceivedCalls());
    }

    [Fact]
    public async Task TestAsksForTheClosureInTheParametersTheEndpointTakes()
    {
        _backend.OnGet(Route, Skeleton());

        await _service.GetSkeletonFromServerAsync(EntitySkeletonQuery.Closure([30, 12, 30], children: true, EntitySkeletonFields.Summary));

        var query = Uri.UnescapeDataString(_backend.LastRequest.Query);
        Assert.Equal("?ids=12,30&children=true&fields=summary", query);
        // The server reads those very parameters back into the same query.
        var sent = query[1..].Split('&').Select(p => p.Split('=')).ToDictionary(p => p[0], p => p[1]);
        Assert.True(EntitySkeletonQuery.TryParse(sent["ids"], sent["children"], sent["fields"], out var parsed, out _, out _));
        Assert.Equal(EntitySkeletonQuery.Closure([12, 30], true, EntitySkeletonFields.Summary).ToString(), parsed!.ToString());
    }

    /// <summary>S81 D7: only "no such route" lets the caller read the whole map.</summary>
    [Fact]
    public async Task TestAnswersNullOnlyWhenTheServerHasNoSuchRoute()
    {
        _backend.OnStatus(Method.Get, Route, HttpStatusCode.NotFound);

        Assert.Null(await _service.GetSkeletonFromServerAsync(EntitySkeletonQuery.Complete()));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.Gone)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task TestAnyOtherRefusalThrowsWithItsStatus(HttpStatusCode status)
    {
        _backend.OnStatus(Method.Get, Route, status);

        var thrown = await Assert.ThrowsAsync<RestComunicationException>(
            () => _service.GetSkeletonFromServerAsync(EntitySkeletonQuery.Complete()));

        Assert.Equal(status, (thrown.InnerException as HttpRequestException)?.StatusCode);
        _authentication.DidNotReceive().DiscardAuthenticationToken();
    }

    [Fact]
    public async Task TestA401DiscardsTheTokenAndThrows()
    {
        _backend.OnStatus(Method.Get, Route, HttpStatusCode.Unauthorized);

        await Assert.ThrowsAsync<RestComunicationException>(() => _service.GetSkeletonFromServerAsync(EntitySkeletonQuery.Complete()));

        _authentication.Received(1).DiscardAuthenticationToken();
    }

    [Fact]
    public async Task TestATransportFailureThrows()
    {
        _backend.OnTransportFailure(Method.Get, Route);

        await Assert.ThrowsAsync<RestComunicationException>(() => _service.GetSkeletonFromServerAsync(EntitySkeletonQuery.Complete()));
    }

    /// <summary>
    /// S81 I2: a body missing what the classification cannot do without is unreadable, never a skeleton of unclassified
    /// entities: a row with no <c>parentId</c> would otherwise read as a root, and lose what it inherits.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("<html>maintenance</html>")]
    [InlineData("""{"schemaVersion":1,"catalogueIncluded":true,"answerable":null}""")]
    [InlineData("""{"schemaVersion":1,"catalogueIncluded":true,"rows":[]}""")]
    [InlineData("""{"catalogueIncluded":true,"answerable":null,"rows":[]}""")]
    [InlineData("""{"schemaVersion":1,"answerable":null,"rows":[]}""")]
    [InlineData("""{"schemaVersion":1,"catalogueIncluded":true,"answerable":null,"rows":[{"id":1,"type":"application"}]}""")]
    [InlineData("""{"schemaVersion":1,"catalogueIncluded":true,"answerable":null,"rows":[{"id":1,"parentId":null}]}""")]
    [InlineData("""{"schemaVersion":1,"catalogueIncluded":true,"answerable":null,"rows":[{"parentId":null,"type":"application"}]}""")]
    [InlineData("""{"schemaVersion":1,"catalogueIncluded":true,"answerable":null,"rows":[{"id":1,"parentId":null,"type":"organizationData","catalogue":{}}]}""")]
    public async Task TestAnUnreadableBodyThrows(string body)
    {
        _backend.OnContent(Method.Get, Route, body, "application/json");

        await Assert.ThrowsAsync<RestComunicationException>(() => _service.GetSkeletonFromServerAsync(EntitySkeletonQuery.Complete()));
    }

    // ---- one request at a time per agent and query, sent after the call --------------------------------------------------------

    [Fact]
    public async Task TestConcurrentReadsShareOneRequestSentAfterTheirCalls()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _backend.OnGet(Route, Skeleton("before")).HoldUntil(Method.Get, Route, release.Task);
        var first = _service.GetSkeletonFromServerAsync(EntitySkeletonQuery.Complete());
        Assert.True(await _backend.RequestsArrivedAsync(1, Patience));

        _backend.OnGet(Route, Skeleton("after"));
        var later = Enumerable.Range(0, 5).Select(_ => _service.GetSkeletonFromServerAsync(EntitySkeletonQuery.Complete())).ToList();
        release.SetResult();

        Assert.Equal("before", (await first)!.Rows[0].Type);
        Assert.All(await Task.WhenAll(later), s => Assert.Equal("after", s!.Rows[0].Type));
        Assert.Equal(2, _backend.Requests.Count);
    }

    /// <summary>The server logs each request with its agent (T358), and a closure never answers for another query.</summary>
    [Fact]
    public async Task TestAnotherAgentOrAnotherQueryIsAnotherRequest()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _backend.OnGet(Route, Skeleton()).HoldUntil(Method.Get, Route, release.Task);

        var reads = new List<Task<EntitySkeletonDto?>>();
        using (AgentCallContext.Begin(new string('a', 22)))
        {
            reads.Add(_service.GetSkeletonFromServerAsync(EntitySkeletonQuery.Complete()));
            reads.Add(_service.GetSkeletonFromServerAsync(EntitySkeletonQuery.Closure([1])));
            reads.Add(_service.GetSkeletonFromServerAsync(EntitySkeletonQuery.Complete(EntitySkeletonFields.Summary)));
        }
        using (AgentCallContext.Begin(new string('b', 22)))
            reads.Add(_service.GetSkeletonFromServerAsync(EntitySkeletonQuery.Complete()));

        Assert.True(await _backend.RequestsArrivedAsync(4, Patience));
        release.SetResult();
        await Task.WhenAll(reads);
        Assert.Equal(4, _backend.Requests.Count);
    }

    [Fact]
    public async Task TestAnAnswerOrAFailureIsNeverServedAgain()
    {
        _backend.OnStatus(Method.Get, Route, HttpStatusCode.ServiceUnavailable);
        await Assert.ThrowsAsync<RestComunicationException>(() => _service.GetSkeletonFromServerAsync(EntitySkeletonQuery.Complete()));

        _backend.OnGet(Route, Skeleton("one"));
        Assert.Equal("one", (await _service.GetSkeletonFromServerAsync(EntitySkeletonQuery.Complete()))!.Rows[0].Type);
        _backend.OnGet(Route, Skeleton("two"));
        Assert.Equal("two", (await _service.GetSkeletonFromServerAsync(EntitySkeletonQuery.Complete()))!.Rows[0].Type);
    }
}
