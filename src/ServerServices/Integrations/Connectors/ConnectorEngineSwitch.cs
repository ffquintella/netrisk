using DAL.Context;
using DAL.Entities;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using ServerServices.Plugins;
using ServerServices.Services;
using ILogger = Serilog.ILogger;

namespace ServerServices.Integrations.Connectors;

/// <summary>Which engine owns a connector kind's connections and queue (connector spec S6 §8, D15).</summary>
public enum ConnectorEngine
{
    /// <summary>The built-in implementation is authoritative; the generic engine ignores the kind.</summary>
    Builtin = 0,

    /// <summary>Neither engine claims, runs or reaps the kind (an adoption is in progress).</summary>
    Paused = 1,

    /// <summary>The generic engine and the plugin are authoritative.</summary>
    Plugin = 2
}

/// <summary>One accepted move of a kind's switch.</summary>
public sealed record ConnectorEngineTransition(string Kind, ConnectorEngine From, ConnectorEngine To);

/// <summary>The stable codes of a refused switch move.</summary>
public static class ConnectorEngineSwitchErrors
{
    public const string KindInvalid = "connector_engine_kind_invalid";
    public const string TransitionInvalid = "connector_engine_transition_invalid";

    /// <summary>The switch no longer holds the value the caller expected: someone else moved it first.</summary>
    public const string Moved = "connector_engine_switch_moved";
}

public sealed class ConnectorEngineSwitchException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>The per-kind engine switch: read by every engine and reader, moved only by a checked transition (S6 §8).</summary>
public interface IConnectorEngineSwitch
{
    Task<ConnectorEngine> GetAsync(string kind, CancellationToken ct = default);

    /// <summary>
    /// Moves <paramref name="kind"/> from <paramref name="from"/> to <paramref name="to"/> as one compare-and-set, audited
    /// under <paramref name="actor"/>; refuses a move S6 §8 does not define, and a switch that no longer reads
    /// <paramref name="from"/>. The primitive the adoption and rollback command (T23) is built on.
    /// </summary>
    Task<ConnectorEngineTransition> TransitionAsync(string kind, ConnectorEngine from, ConnectorEngine to,
        string? actor = null, CancellationToken ct = default);
}

/// <summary>The switch's pure rules (S6 §8): the default of a kind, how a stored value reads, and the legal moves.</summary>
public static class ConnectorEngineRules
{
    /// <summary>
    /// Kinds the host implements itself. Only these may be <c>builtin</c>, and only by an explicit stored value: the
    /// default is <c>plugin</c> for every kind. The plugin repository's T25 empties the set.
    /// </summary>
    public static readonly IReadOnlySet<string> BuiltinKinds =
        new HashSet<string>(StringComparer.Ordinal) { ConnectorIntegrationKinds.TenableVm };

    public static bool HasBuiltin(string? kind) => kind is not null && BuiltinKinds.Contains(kind);

    /// <summary>
    /// <c>plugin</c> for every kind, including one with a built-in implementation (T428): a new install runs
    /// <c>tenable-vm</c> on the plugin. An install that already had built-in Tenable connections keeps them because schema
    /// version 126 (<c>DB/Data/126.sql</c>) stored <c>builtin</c> for it, not because of this default.
    /// </summary>
    public static ConnectorEngine Default(string? kind) => ConnectorEngine.Plugin;

    /// <summary>
    /// A stored value as the engines read it. Missing, empty or unrecognised is the kind's default (<c>plugin</c>);
    /// <c>builtin</c> reads as <c>builtin</c> only on a kind with a built-in implementation, and as <c>plugin</c> on any
    /// other, because no built-in engine exists to own it.
    /// </summary>
    public static ConnectorEngine Read(string? kind, string? stored) => stored?.Trim().ToLowerInvariant() switch
    {
        "plugin" => ConnectorEngine.Plugin,
        "paused" => ConnectorEngine.Paused,
        "builtin" when HasBuiltin(kind) => ConnectorEngine.Builtin,
        _ => Default(kind)
    };

    public static string Text(ConnectorEngine engine) => engine switch
    {
        ConnectorEngine.Builtin => "builtin",
        ConnectorEngine.Paused => "paused",
        ConnectorEngine.Plugin => "plugin",
        _ => throw new ArgumentOutOfRangeException(nameof(engine))
    };

    /// <summary>
    /// Why the move is refused, or null. Every move passes through <c>paused</c>, so no instant has both engines or
    /// neither store authoritative by accident; a kind without a built-in implementation moves between plugin and paused.
    /// </summary>
    public static string? TransitionProblem(string kind, ConnectorEngine from, ConnectorEngine to)
    {
        if (!Enum.IsDefined(from) || !Enum.IsDefined(to)) return "The engine is builtin, paused or plugin.";
        if (from == to) return $"The switch of '{kind}' would not move.";
        if (!HasBuiltin(kind) && (from == ConnectorEngine.Builtin || to == ConnectorEngine.Builtin))
            return $"'{kind}' has no built-in implementation; its switch moves only between plugin and paused.";
        if (from != ConnectorEngine.Paused && to != ConnectorEngine.Paused)
            return $"The switch of '{kind}' moves between builtin and plugin only through paused.";
        return null;
    }
}

/// <summary>
/// The switch as a <c>settings</c> row named <c>connector_engine_&lt;kind&gt;</c>. A missing, empty or unrecognised value
/// reads as the kind's default (<see cref="ConnectorEngineRules.Default"/>), which is <c>plugin</c> for every kind (T428).
/// The built-in engine owns <c>tenable-vm</c> only while the row says <c>builtin</c>: schema version 126 wrote that for
/// every install that already had built-in Tenable connections, and a rollback writes it again.
/// </summary>
public class SettingsConnectorEngineSwitch(IDalService dalService, ILogger? logger = null) : IConnectorEngineSwitch
{
    public const string KeyPrefix = ConnectorEngineSettingKeys.Prefix;

    private const int MaxActorLength = 64;

    public static string Key(string kind) => ConnectorEngineSettingKeys.For(kind);

    public async Task<ConnectorEngine> GetAsync(string kind, CancellationToken ct = default)
    {
        await using var db = dalService.GetContext();
        return await ReadAsync(db, kind, ct);
    }

    /// <summary>The switch read through a context the caller already holds, as the readers of S6 §5 do.</summary>
    public static async Task<ConnectorEngine> ReadAsync(NRDbContext db, string kind, CancellationToken ct = default)
    {
        var key = Key(kind);
        var value = await db.Settings.AsNoTracking().Where(s => s.Name == key).Select(s => s.Value).FirstOrDefaultAsync(ct);
        return ConnectorEngineRules.Read(kind, value);
    }

    /// <summary>
    /// Saves <paramref name="db"/>'s changes only while the caller's engine owns <paramref name="kind"/> (S6 §8): one
    /// transaction reads the switch <c>LOCK IN SHARE MODE</c> to its commit and hands it to <paramref name="require"/>,
    /// which throws if the kind is no longer the caller's. A transition or the adoption copy (<c>FOR UPDATE</c>) that comes
    /// second waits for this commit; a write that comes second reads what they committed and is refused, so it never lands
    /// in a store the copy already read. In memory (no locks) it is the same re-check and a plain save.
    /// </summary>
    public static async Task SaveOwnedAsync(NRDbContext db, string kind, Action<ConnectorEngine> require,
        CancellationToken ct = default)
    {
        if (!db.Database.IsRelational())
        {
            require(await ReadAsync(db, kind, ct));
            await db.SaveChangesAsync(ct);
            return;
        }

        var key = Key(kind);
        // The row must exist to be locked; '' reads as the kind's default, as TransitionAsync creates it.
        await db.Database.ExecuteSqlAsync($"INSERT IGNORE INTO settings (name, value) VALUES ({key}, '')", ct);

        // Changes are accepted only after the commit, so a retried attempt saves them again rather than nothing.
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var rows = await db.Settings.FromSql($"SELECT * FROM settings WHERE name = {key} LOCK IN SHARE MODE")
                .AsNoTracking().ToListAsync(ct);
            require(ConnectorEngineRules.Read(kind, rows.FirstOrDefault()?.Value));
            await db.SaveChangesAsync(acceptAllChangesOnSuccess: false, ct);
            await transaction.CommitAsync(ct);
        });
        db.ChangeTracker.AcceptAllChanges();
    }

    public async Task<ConnectorEngineTransition> TransitionAsync(string kind, ConnectorEngine from, ConnectorEngine to,
        string? actor = null, CancellationToken ct = default)
    {
        if (!ConnectorKindRules.IsWellFormed(kind))
            throw new ConnectorEngineSwitchException(ConnectorEngineSwitchErrors.KindInvalid,
                "A connector kind is lower-case and URL-safe, at most 64 characters.");
        if (ConnectorEngineRules.TransitionProblem(kind, from, to) is { } problem)
            throw new ConnectorEngineSwitchException(ConnectorEngineSwitchErrors.TransitionInvalid, problem);

        var key = Key(kind);
        await using var db = dalService.GetContext();
        if (!string.IsNullOrWhiteSpace(actor))
            db.AuditActor = actor.Trim().Length <= MaxActorLength ? actor.Trim() : actor.Trim()[..MaxActorLength];

        if (!db.Database.IsRelational())
        {
            // The unit tests' in-memory provider has no transactions; the relational path below holds the row lock.
            await CompareAndSetAsync(db, kind, key, from, to, ct);
        }
        else
        {
            // The row must exist to be locked; '' reads as the kind's default, so creating it moves nothing.
            await db.Database.ExecuteSqlAsync($"INSERT IGNORE INTO settings (name, value) VALUES ({key}, '')", ct);

            // Production retries transient failures and refuses a bare BeginTransaction (PluginSyncCredentialService).
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                await db.Settings.FromSql($"SELECT * FROM settings WHERE name = {key} FOR UPDATE")
                    .AsNoTracking().ToListAsync(ct);
                await CompareAndSetAsync(db, kind, key, from, to, ct);
                await transaction.CommitAsync(ct);
            });
        }

        logger?.Information("The connector engine switch of {Kind} moved from {From} to {To}", kind,
            ConnectorEngineRules.Text(from), ConnectorEngineRules.Text(to));
        return new ConnectorEngineTransition(kind, from, to);
    }

    /// <summary>A tracked write, so the audit interceptor records the old and new value under the context's actor.</summary>
    private static async Task CompareAndSetAsync(AuditableContext db, string kind, string key, ConnectorEngine from,
        ConnectorEngine to, CancellationToken ct)
    {
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Name == key, ct);
        var current = ConnectorEngineRules.Read(kind, row?.Value);
        if (current != from)
            throw new ConnectorEngineSwitchException(ConnectorEngineSwitchErrors.Moved,
                $"The switch of '{kind}' is {ConnectorEngineRules.Text(current)}, not {ConnectorEngineRules.Text(from)}.");

        if (row is null) db.Settings.Add(new Setting { Name = key, Value = ConnectorEngineRules.Text(to) });
        else row.Value = ConnectorEngineRules.Text(to);
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>
/// The <c>integration_sync_logs.integration</c> value of a connector kind (S6 §5): <c>tenable-vm</c> keeps
/// <see cref="IntegrationKind.Tenable"/> so adopted connections keep their log rows; every other kind is
/// <see cref="IntegrationKind.Connector"/>, told apart by the connection.
/// </summary>
public static class ConnectorIntegrationKinds
{
    public const string TenableVm = "tenable-vm";

    public static IntegrationKind For(string kind) =>
        string.Equals(kind, TenableVm, StringComparison.Ordinal) ? IntegrationKind.Tenable : IntegrationKind.Connector;
}
