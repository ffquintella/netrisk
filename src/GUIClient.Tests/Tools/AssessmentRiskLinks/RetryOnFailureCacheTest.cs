using System;
using System.Threading.Tasks;
using GUIClient.Tools.AssessmentRiskLinks;
using JetBrains.Annotations;
using Xunit;

namespace GUIClient.Tests.Tools.AssessmentRiskLinks;

/// <summary>
/// M86 (S72): the run viewer's risk list and category/source lists are read once per viewer, and a failed read is read
/// again on the next use. The viewer's first version cached with <c>field ??= ReadAsync()</c> and cleared the field in
/// the read's catch — but a read that fails before its first await runs that catch synchronously, before <c>??=</c>
/// assigns, so the failed (or empty) task was kept for the viewer's whole life.
/// </summary>
[TestSubject(typeof(RetryOnFailureCache<>))]
public class RetryOnFailureCacheTest
{
    [Fact]
    public async Task TestASourceThatThrowsSynchronouslyIsReadAgainOnTheNextUse()
    {
        var calls = 0;
        var cache = new RetryOnFailureCache<string>(() =>
        {
            calls++;
            if (calls == 1) throw new InvalidOperationException("unreachable");
            return Task.FromResult("risks");
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => cache.GetAsync());
        Assert.Equal("risks", await cache.GetAsync());
        Assert.Equal("risks", await cache.GetAsync());
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task TestASourceThatFailsBeforeItsFirstAwaitIsReadAgain()
    {
        var calls = 0;
        var cache = new RetryOnFailureCache<string>(async () =>
        {
            calls++;
            if (calls == 1) throw new InvalidOperationException("refused");
            await Task.Yield();
            return "lookups";
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => cache.GetAsync());
        Assert.Equal("lookups", await cache.GetAsync());
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task TestASourceThatFailsLaterIsReadAgain()
    {
        var calls = 0;
        var cache = new RetryOnFailureCache<int>(async () =>
        {
            calls++;
            await Task.Yield();
            if (calls == 1) throw new InvalidOperationException("timeout");
            return 42;
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => cache.GetAsync());
        Assert.Equal(42, await cache.GetAsync());
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task TestASuccessIsReadOnceAndInvalidateReadsAgain()
    {
        var calls = 0;
        var cache = new RetryOnFailureCache<int>(() => Task.FromResult(++calls));

        Assert.Equal(1, await cache.GetAsync());
        Assert.Equal(1, await cache.GetAsync());

        cache.Invalidate();
        Assert.Equal(2, await cache.GetAsync());
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task TestACancelledReadIsReadAgain()
    {
        var calls = 0;
        var cache = new RetryOnFailureCache<int>(() =>
            ++calls == 1 ? Task.FromCanceled<int>(new System.Threading.CancellationToken(true)) : Task.FromResult(7));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cache.GetAsync());
        Assert.Equal(7, await cache.GetAsync());
    }
}
