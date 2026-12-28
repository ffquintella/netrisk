using DAL.Entities;
using DAL.Enums;
using Serilog;
using ServerServices.Services;

namespace ServerServices.Plugins.Data;

/// <summary>Who is reading through which plugin: what every access row and log line of one query has in common.</summary>
internal sealed record PluginDataAccessSubject(int InstallationId, string PluginKey, string SourceId, int UserId, string Actor,
    string CorrelationId);

/// <summary>
/// Writes the <c>plugin_data_access_events</c> row and the log line of one call (S79 D3.7, T612). Neither ever carries a
/// record, a filter, a parameter, a path or a body — only counts, the outcome and, for an outbound request, the host name.
/// </summary>
internal sealed class PluginDataAccessRecorder(ILogger logger, IDalService dalService, PluginDataAccessSubject subject,
    TimeSpan timeout)
{
    /// <summary>
    /// True when the row is committed. False when it is not, for whatever reason, and then the caller must not hand out what
    /// it read: a read nobody can see afterwards is the one thing this feature promises never to do.
    /// </summary>
    public async Task<bool> TryRecordAsync(string capability, PluginDataAccessOperation operation,
        PluginDataAccessOutcome outcome, int rows, string? targetHost = null)
    {
        try
        {
            // Its own time and not the query's: a query that ran out of time still leaves its row.
            using var limit = new CancellationTokenSource(timeout);
            await using var db = dalService.GetContext(withIdentity: false, bypassEntityScope: true);
            db.UserId = subject.UserId;
            db.AuditActor = subject.Actor;
            db.PluginDataAccessEvents.Add(new PluginDataAccessEvent
            {
                PluginInstallationId = subject.InstallationId, UserId = subject.UserId, Capability = capability,
                Operation = operation, SourceId = subject.SourceId, RowCount = rows, Outcome = outcome,
                TargetHost = targetHost, CorrelationId = subject.CorrelationId, CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync(limit.Token);
        }
        catch (Exception ex)
        {
            logger.Error(ex,
                "plugin.data.unrecorded ; plugin={Plugin} user={UserId} capability={Capability} outcome={Outcome}: the access row could not be written, so the call is refused",
                subject.PluginKey, subject.UserId, capability, outcome);
            return false;
        }

        logger.Information("plugin.data.read ; plugin={Plugin} user={UserId} capability={Capability} rows={Rows} outcome={Outcome}",
            subject.PluginKey, subject.UserId, capability, rows, outcome);
        return true;
    }

    /// <summary>A call after the query returned: worth a warning, because no honest plugin keeps its reader.</summary>
    public void WarnLate(string capability) => logger.Warning(
        "plugin.data.late ; plugin={Plugin} user={UserId} capability={Capability}: the plugin used its reader after its query returned",
        subject.PluginKey, subject.UserId, capability);

    /// <summary>What went wrong, for the operator; the plugin is only told that the host could not serve the read.</summary>
    public void Failed(Exception exception, string capability) => logger.Error(exception,
        "plugin.data.failed ; plugin={Plugin} user={UserId} capability={Capability}", subject.PluginKey, subject.UserId, capability);
}
