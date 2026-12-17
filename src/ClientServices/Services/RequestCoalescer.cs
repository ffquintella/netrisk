using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace ClientServices.Services;

/// <summary>Which earlier request a caller of a <see cref="RequestCoalescer{TKey,TResult}"/> may take its answer from.</summary>
internal enum CoalescingMode
{
    /// <summary>The request already in flight. For a cache fill: what the caller would have read from the cache anyway.</summary>
    ShareInFlight,

    /// <summary>
    /// Never a request sent before the call: callers arriving while one is in flight share the single request sent once
    /// it ends, so every answer is the server's state after the call. For reads promised fresh.
    /// </summary>
    ShareNext
}

/// <summary>
/// T572: concurrent callers of the same read share one request, so N callers of an expensive list cause one download at a
/// time instead of N in parallel. The request runs on the thread pool, never on a caller's synchronization context, so a
/// caller blocking on its answer on the UI thread cannot deadlock one started there. A request is forgotten before anyone
/// sees its outcome: a failure is never served again, and a caller arriving after an answer sends anew. No caller's token
/// reaches the fetch, so none can cancel what others wait for. Callers share the result object: treat it as read-only.
/// </summary>
internal sealed class RequestCoalescer<TKey, TResult>(CoalescingMode mode) where TKey : notnull
{
    private readonly object _gate = new();
    private readonly Dictionary<TKey, Task<TResult>> _inFlight = new();
    private readonly Dictionary<TKey, Task<TResult>> _queued = new();

    public CoalescingMode Mode { get; } = mode;

    /// <summary>The answer to <paramref name="fetch"/> for <paramref name="key"/>, shared as <see cref="Mode"/> allows.</summary>
    public Task<TResult> RunAsync(TKey key, Func<Task<TResult>> fetch)
    {
        ArgumentNullException.ThrowIfNull(fetch);

        lock (_gate)
        {
            // A registered request is removed before it completes; IsCompleted only guards against ever serving an answer.
            if (Mode == CoalescingMode.ShareInFlight)
                return _inFlight.TryGetValue(key, out var shared) && !shared.IsCompleted ? shared : StartLocked(key, fetch);

            // Not sent yet: what it answers is the server's state after every caller sharing it arrived.
            if (_queued.TryGetValue(key, out var queued) && !queued.IsCompleted) return queued;
            if (!_inFlight.TryGetValue(key, out var running) || running.IsCompleted) return StartLocked(key, fetch);

            var next = SendAfterAsync(key, running, fetch);
            _queued[key] = next;
            return next;
        }
    }

    private async Task<TResult> SendAfterAsync(TKey key, Task<TResult> running, Func<Task<TResult>> fetch)
    {
        try
        {
            await running.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // That request's failure is its own callers'; this one is a request of its own.
        }

        Task<TResult> mine;
        lock (_gate)
        {
            _queued.Remove(key);
            mine = StartLocked(key, fetch);
        }

        return await mine.ConfigureAwait(false);
    }

    private Task<TResult> StartLocked(TKey key, Func<Task<TResult>> fetch)
    {
        Task<TResult>? request = null;
        // The finally takes the gate, which the caller holds until `request` is assigned and registered below.
        request = Task.Run(async () =>
        {
            try
            {
                return await fetch().ConfigureAwait(false);
            }
            finally
            {
                lock (_gate)
                {
                    if (_inFlight.TryGetValue(key, out var current) && ReferenceEquals(current, request))
                        _inFlight.Remove(key);
                }
            }
        });
        _inFlight[key] = request;
        return request;
    }
}
