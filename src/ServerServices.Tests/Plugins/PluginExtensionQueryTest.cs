using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Contracts.Data;
using Contracts.Extensions;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;
using Model.Exceptions;
using Model.Findings;
using Model.Plugins;
using NSubstitute;
using ServerServices.Plugins.Approval;
using ServerServices.Plugins.Data;
using ServerServices.Plugins.Extensions;
using ServerServices.Plugins.Manifest;
using Xunit;

namespace ServerServices.Tests.Plugins;

/// <summary>
/// T616 (S79 D4.6): one query, from the refusals that happen before any plugin code runs to what is left of an answer. The
/// approvals, the reader, the user's scope and the limiter are real.
/// </summary>
[TestSubject(typeof(PluginExtensionService))]
public class PluginExtensionQueryTest
{
    private readonly PluginExtensionTestKit _kit = new();

    /// <summary>Everything granted, asked by a user with every module who sees every entity.</summary>
    private async Task ReadyAsync(PluginExtensionTestKit? kit = null)
    {
        await (kit ?? _kit).GrantAllButAsync();
        (kit ?? _kit).Kit.ActAsGlobalUser(PluginDataTestKit.AllDataPermissions);
    }

    private static PluginQueryInput Filter(string key, string value) => new() { Filters = { [key] = value } };

    private static PluginQueryInput Parameter(string key, string value) => new() { Parameters = { [key] = value } };

    private async Task<PluginQueryRefusedException> RefusedAsync(Func<Task> query, string code)
    {
        var refused = await Assert.ThrowsAsync<PluginQueryRefusedException>(query);
        Assert.Equal(code, refused.Code);
        return refused;
    }

    // ---- the answer -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AnAcceptedQueryReachesThePluginAndItsAnswerTheUser()
    {
        await ReadyAsync();
        PluginQueryRequest? asked = null;
        PluginQueryContext? lent = null;
        _kit.Plugin.Answer = async (request, context, ct) =>
        {
            (asked, lent) = (request, context);
            var hosts = await context.Data.ListHostsAsync(new PluginHostQuery(), ct);
            return new PluginQueryResult
            {
                Message = "All hosts",
                Rows = hosts.Items.Select(h => new PluginRow
                {
                    Values = new Dictionary<string, PluginValue> { ["host"] = h.HostName, ["extra"] = "not a declared column" },
                    ActionValue = h.Id.ToString()
                }).ToList()
            };
        };
        var input = new PluginQueryInput
        {
            Parameters = { ["count"] = "+07", ["name"] = "a name" },
            Filters = { ["text"] = "some text", ["choice"] = "b", ["toggle"] = "True", ["number"] = "-5", ["since"] = "2026-02-28" }
        };

        var result = await _kit.QueryAsync(input: input);

        Assert.Equal((PluginQueryOutcome.Ok, "All hosts", false), (result.Outcome, result.Message, result.Truncated));
        Assert.Equal(["host1", "host2", "host3", "host4"], result.Rows!.Select(r => r.Values["host"].Text));
        Assert.All(result.Rows!, r => Assert.Equal(["host"], r.Values.Keys));
        Assert.Equal("1", result.Rows![0].ActionValue);
        // Only what the source's components draw: the plugin did not answer metrics, and none is invented.
        Assert.Null(result.Metrics);

        Assert.Equal(("board", "hosts"), (asked!.WindowId, asked.SourceId));
        Assert.Equal(new Dictionary<string, string> { ["count"] = "7", ["name"] = "a name" }, asked.Parameters);
        Assert.Equal(
            new Dictionary<string, string> { ["text"] = "some text", ["choice"] = "b", ["toggle"] = "true", ["number"] = "-5", ["since"] = "2026-02-28" },
            asked.Filters);
        Assert.Null(lent!.Http);
        Assert.Equal("en-US", lent.Caller.Culture);
        Assert.Equal((1, 1, false), (_kit.Plugin.Queries, _kit.Plugin.Disposed, _kit.Plugin.GivenALogger));
    }

    /// <summary>The reader is worth nothing once the query returned.</summary>
    [Fact]
    public async Task AReaderKeptPastTheQueryIsClosed()
    {
        await ReadyAsync();
        IPluginDataReader? kept = null;
        _kit.Plugin.Answer = (_, context, _) =>
        {
            kept = context.Data;
            return Task.FromResult(new PluginQueryResult());
        };

        await _kit.QueryAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => kept!.ListHostsAsync(new PluginHostQuery()));
    }

    /// <summary>
    /// The query runs without the request's ambient context: a plugin that makes its own accessor finds no request, so
    /// neither the caller's token nor the request's services.
    /// </summary>
    [Fact]
    public async Task ThePluginFindsNoAmbientRequest()
    {
        await ReadyAsync();
        new HttpContextAccessor().HttpContext = _kit.Kit.Accessor.HttpContext;
        var ambient = new AsyncLocal<string?> { Value = "of the request" };
        var found = "nothing was asked";
        _kit.Plugin.Answer = (_, _, _) =>
        {
            found = (new HttpContextAccessor().HttpContext is null ? "no request" : "the request") + ", " + (ambient.Value ?? "no value");
            return Task.FromResult(new PluginQueryResult());
        };

        await _kit.QueryAsync();

        Assert.Equal("no request, no value", found);
        Assert.Equal("of the request", ambient.Value);
    }

    // ---- the caller's scope ------------------------------------------------------------------------------------------

    /// <summary>
    /// [R] The id a row carried is the client's to change. The reader answers for entity 10 and below; host 3 is of entity
    /// 20, so it reads as a host that does not exist.
    /// </summary>
    [Fact]
    public async Task ARowActionIdOutsideTheCallersScopeIsNotFound()
    {
        await _kit.GrantAllButAsync();
        _kit.Kit.ActAsUserOf(10);
        _kit.Plugin.Answer = async (request, context, ct) =>
        {
            var host = await context.Data.GetHostAsync(int.Parse(request.Parameters["hostId"]), ct);
            return new PluginQueryResult { Row = host is null ? null : [new PluginDetailField { Label = "Host", Value = host.HostName }] };
        };

        var own = await _kit.QueryAsync("host-detail", "detail", Parameter("hostId", "1"));
        var foreign = await _kit.QueryAsync("host-detail", "detail", Parameter("hostId", "3"));
        var absent = await _kit.QueryAsync("host-detail", "detail", Parameter("hostId", "999"));

        Assert.Equal("host1", Assert.Single(own.Row!).Value!.Text);
        Assert.Equal(PluginQueryOutcome.Ok, foreign.Outcome);
        Assert.Empty(foreign.Row!);
        Assert.Equal(JsonSerializer.Serialize(absent), JsonSerializer.Serialize(foreign));
    }

    // ---- refused before the plugin runs -------------------------------------------------------------------------------

    [Fact]
    public async Task AWindowThatIsNotOfferedIsRefused()
    {
        await ReadyAsync();
        await RefusedAsync(() => _kit.QueryAsync("no-such-window"), PluginQueryError.NotOffered);
        await RefusedAsync(() => _kit.QueryAsync("twins", "s"), PluginQueryError.NotOffered);

        _kit.Kit.ActAsGlobalUser("hosts");
        await RefusedAsync(() => _kit.QueryAsync("incidents", "list"), PluginQueryError.NotOffered);

        _kit.Kit.ActAsGlobalUser(PluginDataTestKit.AllDataPermissions);
        _kit.Kit.Plugins.PluginIsEnabledAsync(PluginDataTestKit.PluginName).Returns(false);
        await RefusedAsync(() => _kit.QueryAsync(), PluginQueryError.NotOffered);
        _kit.Kit.Plugins.PluginIsEnabledAsync(PluginDataTestKit.PluginName).Returns(true);

        await _kit.Kit.Approvals.RevokeAsync(_kit.Kit.InstallationId, PluginRevokeRequest.All, PluginApprovalActor.System);
        await RefusedAsync(() => _kit.QueryAsync(), PluginQueryError.NotOffered);
        Assert.Equal(0, _kit.Plugin.Queries);
    }

    [Fact]
    public async Task APluginWithNoInstallationIsRefused()
    {
        _kit.Kit.ActAsGlobalUser(PluginDataTestKit.AllDataPermissions);

        await RefusedAsync(() => _kit.QueryAsync(), PluginQueryError.NotOffered);
    }

    [Fact]
    public async Task ASourceTheWindowDoesNotDeclareIsNotFound()
    {
        await ReadyAsync();

        await RefusedAsync(() => _kit.QueryAsync("board", "no-such-source"), PluginQueryError.UnknownSource);
        // Another window's source is not this window's.
        await RefusedAsync(() => _kit.QueryAsync("board", "detail"), PluginQueryError.UnknownSource);
        Assert.Equal(0, _kit.Plugin.Queries);
    }

    [Fact]
    public async Task ASourceNothingDrawsIsRefused()
    {
        await ReadyAsync();
        await RefusedAsync(() => _kit.QueryAsync("board", "undrawn"), PluginQueryError.NotOffered);

        var narrowed = new PluginExtensionTestKit();
        await narrowed.GrantAllButAsync(PluginCapabilityIds.RisksRead);
        narrowed.Kit.ActAsGlobalUser(PluginDataTestKit.AllDataPermissions);
        await RefusedAsync(() => narrowed.QueryAsync("board", "totals"), PluginQueryError.NotOffered);
        Assert.Equal(0, narrowed.Plugin.Queries);
    }

    /// <summary>Behind the endpoint's own refusal.</summary>
    [Fact]
    public async Task ATokenIsRefused()
    {
        await ReadyAsync();
        _kit.Kit.Accessor.HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.Sid, "1"), new Claim(ClaimTypes.Role, "Admin")], ApiTokenClaims.SchemeName))
        };

        await RefusedAsync(() => _kit.QueryAsync(), PluginQueryError.NotOffered);
    }

    public static TheoryData<string, string, bool> BadValues => new()
    {
        { "count", "seven", true }, { "count", "7.5", true }, { "count", "99999999999", true }, { "count", " 7", true },
        { "name", new string('x', PluginQueryInput.MaxValueLength + 1), true }, { "name", "a\nb", true }, { "name", "a\u202Eb", true },
        { "undeclared", "1", true },
        { "text", new string('x', PluginQueryInput.MaxValueLength + 1), false }, { "text", "a\0b", false },
        { "choice", "c", false }, { "choice", "A", false }, { "toggle", "yes", false }, { "number", "1e3", false },
        { "number", "99999999999999999999", false }, { "since", "28/02/2026", false }, { "since", "2026-02-30", false },
        { "undeclared", "1", false }
    };

    [Theory]
    [MemberData(nameof(BadValues))]
    public async Task AValueThatDoesNotFitItsDeclarationIsRefused(string key, string value, bool parameter)
    {
        await ReadyAsync();

        var refused = await RefusedAsync(() => _kit.QueryAsync(input: parameter ? Parameter(key, value) : Filter(key, value)),
            PluginQueryError.InvalidInput);

        // The value is the client's text and may be anything: it is not repeated.
        Assert.DoesNotContain($"'{value}'", refused.Message);
        Assert.True(refused.Message.Length < 80);
        Assert.Equal(0, _kit.Plugin.Queries);
    }

    [Fact]
    public async Task AnEmptyValueIsNoValue()
    {
        await ReadyAsync();
        PluginQueryRequest? asked = null;
        _kit.Plugin.Answer = (request, _, _) =>
        {
            asked = request;
            return Task.FromResult(new PluginQueryResult());
        };

        await _kit.QueryAsync(input: new PluginQueryInput { Parameters = { ["count"] = "" }, Filters = { ["choice"] = " ", ["since"] = null } });

        Assert.Empty(asked!.Parameters);
        Assert.Empty(asked.Filters);
    }

    [Fact]
    public void ARequiredFilterWithNoValueIsRefused()
    {
        var label = new PluginLocalizedText("Label", new Dictionary<string, string>());
        var component = new PluginManifestComponent("f", "filters", null, null, null,
            [new PluginManifestField("needed", label, "text", null, true, [])], [], [], null, null, null, null);
        var window = new PluginOfferedWindow(
            new PluginManifestWindow("w", label, "standard", "auxiliary", [], [], [component]), [component], [], false);

        Assert.Contains("needed", PluginQueryInputRules.Validate(window, new PluginQueryInput(), out _, out _));
        Assert.NotNull(PluginQueryInputRules.Validate(window, null, out _, out _));
        Assert.Null(PluginQueryInputRules.Validate(window, Filter("needed", "x"), out _, out var filters));
        Assert.Equal("x", filters["needed"]);
    }

    // ---- limits ----------------------------------------------------------------------------------------------------

    private static readonly PluginDataLimits Short = PluginDataLimits.Default with { Duration = TimeSpan.FromMilliseconds(150) };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASlowPluginIsCancelledAtTheTimeout(bool blocks)
    {
        await ReadyAsync();
        using var release = new ManualResetEventSlim();
        var cancelled = false;
        _kit.Plugin.Answer = async (_, _, ct) =>
        {
            ct.Register(() => cancelled = true);
            // One that ignores the token and never even returns a task must not hold the request either.
            if (blocks) release.Wait(TimeSpan.FromSeconds(30), CancellationToken.None);
            else await Task.Delay(TimeSpan.FromSeconds(30), CancellationToken.None);
            return new PluginQueryResult { Message = "too late" };
        };
        var watch = Stopwatch.StartNew();

        var result = await _kit.QueryAsync(limits: Short);

        release.Set();
        Assert.Equal((PluginQueryOutcome.TimedOut, (string?)null), (result.Outcome, result.Message));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"The query was held for {watch.Elapsed}.");
        Assert.True(cancelled);
    }

    /// <summary>The answer is the plugin's own collection: reading it is the plugin's code running, under the same time.</summary>
    [Fact]
    public async Task AnAnswerThatNeverEndsRunsOutOfTime()
    {
        await ReadyAsync();
        _kit.Plugin.Answer = (_, _, _) => Task.FromResult(new PluginQueryResult { Rows = new EndlessRows() });

        Assert.Equal(PluginQueryOutcome.TimedOut, (await _kit.QueryAsync(limits: Short)).Outcome);
    }

    [Fact]
    public async Task AResultOverTheRowCapIsTruncated()
    {
        await ReadyAsync();
        _kit.Plugin.Answer = (_, _, _) => Task.FromResult(new PluginQueryResult
        {
            Rows = Enumerable.Range(0, PluginQueryResultProjection.MaxRows + 1)
                .Select(i => new PluginRow { Values = new Dictionary<string, PluginValue> { ["host"] = $"h{i}" } }).ToList()
        });

        var result = await _kit.QueryAsync();

        Assert.True(result.Truncated);
        Assert.Equal(PluginQueryResultProjection.MaxRows, result.Rows!.Count);
    }

    /// <summary>One user's budget for one plugin; a refused query costs one too, or asking wrongly would be free.</summary>
    [Fact]
    public async Task QueriesBeyondTheLimitAre429()
    {
        var kit = new PluginExtensionTestKit(queriesPerMinute: 2);
        await ReadyAsync(kit);

        await kit.QueryAsync();
        await RefusedAsync(() => kit.QueryAsync("no-such-window"), PluginQueryError.NotOffered);
        var refused = await RefusedAsync(() => kit.QueryAsync(), PluginQueryError.RateLimited);

        Assert.InRange(refused.RetryAfter!.Value, TimeSpan.FromMilliseconds(1), TimeSpan.FromMinutes(1));
        Assert.Equal(1, kit.Plugin.Queries);
    }

    [Fact]
    public void TheLimitIsPerUserAndPlugin()
    {
        using var limiter = new PluginQueryRateLimiter(1);

        Assert.True(limiter.TryAcquire(1, "example.one", out _));
        Assert.False(limiter.TryAcquire(1, "example.one", out _));
        Assert.True(limiter.TryAcquire(1, "example.two", out _));
        Assert.True(limiter.TryAcquire(2, "example.one", out _));
    }

    /// <summary>
    /// MariaDB finds the plugin under any case or accent of its key and the limiter counts what was written, so each spelling
    /// that answered would be another full limit. Only the plugin's own spelling answers.
    /// </summary>
    [Fact]
    public async Task AnotherSpellingOfThePluginsKeyDoesNotAnswer()
    {
        await ReadyAsync();
        var installation = await _kit.Kit.Approvals.GetActiveInstallationAsync(PluginDataTestKit.PluginKey);
        var grants = await _kit.Kit.Approvals.GetGrantsInForceAsync(installation!.InstallationId);
        var collated = Substitute.For<IPluginApprovalService>(); // finds the row as the database's collation does
        collated.GetActiveInstallationAsync(Arg.Any<string>()).Returns(installation);
        collated.GetGrantsInForceAsync(installation.InstallationId).Returns(grants);
        var service = _kit.Service(approvals: collated);

        Task<PluginQueryResultView> Ask(string key) =>
            service.QueryAsync(key, "board", "hosts", new PluginQueryInput(), CultureInfo.InvariantCulture);

        await Ask(PluginDataTestKit.PluginKey);
        Assert.Equal(1, _kit.Plugin.Queries);
        await RefusedAsync(() => Ask(PluginDataTestKit.PluginKey.ToUpperInvariant()), PluginQueryError.NotOffered);
        Assert.Equal(1, _kit.Plugin.Queries);
    }

    /// <summary>There is no value that switches the limit off.</summary>
    [Theory]
    [InlineData(null, 60)]
    [InlineData("", 60)]
    [InlineData("0", 60)]
    [InlineData("-1", 60)]
    [InlineData("many", 60)]
    [InlineData("30", 30)]
    [InlineData("100000", 600)]
    public void TheConfiguredLimitIsAlwaysALimit(string? configured, int expected) =>
        Assert.Equal(expected, PluginQueryRateLimiter.PerMinute(configured));

    // ---- failures ---------------------------------------------------------------------------------------------------

    /// <summary>What a plugin throws is a line in the log and nothing on the screen, wherever it throws it.</summary>
    [Fact]
    public async Task ThePluginsExceptionTextNeverLeavesTheHost()
    {
        await ReadyAsync();
        const string secret = "Server=db.example.com;Password=hunter2";
        Func<PluginQueryRequest, PluginQueryContext, CancellationToken, Task<PluginQueryResult>>[] failures =
        [
            (_, _, _) => throw new InvalidOperationException(secret),
            (_, _, _) => Task.FromException<PluginQueryResult>(new InvalidOperationException(secret)),
            (_, _, _) => Task.FromResult(new PluginQueryResult { Rows = new ThrowingRows(secret) }),
            (_, _, _) => Task.FromResult<PluginQueryResult>(null!)
        ];

        foreach (var failure in failures)
        {
            _kit.Plugin.Answer = failure;
            var result = await _kit.QueryAsync();

            Assert.Equal(PluginQueryOutcome.Failed, result.Outcome);
            Assert.Equal(JsonSerializer.Serialize(new PluginQueryResultView { Outcome = PluginQueryOutcome.Failed }), JsonSerializer.Serialize(result));
        }

        Assert.Equal(failures.Length, _kit.Kit.LogEvents.Count(e => e.Level == Serilog.Events.LogEventLevel.Error));
        Assert.Contains(_kit.Kit.LogEvents, e => e.Exception?.Message == secret);
        Assert.Equal(failures.Length, _kit.Plugin.Disposed);
    }

    [Fact]
    public async Task AnApprovedPluginThatIsNotLoadedFails()
    {
        await ReadyAsync();
        _kit.Loaded = false;

        Assert.Equal(PluginQueryOutcome.Failed, (await _kit.QueryAsync()).Outcome);
    }

    /// <summary>The reader's refusals become "not available": here a face that was not verified.</summary>
    [Fact]
    public async Task ARefusedReadIsUnavailableAndNotAFailure()
    {
        await ReadyAsync();
        _kit.Kit.FaceId.IsFaceIDPluginEnabled().Returns(true);
        _kit.Plugin.Answer = async (_, context, ct) =>
        {
            await context.Data.ListIncidentsAsync(new PluginIncidentQuery(), ct);
            return new PluginQueryResult { Message = "unreachable" };
        };

        var result = await _kit.QueryAsync("incidents", "list");

        Assert.Equal((PluginQueryOutcome.Unavailable, (string?)null), (result.Outcome, result.Message));
        Assert.Equal(PluginDataAccessOutcome.DeniedFaceId, Assert.Single(_kit.Kit.Rows()).Outcome);
    }

    [Fact]
    public async Task AQueryOverItsReadBudgetIsUnavailable()
    {
        await ReadyAsync();
        _kit.Plugin.Answer = async (_, context, ct) =>
        {
            for (var i = 0; i < 11; i++) await context.Data.GetHostAsync(1, ct);
            return new PluginQueryResult();
        };

        Assert.Equal(PluginQueryOutcome.Unavailable, (await _kit.QueryAsync()).Outcome);
    }

    // ---- the plugin's log ----------------------------------------------------------------------------------------------

    /// <summary>A plugin cannot forge a line, choose a template or fill the log.</summary>
    [Fact]
    public async Task ThePluginsLogLinesAreCleanedAndCounted()
    {
        await ReadyAsync();
        _kit.Plugin.Answer = (_, context, _) =>
        {
            context.Logger.Warning("one\n[ERR] {forged} line");
            context.Logger.Error("failed", new InvalidOperationException("a reason\nand another line"));
            for (var i = 0; i < 100; i++) context.Logger.Information($"line {i}");
            return Task.FromResult(new PluginQueryResult());
        };

        await _kit.QueryAsync();

        var lines = _kit.Kit.LogEvents.Where(e => e.MessageTemplate.Text.Contains("says:", StringComparison.Ordinal)).ToList();
        Assert.Equal(PluginQueryLogger.MaxLines, lines.Count);
        Assert.Contains("one [ERR] {forged} line", lines[0].RenderMessage());
        Assert.Contains("a reason and another line", lines[1].RenderMessage());
        Assert.All(lines, l => Assert.Null(l.Exception));
        Assert.All(lines, l => Assert.DoesNotContain('\n', l.RenderMessage()));
    }

    private abstract class LazyRows : IReadOnlyList<PluginRow>
    {
        public abstract IEnumerator<PluginRow> GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

        public int Count => 1;

        public PluginRow this[int index] => throw new NotSupportedException();
    }

    private sealed class ThrowingRows(string message) : LazyRows
    {
        public override IEnumerator<PluginRow> GetEnumerator() => throw new InvalidOperationException(message);
    }

    private sealed class EndlessRows : LazyRows
    {
        public override IEnumerator<PluginRow> GetEnumerator()
        {
            Thread.Sleep(TimeSpan.FromSeconds(5));
            yield break;
        }
    }
}
