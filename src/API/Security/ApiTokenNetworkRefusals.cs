using System.Collections.Concurrent;

namespace API.Security;

/// <summary>
/// T596 (S77 D7): de-duplicates the Warning a token's refusal from outside its allowed networks logs, to one per token per
/// <see cref="Interval"/> and API process, so a misconfigured client retrying in a loop cannot flood the log. In memory,
/// like the confinement observations (<see cref="ApiTokenScopeConfinement.ShouldLogObservation"/>).
/// </summary>
public static class ApiTokenNetworkRefusals
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    /// <summary>More tokens than any installation issues; past it the memory is cleared rather than left to grow.</summary>
    private const int MaxTrackedTokens = 10_000;

    private static readonly ConcurrentDictionary<int, DateTime> LastLogged = new();

    /// <summary>True for a token's first refusal this process has seen, and again once an hour has passed since the last.</summary>
    public static bool ShouldLog(int tokenId, DateTime nowUtc)
    {
        if (LastLogged.Count >= MaxTrackedTokens) LastLogged.Clear();

        while (true)
        {
            if (!LastLogged.TryGetValue(tokenId, out var last))
            {
                if (LastLogged.TryAdd(tokenId, nowUtc)) return true;
                continue;
            }

            if (nowUtc - last < Interval) return false;
            if (LastLogged.TryUpdate(tokenId, nowUtc, last)) return true;
        }
    }
}
