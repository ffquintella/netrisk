using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using JetBrains.Annotations;
using Model.Systemic;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using ServerServices.Systemic;
using Xunit;

namespace ServerServices.Tests.Systemic;

/// <summary>
/// T691 (S82 D7): the batch over substitutes of the two systemic services, so what is asserted is the batch alone — the
/// envelope refused whole before anything runs, each item handed to its single route's service method, the order, each
/// item's own outcome, and the deadline. The real services run under the batch in <c>API.Tests</c>. Invented data only.
/// </summary>
[TestSubject(typeof(SystemicBatchService))]
public class SystemicBatchServiceTest
{
    private const int Actor = 7;
    private static readonly DateTime Stamp = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    private static readonly IReadOnlySet<SystemicBatchOp> Every = Enum.GetValues<SystemicBatchOp>().ToHashSet();

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly ISystemicEntitiesService _entities = Substitute.For<ISystemicEntitiesService>();
    private readonly ISystemicHostsService _hosts = Substitute.For<ISystemicHostsService>();
    private readonly ManualClock _clock = new();

    private SystemicBatchService Service() => new(_entities, _hosts, _clock);

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private static SystemicEntityDetail Entity(int id) =>
        new(new SystemicEntitySummary(id, "application", "Portal", "active", 1, "ExampleCmdb", $"app-{id}", [], Stamp, Stamp,
            $"\"e{id}\""), [], new SystemicWithheldCounts(0, 0, 0, 0), $"\"e{id}\"");

    private static SystemicHostDetail Host(int id) =>
        new(new SystemicHostSummary(id, $"app{id}", "192.0.2.9", null, null, null, 1, "systemic-api", null, null, 1, [1],
            "ExampleCmdb", $"srv-{id}", Stamp, null, $"\"h{id}\""), null, [], null, true, $"\"h{id}\"");

    private Task<SystemicBatchResponse> Run(string json, IReadOnlySet<SystemicBatchOp>? permitted = null,
        bool includeFindings = false, CancellationToken cancellation = default) =>
        Service().RunAsync(Json(json), new SystemicBatchCaller(Actor, permitted ?? Every, includeFindings), cancellation);

    private static string Items(IEnumerable<string> items) => """{"items":[""" + string.Join(",", items) + "]}";

    private static string Patch(int id) => $$"""{"op":"patch-entity","id":{{id}},"ifMatch":"\"e{{id}}\"","body":{"name":"Portal"} }""";

    private void NothingRan()
    {
        Assert.Empty(_entities.ReceivedCalls());
        Assert.Empty(_hosts.ReceivedCalls());
    }

    // ---- the envelope -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestTwoHundredItemsRun()
    {
        _entities.UpdateAsync(Actor, Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<JsonElement>())
            .Returns(call => Entity(call.ArgAt<int>(1)));

        var response = await Run(Items(Enumerable.Range(1, 200).Select(Patch)));

        Assert.Equal(200, response.Results.Count);
        Assert.Equal(Enumerable.Range(0, 200), response.Results.Select(r => r.Index));
        Assert.All(response.Results, r => Assert.Equal(200, r.Status));
        await _entities.Received(200).UpdateAsync(Actor, Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<JsonElement>());
    }

    [Fact]
    public async Task TestTwoHundredAndOneItemsAreRefusedWholeAndNothingRuns()
    {
        var refused = await Assert.ThrowsAsync<SystemicRequestException>(() => Run(Items(Enumerable.Range(1, 201).Select(Patch))));

        Assert.Equal((400, "batch_too_large"), (refused.Status, refused.Error));
        Assert.Contains("200", refused.Message);
        NothingRan();
    }

    [Theory]
    [InlineData("""{"items":[]}""", "invalid_field")]
    [InlineData("""{}""", "invalid_field")]
    [InlineData("""{"items":null}""", "invalid_field")]
    [InlineData("""{"items":{"op":"patch-entity"}}""", "invalid_field")]
    [InlineData("""[]""", "invalid_body")]
    [InlineData("""{"items":[],"atomic":true}""", "unknown_field")]
    public async Task TestAnEnvelopeWithoutItemsIsRefused(string json, string error)
    {
        var refused = await Assert.ThrowsAsync<SystemicRequestException>(() => Run(json));

        Assert.Equal((400, error), (refused.Status, refused.Error));
        NothingRan();
    }

    /// <summary>
    /// Any malformed item refuses the whole request, and the valid item before it does not run: the item's shape — its
    /// <c>op</c> and the fields that op takes, and their JSON types — is checked for every item before the first runs.
    /// </summary>
    [Theory]
    [InlineData("""{"op":"delete-entity","id":2,"body":{}}""", "unknown_op")]
    [InlineData("""{"op":"post-entity","body":{}}""", "unknown_op")]
    [InlineData("""{"op":"add-responsible","id":2,"body":{}}""", "unknown_op")]
    [InlineData("""{"op":"PATCH-ENTITY ","id":2,"body":{}}""", "unknown_op")]
    [InlineData("""{"op":7,"id":2,"body":{}}""", "unknown_op")]
    [InlineData("""{"id":2,"body":{}}""", "invalid_field")]
    [InlineData("""{"op":"patch-entity","id":2,"body":{},"note":"x"}""", "unknown_field")]
    [InlineData("""{"op":"patch-entity","id":2,"body":{},"provider":"ExampleCmdb"}""", "unknown_field")]
    [InlineData("""{"op":"patch-host","id":2,"body":{},"ifNoneMatch":"*"}""", "unknown_field")]
    [InlineData("""{"op":"put-entity","provider":"ExampleCmdb","externalId":"app-1","id":2,"body":{}}""", "unknown_field")]
    [InlineData("""{"op":"patch-entity","id":2,"body":{},"Body":{}}""", "invalid_body")]
    [InlineData("""{"op":"patch-entity","body":{}}""", "invalid_field")]
    [InlineData("""{"op":"patch-entity","id":"2","body":{}}""", "invalid_field")]
    [InlineData("""{"op":"patch-entity","id":0,"body":{}}""", "invalid_field")]
    [InlineData("""{"op":"patch-entity","id":2}""", "invalid_field")]
    [InlineData("""{"op":"patch-entity","id":2,"body":null}""", "invalid_field")]
    [InlineData("""{"op":"patch-entity","id":2,"body":"{}"}""", "invalid_field")]
    [InlineData("""{"op":"patch-entity","id":2,"body":{},"ifMatch":3}""", "invalid_field")]
    [InlineData("""{"op":"put-host","externalId":"srv-1","body":{}}""", "invalid_field")]
    [InlineData("""{"op":"put-host","provider":"ExampleCmdb","body":{}}""", "invalid_field")]
    [InlineData("""{"op":"put-host","provider":["ExampleCmdb"],"externalId":"srv-1","body":{}}""", "invalid_field")]
    [InlineData("""["patch-entity",2]""", "invalid_body")]
    public async Task TestAMalformedItemRefusesTheWholeRequestBeforeAnythingRuns(string item, string error)
    {
        var refused = await Assert.ThrowsAsync<SystemicRequestException>(() => Run(Items([Patch(2), item])));

        Assert.Equal((400, error), (refused.Status, refused.Error));
        Assert.StartsWith("items[1]", refused.Message);
        NothingRan();
    }

    // ---- each item through its single route's method ------------------------------------------------------------------

    [Fact]
    public async Task TestEachOpCallsItsSingleRoutesMethodWithTheItemsIdentifiersPreconditionsAndBody()
    {
        _entities.UpsertByExternalAsync(Actor, "ExampleCmdb", "app-1", null, "*", Arg.Any<JsonElement>())
            .Returns(new SystemicUpsertResult(Entity(11), true));
        _entities.UpdateAsync(Actor, 12, "\"e12\"", Arg.Any<JsonElement>()).Returns(Entity(12));
        _hosts.UpsertByExternalAsync("ExampleCmdb", "srv/0001", "\"h13\"", null, Arg.Any<JsonElement>(), true)
            .Returns(new SystemicHostUpsertResult(Host(13), false));
        _hosts.UpdateAsync(14, "\"h14\"", Arg.Any<JsonElement>(), true).Returns(Host(14));

        var response = await Run(Items([
            """{"op":"put-entity","provider":"ExampleCmdb","externalId":"app-1","ifNoneMatch":"*","body":{"type":"application","parentId":1,"name":"Inventory"}}""",
            """{"op":"patch-entity","id":12,"ifMatch":"\"e12\"","body":{"name":"Portal"}}""",
            """{"op":"put-host","provider":"ExampleCmdb","externalId":"srv/0001","ifMatch":"\"h13\"","ifNoneMatch":null,"body":{"hostName":"app13"}}""",
            """{"Op":"patch-host","ID":14,"IfMatch":"\"h14\"","Body":{"comment":"Reviewed"}}"""
        ]), includeFindings: true);

        Assert.Equal([(0, 201, 11, "\"e11\""), (1, 200, 12, "\"e12\""), (2, 200, 13, "\"h13\""), (3, 200, 14, "\"h14\"")],
            response.Results.Select(r => (r.Index, r.Status, r.Id!.Value, r.Etag!)));
        Assert.IsType<SystemicEntityDetail>(response.Results[0].Body);
        Assert.IsType<SystemicHostDetail>(response.Results[3].Body);
        Assert.All(response.Results, r => Assert.Null(r.Error));
        await _entities.Received(1).UpsertByExternalAsync(Actor, "ExampleCmdb", "app-1", null, "*",
            Arg.Is<JsonElement>(b => b.GetProperty("name").GetString() == "Inventory"));
        await _hosts.Received(1).UpdateAsync(14, "\"h14\"",
            Arg.Is<JsonElement>(b => b.GetProperty("comment").GetString() == "Reviewed"), true);
    }

    [Fact]
    public async Task TestItemsRunOneAfterTheOtherInArrayOrder()
    {
        _entities.UpdateAsync(Actor, Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<JsonElement>())
            .Returns(call => Entity(call.ArgAt<int>(1)));
        _hosts.UpdateAsync(Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<JsonElement>(), Arg.Any<bool>())
            .Returns(call => Host(call.ArgAt<int>(0)));

        await Run(Items([Patch(3), """{"op":"patch-host","id":4,"ifMatch":"\"h4\"","body":{"comment":"x"}}""", Patch(5)]));

        Received.InOrder(() =>
        {
            _entities.UpdateAsync(Actor, 3, "\"e3\"", Arg.Any<JsonElement>());
            _hosts.UpdateAsync(4, "\"h4\"", Arg.Any<JsonElement>(), false);
            _entities.UpdateAsync(Actor, 5, "\"e5\"", Arg.Any<JsonElement>());
        });
    }

    /// <summary>A refusal is that item's result, with the single route's error (its etag, its id); the items after it still run.</summary>
    [Fact]
    public async Task TestARefusalIsThatItemsResultAndTheNextItemsRun()
    {
        _entities.UpdateAsync(Actor, 3, Arg.Any<string?>(), Arg.Any<JsonElement>())
            .Throws(SystemicRequestException.PreconditionFailed("\"e3-current\""));
        _hosts.UpsertByExternalAsync("ExampleCmdb", "srv-4", null, null, Arg.Any<JsonElement>(), false)
            .Throws(new SystemicRequestException(409, "host_exists", "A host with this IP address already exists: host 8.",
                id: 8, matchedBy: "ip"));
        _entities.UpdateAsync(Actor, 5, Arg.Any<string?>(), Arg.Any<JsonElement>()).Returns(Entity(5));

        var response = await Run(Items([Patch(3),
            """{"op":"put-host","provider":"ExampleCmdb","externalId":"srv-4","body":{"hostName":"app04","ip":"192.0.2.8"}}""",
            Patch(5)]));

        var stale = response.Results[0];
        Assert.Equal((412, "precondition_failed", "\"e3-current\""), (stale.Status, stale.Error!.Error, stale.Error.Etag));
        Assert.Null(stale.Body);
        Assert.Null(stale.Id);
        var duplicate = response.Results[1];
        Assert.Equal((409, "host_exists", 8, "ip"), (duplicate.Status, duplicate.Error!.Error, duplicate.Error.Id, duplicate.Error.MatchedBy));
        Assert.Equal((200, 5), (response.Results[2].Status, response.Results[2].Id));
    }

    /// <summary>
    /// An unexpected failure of one item is its 500 <c>internal_error</c>, saying nothing of the cause (the message,
    /// the type, a value the failure carried); the items after it run.
    /// </summary>
    [Fact]
    public async Task TestAnUnexpectedFailureIsThatItemsBare500AndTheNextItemsRun()
    {
        _entities.UpdateAsync(Actor, 3, Arg.Any<string?>(), Arg.Any<JsonElement>())
            .Throws(new InvalidOperationException("Connection to db-internal.example.invalid refused for user netrisk_rw"));
        _entities.UpdateAsync(Actor, 5, Arg.Any<string?>(), Arg.Any<JsonElement>()).Returns(Entity(5));

        var response = await Run(Items([Patch(3), Patch(5)]));

        var failed = response.Results[0];
        Assert.Equal((500, "internal_error"), (failed.Status, failed.Error!.Error));
        Assert.DoesNotContain("example.invalid", failed.Error.Message);
        Assert.DoesNotContain("netrisk_rw", failed.Error.Message);
        Assert.DoesNotContain("InvalidOperation", failed.Error.Message);
        Assert.Equal((null, null, null, null), (failed.Body, failed.Id, failed.Etag, failed.Error.Etag));
        Assert.Equal(200, response.Results[1].Status);
    }

    // ---- what the caller may run --------------------------------------------------------------------------------------

    /// <summary>
    /// An item whose operation the caller's scopes or permissions do not cover is 403 <c>scope_missing</c> and is never
    /// handed to a service; the caller's other items run.
    /// </summary>
    [Fact]
    public async Task TestAnItemTheCallerMayNotRunIs403ScopeMissingAlone()
    {
        _entities.UpdateAsync(Actor, 3, Arg.Any<string?>(), Arg.Any<JsonElement>()).Returns(Entity(3));

        var response = await Run(Items([
                """{"op":"put-host","provider":"ExampleCmdb","externalId":"srv-1","body":{"hostName":"app01"}}""", Patch(3),
                """{"op":"patch-host","id":4,"ifMatch":"\"h4\"","body":{"comment":"x"}}"""
            ]),
            new HashSet<SystemicBatchOp> { SystemicBatchOp.PutEntity, SystemicBatchOp.PatchEntity });

        Assert.Equal([403, 200, 403], response.Results.Select(r => r.Status));
        Assert.Equal(["scope_missing", null, "scope_missing"], response.Results.Select(r => r.Error?.Error));
        Assert.Empty(_hosts.ReceivedCalls());
    }

    // ---- the deadline -------------------------------------------------------------------------------------------------

    /// <summary>
    /// Each item here takes 25 s. The batch has 60 s from its start: the third item starts at 50 s and finishes, the fourth
    /// would start at 75 s and is 408 <c>not_processed</c>, as is every item after it. Nothing is cut off mid-item.
    /// </summary>
    [Fact]
    public async Task TestItemsNotStartedBeforeTheDeadlineAre408NotProcessed()
    {
        _entities.UpdateAsync(Actor, Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<JsonElement>())
            .Returns(call =>
            {
                _clock.Now += TimeSpan.FromSeconds(25);
                return Entity(call.ArgAt<int>(1));
            });

        var response = await Run(Items(Enumerable.Range(1, 5).Select(Patch)));

        Assert.Equal([200, 200, 200, 408, 408], response.Results.Select(r => r.Status));
        Assert.Equal([null, null, null, "not_processed", "not_processed"], response.Results.Select(r => r.Error?.Error));
        Assert.Equal(Enumerable.Range(0, 5), response.Results.Select(r => r.Index));
        await _entities.Received(3).UpdateAsync(Actor, Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<JsonElement>());
        await _entities.DidNotReceive().UpdateAsync(Actor, 4, Arg.Any<string?>(), Arg.Any<JsonElement>());
    }

    [Fact]
    public async Task TestAnItemStartingExactlyAtTheDeadlineIsNotProcessed()
    {
        _entities.UpdateAsync(Actor, Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<JsonElement>())
            .Returns(call =>
            {
                _clock.Now += TimeSpan.FromSeconds(60);
                return Entity(call.ArgAt<int>(1));
            });

        var response = await Run(Items([Patch(1), Patch(2)]));

        Assert.Equal([200, 408], response.Results.Select(r => r.Status));
    }

    /// <summary>A request the caller abandoned starts no further item: the rest are 408 <c>not_processed</c>.</summary>
    [Fact]
    public async Task TestAnAbandonedRequestStartsNoFurtherItem()
    {
        using var abandoned = new CancellationTokenSource();
        _entities.UpdateAsync(Actor, Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<JsonElement>())
            .Returns(call =>
            {
                abandoned.Cancel();
                return Entity(call.ArgAt<int>(1));
            });

        var response = await Run(Items([Patch(1), Patch(2), Patch(3)]), cancellation: abandoned.Token);

        Assert.Equal([200, 408, 408], response.Results.Select(r => r.Status));
    }
}
