using DAL.Context;
using DAL.Entities;
using Microsoft.EntityFrameworkCore;

namespace ServerServices.Topology;

/// <summary>Stores a host's route as reported by one tool, replacing what that tool reported before (S83, M112, T716).</summary>
public static class RouteHopRecorder
{
    /// <summary>
    /// Replaces the hops of (<paramref name="hostId"/>, <paramref name="source"/>) with <paramref name="hops"/>. Importing the
    /// same scan twice therefore leaves the same rows. An empty list changes nothing: no readable route is not evidence the
    /// old one is gone.
    /// </summary>
    public static async Task<int> ReplaceAsync(NRDbContext db, int hostId, string source, IReadOnlyList<string> hops,
        CancellationToken ct = default)
    {
        if (hops.Count == 0) return 0;

        var tool = source.Length > 64 ? source[..64] : source;
        var old = await db.HostRouteHops.Where(h => h.HostId == hostId && h.Source == tool).ToListAsync(ct);
        db.HostRouteHops.RemoveRange(old);
        // The unique key is (host, source, index): the removals must reach the database before the inserts do.
        if (old.Count > 0) await db.SaveChangesAsync(ct);

        var now = DateTime.UtcNow;
        for (var i = 0; i < hops.Count; i++)
            db.HostRouteHops.Add(new HostRouteHop { HostId = hostId, Source = tool, HopIndex = i + 1, HopIp = hops[i], CreatedAt = now });

        await db.SaveChangesAsync(ct);
        return hops.Count;
    }
}
