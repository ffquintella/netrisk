using System;
using System.Threading;
using System.Threading.Tasks;
using GUIClient.Tools.Dashboard;
using JetBrains.Annotations;
using Xunit;

namespace GUIClient.Tests.Tools.Dashboard;

/// <summary>
/// T454 (S61 §6.7): equal reads of different panels are one call, valid for the cadence; a failure is forgotten at once;
/// a new session reads everything again.
/// </summary>
[TestSubject(typeof(DashboardReadCache))]
public class DashboardReadCacheTest
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    [Fact]
    public void TestTheKeyOrdersParametersAndDropsNullOnes()
    {
        var a = DashboardReadKey.Of("/Statistics/X", ("b", "2"), ("a", "1"), ("c", null));
        var b = DashboardReadKey.Of("/Statistics/X", ("a", "1"), ("b", "2"));

        Assert.Equal(a, b);
        Assert.Equal("/Statistics/X?a=1&b=2", a.ToString());
        Assert.Equal("/Statistics/X", DashboardReadKey.Of("/Statistics/X").ToString());
        Assert.NotEqual(a, DashboardReadKey.Of("/Statistics/X", ("a", "1"), ("b", "3")));
        Assert.Throws<ArgumentException>(() => DashboardReadKey.Of(" "));
    }

    [Fact]
    public async Task TestTwoRequestsForTheSameReadWithinItsValidityAreOneCall()
    {
        using var cache = new DashboardReadCache();
        var calls = 0;
        var key = DashboardReadKey.Of("/Statistics/Numbers");

        var first = await cache.GetAsync(key, T0, Minute, _ => Task.FromResult(++calls), TestContext.Current.CancellationToken);
        var second = await cache.GetAsync(key, T0.AddSeconds(30), Minute, _ => Task.FromResult(++calls),
            TestContext.Current.CancellationToken);

        Assert.Equal(1, first);
        Assert.Equal(1, second);
        Assert.Equal(1, cache.ReadsStarted);
    }

    [Fact]
    public async Task TestAReadInFlightIsSharedByEveryPanelThatAsks()
    {
        using var cache = new DashboardReadCache();
        var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var key = DashboardReadKey.Of("/Statistics/Numbers");

        var first = cache.GetAsync(key, T0, Minute, _ => gate.Task, TestContext.Current.CancellationToken);
        var second = cache.GetAsync(key, T0, Minute, _ => Task.FromResult(99), TestContext.Current.CancellationToken);
        gate.SetResult(5);

        Assert.Equal(5, await first);
        Assert.Equal(5, await second);
        Assert.Equal(1, cache.ReadsStarted);
    }

    [Fact]
    public async Task TestAnExpiredEntryOrAClockThatWentBackReadsAgain()
    {
        using var cache = new DashboardReadCache();
        var calls = 0;
        var key = DashboardReadKey.Of("/Statistics/Numbers");
        var ct = TestContext.Current.CancellationToken;

        await cache.GetAsync(key, T0, Minute, _ => Task.FromResult(++calls), ct);
        Assert.Equal(2, await cache.GetAsync(key, T0 + Minute, Minute, _ => Task.FromResult(++calls), ct));
        Assert.Equal(3, await cache.GetAsync(key, T0, Minute, _ => Task.FromResult(++calls), ct));
    }

    [Fact]
    public async Task TestAFailedReadIsNotKeptSoTheNextRequestReadsAgain()
    {
        using var cache = new DashboardReadCache();
        var key = DashboardReadKey.Of("/Statistics/Numbers");
        var ct = TestContext.Current.CancellationToken;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            cache.GetAsync<int>(key, T0, Minute, _ => throw new InvalidOperationException("down"), ct));
        var value = await cache.GetAsync(key, T0.AddSeconds(1), Minute, _ => Task.FromResult(7), ct);

        Assert.Equal(7, value);
        Assert.Equal(2, cache.ReadsStarted);
    }

    [Fact]
    public async Task TestACallerThatStopsWaitingDoesNotCancelTheReadForTheOthers()
    {
        using var cache = new DashboardReadCache();
        var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var key = DashboardReadKey.Of("/Statistics/Numbers");
        using var leaving = new CancellationTokenSource();

        var abandoned = cache.GetAsync(key, T0, Minute, _ => gate.Task, leaving.Token);
        var staying = cache.GetAsync(key, T0, Minute, _ => gate.Task, TestContext.Current.CancellationToken);
        await leaving.CancelAsync();
        gate.SetResult(3);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => abandoned);
        Assert.Equal(3, await staying);
    }

    [Fact]
    public async Task TestClearStopsTheReadsInFlightAndForgetsEverything()
    {
        using var cache = new DashboardReadCache();
        var key = DashboardReadKey.Of("/Statistics/Numbers");
        var ct = TestContext.Current.CancellationToken;
        CancellationToken seen = default;
        var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        var inFlight = cache.GetAsync(key, T0, Minute, token =>
        {
            seen = token;
            token.Register(() => gate.TrySetCanceled(token));
            return gate.Task;
        }, ct);
        cache.Clear();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => inFlight);
        Assert.True(seen.IsCancellationRequested);
        Assert.Equal(9, await cache.GetAsync(key, T0, Minute, _ => Task.FromResult(9), ct));
        Assert.Equal(2, cache.ReadsStarted);
    }
}
