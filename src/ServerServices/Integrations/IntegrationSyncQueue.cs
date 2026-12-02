using DAL.Context;
using DAL.Entities;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;

namespace ServerServices.Integrations;

/// <summary>
/// The queued manual request (M56, T265; S40 §8.7): the API writes a Queued row and the job host claims it. Shared by the
/// built-in Tenable engine and the generic connector engine (connector spec S4 §4), so both claim one way.
/// </summary>
public static class IntegrationSyncQueue
{
    /// <summary>A Queued request the job host has not picked up in this long is settled, so it cannot refuse every retry.</summary>
    public static readonly TimeSpan QueuedExpiry = TimeSpan.FromHours(24);

    /// <summary>
    /// <c>UPDATE … SET status = Running, started_at = now, heartbeat_at = now WHERE id = ? AND status = Queued</c>, checking
    /// the rows affected (S40 §9.4), so two job hosts never run one request; the in-memory provider takes a tracked update.
    /// Answers the claimed row, or null when another claim won.
    /// </summary>
    public static async Task<IntegrationSyncLog?> ClaimAsync(AuditableContext db, int logId, DateTime nowUtc, CancellationToken ct)
    {
        if (db.Database.IsRelational())
        {
            var won = await db.IntegrationSyncLogs
                .Where(l => l.Id == logId && l.Status == IntegrationSyncStatus.Queued)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(l => l.Status, IntegrationSyncStatus.Running)
                    .SetProperty(l => l.StartedAt, nowUtc)
                    .SetProperty(l => l.HeartbeatAt, nowUtc)
                    .SetProperty(l => l.Summary, (string?)null), ct) == 1;
            return won ? await db.IntegrationSyncLogs.AsNoTracking().FirstAsync(l => l.Id == logId, ct) : null;
        }

        var row = await db.IntegrationSyncLogs.FirstOrDefaultAsync(
            l => l.Id == logId && l.Status == IntegrationSyncStatus.Queued, ct);
        if (row is null) return null;
        row.Status = IntegrationSyncStatus.Running;
        row.StartedAt = nowUtc;
        row.HeartbeatAt = nowUtc;
        row.Summary = null;
        await db.SaveChangesAsync(ct);
        return row;
    }

    /// <summary>
    /// Returns a claimed request to the queue exactly as it was queued (<paramref name="request"/> is the row read before
    /// the claim), for a connector engine that claimed it and then found its engine switch moved: the engine that owns
    /// the queue next runs it (connector spec S6 §8 step 3). Only while it is still Running.
    /// </summary>
    public static async Task<bool> ReleaseAsync(AuditableContext db, IntegrationSyncLog request, CancellationToken ct)
    {
        if (db.Database.IsRelational())
            return await db.IntegrationSyncLogs
                .Where(l => l.Id == request.Id && l.Status == IntegrationSyncStatus.Running)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(l => l.Status, IntegrationSyncStatus.Queued)
                    .SetProperty(l => l.StartedAt, request.StartedAt)
                    .SetProperty(l => l.HeartbeatAt, request.HeartbeatAt)
                    .SetProperty(l => l.Summary, request.Summary), ct) == 1;

        var row = await db.IntegrationSyncLogs.FirstOrDefaultAsync(
            l => l.Id == request.Id && l.Status == IntegrationSyncStatus.Running, ct);
        if (row is null) return false;
        row.Status = IntegrationSyncStatus.Queued;
        row.StartedAt = request.StartedAt;
        row.HeartbeatAt = request.HeartbeatAt;
        row.Summary = request.Summary;
        await db.SaveChangesAsync(ct);
        return true;
    }
}
