using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GUIClient.Notifications;

/// <summary>Outcome of a bulk operation over notifications.</summary>
public readonly record struct NotificationBatchResult(int Succeeded, IReadOnlyList<int> Failed);

/// <summary>
/// Runs one per-message call for many messages. The API has no bulk "mark as read" endpoint, so
/// "mark all as read" is a bounded-parallel fan-out of the single-message call. A failure on one
/// message must not stop the rest, and must be reported, not swallowed: the caller reloads the
/// list afterwards, so whatever the server refused stays visibly unread.
/// </summary>
public static class NotificationBatch
{
    public const int DefaultParallelism = 4;

    public static async Task<NotificationBatchResult> RunAsync(
        IEnumerable<int> ids,
        Func<int, Task> action,
        int maxParallelism = DefaultParallelism,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(action);
        if (maxParallelism < 1) throw new ArgumentOutOfRangeException(nameof(maxParallelism));

        var succeeded = 0;
        var failed = new List<int>();
        var gate = new object();

        await Parallel.ForEachAsync(
            ids.Distinct(),
            new ParallelOptions { MaxDegreeOfParallelism = maxParallelism, CancellationToken = cancellationToken },
            async (id, _) =>
            {
                try
                {
                    await action(id);
                    lock (gate) succeeded++;
                }
                catch (Exception)
                {
                    lock (gate) failed.Add(id);
                }
            });

        failed.Sort();
        return new NotificationBatchResult(succeeded, failed);
    }
}
