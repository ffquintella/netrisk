using System.Globalization;
using Contracts.Connectors;
using Contracts.Ui;
using DAL.Context;
using DAL.Entities;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Model.Integrations;
using Model.Secrets;
using ServerServices.Interfaces;
using ServerServices.Plugins;
using ServerServices.Services;
using ILogger = Serilog.ILogger;

namespace ServerServices.Integrations.Connectors;

/// <summary>The generic connection store behind /Connectors (connector spec S4 §6, S6; T11, T34).</summary>
public interface IConnectorConnectionService
{
    /// <summary>The connector plugins installed on this host, each with its editor or the reason it has none.</summary>
    Task<List<ConnectorKindView>> GetKindsAsync(CancellationToken ct = default);

    Task<List<ConnectorConnectionView>> GetConnectionsAsync(string? kind = null, CancellationToken ct = default);

    Task<ConnectorConnectionView> GetConnectionAsync(int id, CancellationToken ct = default);

    Task<ConnectorConnectionView> CreateConnectionAsync(ConnectorConnectionUpsert request, CancellationToken ct = default);

    Task<ConnectorConnectionView> UpdateConnectionAsync(int id, ConnectorConnectionUpsert request, CancellationToken ct = default);

    /// <summary>Deletes the connection, its secrets, its tag rules and its frozen built-in row; logs, hosts and findings stay.</summary>
    Task DeleteConnectionAsync(int id, CancellationToken ct = default);

    /// <summary>
    /// The probe, only ever against the stored connection (S2 §2.4 rule 2), run here in the API. Each step's text is
    /// resolved in the UI culture current at the call, which the API sets from the request's Accept-Language.
    /// </summary>
    Task<ConnectorTestResultView> TestConnectionAsync(int id, CancellationToken ct = default);

    /// <summary>Writes a Queued <c>integration_sync_logs</c> row and returns; the job host runs it (S4 §4).</summary>
    Task<ConnectorSyncQueuedDto> QueueSyncAsync(int id, CancellationToken ct = default);

    Task<List<IntegrationSyncLog>> GetSyncLogAsync(string? kind = null, int limit = 50, CancellationToken ct = default);
}

/// <summary>
/// Connection CRUD over <c>integration_connections</c> and <c>integration_connection_secrets</c>. Settings pass the host's
/// own validation first, then the plugin's <c>Validate</c>; a secret is written through <see cref="ISecretProtector"/> or
/// stored as a vault reference and never read back to a client; <c>config_version</c> moves with every write of settings
/// or a secret. Every mutation, the probe and a queued sync need the kind's switch at <c>plugin</c> (S6 §8); a create,
/// update or delete re-reads it under a shared lock in the transaction that saves it (a queued row is engine-neutral).
/// </summary>
public class ConnectorConnectionService(
    ILogger logger,
    IDalService dalService,
    IPluginsService plugins,
    IConnectorEngineSwitch engineSwitch,
    ISecretProtector protector,
    ISecretResolver resolver,
    IConnectorTestRunner testRunner)
    : ServiceBase(logger, dalService), IConnectorConnectionService
{
    public const int MaxNameLength = 120;
    public const string NotInstalledKey = "ConnectorTest_NotInstalled";
    public const string DisabledKey = "ConnectorTest_Disabled";
    public const string IncompatibleKey = "ConnectorTest_Incompatible";

    // --- reads -------------------------------------------------------------------------------------------------------------

    public async Task<List<ConnectorKindView>> GetKindsAsync(CancellationToken ct = default)
    {
        var views = new List<ConnectorKindView>();
        foreach (var candidate in await plugins.GetConnectorsAsync())
        {
            var engine = ConnectorKindRules.IsWellFormed(candidate.Kind)
                ? (await engineSwitch.GetAsync(candidate.Kind!, ct)).ToString().ToLowerInvariant()
                : "none";

            if (candidate.Plugin is not { } plugin)
            {
                views.Add(new ConnectorKindView(candidate.PluginName, candidate.Kind, null, candidate.Enabled, candidate.Refusal,
                    null, engine, DefaultInterval(null), []));
                continue;
            }

            var editor = candidate.Enabled ? ConnectorDeclaration.Describe(plugin) : null;
            var strings = candidate.Enabled ? ConnectorStrings.Load(plugin, Logger) : null;
            views.Add(new ConnectorKindView(candidate.PluginName, candidate.Kind, SafeDisplayName(plugin), candidate.Enabled,
                null, editor?.Problem, engine, DefaultInterval(plugin),
                editor is { IsValid: true } ? editor.Fields.Select(FieldView).ToList() : [], strings?.Problem));
        }

        return views;
    }

    public async Task<List<ConnectorConnectionView>> GetConnectionsAsync(string? kind = null, CancellationToken ct = default)
    {
        await using var db = DalService.GetContext();
        var query = db.IntegrationConnections.AsNoTracking();
        if (kind is not null) query = query.Where(c => c.Kind == kind);
        var rows = await ServedAsync(await query.OrderBy(c => c.Kind).ThenBy(c => c.Name).ToListAsync(ct), c => c.Kind, ct);

        var ids = rows.Select(r => r.Id).ToList();
        var secrets = await db.IntegrationConnectionSecrets.AsNoTracking().Where(s => ids.Contains(s.ConnectionId))
            .ToListAsync(ct);
        return rows.Select(r => ToView(r, secrets.Where(s => s.ConnectionId == r.Id))).ToList();
    }

    public async Task<ConnectorConnectionView> GetConnectionAsync(int id, CancellationToken ct = default)
    {
        await using var db = DalService.GetContext();
        var row = await LoadAsync(db, id, tracked: false, ct);
        if (await engineSwitch.GetAsync(row.Kind, ct) == ConnectorEngine.Builtin)
            throw ConnectorConnectionException.Conflict(ConnectorErrors.EngineBuiltin, BuiltinServes(row.Kind));
        return ToView(row, await SecretRowsAsync(db, id, tracked: false, ct));
    }

    public async Task<List<IntegrationSyncLog>> GetSyncLogAsync(string? kind = null, int limit = 50,
        CancellationToken ct = default)
    {
        await using var db = DalService.GetContext();
        var connections = await ServedAsync(await db.IntegrationConnections.AsNoTracking()
            .Where(c => kind == null || c.Kind == kind)
            .Select(c => new { c.Id, c.Kind })
            .ToListAsync(ct), c => c.Kind, ct);
        var integrationOf = connections.ToDictionary(c => c.Id, c => ConnectorIntegrationKinds.For(c.Kind));
        var ids = integrationOf.Keys.ToList();

        var rows = await db.IntegrationSyncLogs.AsNoTracking()
            .Where(l => (l.Integration == IntegrationKind.Connector || l.Integration == IntegrationKind.Tenable) &&
                        l.ConnectionId != null && ids.Contains(l.ConnectionId.Value))
            .OrderByDescending(l => l.Id)
            .ToListAsync(ct);

        return rows.Where(l => integrationOf[l.ConnectionId!.Value] == l.Integration)
            .Take(Math.Clamp(limit, 1, 500))
            .ToList();
    }

    // --- create and update ---------------------------------------------------------------------------------------------

    public async Task<ConnectorConnectionView> CreateConnectionAsync(ConnectorConnectionUpsert request,
        CancellationToken ct = default)
    {
        Required(request);
        var kind = request.Kind?.Trim();
        if (string.IsNullOrEmpty(kind) || ConnectorKindProfiles.Find(kind) is null)
            throw ConnectorConnectionException.BadRequest(ConnectorErrors.KindUnknown,
                $"The connector kind '{ConnectorDeclaration.Clip(kind, 64)}' is not known to this host.");

        await RequirePluginEngineAsync(kind, ct);

        var candidate = (await plugins.GetConnectorsAsync())
            .FirstOrDefault(c => string.Equals(c.Kind, kind, StringComparison.Ordinal));
        var (plugin, editor) = Editor(candidate is null
            ? null
            : new ConnectorResolution(candidate.Plugin, candidate.Refusal, candidate.KindRefused), candidate?.Enabled ?? false,
            kind);

        var name = Name(request.Name);
        var interval = Interval(request.SyncIntervalHours ?? DefaultInterval(plugin));
        var settings = ConnectorDeclaration.NormalizeSettings(editor, request.Settings ?? []);
        var changes = SecretChanges(editor, request.Secrets, stored: new HashSet<string>());

        var missing = editor.Secrets.FirstOrDefault(f => f.Required && !changes.Any(c => c.Key == f.Key && c.Writes));
        if (missing is not null)
            throw ConnectorConnectionException.BadRequest(ConnectorErrors.CredentialsRequired,
                $"'{missing.Key}' is required: type it or choose it from a vault.", missing.Key);

        PluginValidate(plugin, editor, settings, changes.Where(c => c.Writes).Select(c => c.Key), Logger);

        await using var db = DalService.GetContext();
        await CheckNameAndEntityAsync(db, kind, name, request.EntityId, null, ct);
        await RefuseSecretInSettingsAsync(settings, changes, [], ct);

        var now = DateTime.UtcNow;
        var row = new IntegrationConnection
        {
            Kind = kind, PluginName = candidate!.PluginName, Name = name, EntityId = request.EntityId,
            Enabled = request.Enabled, SyncIntervalHours = interval, SettingsJson = ConnectorDeclaration.Serialize(settings),
            CursorsJson = "{}", ConfigVersion = 1, CreatedAt = now
        };
        foreach (var change in changes.Where(c => c.Writes))
            row.Secrets.Add(new IntegrationConnectionSecret
            {
                FieldKey = change.Key, EncryptedValue = Store(change), CreatedAt = now
            });

        db.IntegrationConnections.Add(row);
        await SaveOwnedAsync(db, kind, ct);

        Logger.Information("Connector connection {Id} ({Kind}, {Name}) created", row.Id, row.Kind, row.Name);
        return ToView(row, row.Secrets);
    }

    public async Task<ConnectorConnectionView> UpdateConnectionAsync(int id, ConnectorConnectionUpsert request,
        CancellationToken ct = default)
    {
        Required(request);

        await using var db = DalService.GetContext();
        var row = await LoadAsync(db, id, tracked: true, ct);
        if (request.Kind is not null && !string.Equals(request.Kind.Trim(), row.Kind, StringComparison.Ordinal))
            throw ConnectorConnectionException.BadRequest(ConnectorErrors.InvalidParameter, "A connection's kind cannot change.");

        await RequirePluginEngineAsync(row.Kind, ct);

        var name = Name(request.Name);
        var interval = Interval(request.SyncIntervalHours ?? row.SyncIntervalHours);
        var stored = await SecretRowsAsync(db, id, tracked: true, ct);
        var storedKeys = stored.Select(s => s.FieldKey).ToHashSet(StringComparer.Ordinal);

        // Settings need the plugin's declaration; leaving them out is what stays possible without one (S2 §2.4).
        INetriskIntegrationConnectorPlugin? plugin = null;
        ConnectorEditor? editor = null;
        SortedDictionary<string, string>? settings = null;
        if (request.Settings is not null)
        {
            (plugin, editor) = Editor(await plugins.ResolveConnectorAsync(row.PluginName),
                await plugins.PluginIsEnabledAsync(row.PluginName), row.Kind);
            settings = ConnectorDeclaration.NormalizeSettings(editor, request.Settings);
        }
        else
        {
            editor = await UsableEditorAsync(row);
        }

        var changes = SecretChanges(editor, request.Secrets, storedKeys);
        if (settings is not null) RequireReentryWhenBindingChanges(editor!, row, settings, changes, storedKeys);
        if (settings is not null)
            PluginValidate(plugin!, editor!, settings,
                storedKeys.Except(changes.Where(c => c.Clears).Select(c => c.Key)).Union(changes.Where(c => c.Writes).Select(c => c.Key)),
                Logger);

        await CheckNameAndEntityAsync(db, row.Kind, name, request.EntityId, id, ct);

        var settingsJson = settings is null ? row.SettingsJson : ConnectorDeclaration.Serialize(settings);
        var touched = changes.Where(c => c.Writes || (c.Clears && storedKeys.Contains(c.Key))).ToList();
        if (settings is not null || touched.Count > 0)
            await RefuseSecretInSettingsAsync(
                (IReadOnlyDictionary<string, string>?)settings ?? ConnectorDeclaration.ParseSettings(row.SettingsJson) ??
                new Dictionary<string, string>(), changes, stored, ct);

        var now = DateTime.UtcNow;
        var configChanged = touched.Count > 0 || !string.Equals(settingsJson, row.SettingsJson, StringComparison.Ordinal);

        row.Name = name;
        row.EntityId = request.EntityId;
        row.Enabled = request.Enabled;
        row.SyncIntervalHours = interval;
        row.SettingsJson = settingsJson;
        row.UpdatedAt = now;
        if (configChanged) row.ConfigVersion++;

        foreach (var change in touched)
        {
            var existing = stored.FirstOrDefault(s => s.FieldKey == change.Key);
            if (change.Clears)
            {
                db.IntegrationConnectionSecrets.Remove(existing!);
                stored.Remove(existing!);
            }
            else if (existing is not null)
            {
                existing.EncryptedValue = Store(change);
                existing.UpdatedAt = now;
            }
            else
            {
                var added = new IntegrationConnectionSecret
                {
                    ConnectionId = id, FieldKey = change.Key, EncryptedValue = Store(change), CreatedAt = now
                };
                db.IntegrationConnectionSecrets.Add(added);
                stored.Add(added);
            }
        }

        await SaveOwnedAsync(db, row.Kind, ct);

        Logger.Information("Connector connection {Id} ({Kind}, {Name}) updated; configuration version {Version}", row.Id,
            row.Kind, row.Name, row.ConfigVersion);
        return ToView(row, stored);
    }

    // --- delete, test, sync ----------------------------------------------------------------------------------------------

    public async Task DeleteConnectionAsync(int id, CancellationToken ct = default)
    {
        await using var db = DalService.GetContext();
        var row = await LoadAsync(db, id, tracked: true, ct);
        await RequirePluginEngineAsync(row.Kind, ct);

        // Explicitly, not only by cascade: the in-memory provider cascades to tracked rows alone (S6 §5).
        db.IntegrationConnectionSecrets.RemoveRange(await SecretRowsAsync(db, id, tracked: true, ct));

        // connection_id is not a foreign key: a rule left behind would apply to whichever connection reuses the id.
        var provider = ConnectorKindProfiles.Find(row.Kind)?.Integration ?? ConnectorIntegrationKinds.For(row.Kind);
        db.VendorEntityMappings.RemoveRange(db.VendorEntityMappings.Where(m => m.Provider == provider && m.ConnectionId == id));

        // The frozen built-in row goes in the same transaction, so a rollback cannot resurrect it (S6 §5).
        if (row.AdoptedFromId is { } adopted)
            db.TenableConnections.RemoveRange(db.TenableConnections.Where(t => t.Id == adopted));

        db.IntegrationConnections.Remove(row);
        await SaveOwnedAsync(db, row.Kind, ct);

        Logger.Information("Connector connection {Id} ({Kind}, {Name}) deleted", id, row.Kind, row.Name);
    }

    public async Task<ConnectorTestResultView> TestConnectionAsync(int id, CancellationToken ct = default)
    {
        // The caller's culture as it asked, not as the plugin's probe code may leave the ambient one.
        var culture = CultureInfo.CurrentUICulture;
        IntegrationConnection connection;
        await using (var db = DalService.GetContext())
        {
            connection = await LoadAsync(db, id, tracked: false, ct);
        }

        await RequirePluginEngineAsync(connection.Kind, ct);

        // The three plugin states of S4 §4, reported at once: the probe runs here, where the plugin is installed.
        var resolution = await plugins.ResolveConnectorAsync(connection.PluginName);
        if (resolution.Refusal is not null) return Refused(IncompatibleKey, resolution.Refusal);
        if (resolution.Plugin is not { } plugin)
            return Refused(NotInstalledKey, $"The connector plugin '{connection.PluginName}' is not installed on this host.");
        if (!await plugins.PluginIsEnabledAsync(connection.PluginName))
            return Refused(DisabledKey, ConnectorSyncService.PluginDisabledMessage);
        if (!string.Equals(plugin.ConnectorKind, connection.Kind, StringComparison.Ordinal))
            return Refused(IncompatibleKey, ConnectorSyncService.WrongKindMessage(connection.Kind));

        var result = await testRunner.TestAsync(connection, plugin, ct);
        var strings = ConnectorStrings.Load(plugin, Logger);
        var steps = (result.Steps ?? [])
            .Select(s => new ConnectorTestStepView(s.StepKey, s.Passed, s.MessageKey, s.Values ?? [], s.Detail,
                strings.Resolve(s.MessageKey, s.Values, culture, s.Detail)))
            .ToList();
        return new ConnectorTestResultView(steps.Count > 0 && steps.All(s => s.Passed), steps);
    }

    public async Task<ConnectorSyncQueuedDto> QueueSyncAsync(int id, CancellationToken ct = default)
    {
        await using var db = DalService.GetContext();
        var connection = await LoadAsync(db, id, tracked: false, ct);
        await RequirePluginEngineAsync(connection.Kind, ct);

        if (!connection.Enabled)
            throw ConnectorConnectionException.Conflict(ConnectorErrors.ConnectionDisabled, "The connection is disabled.");

        var integration = ConnectorIntegrationKinds.For(connection.Kind);
        await IntegrationSyncLedger.ReapAbandonedAsync(db, integration, DateTime.UtcNow, id, ct);

        if (await db.IntegrationSyncLogs.AnyAsync(l => l.Integration == integration && l.ConnectionId == id &&
                                                      (l.Status == IntegrationSyncStatus.Queued ||
                                                       l.Status == IntegrationSyncStatus.Running), ct))
            throw ConnectorConnectionException.Conflict(ConnectorErrors.SyncRunning,
                "A synchronization of this connection is already queued or running.");

        var row = new IntegrationSyncLog
        {
            Integration = integration, ConnectionId = id, ConnectionName = connection.Name, StartedAt = DateTime.UtcNow,
            Status = IntegrationSyncStatus.Queued, Summary = "Queued: the job host runs it on its next tick."
        };
        db.IntegrationSyncLogs.Add(row);
        await db.SaveChangesAsync(ct);

        Logger.Information("Connector sync of connection {Id} ({Kind}) queued as log {Log}", id, connection.Kind, row.Id);
        return new ConnectorSyncQueuedDto(row.Id);
    }

    // --- rules -------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// S6 §5 (T36): a kind switched to <c>builtin</c> is served by the built-in store, so its generic rows — shadows a
    /// rollback left — are not read here; a reader would otherwise count a connection twice or show a stale one.
    /// </summary>
    private async Task<List<T>> ServedAsync<T>(List<T> rows, Func<T, string> kindOf, CancellationToken ct)
    {
        var served = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var kind in rows.Select(kindOf).Distinct(StringComparer.Ordinal))
            served[kind] = await engineSwitch.GetAsync(kind, ct) != ConnectorEngine.Builtin;
        return rows.Where(r => served[kindOf(r)]).ToList();
    }

    /// <summary>
    /// Only the engine that owns a kind writes its connections (S6 §8): <c>paused</c> is 409 "adoption in progress". This
    /// early check is the fast refusal; a write is decided by <see cref="SaveOwnedAsync"/>'s re-check in its transaction.
    /// </summary>
    private async Task RequirePluginEngineAsync(string kind, CancellationToken ct) =>
        RequirePlugin(kind, await engineSwitch.GetAsync(kind, ct));

    private static void RequirePlugin(string kind, ConnectorEngine engine)
    {
        switch (engine)
        {
            case ConnectorEngine.Plugin:
                return;
            case ConnectorEngine.Paused:
                throw ConnectorConnectionException.Conflict(ConnectorErrors.AdoptionInProgress,
                    $"An adoption of the '{kind}' connections is in progress; try again when it is over.");
            default:
                throw ConnectorConnectionException.Conflict(ConnectorErrors.EngineBuiltin, BuiltinServes(kind));
        }
    }

    /// <summary>The write's own save, serialised with the adoption copy (S6 §8; ConnectorEngineWriteLockMariaDbTests).</summary>
    private static Task SaveOwnedAsync(NRDbContext db, string kind, CancellationToken ct) =>
        SettingsConnectorEngineSwitch.SaveOwnedAsync(db, kind, engine => RequirePlugin(kind, engine), ct);

    private static string BuiltinServes(string kind) =>
        $"The '{kind}' connections are served by the built-in implementation, not by a connector plugin.";

    /// <summary>The plugin and its valid editor, or the 409 that says why the declared fields cannot be edited now.</summary>
    private static (INetriskIntegrationConnectorPlugin Plugin, ConnectorEditor Editor) Editor(ConnectorResolution? resolution,
        bool enabled, string kind)
    {
        if (resolution?.Refusal is { } refusal)
            throw ConnectorConnectionException.Conflict(ConnectorErrors.Incompatible,
                "The connector plugin cannot run on this host: " + refusal);
        if (resolution?.Plugin is not { } plugin)
            throw ConnectorConnectionException.Conflict(ConnectorErrors.NotInstalled,
                $"No connector plugin for '{kind}' is installed on this host.");
        if (!enabled)
            throw ConnectorConnectionException.Conflict(ConnectorErrors.PluginDisabled, ConnectorSyncService.PluginDisabledMessage);
        if (!string.Equals(plugin.ConnectorKind, kind, StringComparison.Ordinal))
            throw ConnectorConnectionException.Conflict(ConnectorErrors.Incompatible, ConnectorSyncService.WrongKindMessage(kind));

        var editor = ConnectorDeclaration.Describe(plugin);
        if (!editor.IsValid)
            throw ConnectorConnectionException.Conflict(ConnectorErrors.DeclarationInvalid,
                $"The connector plugin declares an invalid connection editor ({editor.Problem}); its settings cannot be " +
                "edited until it is fixed. Secrets can still be rotated or cleared, and the connection enabled, disabled or deleted.");
        return (plugin, editor);
    }

    /// <summary>The declaration when it can be used, else null; a secret-only edit never depends on it (S2 §2.4).</summary>
    private async Task<ConnectorEditor?> UsableEditorAsync(IntegrationConnection row)
    {
        try
        {
            var resolution = await plugins.ResolveConnectorAsync(row.PluginName);
            if (resolution.Plugin is not { } plugin || !await plugins.PluginIsEnabledAsync(row.PluginName) ||
                !string.Equals(plugin.ConnectorKind, row.Kind, StringComparison.Ordinal))
                return null;
            var editor = ConnectorDeclaration.Describe(plugin);
            return editor.IsValid ? editor : null;
        }
        catch (Exception ex)
        {
            Logger.Warning("The connector plugin of connection {Id} could not be described ({Type})", row.Id, ex.GetType().Name);
            return null;
        }
    }

    private sealed record SecretChange(string Key, ConnectorSecretInput Input)
    {
        public bool Writes => !string.IsNullOrEmpty(Input.Value) || !string.IsNullOrWhiteSpace(Input.VaultReference);
        public bool Clears => Input.Clear;
    }

    /// <summary>
    /// Each secret input checked: a declared <c>Secret</c> field, or, when the declaration is unusable, a secret already
    /// stored (rotate or clear only). A key is one namespace per connector, so a setting's key is refused here.
    /// </summary>
    private static List<SecretChange> SecretChanges(ConnectorEditor? editor, Dictionary<string, ConnectorSecretInput>? input,
        IReadOnlySet<string> stored)
    {
        var changes = new List<SecretChange>();
        if (input is null) return changes;
        if (input.Count > ConnectorDeclaration.MaxFields)
            throw ConnectorConnectionException.BadRequest(ConnectorErrors.InvalidParameter,
                $"At most {ConnectorDeclaration.MaxFields} secrets may be sent.");

        foreach (var (key, value) in input)
        {
            var field = editor?.Field(key);
            var declaredSecret = field is { Kind: PluginFieldKind.Secret };
            if (!declaredSecret && !stored.Contains(key))
                throw ConnectorConnectionException.BadRequest(ConnectorErrors.FieldNotDeclared,
                    $"'{ConnectorDeclaration.Clip(key, 40)}' is not a secret field of this connector.",
                    ConnectorDeclaration.Clip(key, 40));

            var secretInput = value ?? new ConnectorSecretInput();
            ConnectorDeclaration.CheckSecretInput(key, declaredSecret ? field : null, secretInput);
            changes.Add(new SecretChange(key, secretInput));
        }

        return changes;
    }

    /// <summary>
    /// S2 §2.4 rule 1: when a field that decides where credentials are sent changes, a blank no longer keeps a stored
    /// secret — every one must be entered again (or cleared), a vault reference included.
    /// </summary>
    private static void RequireReentryWhenBindingChanges(ConnectorEditor editor, IntegrationConnection row,
        SortedDictionary<string, string> settings, List<SecretChange> changes, IReadOnlySet<string> storedKeys)
    {
        var before = ConnectorDeclaration.ParseSettings(row.SettingsJson) ?? [];
        var moved = editor.Settings.Where(f => f.BindsSecrets).FirstOrDefault(f =>
            !string.Equals(before.GetValueOrDefault(f.Key), settings.GetValueOrDefault(f.Key), StringComparison.Ordinal));
        if (moved is null) return;

        var kept = storedKeys.FirstOrDefault(k => !changes.Any(c => c.Key == k && (c.Writes || c.Clears)));
        if (kept is not null)
            throw ConnectorConnectionException.BadRequest(ConnectorErrors.SecretsReentryRequired,
                $"'{moved.Key}' decides where the credentials are sent, so every secret must be entered again; " +
                $"'{kept}' was not.", kept);
    }

    /// <summary>The plugin's second check (S2 §2.4); a throw is the plugin's fault, not the caller's.</summary>
    private static void PluginValidate(INetriskIntegrationConnectorPlugin plugin, ConnectorEditor editor,
        IReadOnlyDictionary<string, string> settings, IEnumerable<string> secretsSet, ILogger logger)
    {
        var declaredSecrets = editor.Secrets.Select(f => f.Key).ToHashSet(StringComparer.Ordinal);
        ConnectorValidation? validation;
        try
        {
            validation = plugin.Validate(new ConnectorSettings
            {
                Values = new Dictionary<string, string>(settings, StringComparer.Ordinal),
                SecretFieldsSet = secretsSet.Where(declaredSecrets.Contains).ToHashSet(StringComparer.Ordinal)
            });
        }
        catch (Exception ex)
        {
            throw ConnectorConnectionException.Conflict(ConnectorErrors.ValidationFailed,
                $"The connector plugin failed while validating the connection ({ex.GetType().Name}).");
        }

        var error = validation?.Errors?.FirstOrDefault(e => e is not null);
        if (error is null) return;

        throw ConnectorConnectionException.BadRequest(ConnectorDeclaration.ErrorCode(error.Code),
            ConnectorDeclaration.Text(plugin, error.Message, logger),
            error.FieldKey is null ? null : ConnectorDeclaration.Clip(error.FieldKey, 40));
    }

    /// <summary>
    /// S6 §3: the audit trail copies <c>settings</c> in full and is append-only, so a setting that holds any resolved secret
    /// of the connection — a credential a plugin mis-declared as text — is refused, whatever the declaration says.
    /// </summary>
    private async Task RefuseSecretInSettingsAsync(IReadOnlyDictionary<string, string> settings, List<SecretChange> changes,
        IReadOnlyList<IntegrationConnectionSecret> stored, CancellationToken ct)
    {
        if (settings.Count == 0) return;

        var secrets = new ConnectorRedactor();
        foreach (var change in changes.Where(c => c.Writes))
            secrets.Add(change.Input.Value is { Length: > 0 } typed ? typed : await TryResolveAsync(change.Input.VaultReference!.Trim(), ct));
        foreach (var row in stored.Where(s => !changes.Any(c => c.Key == s.FieldKey && (c.Writes || c.Clears))))
            secrets.Add(await TryResolveAsync(row.EncryptedValue, ct));

        var leaking = settings.FirstOrDefault(kv => secrets.ContainsSecret(kv.Value));
        if (leaking.Key is not null)
            throw ConnectorConnectionException.BadRequest(ConnectorErrors.SettingsContainSecret,
                $"'{leaking.Key}' holds the value of one of the connection's secrets; a credential belongs in a secret field.",
                leaking.Key);
    }

    private async Task<string?> TryResolveAsync(string stored, CancellationToken ct)
    {
        try
        {
            return await resolver.ResolveAsync(stored, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logger.Warning("A connector secret did not resolve while checking settings ({Type})", ex.GetType().Name);
            return null;
        }
    }

    private string Store(SecretChange change) =>
        !string.IsNullOrWhiteSpace(change.Input.VaultReference)
            ? change.Input.VaultReference.Trim()
            : protector.Protect(change.Input.Value)!;

    private static void Required(ConnectorConnectionUpsert? request)
    {
        if (request is null)
            throw ConnectorConnectionException.BadRequest(ConnectorErrors.InvalidParameter, "A body is required.");
    }

    private static string Name(string? requested)
    {
        var name = requested?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > MaxNameLength || name.Any(char.IsControl))
            throw ConnectorConnectionException.BadRequest(ConnectorErrors.InvalidParameter,
                $"The name is required, up to {MaxNameLength} characters, with no control characters.");
        return name;
    }

    private static int Interval(int hours)
    {
        if (hours is < ConnectorSyncCadence.MinIntervalHours or > ConnectorSyncCadence.MaxIntervalHours)
            throw ConnectorConnectionException.BadRequest(ConnectorErrors.InvalidParameter,
                $"The interval is between {ConnectorSyncCadence.MinIntervalHours} and {ConnectorSyncCadence.MaxIntervalHours} hours.");
        return hours;
    }

    private static async Task CheckNameAndEntityAsync(NRDbContext db, string kind, string name, int? entityId, int? self,
        CancellationToken ct)
    {
        if (await db.IntegrationConnections.AsNoTracking()
                .AnyAsync(c => c.Kind == kind && c.Name == name && c.Id != (self ?? 0), ct))
            throw ConnectorConnectionException.Conflict(ConnectorErrors.NameTaken, "Another connection of this kind has this name.");

        if (entityId is { } entity && !await db.Entities.AsNoTracking().AnyAsync(e => e.Id == entity, ct))
            throw ConnectorConnectionException.BadRequest(ConnectorErrors.EntityNotFound, "The default entity does not exist.");
    }

    private static async Task<IntegrationConnection> LoadAsync(NRDbContext db, int id, bool tracked, CancellationToken ct)
    {
        var query = tracked ? db.IntegrationConnections : db.IntegrationConnections.AsNoTracking();
        return await query.FirstOrDefaultAsync(c => c.Id == id, ct)
               ?? throw ConnectorConnectionException.NotFound($"Connection {id} was not found.");
    }

    private static async Task<List<IntegrationConnectionSecret>> SecretRowsAsync(NRDbContext db, int id, bool tracked,
        CancellationToken ct)
    {
        var query = tracked ? db.IntegrationConnectionSecrets : db.IntegrationConnectionSecrets.AsNoTracking();
        return await query.Where(s => s.ConnectionId == id).ToListAsync(ct);
    }

    private static ConnectorTestResultView Refused(string key, string detail) =>
        new(false, [new ConnectorTestStepView("connector", false, key, [], ConnectorDeclaration.Clip(detail, 1000))]);

    /// <summary>Whether each secret is set and, for a vault-backed one, its reference — never a value or its ciphertext.</summary>
    private static ConnectorConnectionView ToView(IntegrationConnection c, IEnumerable<IntegrationConnectionSecret> secrets)
    {
        var settings = ConnectorDeclaration.ParseSettings(c.SettingsJson);
        return new ConnectorConnectionView(c.Id, c.Kind, c.PluginName, c.Name, c.EntityId, c.Enabled, c.SyncIntervalHours,
            settings ?? new Dictionary<string, string>(), settings is not null,
            secrets.Where(s => !string.IsNullOrEmpty(s.EncryptedValue)).OrderBy(s => s.FieldKey, StringComparer.Ordinal)
                .Select(s => new ConnectorSecretState(s.FieldKey, true, SecretReference.StoredReferenceOrNull(s.EncryptedValue)))
                .ToList(),
            c.ConfigVersion, c.NextDueAt, c.LastSyncAt, (int?)c.LastSyncStatus, c.LastSyncError);
    }

    private static ConnectorFieldView FieldView(PluginFieldSpec f) => new(
        f.Key, ConnectorDeclaration.Clip(f.Label, 120), f.Help is null ? null : ConnectorDeclaration.Clip(f.Help, 300),
        Translations(f.LabelTranslations, 120), Translations(f.HelpTranslations, 300), f.Kind.ToString().ToLowerInvariant(),
        f.Required, f.DefaultValue, f.Format.ToString(),
        Math.Clamp(f.MaxLength, 1, f.Kind == PluginFieldKind.Secret ? ConnectorDeclaration.MaxSecretLength
            : ConnectorDeclaration.MaxSettingLength),
        f.Minimum, f.Maximum, f.ReadOnly, f.BindsSecrets);

    private static IReadOnlyDictionary<string, string> Translations(IReadOnlyDictionary<string, string>? texts, int max)
    {
        var bounded = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (culture, text) in texts ?? new Dictionary<string, string>())
        {
            if (bounded.Count == ConnectorDeclaration.MaxTranslations) break;
            if (string.IsNullOrWhiteSpace(culture) || culture.Length > 16 || string.IsNullOrWhiteSpace(text)) continue;
            bounded.TryAdd(ConnectorDeclaration.Clip(culture, 16), ConnectorDeclaration.Clip(text, max));
        }

        return bounded;
    }

    private static string? SafeDisplayName(INetriskIntegrationConnectorPlugin plugin)
    {
        try
        {
            return ConnectorDeclaration.Clip(plugin.DisplayName, 120);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The connector's suggested interval, held to the host's own 1–168 h (D7: the cadence is advisory).</summary>
    private static int DefaultInterval(INetriskIntegrationConnectorPlugin? plugin)
    {
        try
        {
            return Math.Clamp(plugin?.Cadence?.DefaultIntervalHours ?? 24, ConnectorSyncCadence.MinIntervalHours,
                ConnectorSyncCadence.MaxIntervalHours);
        }
        catch (Exception)
        {
            return 24;
        }
    }
}
