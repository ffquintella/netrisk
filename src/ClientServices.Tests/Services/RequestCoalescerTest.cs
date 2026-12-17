using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Services;
using JetBrains.Annotations;
using Xunit;

namespace ClientServices.Tests.Services;

/// <summary>
/// T572: concurrent callers of one read share one request; a failure is never served to a later caller; a fresh read
/// never takes a request sent before it; and the request never runs on a caller's synchronization context.
/// </summary>
[TestSubject(typeof(RequestCoalescer<,>))]
public class RequestCoalescerTest
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    /// <summary>A fetch the test answers by hand, counting how many were sent and how many ran at once.</summary>
    private sealed class ScriptedFetch
    {
        private readonly List<TaskCompletionSource<string>> _sent = new();
        private int _running;
        private int _maxRunning;

        public int Sent
        {
            get
            {
                lock (_sent) return _sent.Count;
            }
        }

        public int MaxRunning => Volatile.Read(ref _maxRunning);

        public async Task<string> RunAsync()
        {
            var answer = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_sent) _sent.Add(answer);
            var running = Interlocked.Increment(ref _running);
            lock (_sent) _maxRunning = Math.Max(_maxRunning, running);
            try
            {
                return await answer.Task;
            }
            finally
            {
                Interlocked.Decrement(ref _running);
            }
        }

        public async Task SentAsync(int count)
        {
            var deadline = DateTime.UtcNow + Patience;
            while (Sent < count)
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException($"{count} requests were never sent ({Sent}).");
                await Task.Delay(5);
            }
        }

        public void Answer(int request, string value)
        {
            lock (_sent) _sent[request].SetResult(value);
        }

        public void Fail(int request, Exception error)
        {
            lock (_sent) _sent[request].SetException(error);
        }
    }

    [Fact]
    public async Task TestConcurrentCallersShareTheRequestInFlight()
    {
        var coalescer = new RequestCoalescer<string, string>(CoalescingMode.ShareInFlight);
        var fetch = new ScriptedFetch();

        var callers = Enumerable.Range(0, 8).Select(_ => coalescer.RunAsync("all", fetch.RunAsync)).ToList();
        await fetch.SentAsync(1);
        fetch.Answer(0, "map");

        Assert.All(await Task.WhenAll(callers), answer => Assert.Equal("map", answer));
        Assert.Equal(1, fetch.Sent);
    }

    [Fact]
    public async Task TestACallerArrivingAfterTheAnswerSendsANewRequest()
    {
        var coalescer = new RequestCoalescer<string, string>(CoalescingMode.ShareInFlight);
        var fetch = new ScriptedFetch();

        var first = coalescer.RunAsync("all", fetch.RunAsync);
        await fetch.SentAsync(1);
        fetch.Answer(0, "old");
        Assert.Equal("old", await first);

        var second = coalescer.RunAsync("all", fetch.RunAsync);
        await fetch.SentAsync(2);
        fetch.Answer(1, "new");

        Assert.Equal("new", await second);
        Assert.Equal(2, fetch.Sent);
    }

    [Theory]
    [InlineData(false)] // ShareInFlight
    [InlineData(true)]  // ShareNext
    public async Task TestAFailureReachesEveryCallerSharingItAndIsNeverServedAgain(bool shareNext)
    {
        var mode = shareNext ? CoalescingMode.ShareNext : CoalescingMode.ShareInFlight;
        var coalescer = new RequestCoalescer<string, string>(mode);
        var fetch = new ScriptedFetch();

        var callers = Enumerable.Range(0, 4).Select(_ => coalescer.RunAsync("all", fetch.RunAsync)).ToList();
        await fetch.SentAsync(1);
        fetch.Fail(0, new InvalidOperationException("refused"));
        if (mode == CoalescingMode.ShareNext)
        {
            // The callers queued behind the failed request get one of their own, sent after it.
            await fetch.SentAsync(2);
            fetch.Fail(1, new InvalidOperationException("refused again"));
        }

        foreach (var caller in callers) await Assert.ThrowsAsync<InvalidOperationException>(() => caller);

        var sentBefore = fetch.Sent;
        var later = coalescer.RunAsync("all", fetch.RunAsync);
        await fetch.SentAsync(sentBefore + 1);
        fetch.Answer(sentBefore, "map");
        Assert.Equal("map", await later);
    }

    [Fact]
    public async Task TestAFreshReadNeverTakesTheRequestAlreadyInFlight()
    {
        var coalescer = new RequestCoalescer<string, string>(CoalescingMode.ShareNext);
        var fetch = new ScriptedFetch();

        var first = coalescer.RunAsync("all", fetch.RunAsync);
        await fetch.SentAsync(1);
        var later = Enumerable.Range(0, 6).Select(_ => coalescer.RunAsync("all", fetch.RunAsync)).ToList();
        await Task.Delay(50);
        Assert.Equal(1, fetch.Sent); // queued: nothing more goes out while the first is in flight

        fetch.Answer(0, "before");
        await fetch.SentAsync(2);
        fetch.Answer(1, "after");

        Assert.Equal("before", await first);
        Assert.All(await Task.WhenAll(later), answer => Assert.Equal("after", answer));
        Assert.Equal(2, fetch.Sent);
        Assert.Equal(1, fetch.MaxRunning);
    }

    [Fact]
    public async Task TestAFreshReadAfterTheAnswerSendsANewRequest()
    {
        var coalescer = new RequestCoalescer<string, string>(CoalescingMode.ShareNext);
        var fetch = new ScriptedFetch();

        var first = coalescer.RunAsync("all", fetch.RunAsync);
        await fetch.SentAsync(1);
        fetch.Answer(0, "one");
        await first;

        var second = coalescer.RunAsync("all", fetch.RunAsync);
        await fetch.SentAsync(2);
        fetch.Answer(1, "two");

        Assert.Equal("two", await second);
    }

    [Theory]
    [InlineData(false)] // ShareInFlight
    [InlineData(true)]  // ShareNext
    public async Task TestDifferentKeysNeverShare(bool shareNext)
    {
        var mode = shareNext ? CoalescingMode.ShareNext : CoalescingMode.ShareInFlight;
        var coalescer = new RequestCoalescer<string, string>(mode);
        var fetch = new ScriptedFetch();

        var a = coalescer.RunAsync("agent-a", fetch.RunAsync);
        var b = coalescer.RunAsync("agent-b", fetch.RunAsync);
        await fetch.SentAsync(2);
        fetch.Answer(0, "first");
        fetch.Answer(1, "second");

        Assert.Equal(new[] { "first", "second" }, (await Task.WhenAll(a, b)).Order());
        Assert.Equal(2, fetch.MaxRunning);
    }

    /// <summary>A UI thread blocked on its answer: anything posted to it never runs.</summary>
    private sealed class BlockedContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
        {
        }

        public override void Send(SendOrPostCallback d, object? state) => throw new InvalidOperationException("blocked");
    }

    [Theory]
    [InlineData(false)] // ShareInFlight
    [InlineData(true)]  // ShareNext
    public async Task TestARequestStartedOnABlockedContextStillCompletes(bool shareNext)
    {
        var mode = shareNext ? CoalescingMode.ShareNext : CoalescingMode.ShareInFlight;
        // GetAll() blocks the UI thread on GetAllAsync (AsyncHelper.RunSync): a shared request that resumed on the
        // context of the caller that started it would never finish, and every caller sharing it would hang.
        var coalescer = new RequestCoalescer<string, int>(mode);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var previous = SynchronizationContext.Current;
        Task<int> answer;
        SynchronizationContext.SetSynchronizationContext(new BlockedContext());
        try
        {
            answer = coalescer.RunAsync("all", async () =>
            {
                await release.Task;
                await Task.Yield();
                return 42;
            });
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        release.SetResult();

        Assert.Equal(42, await answer.WaitAsync(Patience)); // a TimeoutException: it resumed on the blocked context
    }
}
