using Contracts.Connectors;
using DAL.Context;
using DAL.Entities;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Model.Exceptions;
using ServerServices.Interfaces;
using ServerServices.Services;
using ILogger = Serilog.ILogger;

namespace ServerServices.Integrations.Connectors;

/// <summary>The generic connector sync engine (connector spec S4 §4): what the job host runs on every tick.</summary>
public interface IConnectorSyncService
{
    /// <summary>
    /// Reaps stale rows, runs the queued manual requests, then the due scheduled runs, of every connector kind whose
    /// engine switch is <see cref="ConnectorEngine.Plugin"/>.
    /// </summary>
    Task<ConnectorSyncTick> RunPendingAsync(DateTime nowUtc, CancellationToken ct = default);
}

/// <summary>What one tick did.</summary>
public sealed class ConnectorSyncTick
{
    /// <summary>Runs handed to the connector.</summary>
    public int Runs { get; set; }

    /// <summary>Runs and requests settled Failed by this tick, including those that could not start.</summary>
    public int Failed { get; set; }

    /// <summary>
    /// Queued requests and due runs left for a later tick or another engine (plugin not on this host, run in flight, the
    /// kind's switch moved away from plugin during the tick).
    /// </summary>
    public int Deferred { get; set; }

    /// <summary>Due runs not run this time (plugin disabled, run in flight); their anchor moved.</summary>
    public int Skipped { get; set; }

    public int Expired { get; set; }
    public int Reaped { get; set; }
}

/// <inheritdoc cref="IConnectorSyncService" />
public class ConnectorSyncService(
    ILogger logger,
    IDalService dalService,
    IIntegrationSyncTracker tracker,
    IPluginsService plugins,
    IConnectorEngineSwitch engineSwitch,
    IConnectorRunExecutor executor)
    : ServiceBase(logger, dalService), IConnectorSyncService
{
    public const string ConnectionDeletedMessage = "The connection was deleted before the job host ran it.";
    public const string ConnectionDisabledMessage = "The connection is disabled.";
    public const string PluginDisabledMessage = "The connector plugin is disabled.";
    public const string WrongContractMessage = "The connector plugin was built for another contract version.";
    public const string KindRefusedMessage = "The connector plugin's kind is refused on this host.";
    public const string PluginBrokenMessage = "The connector plugin is installed but cannot be used on this host.";
    public const string CancelledMessage = "The run was cancelled.";
    public const string QueuedExpiredMessage =
        "The manual request was not picked up by the job host within a day; request it again.";
    public const string PluginNotInstalledMessage =
        "The manual request expired: the connector plugin is not installed on the job host.";

    private const int MaxMessageLength = 2000;

    public async Task<ConnectorSyncTick> RunPendingAsync(DateTime nowUtc, CancellationToken ct = default)
    {
        var tick = new ConnectorSyncTick();
        var state = await LoadTickStateAsync(ct);
        var ranNow = new HashSet<int>();

        await SettleStaleRowsAsync(state, nowUtc, tick, ct);
        await RunQueuedAsync(state, nowUtc, ranNow, tick, ct);
        await RunDueAsync(state, nowUtc, ranNow, tick, ct);

        return tick;
    }

    public static string WrongKindMessage(string kind) =>
        $"The connector plugin no longer serves this connection's kind ('{kind}').";

    // --- ownership ---------------------------------------------------------------------------------------------------

    private async Task<TickState> LoadTickStateAsync(CancellationToken ct)
    {
        List<IntegrationConnection> connections;
        await using (var db = DalService.GetContext())
        {
            connections = await db.IntegrationConnections.AsNoTracking().OrderBy(c => c.Id).ToListAsync(ct);
        }

        var engines = new Dictionary<string, ConnectorEngine>(StringComparer.Ordinal);
        foreach (var kind in connections.Select(c => c.Kind).Append(ConnectorIntegrationKinds.TenableVm).Distinct())
            engines[kind] = await engineSwitch.GetAsync(kind, ct);

        return new TickState(connections, engines);
    }

    private enum PluginState { Ready, NotLoaded, Disabled, Unsupported, WrongKind }

    private sealed record Resolved(PluginState State, INetriskIntegrationConnectorPlugin? Plugin, string? Message);

    private sealed record PluginLookup(INetriskIntegrationConnectorPlugin? Plugin, string? Refusal, bool Enabled,
        bool KindRefused = false, bool Broken = false);

    /// <summary>The D9 cases of S4 §4, resolved once per plugin per tick. A failed lookup defers rather than fails.</summary>
    private async Task<Resolved> ResolveAsync(TickState state, IntegrationConnection connection)
    {
        if (!state.Plugins.TryGetValue(connection.PluginName, out var lookup))
        {
            try
            {
                var resolution = await plugins.ResolveConnectorAsync(connection.PluginName);
                var enabled = resolution.Plugin is not null && await plugins.PluginIsEnabledAsync(connection.PluginName);
                lookup = new PluginLookup(resolution.Plugin, resolution.Refusal, enabled, resolution.KindRefused,
                    resolution.Broken);
            }
            catch (Exception ex)
            {
                Logger.Error("Resolving the connector plugin {Plugin} failed ({Type}); its runs are deferred",
                    connection.PluginName, ex.GetType().Name);
                lookup = new PluginLookup(null, null, false);
            }

            state.Plugins[connection.PluginName] = lookup;
        }

        if (lookup.Refusal is not null)
            return new Resolved(PluginState.Unsupported, null,
                $"{(lookup.KindRefused ? KindRefusedMessage : lookup.Broken ? PluginBrokenMessage : WrongContractMessage)} " +
                lookup.Refusal);
        if (lookup.Plugin is null) return new Resolved(PluginState.NotLoaded, null, null);
        if (!lookup.Enabled) return new Resolved(PluginState.Disabled, null, PluginDisabledMessage);
        if (!string.Equals(lookup.Plugin.ConnectorKind, connection.Kind, StringComparison.Ordinal))
            return new Resolved(PluginState.WrongKind, null, WrongKindMessage(connection.Kind));
        return new Resolved(PluginState.Ready, lookup.Plugin, null);
    }

    /// <summary>
    /// S6 §8, read after a claim has committed its Running row and before anything runs: a transition committed before
    /// this read is seen here, and one committed after it is followed by a drain that sees the claimed row and waits for
    /// the run. A kind found lost stays lost for the rest of the tick, which then claims nothing more of it.
    /// </summary>
    private async Task<bool> StillOwnedAsync(TickState state, string? kind, CancellationToken ct)
    {
        if (kind is null) return true;
        if (state.Lost.Contains(kind)) return false;

        var engine = await engineSwitch.GetAsync(kind, ct);
        if (engine == ConnectorEngine.Plugin) return true;

        state.Lost.Add(kind);
        Logger.Information("The {Kind} engine switch moved to {Engine} during the tick; its remaining runs are left to the " +
                           "engine that owns it", kind, ConnectorEngineRules.Text(engine));
        return false;
    }

    /// <summary>The kind a queued row belongs to: its connection's, else tenable-vm for a Tenable row, else none to own.</summary>
    private static string? KindOf(IntegrationSyncLog row, IntegrationConnection? connection) =>
        connection?.Kind ?? (row.Integration == IntegrationKind.Tenable ? ConnectorIntegrationKinds.TenableVm : null);

    /// <summary>Puts a request claimed by a tick that lost the kind back in the queue, as it was queued.</summary>
    private async Task ReleaseQueuedAsync(IntegrationSyncLog request, CancellationToken ct)
    {
        try
        {
            await using var db = DalService.GetContext();
            await IntegrationSyncQueue.ReleaseAsync(db, request, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Left Running, it is a stale row the next owner's reaper settles; nothing ran under it.
            Logger.Error("The connector sync request {Log} could not be returned to the queue ({Type})", request.Id,
                ex.GetType().Name);
        }
    }

    /// <summary>Takes back a scheduled claim nothing ran under: no row, no run, no failure.</summary>
    private async Task ReleaseScheduledAsync(int logId, CancellationToken ct)
    {
        try
        {
            await using var db = DalService.GetContext();
            await IntegrationSyncLedger.ReleaseAsync(db, logId, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.Error("The connector sync claim {Log} could not be taken back ({Type})", logId, ex.GetType().Name);
        }
    }

    /// <summary>One Information line per connection per tick while its plugin has not reached this host (D9).</summary>
    private void AnnounceDeferral(TickState state, IntegrationConnection connection)
    {
        if (!state.Announced.Add(connection.Id)) return;
        Logger.Information(
            "Connector connection {Connection} ({Kind}) waits for its plugin {Plugin}, which is not installed on this job host yet",
            connection.Id, connection.Kind, connection.PluginName);
    }

    // --- 1. stale rows -------------------------------------------------------------------------------------------------

    /// <summary>Running rows past the heartbeat horizon, and Queued rows nobody claimed in a day, of owned connections.</summary>
    private async Task SettleStaleRowsAsync(TickState state, DateTime nowUtc, ConnectorSyncTick tick, CancellationToken ct)
    {
        var integrations = state.Integrations;
        var heartbeatHorizon = nowUtc - IntegrationSyncLedger.StaleAfter;
        var queuedHorizon = nowUtc - IntegrationSyncQueue.QueuedExpiry;

        await using var db = DalService.GetContext();
        var stale = (await db.IntegrationSyncLogs
                .Where(l => integrations.Contains(l.Integration) &&
                            ((l.Status == IntegrationSyncStatus.Running && (l.HeartbeatAt ?? l.StartedAt) < heartbeatHorizon) ||
                             (l.Status == IntegrationSyncStatus.Queued && l.StartedAt < queuedHorizon)))
                .ToListAsync(ct))
            .Where(state.OwnsRow)
            .ToList();

        foreach (var row in stale)
        {
            if (row.Status == IntegrationSyncStatus.Running)
            {
                row.ErrorMessage = IntegrationSyncLedger.AbandonedMessage(nowUtc - row.StartedAt,
                    nowUtc - (row.HeartbeatAt ?? row.StartedAt));
                tick.Reaped++;
            }
            else
            {
                var notInstalled = row.ConnectionId is { } id && state.Connections.TryGetValue(id, out var connection) &&
                                   (await ResolveAsync(state, connection)).State == PluginState.NotLoaded;
                row.ErrorMessage = notInstalled ? PluginNotInstalledMessage : QueuedExpiredMessage;
                tick.Expired++;
            }

            row.Status = IntegrationSyncStatus.Failed;
            row.FinishedAt = nowUtc;
        }

        if (stale.Count > 0) await db.SaveChangesAsync(ct);
    }

    // --- 2. queued manual requests -------------------------------------------------------------------------------------

    private async Task RunQueuedAsync(TickState state, DateTime nowUtc, HashSet<int> ranNow, ConnectorSyncTick tick,
        CancellationToken ct)
    {
        var integrations = state.Integrations;
        List<IntegrationSyncLog> queued;
        await using (var db = DalService.GetContext())
        {
            queued = (await db.IntegrationSyncLogs.AsNoTracking()
                    .Where(l => integrations.Contains(l.Integration) && l.Status == IntegrationSyncStatus.Queued)
                    .OrderBy(l => l.Id)
                    .ToListAsync(ct))
                .Where(state.OwnsRow)
                .ToList();
        }

        foreach (var request in queued)
        {
            if (request.ConnectionId is not { } connectionId || ranNow.Contains(connectionId)) continue;
            state.Connections.TryGetValue(connectionId, out var connection);
            var kind = KindOf(request, connection);
            if (kind is not null && state.Lost.Contains(kind))
            {
                tick.Deferred++;
                continue;
            }

            Resolved? resolved = null;
            if (connection is { Enabled: true })
            {
                resolved = await ResolveAsync(state, connection);
                if (resolved.State == PluginState.NotLoaded)
                {
                    AnnounceDeferral(state, connection);
                    tick.Deferred++;
                    continue;
                }

                if (await InFlightAsync(request.Integration, connectionId, ct))
                {
                    Logger.Information("Connector connection {Connection}: a run is in flight, so the manual request {Log} waits",
                        connectionId, request.Id);
                    tick.Deferred++;
                    continue;
                }
            }

            IntegrationSyncLog? claimed;
            await using (var db = DalService.GetContext())
            {
                claimed = await IntegrationSyncQueue.ClaimAsync(db, request.Id, nowUtc, ct);
            }

            if (claimed is null) continue;

            // S6 §8: the claim is committed, so the switch is read now; a lost kind gets its request back unrun.
            if (!await StillOwnedAsync(state, kind, ct))
            {
                await ReleaseQueuedAsync(request, ct);
                tick.Deferred++;
                continue;
            }

            ranNow.Add(connectionId);

            var failure = connection is null ? ConnectionDeletedMessage
                : !connection.Enabled ? ConnectionDisabledMessage
                : resolved!.State == PluginState.Ready ? null
                : resolved.Message;

            await using var run = await tracker.ResumeAsync(claimed, connection?.Kind ?? "Connector", ct);

            if (failure is not null)
            {
                await CompleteAsync(run, connection?.Id, null, failure, ct);
                tick.Failed++;
                continue;
            }

            await RunAsync(connectionId, resolved!.Plugin!, ConnectorRunMode.Manual, run, tick, ct);
        }
    }

    /// <summary>Single-flight: a live Running row of the connection holds its queued request back (the reaper ran first).</summary>
    private async Task<bool> InFlightAsync(IntegrationKind integration, int connectionId, CancellationToken ct)
    {
        await using var db = DalService.GetContext();
        return await db.IntegrationSyncLogs.AnyAsync(l => l.Integration == integration && l.ConnectionId == connectionId &&
                                                          l.Status == IntegrationSyncStatus.Running, ct);
    }

    // --- 3. scheduled runs ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Advances every due connection before running any (a long run never stacks). A connection whose plugin has not
    /// reached this host keeps its anchor, so it runs on the first tick after the plugin arrives (D9).
    /// </summary>
    private async Task RunDueAsync(TickState state, DateTime nowUtc, HashSet<int> ranNow, ConnectorSyncTick tick,
        CancellationToken ct)
    {
        var due = new List<(IntegrationConnection Connection, Resolved Resolved)>();
        var owned = state.Connections.Values.Where(c => c.Enabled && state.Owns(c)).OrderBy(c => c.Id).ToList();

        // The queued runs may have been long: a kind whose switch moved since the tick began is not advanced here, so its
        // slot is still due for the engine that owns it now. Each run below re-checks after its own claim regardless.
        foreach (var kind in owned.Select(c => c.Kind).Distinct(StringComparer.Ordinal))
            await StillOwnedAsync(state, kind, ct);

        await using (var db = DalService.GetContext())
        {
            foreach (var connection in owned)
            {
                if (!ConnectorSyncCadence.IsDue(connection.NextDueAt, nowUtc)) continue;
                if (state.Lost.Contains(connection.Kind))
                {
                    tick.Deferred++;
                    continue;
                }

                var resolved = await ResolveAsync(state, connection);
                if (resolved.State == PluginState.NotLoaded)
                {
                    AnnounceDeferral(state, connection);
                    tick.Deferred++;
                    continue;
                }

                var next = ConnectorSyncCadence.NextDue(connection.NextDueAt ?? nowUtc, connection.SyncIntervalHours, nowUtc);
                if (await TryAdvanceAsync(db, connection.Id, connection.NextDueAt, next, ct)) due.Add((connection, resolved));
            }
        }

        foreach (var (connection, resolved) in due)
        {
            if (ranNow.Contains(connection.Id)) continue;
            if (state.Lost.Contains(connection.Kind))
            {
                tick.Deferred++;
                continue;
            }

            if (resolved.State == PluginState.Disabled)
            {
                Logger.Warning("Connector connection {Connection} ({Kind}) was not synchronized: its plugin {Plugin} is disabled",
                    connection.Id, connection.Kind, connection.PluginName);
                tick.Skipped++;
                continue;
            }

            await RunScheduledAsync(state, connection, resolved, tick, ct);
        }
    }

    /// <summary>
    /// A scheduled run under the single-flight claim; an unsupported plugin settles one Failed row per due slot. The claim
    /// is committed before the switch is re-read (S6 §8), and a lost kind's claim is taken back before it is announced.
    /// </summary>
    private async Task RunScheduledAsync(TickState state, IntegrationConnection connection, Resolved resolved,
        ConnectorSyncTick tick, CancellationToken ct)
    {
        IntegrationSyncLog claimed;
        try
        {
            await using var db = DalService.GetContext();
            claimed = await IntegrationSyncLedger.ClaimAsync(db, ConnectorIntegrationKinds.For(connection.Kind),
                connection.Id, connection.Name, connection.Kind, DateTime.UtcNow, ct);
        }
        catch (IntegrationSyncBusyException ex)
        {
            Logger.Information("Connector connection {Connection} was skipped: {Message}", connection.Id, ex.Message);
            tick.Skipped++;
            return;
        }

        if (!await StillOwnedAsync(state, connection.Kind, ct))
        {
            await ReleaseScheduledAsync(claimed.Id, ct);
            tick.Deferred++;
            return;
        }

        await using var run = await tracker.OpenAsync(claimed, connection.Kind, ct);

        if (resolved.State == PluginState.Ready)
        {
            await RunAsync(connection.Id, resolved.Plugin!, ConnectorRunMode.Scheduled, run, tick, ct);
            return;
        }

        await CompleteAsync(run, connection.Id, null, resolved.Message, ct);
        tick.Failed++;
    }

    /// <summary>
    /// Moves <c>next_due_at</c> from the value this tick read with a conditional update of that column alone (S6 §4), so of
    /// two job hosts only one advances, and runs, the slot.
    /// </summary>
    private static async Task<bool> TryAdvanceAsync(AuditableContext db, int connectionId, DateTime? observed, DateTime next,
        CancellationToken ct)
    {
        if (db.Database.IsRelational())
            return await db.IntegrationConnections
                .Where(c => c.Id == connectionId && c.NextDueAt == observed)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.NextDueAt, (DateTime?)next), ct) == 1;

        var row = await db.IntegrationConnections.FirstOrDefaultAsync(c => c.Id == connectionId, ct);
        if (row is null || row.NextDueAt != observed) return false;
        row.NextDueAt = next;
        await db.SaveChangesAsync(ct);
        return true;
    }

    // --- 4. one run ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// Reads the connection at the run's start (its <c>ConfigVersion</c> guards the cursor commit) and hands it to the
    /// executor. Only a redacted <see cref="ConnectorRunFailedException"/> message is stored; any other failure is its type.
    /// </summary>
    private async Task RunAsync(int connectionId, INetriskIntegrationConnectorPlugin plugin, ConnectorRunMode mode,
        IntegrationSyncRun run, ConnectorSyncTick tick, CancellationToken ct)
    {
        IntegrationConnection? connection;
        await using (var db = DalService.GetContext())
        {
            connection = await db.IntegrationConnections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == connectionId, ct);
        }

        if (connection is null || !connection.Enabled)
        {
            await CompleteAsync(run, connection?.Id, null,
                connection is null ? ConnectionDeletedMessage : ConnectionDisabledMessage, ct);
            tick.Failed++;
            return;
        }

        tick.Runs++;
        ConnectorRunResult result;
        try
        {
            result = await executor.ExecuteAsync(new ConnectorRunRequest(connection, plugin, mode, run, DateTime.UtcNow), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await CompleteAsync(run, connection.Id, null, CancelledMessage, CancellationToken.None);
            tick.Failed++;
            throw;
        }
        catch (Exception ex)
        {
            var message = ex is ConnectorRunFailedException
                ? ex.Message
                : $"The connector run failed ({ex.GetType().Name}).";
            Logger.Error("Connector sync of connection {Connection} failed ({Type}): {Message}", connection.Id,
                ex.GetType().Name, Truncate(message, MaxMessageLength));
            // What the committed steps wrote is counted on a failed run too, as the built-in connector did.
            await CompleteAsync(run, connection.Id, (ex as ConnectorRunFailedException)?.Partial, message,
                CancellationToken.None);
            tick.Failed++;
            return;
        }

        if (await CompleteAsync(run, connection.Id, result, null, ct) == IntegrationSyncStatus.Failed) tick.Failed++;
    }

    /// <summary>Settles the log row, then the connection's last-sync columns alone, then announces the outcome.</summary>
    private async Task<IntegrationSyncStatus> CompleteAsync(IntegrationSyncRun run, int? connectionId,
        ConnectorRunResult? result, string? error, CancellationToken ct)
    {
        error = Truncate(error, MaxMessageLength);
        var status = error is not null ? IntegrationSyncStatus.Failed
            : result is { Failed: > 0 } or { Skipped: > 0 } ? IntegrationSyncStatus.PartiallySucceeded
            : IntegrationSyncStatus.Succeeded;
        var summary = result is null ? null : Summary(result);
        var finishedAt = DateTime.UtcNow;

        try
        {
            await using var db = DalService.GetContext();
            var stored = await db.IntegrationSyncLogs.FirstOrDefaultAsync(l => l.Id == run.LogId, ct);
            if (stored is not null)
            {
                stored.FinishedAt = finishedAt;
                stored.HeartbeatAt = finishedAt;
                stored.Status = status;
                stored.CreatedCount = result?.Created ?? 0;
                stored.UpdatedCount = result?.Updated ?? 0;
                stored.SkippedCount = result?.Skipped ?? 0;
                stored.FailedCount = (result?.Failed ?? 0) + (error is null ? 0 : 1);
                stored.Summary = summary;
                stored.ErrorMessage = error;
                run.Note("finished", $"Run ended {status}." + (error is null ? "" : " " + error));
                stored.ProgressLog = run.DrainInto(stored.ProgressLog);
                await db.SaveChangesAsync(ct);
            }

            if (connectionId is { } id) await SetLastSyncAsync(db, id, finishedAt, status, error, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Swallowed like the built-in settle: this runs on the failure path too, and the reaper settles the row.
            Logger.Error("The connector sync log {Log} could not be settled ({Type})", run.LogId, ex.GetType().Name);
        }

        await run.NotifyFinishedAsync(status, summary, error, ct);
        return status;
    }

    /// <summary>The run-state columns only, never the whole entity (S6 §4); the in-memory provider takes a tracked update.</summary>
    private static async Task SetLastSyncAsync(AuditableContext db, int connectionId, DateTime at, IntegrationSyncStatus status,
        string? error, CancellationToken ct)
    {
        if (db.Database.IsRelational())
        {
            await db.IntegrationConnections.Where(c => c.Id == connectionId).ExecuteUpdateAsync(s => s
                .SetProperty(c => c.LastSyncAt, (DateTime?)at)
                .SetProperty(c => c.LastSyncStatus, (IntegrationSyncStatus?)status)
                .SetProperty(c => c.LastSyncError, error), ct);
            return;
        }

        var row = await db.IntegrationConnections.FirstOrDefaultAsync(c => c.Id == connectionId, ct);
        if (row is null) return;
        row.LastSyncAt = at;
        row.LastSyncStatus = status;
        row.LastSyncError = error;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// The run in one line; when the asset step touched a host or a reading, the counts the built-in summary gave an
    /// operator follow (hosts, rule attribution, readings), so the cut-over loses none of them (plugin repo T22).
    /// </summary>
    internal static string Summary(ConnectorRunResult r) =>
        $"{r.AssetsReceived} asset(s) and {r.FindingsReceived} finding record(s) received; {r.Created} created, " +
        $"{r.Updated} updated, {r.Closed} closed, {r.Failed} failed, {r.Skipped} skipped." +
        (r.HostsCreated + r.HostsUpdated + r.ScoresWritten == 0
            ? ""
            : $" Hosts: {r.HostsCreated} created, {r.HostsUpdated} updated, {r.HostsAssignedByRule} attributed and " +
              $"{r.HostsReassignedByRule} reattributed by rule; {r.ScoresWritten} reading(s) opened.");

    private static string? Truncate(string? text, int max) =>
        text is null || text.Length <= max ? text : text[..(max - 1)] + "…";

    /// <summary>
    /// The connections and switches read at the start of a tick. A row is owned when its connection's kind is switched to
    /// the plugin; a row whose connection is gone is owned when no other engine can claim its queue.
    /// </summary>
    private sealed class TickState(List<IntegrationConnection> connections, Dictionary<string, ConnectorEngine> engines)
    {
        public Dictionary<int, IntegrationConnection> Connections { get; } = connections.ToDictionary(c => c.Id);
        public Dictionary<string, PluginLookup> Plugins { get; } = new(StringComparer.Ordinal);
        public HashSet<int> Announced { get; } = [];

        /// <summary>Kinds whose switch was found moved away from plugin after a claim this tick (S6 §8).</summary>
        public HashSet<string> Lost { get; } = new(StringComparer.Ordinal);

        private bool TenableOwned => engines.GetValueOrDefault(ConnectorIntegrationKinds.TenableVm) == ConnectorEngine.Plugin;

        public IntegrationKind[] Integrations => TenableOwned
            ? [IntegrationKind.Tenable, IntegrationKind.Connector]
            : [IntegrationKind.Connector];

        public bool Owns(IntegrationConnection connection) =>
            engines.GetValueOrDefault(connection.Kind) == ConnectorEngine.Plugin;

        public bool OwnsRow(IntegrationSyncLog row)
        {
            if (row.ConnectionId is { } id && Connections.TryGetValue(id, out var connection))
                return Owns(connection) && ConnectorIntegrationKinds.For(connection.Kind) == row.Integration;

            return row.Integration == IntegrationKind.Connector || (row.Integration == IntegrationKind.Tenable && TenableOwned);
        }
    }
}
