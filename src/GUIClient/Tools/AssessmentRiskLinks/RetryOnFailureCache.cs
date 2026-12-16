using System;
using System.Threading;
using System.Threading.Tasks;

namespace GUIClient.Tools.AssessmentRiskLinks;

/// <summary>
/// A value read once and kept for the life of its owner, unless the read fails (throws, faults or is cancelled): then
/// the next use reads again. The run viewer's risk list and category/source lists (M86, S72) go through it. The task is
/// stored first and forgotten by a continuation that runs after the store, so a read that fails before its first await
/// is not kept — the viewer's earlier <c>_field ??= ReadAsync()</c> kept it for good (RetryOnFailureCacheTest).
/// </summary>
public sealed class RetryOnFailureCache<T>(Func<Task<T>> source)
{
    private readonly Func<Task<T>> _source = source ?? throw new ArgumentNullException(nameof(source));
    private readonly Lock _gate = new();
    private Task<T>? _task;

    /// <summary>The cached read, or a new one when there is none or the last one failed.</summary>
    public Task<T> GetAsync()
    {
        Task<T> task;
        lock (_gate)
        {
            if (_task is { } cached) return cached;

            try
            {
                task = _source() ?? Task.FromException<T>(new InvalidOperationException("The source returned no task."));
            }
            catch (Exception ex)
            {
                // A synchronous failure is answered as a failed task and never stored.
                return Task.FromException<T>(ex);
            }

            _task = task;
        }

        // After the store, so a task that has already failed is forgotten too (the continuation then runs at once).
        task.ContinueWith(Forget, task, CancellationToken.None,
            TaskContinuationOptions.NotOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return task;
    }

    /// <summary>Forgets the cached value: the next use reads again (a risk was created, so the list is stale).</summary>
    public void Invalidate()
    {
        lock (_gate) _task = null;
    }

    private void Forget(Task<T> _, object? failed)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_task, failed)) _task = null;
        }
    }
}
