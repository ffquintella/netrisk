using System.Collections.Concurrent;

namespace ServerServices.Findings;

/// <summary>
/// T586 (S77 G7): lets <see cref="ApiTokensService.TouchAsync"/> write a token's last use at most once per
/// <see cref="Interval"/>. In memory and per process: a second API host may write once more in the same minute, which
/// is the cost of keeping a database write off every authenticated request.
/// </summary>
public sealed class ApiTokenUseThrottle
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    /// <summary>More tokens than any installation issues; past it the map is cleared rather than left to grow.</summary>
    internal const int MaxTrackedTokens = 10_000;

    private readonly ConcurrentDictionary<int, DateTime> _lastWritten = new();

    /// <summary>
    /// True when the use at <paramref name="nowUtc"/> should be written: the token's first use this process has seen, or
    /// one at least <see cref="Interval"/> after the last written. A true answer records the use, so of two concurrent
    /// callers in the same minute only one is told to write.
    /// </summary>
    public bool TryEnter(int tokenId, DateTime nowUtc)
    {
        if (_lastWritten.Count >= MaxTrackedTokens) _lastWritten.Clear();

        while (true)
        {
            if (!_lastWritten.TryGetValue(tokenId, out var last))
            {
                if (_lastWritten.TryAdd(tokenId, nowUtc)) return true;
                continue;
            }

            if (nowUtc - last < Interval) return false;
            if (_lastWritten.TryUpdate(tokenId, nowUtc, last)) return true;
        }
    }
}
