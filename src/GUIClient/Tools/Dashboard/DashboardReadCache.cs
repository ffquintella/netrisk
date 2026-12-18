using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GUIClient.Tools.Dashboard;

/// <summary>
/// A read of the main dashboard, named by its route and parameters (S61 §6.7). Parameters are ordered by name and a
/// null value is dropped, so two panels that ask for the same thing in a different order share one call.
/// </summary>
public readonly record struct DashboardReadKey(string Route, string Parameters)
{
    public static DashboardReadKey Of(string route, params (string Name, string? Value)[] parameters)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(route);
        var query = string.Join("&", (parameters ?? [])
            .Where(p => p.Value is not null)
            .OrderBy(p => p.Name, StringComparer.Ordinal)
            .Select(p => Uri.EscapeDataString(p.Name) + "=" + Uri.EscapeDataString(p.Value!)));
        return new DashboardReadKey(route, query);
    }

    public override string ToString() => Parameters.Length == 0 ? Route : Route + "?" + Parameters;
}

/// <summary>
/// The main dashboard's read cache (S61 §6.7): equal reads of different panels are one call, valid for the cadence of
/// the panel that asks. A read in flight is shared and a failed one is forgotten at once, so "try again" really tries.
/// A caller can stop waiting without cancelling the read for the others; the read stops only on Clear or Dispose.
/// An entry's age counts from the <c>now</c> of the request that started it — the host's tick, from which the panel's
/// cadence is also measured — so when a panel is due, its own entry has expired.
/// </summary>
public sealed class DashboardReadCache : IDisposable
{
    private readonly object _sync = new();
    private readonly Dictionary<DashboardReadKey, Entry> _entries = new();
    private CancellationTokenSource _lifetime = new();

    private sealed record Entry(DateTimeOffset StartedAt, Task<object?> Read);

    /// <summary>How many reads were started rather than served from the cache.</summary>
    public int ReadsStarted { get; private set; }

    /// <summary>
    /// The value of <paramref name="key"/>: the cached one when it was started less than <paramref name="validity"/>
    /// before <paramref name="now"/> and has not failed, otherwise a new read.
    /// </summary>
    public Task<T> GetAsync<T>(DashboardReadKey key, DateTimeOffset now, TimeSpan validity,
        Func<CancellationToken, Task<T>> read, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(read);
        Task<object?> shared;
        lock (_sync)
        {
            if (!_entries.TryGetValue(key, out var entry) || entry.Read.IsFaulted || entry.Read.IsCanceled ||
                now - entry.StartedAt >= validity || now < entry.StartedAt)
            {
                entry = new Entry(now, Start(key, read, _lifetime.Token));
                _entries[key] = entry;
                ReadsStarted++;
            }

            shared = entry.Read;
        }

        return Await<T>(shared, cancellationToken);
    }

    /// <summary>Forgets every entry and stops the reads in flight: a new session (another user) starts from nothing.</summary>
    public void Clear()
    {
        CancellationTokenSource previous;
        lock (_sync)
        {
            _entries.Clear();
            previous = _lifetime;
            _lifetime = new CancellationTokenSource();
        }

        previous.Cancel();
        previous.Dispose();
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _entries.Clear();
            _lifetime.Cancel();
            _lifetime.Dispose();
        }
    }

    private Task<object?> Start<T>(DashboardReadKey key, Func<CancellationToken, Task<T>> read, CancellationToken lifetime)
    {
        var task = Run(read, lifetime);
        // A failure is not an answer: drop it so the next request reads again, if it is still this key's entry.
        task.ContinueWith(t =>
        {
            _ = t.Exception; // observed: every waiter may have stopped waiting already
            lock (_sync)
                if (_entries.TryGetValue(key, out var current) && ReferenceEquals(current.Read, t))
                    _entries.Remove(key);
        }, CancellationToken.None, TaskContinuationOptions.NotOnRanToCompletion, TaskScheduler.Default);
        return task;
    }

    private static async Task<object?> Run<T>(Func<CancellationToken, Task<T>> read, CancellationToken lifetime) =>
        await read(lifetime);

    private static async Task<T> Await<T>(Task<object?> shared, CancellationToken cancellationToken)
    {
        var value = await shared.WaitAsync(cancellationToken);
        return value is null ? default! : (T)value;
    }
}
