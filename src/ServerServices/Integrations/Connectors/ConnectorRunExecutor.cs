using System.Text.Json;
using Contracts.Connectors;
using Contracts.Ui;
using DAL.Entities;
using Microsoft.EntityFrameworkCore;
using ServerServices.Interfaces;
using ServerServices.Services;
using ILogger = Serilog.ILogger;

namespace ServerServices.Integrations.Connectors;

/// <summary>The connection probe behind "Test connection" (S2 §2.6), for the API (T11). Never throws but on cancellation.</summary>
public interface IConnectorTestRunner
{
    /// <summary>The plugin's steps with every value and detail redacted and clipped; a probe that throws is a failed step.</summary>
    Task<ConnectorTestResult> TestAsync(IntegrationConnection connection, INetriskIntegrationConnectorPlugin plugin,
        CancellationToken ct);
}

/// <summary>
/// One connector run (connector spec S2, S4 §4; T9): builds the <see cref="ConnectorContext"/> — declared non-secret
/// settings, secrets through <see cref="ISecretResolver"/>, HTTP through <see cref="IOutboundHttpClient"/> with the kind's
/// response cap, the stored cursors, the clock, the mode, the redacting logger and the sink — runs the plugin, and maps
/// what happened to the host's counts or to a <see cref="ConnectorRunFailedException"/> whose text is redacted. The sink,
/// the secrets and the HTTP seam are invalidated when the plugin returns, so a reference it kept is useless.
/// </summary>
public class ConnectorRunExecutor(
    ILogger logger,
    IDalService dalService,
    ISecretResolver resolver,
    IOutboundHttpClient outbound,
    IFindingIngestionService ingestion,
    IFindingLifecycleService lifecycle,
    IExploitationSignalsSyncService signals,
    ConnectorRunOptions? options = null,
    TimeProvider? time = null) : IConnectorRunExecutor, IConnectorTestRunner
{
    public const string CredentialsRequired = "credentials_required";
    public const string TestFailedKey = "ConnectorTest_Failed";
    public const string CredentialsUnreadableKey = "ConnectorTest_CredentialsUnreadable";

    public const string SettingsUnreadableMessage =
        "The connection's settings are unreadable; save the connection again to repair them.";

    public const string StillRunningMessage =
        "A sink call was still running when the connector returned, so the run's writes are incomplete.";

    public const string NoOutcomeMessage = "The connector returned no outcome.";

    private const int MaxMessageLength = 2000;
    private const int MaxTestSteps = 50;

    private readonly ConnectorRunOptions _options = options ?? new ConnectorRunOptions();
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public static string UnknownKindMessage(string kind) =>
        $"The connector kind '{Trim(kind)}' is not known to this host, so its connections cannot run.";

    public static string UncommittedMessage(int pending) =>
        $"The connector returned with {pending} buffered record(s) it never committed with CommitStepAsync; they were discarded.";

    public async Task<ConnectorRunResult> ExecuteAsync(ConnectorRunRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Mode == ConnectorRunMode.Test)
            throw new ArgumentException("A connection test runs through TestAsync, never as a sync.", nameof(request));

        await using var run = await PrepareAsync(request.Connection, request.Plugin, request.Mode, request.Run,
            request.RunStartedUtc, ct);

        ConnectorRunOutcome? outcome;
        try
        {
            outcome = await request.Plugin.SyncAsync(run.Context, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            run.End();
            run.Sink.Discard();
            throw;
        }
        catch (Exception ex)
        {
            run.End();
            run.Sink.Discard();
            throw run.Failure(Describe(run, ex), Counts(run, null));
        }

        var failure = run.End() ? StillRunningMessage
            : run.Sink.Failure is { } refused ? refused
            : outcome is null ? NoOutcomeMessage
            : run.Sink.Pending > 0 ? UncommittedMessage(run.Sink.Pending)
            : null;

        if (failure is not null)
        {
            run.Sink.Discard();
            throw run.Failure(failure, Counts(run, outcome));
        }

        run.Sink.Summarize(outcome!.Messages);
        return Counts(run, outcome);
    }

    /// <summary>
    /// What the host wrote, counted by the sink. Without an outcome (the run failed) the received counts are the records
    /// the connector handed over, so a failed run's log still says what its committed steps did (plugin repo T22).
    /// </summary>
    private static ConnectorRunResult Counts(PreparedRun run, ConnectorRunOutcome? outcome) => new()
    {
        AssetsReceived = Math.Max(0, outcome?.AssetsReceived ?? run.Sink.AssetsWritten),
        FindingsReceived = Math.Max(0, outcome?.FindingsReceived ?? run.Sink.FindingsWritten),
        Created = run.Sink.HostsCreated + run.Sink.FindingsCreated,
        Updated = run.Sink.HostsUpdated + run.Sink.FindingsUpdated,
        Closed = run.Sink.FindingsClosed,
        Failed = run.Sink.FailedRecords,
        Skipped = run.Sink.Skipped,
        HostsCreated = run.Sink.HostsCreated,
        HostsUpdated = run.Sink.HostsUpdated,
        HostsAssignedByRule = run.Sink.HostsAssignedByRule,
        HostsReassignedByRule = run.Sink.HostsReassignedByRule,
        ScoresWritten = run.Sink.ScoresWritten
    };

    public async Task<ConnectorTestResult> TestAsync(IntegrationConnection connection,
        INetriskIntegrationConnectorPlugin plugin, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(plugin);

        PreparedRun run;
        try
        {
            run = await PrepareAsync(connection, plugin, ConnectorRunMode.Test, null, _time.GetUtcNow().UtcDateTime, ct);
        }
        catch (ConnectorRunFailedException ex)
        {
            return Failed("connection", TestFailedKey, ex.Message);
        }

        await using (run)
        {
            ConnectorTestResult? result;
            try
            {
                result = await plugin.TestAsync(run.Context, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                run.End();
                throw;
            }
            catch (ConnectorSecretMissingException ex)
            {
                run.End();
                return Failed("credentials", CredentialsUnreadableKey, run.Clean(ex.Message));
            }
            catch (Exception ex)
            {
                run.End();
                var detail = run.Clean(Describe(run, ex));
                logger.Warning("Testing connector connection {Connection} ({Kind}) threw: {Message}", connection.Id,
                    connection.Kind, detail);
                return Failed("connector", TestFailedKey, detail);
            }

            run.End();
            var steps = (result?.Steps ?? []).Where(s => s is not null).Take(MaxTestSteps).Select(s => Scrub(run, s)).ToList();

            // A probe that wrote is a defect (S2 §2.1): it is reported, not hidden behind the plugin's own verdict.
            if (run.Sink.Failure is { } refused) steps.Add(Step("connector", TestFailedKey, refused));
            return new ConnectorTestResult { Steps = steps };
        }
    }

    // --- the context -----------------------------------------------------------------------------------------------------

    private async Task<PreparedRun> PrepareAsync(IntegrationConnection connection, INetriskIntegrationConnectorPlugin plugin,
        ConnectorRunMode mode, IntegrationSyncRun? syncRun, DateTime runStartedUtc, CancellationToken ct)
    {
        var profile = ConnectorKindProfiles.Find(connection.Kind)
                      ?? throw new ConnectorRunFailedException(UnknownKindMessage(connection.Kind));
        if (!string.Equals(plugin.ConnectorKind, connection.Kind, StringComparison.Ordinal))
            throw new ConnectorRunFailedException(ConnectorSyncService.WrongKindMessage(Trim(connection.Kind)));

        var stored = await LoadSecretsAsync(connection.Id, ct);

        // A connection test reads every vault secret past the cache: the operator may have just rotated it (T494).
        var fresh = mode == ConnectorRunMode.Test;

        // The redaction set is every secret of the connection, resolved whether or not the plugin asks for it (S2 §4).
        var redactor = new ConnectorRedactor();
        foreach (var (field, value) in stored)
        {
            try
            {
                var resolved = await ConnectorSecrets.ResolveAsync(resolver, value, fresh, ct);
                var handedOut = ConnectorSecrets.Normalize(resolved);

                // Both forms: the stored one may still surface in a message. A blank value redacts nothing but blanks.
                if (!string.IsNullOrEmpty(handedOut))
                {
                    redactor.Add(resolved);
                    redactor.Add(handedOut);
                }

                // Once per run and field, never the value: the only trace of a vault secret written with a newline.
                if (!string.Equals(resolved, handedOut, StringComparison.Ordinal))
                    logger.Warning("Secret field {Field} of connector connection {Connection} had surrounding whitespace, " +
                                   "which was removed before the connector read it; fix the value where it is stored " +
                                   "(a vault secret written with a trailing newline, typically)", field, connection.Id);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.Warning("Secret field {Field} of connector connection {Connection} did not resolve ({Type}); the " +
                               "connector cannot read it either", field, connection.Id, ex.GetType().Name);
            }
        }

        var settings = Settings(connection, plugin, stored.Keys);
        var cursors = Cursors(connection, out var cursorsUnreadable);

        var sink = new ConnectorSink(new ConnectorSinkServices(logger, dalService, ingestion, lifecycle, signals, _time),
            connection, profile, mode, redactor, syncRun, cursors, _options.Limits());
        if (cursorsUnreadable)
            sink.Note("cursors", "The stored cursors were unreadable and were ignored: this run reads from the start.");

        var secrets = new ConnectorSecrets(logger, resolver, stored, redactor, connection.Id, fresh);
        var http = new ConnectorHttpClient(outbound, _options.MaxResponseBytesFor(profile));
        var context = new ConnectorContext
        {
            ConnectionId = connection.Id,
            ConnectionName = connection.Name,
            Settings = settings,
            Secrets = secrets,
            Http = http,
            Cursors = new Dictionary<string, string>(cursors, StringComparer.Ordinal),
            Time = _time,
            RunStartedUtc = runStartedUtc,
            Mode = mode,
            Logger = new RedactingConnectorLogger(logger, redactor, connection.Kind, connection.Id),
            Sink = sink
        };

        return new PreparedRun(context, sink, secrets, http, redactor);
    }

    private async Task<Dictionary<string, string>> LoadSecretsAsync(int connectionId, CancellationToken ct)
    {
        await using var db = dalService.GetContext();
        var rows = await db.IntegrationConnectionSecrets.AsNoTracking()
            .Where(s => s.ConnectionId == connectionId)
            .Select(s => new { s.FieldKey, s.EncryptedValue })
            .ToListAsync(ct);

        var stored = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in rows.Where(r => !string.IsNullOrEmpty(r.EncryptedValue))) stored.TryAdd(row.FieldKey, row.EncryptedValue);
        return stored;
    }

    /// <summary>
    /// The declared, non-secret settings (S6 §3): a key the plugin no longer declares, or now declares <c>Secret</c>, is
    /// ignored; a key that has a secret row is never a setting. Text that is not a JSON object of strings fails the run.
    /// </summary>
    private IReadOnlyDictionary<string, string> Settings(IntegrationConnection connection,
        INetriskIntegrationConnectorPlugin plugin, IEnumerable<string> secretKeys)
    {
        Dictionary<string, string?>? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<Dictionary<string, string?>>(connection.SettingsJson ?? "{}");
        }
        catch (JsonException)
        {
            parsed = null;
        }

        if (parsed is null) throw new ConnectorRunFailedException(SettingsUnreadableMessage);

        var secret = new HashSet<string>(secretKeys, StringComparer.Ordinal);
        HashSet<string>? declared = null;
        try
        {
            foreach (var field in plugin.DescribeConnection() ?? [])
            {
                if (field?.Key is null) continue;
                if (field.Kind == PluginFieldKind.Secret) secret.Add(field.Key);
                else (declared ??= new HashSet<string>(StringComparer.Ordinal)).Add(field.Key);
            }
        }
        catch (Exception ex)
        {
            // An editor that cannot be described does not stop existing connections from syncing (S2 §2.4).
            logger.Warning("Connector {Kind} did not describe its connection ({Type}); stored settings are passed unfiltered",
                connection.Kind, ex.GetType().Name);
            declared = null;
        }

        return parsed
            .Where(kv => kv.Value is not null && !secret.Contains(kv.Key) && (declared is null || declared.Contains(kv.Key)))
            .ToDictionary(kv => kv.Key, kv => kv.Value!, StringComparer.Ordinal);
    }

    /// <summary>Unreadable cursors are ignored (the run starts over, which is safe), never a reason the connection cannot run.</summary>
    private static Dictionary<string, string> Cursors(IntegrationConnection connection, out bool unreadable)
    {
        unreadable = false;
        try
        {
            var parsed = JsonSerializer.Deserialize<Dictionary<string, string?>>(connection.CursorsJson ?? "{}");
            if (parsed is not null)
                return parsed.Where(kv => kv.Value is not null)
                    .ToDictionary(kv => kv.Key, kv => kv.Value!, StringComparer.Ordinal);
        }
        catch (JsonException)
        {
        }

        unreadable = true;
        return new Dictionary<string, string>(StringComparer.Ordinal);
    }

    // --- failure text --------------------------------------------------------------------------------------------------

    /// <summary>
    /// The host's own refusal when there is one (the plugin may have let it propagate or thrown its own after it); a missing
    /// secret as the connector's <c>credentials_required</c>; anything else as its type and message chain, redacted.
    /// </summary>
    private static string Describe(PreparedRun run, Exception ex)
    {
        if (run.Sink.Failure is { } refused) return refused;
        if (ex is ConnectorSecretMissingException missing) return $"{CredentialsRequired}: {missing.Message}";

        var messages = new List<string>();
        for (var current = ex; current is not null && messages.Count < 5; current = current.InnerException)
            messages.Add($"{current.GetType().Name}: {current.Message}");
        return "The connector failed: " + string.Join(" ---> ", messages);
    }

    private static ConnectorTestStep Scrub(PreparedRun run, ConnectorTestStep step) => new()
    {
        StepKey = Token(run, step.StepKey, "step"),
        Passed = step.Passed,
        MessageKey = Token(run, step.MessageKey, TestFailedKey),
        Values = (step.Values ?? []).Take(ConnectorSinkLimits.MaxMessageValues)
            .Select(v => RedactingConnectorLogger.Clip(run.Redactor.Redact(v) ?? string.Empty, ConnectorSinkLimits.MaxMessageValueLength))
            .ToList(),
        Detail = step.Detail is null ? null : RedactingConnectorLogger.Clip(run.Clean(step.Detail), ConnectorSinkLimits.MaxDetailLength)
    };

    private static string Token(PreparedRun run, string? value, string fallback)
    {
        var text = run.Redactor.Redact(value?.Trim());
        return string.IsNullOrEmpty(text) ? fallback : RedactingConnectorLogger.Clip(text, 100);
    }

    private static ConnectorTestResult Failed(string step, string key, string detail) => new() { Steps = [Step(step, key, detail)] };

    private static ConnectorTestStep Step(string step, string key, string detail) =>
        new() { StepKey = step, Passed = false, MessageKey = key, Detail = RedactingConnectorLogger.Clip(detail, ConnectorSinkLimits.MaxDetailLength) };

    private static string Trim(string? kind) => RedactingConnectorLogger.Clip(kind ?? string.Empty, 64);

    /// <summary>One run's context and the parts of it the host invalidates and inspects afterwards.</summary>
    private sealed class PreparedRun(
        ConnectorContext context,
        ConnectorSink sink,
        ConnectorSecrets secrets,
        ConnectorHttpClient http,
        ConnectorRedactor redactor) : IAsyncDisposable
    {
        public ConnectorContext Context { get; } = context;
        public ConnectorSink Sink { get; } = sink;
        public ConnectorRedactor Redactor { get; } = redactor;

        /// <summary>Invalidates the sink, the secrets and the HTTP seam; answers whether a sink call was still in flight.</summary>
        public bool End()
        {
            secrets.Invalidate();
            http.Invalidate();
            return Sink.Invalidate();
        }

        /// <summary>Redacted, then clipped.</summary>
        public string Clean(string? text) =>
            RedactingConnectorLogger.Clip(Redactor.Redact(text) ?? string.Empty, MaxMessageLength);

        public ConnectorRunFailedException Failure(string message, ConnectorRunResult? partial = null) =>
            new(Clean(message), partial);

        public ValueTask DisposeAsync() => Sink.DisposeAsync();
    }
}
