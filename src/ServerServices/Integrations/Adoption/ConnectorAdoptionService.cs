using DAL.Context;
using DAL.Entities;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using ServerServices.Integrations.Connectors;
using ServerServices.Interfaces;
using ServerServices.Services;
using ILogger = Serilog.ILogger;

namespace ServerServices.Integrations.Adoption;

/// <summary>
/// Moves a kind's connections between the built-in store and the generic one (connector spec S6 §8, D15, D16; T23):
/// pause, drain, copy in one transaction keeping ids, then switch. Secrets move as the text stored, never decrypted.
/// </summary>
public interface IConnectorAdoptionService
{
    Task<ConnectorAdoptionStatus> GetStatusAsync(string kind, CancellationToken ct = default);

    /// <summary><c>builtin</c> → <c>plugin</c>. A no-op when the switch is already <c>plugin</c>.</summary>
    Task<ConnectorAdoptionReport> AdoptAsync(string kind, ConnectorAdoptionRequest request, CancellationToken ct = default);

    /// <summary><c>plugin</c> → <c>builtin</c>. The generic rows stay as shadows; a later adoption refreshes them.</summary>
    Task<ConnectorAdoptionReport> RollbackAsync(string kind, ConnectorAdoptionRequest request, CancellationToken ct = default);

    /// <summary>From <c>paused</c> back to the engine whose store holds the authoritative copy, copying nothing.</summary>
    Task<ConnectorEngineTransition> AbortAsync(string kind, string actor, CancellationToken ct = default);
}

public class ConnectorAdoptionService(
    ILogger logger,
    IDalService dalService,
    IConnectorEngineSwitch engineSwitch,
    IPluginsService plugins,
    ConnectorAdoptionOptions? options = null,
    TimeProvider? time = null) : IConnectorAdoptionService
{
    /// <summary>
    /// <c>settings</c> row naming the store a paused kind's authoritative copy is in (<c>builtin</c>/<c>plugin</c>), written
    /// in the copy's transaction: what tells <c>--resume</c> and abort whether the copy committed.
    /// </summary>
    public const string StoreKeyPrefix = "connector_store_";

    private const int MaxActorLength = 64;

    private readonly ConnectorAdoptionOptions _options = options ?? new ConnectorAdoptionOptions();
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>The drain's wait between polls (default: the clock's); a test advances its clock here instead of sleeping.</summary>
    internal Func<TimeSpan, CancellationToken, Task>? DelayAsync { get; set; }

    /// <summary>Test seam: runs after the copy is written and before it commits, so a failure can be injected there.</summary>
    internal Func<CancellationToken, Task>? BeforeCommitAsync { get; set; }

    public static string StoreKey(string kind) => StoreKeyPrefix + kind;

    // --- status --------------------------------------------------------------------------------------------------------

    public async Task<ConnectorAdoptionStatus> GetStatusAsync(string kind, CancellationToken ct = default)
    {
        RequireSupported(kind);
        var engine = await engineSwitch.GetAsync(kind, ct);
        var store = await StoreAsync(kind, engine, ct);

        await using var db = dalService.GetContext();
        var builtin = await db.TenableConnections.AsNoTracking().Select(c => new { c.Id, c.Enabled }).ToListAsync(ct);
        var generic = await db.IntegrationConnections.AsNoTracking().Where(c => c.Kind == kind)
            .Select(c => new { c.Id, c.AdoptedFromId }).ToListAsync(ct);
        var builtinIds = builtin.Select(b => b.Id).ToHashSet();
        var integration = ConnectorIntegrationKinds.For(kind);
        var running = await db.IntegrationSyncLogs.AsNoTracking()
            .CountAsync(l => l.Integration == integration && l.Status == IntegrationSyncStatus.Running, ct);
        var queued = await db.IntegrationSyncLogs.AsNoTracking()
            .CountAsync(l => l.Integration == integration && l.Status == IntegrationSyncStatus.Queued, ct);

        var adopted = generic.Count(g => g.AdoptedFromId == g.Id && builtinIds.Contains(g.Id));
        return new ConnectorAdoptionStatus(kind, engine, store, builtin.Count, builtin.Count(b => b.Enabled), adopted,
            generic.Count - adopted, running, queued);
    }

    // --- adopt ---------------------------------------------------------------------------------------------------------

    public async Task<ConnectorAdoptionReport> AdoptAsync(string kind, ConnectorAdoptionRequest request,
        CancellationToken ct = default)
    {
        RequireSupported(kind);
        var actor = Actor(request);
        var before = await engineSwitch.GetAsync(kind, ct);
        if (before == ConnectorEngine.Plugin) return Nothing(kind, ConnectorAdoptionDirection.Adopt, actor);
        RefuseUnrequestedResume(kind, before, request);

        var pluginName = await RequirePluginAsync(kind);
        var store = await StoreAsync(kind, before, ct);
        var correlation = Correlation("adopt", kind);
        var drained = TimeSpan.Zero;
        CopyResult copy = CopyResult.AlreadyCommitted;

        if (store == ConnectorEngine.Builtin)
        {
            await PreflightAdoptAsync(kind, ct);
            if (before == ConnectorEngine.Builtin) await MoveAsync(kind, ConnectorEngine.Builtin, ConnectorEngine.Paused, actor, ct);
            drained = await DrainAsync(kind, request, ConnectorEngine.Builtin, actor, ct);
            copy = await CopyAsync(kind, ConnectorAdoptionDirection.Adopt, pluginName, actor, correlation, false, ct);
        }

        await FinishAsync(kind, ConnectorEngine.Plugin, actor, ct);
        return Report(kind, ConnectorAdoptionDirection.Adopt, before, ConnectorEngine.Plugin, actor, correlation, copy, drained);
    }

    // --- rollback ------------------------------------------------------------------------------------------------------

    public async Task<ConnectorAdoptionReport> RollbackAsync(string kind, ConnectorAdoptionRequest request,
        CancellationToken ct = default)
    {
        RequireSupported(kind);
        var actor = Actor(request);
        var before = await engineSwitch.GetAsync(kind, ct);
        if (before == ConnectorEngine.Builtin) return Nothing(kind, ConnectorAdoptionDirection.Rollback, actor);
        RefuseUnrequestedResume(kind, before, request);

        var store = await StoreAsync(kind, before, ct);
        var correlation = Correlation("rollback", kind);
        var drained = TimeSpan.Zero;
        CopyResult copy = CopyResult.AlreadyCommitted;

        if (store == ConnectorEngine.Plugin)
        {
            await PreflightRollbackAsync(kind, request.LeavePluginOnly, ct);
            if (before == ConnectorEngine.Plugin) await MoveAsync(kind, ConnectorEngine.Plugin, ConnectorEngine.Paused, actor, ct);
            drained = await DrainAsync(kind, request, ConnectorEngine.Plugin, actor, ct);
            copy = await CopyAsync(kind, ConnectorAdoptionDirection.Rollback, null, actor, correlation, request.LeavePluginOnly,
                ct);
        }

        await FinishAsync(kind, ConnectorEngine.Builtin, actor, ct);
        return Report(kind, ConnectorAdoptionDirection.Rollback, before, ConnectorEngine.Builtin, actor, correlation, copy,
            drained);
    }

    // --- abort ---------------------------------------------------------------------------------------------------------

    public async Task<ConnectorEngineTransition> AbortAsync(string kind, string actor, CancellationToken ct = default)
    {
        RequireSupported(kind);
        var who = Actor(new ConnectorAdoptionRequest { Actor = actor });
        var engine = await engineSwitch.GetAsync(kind, ct);
        if (engine != ConnectorEngine.Paused)
            throw new ConnectorAdoptionException(ConnectorAdoptionErrors.NotPaused,
                $"The switch of '{kind}' is {ConnectorEngineRules.Text(engine)}; only a paused kind can be aborted.");

        var store = await StoreAsync(kind, engine, ct);
        var moved = await MoveAsync(kind, ConnectorEngine.Paused, store, who, ct);
        logger.Information("Connector adoption of {Kind} aborted by {Actor}: switch returned to {Engine}", kind, who,
            ConnectorEngineRules.Text(store));
        return moved;
    }

    // --- preconditions ---------------------------------------------------------------------------------------------------

    private static void RequireSupported(string kind)
    {
        if (!string.Equals(kind, ConnectorIntegrationKinds.TenableVm, StringComparison.Ordinal))
            throw new ConnectorAdoptionException(ConnectorAdoptionErrors.KindUnsupported,
                $"Only '{ConnectorIntegrationKinds.TenableVm}' has a built-in implementation to adopt from or roll back to.");
    }

    private static string Actor(ConnectorAdoptionRequest request)
    {
        var actor = request.Actor?.Trim();
        if (string.IsNullOrEmpty(actor))
            throw new ArgumentException("An adoption names the operator it is audited under.", nameof(request));
        return actor.Length <= MaxActorLength ? actor : actor[..MaxActorLength];
    }

    private static void RefuseUnrequestedResume(string kind, ConnectorEngine engine, ConnectorAdoptionRequest request)
    {
        if (engine == ConnectorEngine.Paused && !request.Resume)
            throw new ConnectorAdoptionException(ConnectorAdoptionErrors.InProgress,
                $"The switch of '{kind}' is paused: an adoption or rollback is running or was interrupted. Re-run with " +
                "--resume to complete it, or abort to return to the engine that holds the connections.");
    }

    /// <summary>S6 §8 step 1: the plugin is installed on this host, compatible and enabled.</summary>
    private async Task<string> RequirePluginAsync(string kind)
    {
        var candidate = (await plugins.GetConnectorsAsync())
            .Where(c => string.Equals(c.Kind, kind, StringComparison.Ordinal))
            .OrderBy(c => c.Plugin is null)
            .FirstOrDefault();

        var problem = candidate switch
        {
            null => $"no connector plugin of kind '{kind}' is installed on this host (set " +
                    $"{PluginsService.PluginsPathEnvironmentVariable} to the plugins directory the API loads)",
            { Plugin: null } => $"the connector plugin '{candidate.PluginName}' is refused: {candidate.Refusal}",
            { Enabled: false } => $"the connector plugin '{candidate.PluginName}' is disabled",
            _ => null
        };
        if (problem is not null)
            throw new ConnectorAdoptionException(ConnectorAdoptionErrors.PluginUnavailable,
                $"Cannot adopt '{kind}': {problem}. Nothing was changed.");
        return candidate!.PluginName;
    }

    private async Task PreflightAdoptAsync(string kind, CancellationToken ct)
    {
        await using var db = dalService.GetContext();
        CheckAdoptable(kind, await db.TenableConnections.AsNoTracking().ToListAsync(ct),
            await db.IntegrationConnections.AsNoTracking().ToListAsync(ct));
    }

    private async Task PreflightRollbackAsync(string kind, bool leavePluginOnly, CancellationToken ct)
    {
        await using var db = dalService.GetContext();
        CheckRollback(kind, await db.TenableConnections.AsNoTracking().ToListAsync(ct),
            await db.IntegrationConnections.AsNoTracking().ToListAsync(ct), leavePluginOnly);
    }

    /// <summary>S6 §5: an id held by anything but this connection's own adoption stops everything, never skipped.</summary>
    internal static void CheckAdoptable(string kind, IReadOnlyCollection<TenableConnection> builtin,
        IReadOnlyCollection<IntegrationConnection> generic)
    {
        var byId = generic.ToDictionary(g => g.Id);
        foreach (var b in builtin)
        {
            if (byId.TryGetValue(b.Id, out var g) && (g.Kind != kind || g.AdoptedFromId != b.Id))
                throw new ConnectorAdoptionException(ConnectorAdoptionErrors.IdClash,
                    $"Generic connection {b.Id} ({g.Kind}) is not the adoption of built-in connection {b.Id}, so the id " +
                    "cannot be kept. Nothing was adopted; resolve the clash before adopting.");
            if (generic.FirstOrDefault(x => x.AdoptedFromId == b.Id && x.Id != b.Id) is { } moved)
                throw new ConnectorAdoptionException(ConnectorAdoptionErrors.IdClash,
                    $"Generic connection {moved.Id} claims to be the adoption of built-in connection {b.Id}. Nothing was adopted.");
        }

        var builtinIds = builtin.Select(b => b.Id).ToHashSet();
        foreach (var other in generic.Where(g => g.Kind == kind && !builtinIds.Contains(g.Id)))
            if (builtin.FirstOrDefault(b => string.Equals(b.Name, other.Name, StringComparison.OrdinalIgnoreCase)) is { } b)
                throw new ConnectorAdoptionException(ConnectorAdoptionErrors.NameClash,
                    $"Built-in connection {b.Id} and generic connection {other.Id} share a name. Rename one before adopting.");
    }

    private static List<int> PluginOnly(string kind, IReadOnlyCollection<TenableConnection> builtin,
        IReadOnlyCollection<IntegrationConnection> generic)
    {
        var builtinIds = builtin.Select(b => b.Id).ToHashSet();
        return generic.Where(g => g.Kind == kind && (g.AdoptedFromId != g.Id || !builtinIds.Contains(g.Id)))
            .Select(g => g.Id).OrderBy(id => id).ToList();
    }

    /// <summary>A connection created under the plugin has no built-in row to return to; it is refused unless asked for.</summary>
    internal static List<int> CheckRollback(string kind, IReadOnlyCollection<TenableConnection> builtin,
        IReadOnlyCollection<IntegrationConnection> generic, bool leavePluginOnly)
    {
        var pluginOnly = PluginOnly(kind, builtin, generic);
        if (pluginOnly.Count > 0 && !leavePluginOnly)
            throw new ConnectorAdoptionException(ConnectorAdoptionErrors.PluginOnly,
                $"Connection(s) {string.Join(", ", pluginOnly)} exist only in the plugin's store and would stop syncing under " +
                "the built-in engine. Nothing was changed; pass --leave-plugin-only to roll back anyway (they return on the " +
                "next adoption).");
        return pluginOnly;
    }

    // --- the switch and the store marker -------------------------------------------------------------------------------

    /// <summary>The store holding the authoritative copy. Outside <c>paused</c> it is the switch, and is recorded as such.</summary>
    private async Task<ConnectorEngine> StoreAsync(string kind, ConnectorEngine engine, CancellationToken ct)
    {
        await using var db = dalService.GetContext();
        var key = StoreKey(kind);
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Name == key, ct);
        if (engine == ConnectorEngine.Paused) return StoreOf(kind, row?.Value);

        var text = ConnectorEngineRules.Text(engine);
        if (row is null) db.Settings.Add(new Setting { Name = key, Value = text });
        else if (row.Value != text) row.Value = text;
        await db.SaveChangesAsync(ct);
        return engine;
    }

    private static ConnectorEngine StoreOf(string kind, string? marker) => marker?.Trim() switch
    {
        "plugin" => ConnectorEngine.Plugin,
        "builtin" => ConnectorEngine.Builtin,
        _ => ConnectorEngineRules.Default(kind)
    };

    private async Task<ConnectorEngineTransition> MoveAsync(string kind, ConnectorEngine from, ConnectorEngine to,
        string actor, CancellationToken ct)
    {
        try
        {
            return await engineSwitch.TransitionAsync(kind, from, to, actor, ct);
        }
        catch (ConnectorEngineSwitchException ex)
        {
            throw new ConnectorAdoptionException(ex.Code,
                ex.Code == ConnectorEngineSwitchErrors.Moved
                    ? $"Another operator moved the switch of '{kind}' first ({ex.Message}). Nothing further was done; run " +
                      "status before retrying."
                    : ex.Message, ex);
        }
    }

    /// <summary>The last step. A concurrent <c>--resume</c> that already reached the target is success, not a conflict.</summary>
    private async Task FinishAsync(string kind, ConnectorEngine target, string actor, CancellationToken ct)
    {
        try
        {
            await engineSwitch.TransitionAsync(kind, ConnectorEngine.Paused, target, actor, ct);
        }
        catch (ConnectorEngineSwitchException ex) when (ex.Code == ConnectorEngineSwitchErrors.Moved)
        {
            var now = await engineSwitch.GetAsync(kind, ct);
            if (now == target) return;
            throw new ConnectorAdoptionException(ConnectorAdoptionErrors.SwitchMoved,
                $"The copy is committed but the switch of '{kind}' is {ConnectorEngineRules.Text(now)}, not paused: another " +
                $"operator moved it. Run status; resume to finish moving it to {ConnectorEngineRules.Text(target)}.", ex);
        }
    }

    // --- drain ---------------------------------------------------------------------------------------------------------

    /// <summary>
    /// S6 §8 step 3: wait until no run of the kind is Running. Queued rows are left for whichever engine owns the queue
    /// next. On timeout or cancellation the switch returns to <paramref name="revertTo"/> and nothing is copied.
    /// </summary>
    private async Task<TimeSpan> DrainAsync(string kind, ConnectorAdoptionRequest request, ConnectorEngine revertTo,
        string actor, CancellationToken ct)
    {
        var timeout = ConnectorAdoptionOptions.ClampTimeout(request.DrainTimeout ?? _options.DrainTimeout);
        var integration = ConnectorIntegrationKinds.For(kind);
        var started = _time.GetUtcNow();

        try
        {
            while (true)
            {
                List<int> running;
                await using (var db = dalService.GetContext())
                {
                    running = await db.IntegrationSyncLogs.AsNoTracking()
                        .Where(l => l.Integration == integration && l.Status == IntegrationSyncStatus.Running)
                        .OrderBy(l => l.Id).Select(l => l.Id).Take(20).ToListAsync(ct);
                }

                var waited = _time.GetUtcNow() - started;
                if (running.Count == 0) return waited;
                if (waited >= timeout)
                {
                    var reverted = await RevertAsync(kind, revertTo, actor);
                    logger.Warning("Connector adoption of {Kind}: {Count} sync run(s) still running after {Timeout}; {Reverted}",
                        kind, running.Count, timeout, reverted);
                    throw new ConnectorAdoptionException(ConnectorAdoptionErrors.DrainTimeout,
                        $"Sync run(s) {string.Join(", ", running)} of '{kind}' were still running after " +
                        $"{timeout.TotalMinutes:0.#} minute(s). Nothing was copied; {reverted} Retry when they finish, or " +
                        "allow a longer --drain-timeout.");
                }

                var left = timeout - waited;
                var wait = left < _options.PollInterval ? left : _options.PollInterval;
                await (DelayAsync?.Invoke(wait, ct) ?? Task.Delay(wait, _time, ct));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await RevertAsync(kind, revertTo, actor);
            throw;
        }
    }

    private async Task<string> RevertAsync(string kind, ConnectorEngine to, string actor)
    {
        try
        {
            await engineSwitch.TransitionAsync(kind, ConnectorEngine.Paused, to, actor, CancellationToken.None);
            return $"the switch was returned to {ConnectorEngineRules.Text(to)}.";
        }
        catch (ConnectorEngineSwitchException ex)
        {
            return $"the switch could not be returned to {ConnectorEngineRules.Text(to)} ({ex.Message}).";
        }
    }

    // --- the one transaction -------------------------------------------------------------------------------------------

    internal sealed record CopyResult(bool Committed, int Created, int Refreshed, int Secrets, int Cursors,
        IReadOnlyList<int> Ids, IReadOnlyList<int> PluginOnlyIds, IReadOnlyList<int> UnreadableIds)
    {
        public static readonly CopyResult AlreadyCommitted = new(true, 0, 0, 0, 0, [], [], []);
    }

    /// <summary>
    /// S6 §8 step 4: under <c>SELECT … FOR UPDATE</c> of the switch, the marker and both stores, require <c>paused</c>, copy,
    /// record the marker, commit. Every row the copy writes is audited under <paramref name="actor"/> and one correlation id.
    /// </summary>
    private async Task<CopyResult> CopyAsync(string kind, ConnectorAdoptionDirection direction, string? pluginName,
        string actor, string correlation, bool leavePluginOnly, CancellationToken ct)
    {
        await using var db = dalService.GetContext();
        db.AuditActor = actor;
        db.AuditCorrelationId = correlation;

        if (!db.Database.IsRelational())
        {
            // The unit tests' in-memory provider has no transactions: everything is staged and saved by one SaveChanges.
            var staged = await StageAsync(db, kind, direction, pluginName, leavePluginOnly, locked: false, ct);
            if (staged.Committed) return staged;
            if (BeforeCommitAsync is { } hook) await hook(ct);
            await db.SaveChangesAsync(ct);
            return staged;
        }

        await db.Database.ExecuteSqlAsync($"INSERT IGNORE INTO settings (name, value) VALUES ({StoreKey(kind)}, '')", ct);
        CopyResult? result = null;
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            result = await StageAsync(db, kind, direction, pluginName, leavePluginOnly, locked: true, ct);
            if (!result.Committed)
            {
                await db.SaveChangesAsync(ct);
                if (BeforeCommitAsync is { } hook) await hook(ct);
            }

            await transaction.CommitAsync(ct);
        });
        return result!;
    }

    private async Task<CopyResult> StageAsync(AuditableContext db, string kind, ConnectorAdoptionDirection direction,
        string? pluginName, bool leavePluginOnly, bool locked, CancellationToken ct)
    {
        var switchKey = SettingsConnectorEngineSwitch.Key(kind);
        var storeKey = StoreKey(kind);
        var settings = locked
            ? await db.Settings.FromSql($"SELECT * FROM settings WHERE name = {switchKey} OR name = {storeKey} FOR UPDATE")
                .ToListAsync(ct)
            : await db.Settings.Where(s => s.Name == switchKey || s.Name == storeKey).ToListAsync(ct);

        var engine = ConnectorEngineRules.Read(kind, settings.FirstOrDefault(s => s.Name == switchKey)?.Value);
        if (engine != ConnectorEngine.Paused)
            throw new ConnectorAdoptionException(ConnectorAdoptionErrors.SwitchMoved,
                $"The switch of '{kind}' is {ConnectorEngineRules.Text(engine)}, not paused: another operator moved it. " +
                "Nothing was copied.");

        var marker = settings.FirstOrDefault(s => s.Name == storeKey);
        var target = direction == ConnectorAdoptionDirection.Adopt ? ConnectorEngine.Plugin : ConnectorEngine.Builtin;
        if (StoreOf(kind, marker?.Value) == target) return CopyResult.AlreadyCommitted;

        var builtin = locked
            ? await db.TenableConnections.FromSql($"SELECT * FROM tenable_connections FOR UPDATE").ToListAsync(ct)
            : await db.TenableConnections.ToListAsync(ct);
        var generic = locked
            ? await db.IntegrationConnections.FromSql($"SELECT * FROM integration_connections FOR UPDATE").ToListAsync(ct)
            : await db.IntegrationConnections.ToListAsync(ct);
        var ids = builtin.Select(b => b.Id).Concat(generic.Where(g => g.Kind == kind).Select(g => g.Id)).Distinct().ToList();
        var secrets = await db.IntegrationConnectionSecrets.Where(s => ids.Contains(s.ConnectionId)).ToListAsync(ct);
        var now = DateTime.UtcNow;

        var result = direction == ConnectorAdoptionDirection.Adopt
            ? StageAdopt(db, kind, pluginName!, builtin, generic, secrets, now)
            : StageRollback(kind, builtin, generic, secrets, now, leavePluginOnly);

        if (marker is null) db.Settings.Add(new Setting { Name = storeKey, Value = ConnectorEngineRules.Text(target) });
        else marker.Value = ConnectorEngineRules.Text(target);
        return result;
    }

    private static CopyResult StageAdopt(AuditableContext db, string kind, string pluginName, List<TenableConnection> builtin,
        List<IntegrationConnection> generic, List<IntegrationConnectionSecret> secrets, DateTime now)
    {
        CheckAdoptable(kind, builtin, generic);
        var byId = generic.ToDictionary(g => g.Id);
        int created = 0, refreshed = 0, secretCount = 0, cursorCount = 0;

        foreach (var b in builtin.OrderBy(b => b.Id))
        {
            var stored = TenableAdoptionMapping.Secrets(b);
            if (byId.TryGetValue(b.Id, out var g))
            {
                var settingsBefore = g.SettingsJson;
                TenableAdoptionMapping.CopyToGeneric(b, g);
                g.PluginName = pluginName;
                g.UpdatedAt = now;
                var secretsChanged = SyncSecrets(db, g.Id, stored, secrets.Where(s => s.ConnectionId == g.Id).ToList(), now);
                if (secretsChanged || !string.Equals(settingsBefore, g.SettingsJson, StringComparison.Ordinal)) g.ConfigVersion++;
                refreshed++;
            }
            else
            {
                g = new IntegrationConnection
                {
                    Id = b.Id, Kind = kind, PluginName = pluginName, ConfigVersion = 1, AdoptedFromId = b.Id,
                    CreatedAt = b.CreatedAt == default ? now : b.CreatedAt, UpdatedAt = now
                };
                TenableAdoptionMapping.CopyToGeneric(b, g);
                foreach (var (key, value) in stored)
                    g.Secrets.Add(new IntegrationConnectionSecret { FieldKey = key, EncryptedValue = value, CreatedAt = now });
                db.IntegrationConnections.Add(g);
                created++;
            }

            secretCount += stored.Count;
            cursorCount += TenableAdoptionMapping.Cursors(b).Count;
            b.Enabled = false;
            b.UpdatedAt = now;
        }

        return new CopyResult(false, created, refreshed, secretCount, cursorCount,
            builtin.Select(b => b.Id).OrderBy(id => id).ToList(), PluginOnly(kind, builtin, generic), []);
    }

    /// <summary>The shadow's secret rows made equal to the built-in columns, as stored; true when any row changed.</summary>
    private static bool SyncSecrets(AuditableContext db, int connectionId, IReadOnlyDictionary<string, string> wanted,
        List<IntegrationConnectionSecret> rows, DateTime now)
    {
        var changed = false;
        foreach (var row in rows.Where(r => !wanted.ContainsKey(r.FieldKey)))
        {
            db.IntegrationConnectionSecrets.Remove(row);
            changed = true;
        }

        foreach (var (key, value) in wanted)
        {
            var row = rows.FirstOrDefault(r => r.FieldKey == key);
            if (row is null)
            {
                db.IntegrationConnectionSecrets.Add(new IntegrationConnectionSecret
                {
                    ConnectionId = connectionId, FieldKey = key, EncryptedValue = value, CreatedAt = now
                });
                changed = true;
            }
            else if (!string.Equals(row.EncryptedValue, value, StringComparison.Ordinal))
            {
                row.EncryptedValue = value;
                row.UpdatedAt = now;
                changed = true;
            }
        }

        return changed;
    }

    private static CopyResult StageRollback(string kind, List<TenableConnection> builtin, List<IntegrationConnection> generic,
        List<IntegrationConnectionSecret> secrets, DateTime now, bool leavePluginOnly)
    {
        var pluginOnly = CheckRollback(kind, builtin, generic, leavePluginOnly);
        var builtinById = builtin.ToDictionary(b => b.Id);
        var unreadable = new List<int>();
        int restored = 0, secretCount = 0, cursorCount = 0;
        var ids = new List<int>();

        foreach (var g in generic.Where(g => g.Kind == kind && g.AdoptedFromId == g.Id && builtinById.ContainsKey(g.Id))
                     .OrderBy(g => g.Id))
        {
            var b = builtinById[g.Id];
            var stored = secrets.Where(s => s.ConnectionId == g.Id)
                .ToDictionary(s => s.FieldKey, s => s.EncryptedValue, StringComparer.Ordinal);
            if (!TenableAdoptionMapping.CopyToBuiltin(g, stored, b)) unreadable.Add(g.Id);
            b.UpdatedAt = now;

            restored++;
            ids.Add(g.Id);
            secretCount += (b.EncryptedAccessKey is null ? 0 : 1) + (b.EncryptedSecretKey is null ? 0 : 1);
            cursorCount += (b.AssetsCursor is null ? 0 : 1) + (b.FindingsCursor is null ? 0 : 1);
        }

        return new CopyResult(false, 0, restored, secretCount, cursorCount, ids, pluginOnly, unreadable);
    }

    // --- reporting -----------------------------------------------------------------------------------------------------

    private static string Correlation(string verb, string kind) => $"{verb}:{kind}:{Guid.NewGuid():N}";

    private static ConnectorAdoptionReport Nothing(string kind, ConnectorAdoptionDirection direction, string actor)
    {
        var engine = direction == ConnectorAdoptionDirection.Adopt ? ConnectorEngine.Plugin : ConnectorEngine.Builtin;
        return new ConnectorAdoptionReport(kind, direction, ConnectorAdoptionOutcome.AlreadyDone, engine, engine, actor, null,
            0, 0, 0, 0, [], [], [], TimeSpan.Zero);
    }

    private ConnectorAdoptionReport Report(string kind, ConnectorAdoptionDirection direction, ConnectorEngine before,
        ConnectorEngine after, string actor, string correlation, CopyResult copy, TimeSpan drained)
    {
        var report = new ConnectorAdoptionReport(kind, direction,
            copy.Committed ? ConnectorAdoptionOutcome.SwitchOnly : ConnectorAdoptionOutcome.Completed, before, after, actor,
            copy.Committed ? null : correlation, copy.Created, copy.Refreshed, copy.Secrets, copy.Cursors, copy.Ids,
            copy.PluginOnlyIds, copy.UnreadableIds, drained);
        logger.Information("Connector {Direction} of {Kind} by {Actor}: {Outcome}; {Created} created, {Refreshed} " +
                           "refreshed, {Secrets} secret(s) copied as stored, {Cursors} cursor(s); correlation {Correlation}",
            direction, kind, actor, report.Outcome, report.Created, report.Refreshed, report.SecretsCopied,
            report.CursorsCopied, report.CorrelationId);
        return report;
    }
}
