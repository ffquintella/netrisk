using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Contracts.Connectors;
using DAL.Context;
using DAL.Entities;
using ServerServices.Integrations.EntityMappings;
using ServerServices.Interfaces;
using ServerServices.Services;
using ILogger = Serilog.ILogger;

namespace ServerServices.Integrations.Connectors;

/// <summary>The host collaborators a sink writes through.</summary>
public sealed record ConnectorSinkServices(
    ILogger Logger,
    IDalService DalService,
    IFindingIngestionService Ingestion,
    IFindingLifecycleService Lifecycle,
    IExploitationSignalsSyncService Signals,
    TimeProvider Time);

/// <summary>The bounds of connector spec S2 §2.7 the sink enforces. The configurable ones are proposals to tune (O2.7).</summary>
public sealed class ConnectorSinkLimits
{
    public int MaxRecordsPerCall { get; init; } = 5000;
    public int MaxBufferedFindings { get; init; } = 500_000;
    public int MaxStoredWarnings { get; init; } = 1000;
    public int MaxCursorValueBytes { get; init; } = 1024;
    public int MaxCursorTotalBytes { get; init; } = 4096;

    /// <summary>Description, solution, evidence, location and host properties of a finding.</summary>
    public const int MaxTextLength = 65_000;

    /// <summary>Any other string of a record. The ingestion pipeline clips further to its columns.</summary>
    public const int MaxShortLength = 1000;

    public const int MaxListEntries = 512;
    public const int MaxToolFields = 64;
    public const int MaxToolFieldValueLength = 4000;
    public const int MaxTagsPerAsset = 256;
    public const int MaxIdentitiesPerKind = 64;

    /// <summary>A host identity, an asset id and a finding id: the width of the columns they land in.</summary>
    public const int MaxIdentityLength = 255;

    public const int MaxMessageValues = 16;
    public const int MaxMessageValueLength = 500;
    public const int MaxDetailLength = 1000;
    public const int MaxReferenceLength = 255;
    public const int MaxReasonLength = 500;
}

/// <summary>The keys of the warnings the host itself raises about a record (S2 §2.5: a stored message is a key and values).</summary>
public static class ConnectorHostMessages
{
    public const string FieldTruncated = "ConnectorHost_FieldTruncated";
    public const string AssetWithoutId = "ConnectorHost_AssetWithoutId";
    public const string AssetIdTooLong = "ConnectorHost_AssetIdTooLong";
    public const string IdentityDropped = "ConnectorHost_IdentityDropped";
    public const string UnknownScoreKind = "ConnectorHost_UnknownScoreKind";
    public const string ScoreOutOfRange = "ConnectorHost_ScoreOutOfRange";
    public const string UnknownSignalKind = "ConnectorHost_UnknownSignalKind";
    public const string InvalidSignal = "ConnectorHost_InvalidSignal";
    public const string ClosureWithoutId = "ConnectorHost_ClosureWithoutId";
    public const string ClosureFailed = "ConnectorHost_ClosureFailed";
    public const string InvalidMessageKey = "ConnectorHost_InvalidMessageKey";
}

/// <summary>
/// The host side of a connector run (connector spec S2 §2.2, S4 §4): assets applied per call through the built-in matching
/// chain, findings, closures and signals buffered and flushed by <see cref="CommitStepAsync"/> in the built-in order, the
/// cursors saved only after ingestion and closure succeeded and only while <c>config_version</c> is unchanged (S6 §4).
/// Every limit of S2 §2.7 is the host's; every text the plugin hands over is redacted before it is clipped or stored.
/// Calls are sequential: a concurrent call, a data write in Test mode and any call after <see cref="Invalidate"/> throw.
/// </summary>
public sealed partial class ConnectorSink : IConnectorSink, IAsyncDisposable
{
    private static readonly JsonSerializerOptions ValuesJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly ConnectorSinkServices _services;
    private readonly IntegrationConnection _connection;
    private readonly ConnectorKindProfile _profile;
    private readonly ConnectorRunMode _mode;
    private readonly ConnectorRedactor _redactor;
    private readonly IntegrationSyncRun? _run;
    private readonly ConnectorSinkLimits _limits;
    private Dictionary<string, string> _cursors;

    /// <summary>Guards <see cref="_busy"/> and <see cref="_disposeOnExit"/> against the run ending under a call.</summary>
    private readonly object _life = new();

    /// <summary>Cancelled when the run ends, so a call the plugin left running stops at its next await.</summary>
    private readonly CancellationTokenSource _ended = new();

    private bool _busy;
    private bool _disposeOnExit;
    private int _invalid;
    private string? _failure;

    /// <param name="connection">Untracked, read at the run's start: its <c>ConfigVersion</c> guards every cursor commit.</param>
    /// <param name="run">The sync log row's trail; null for a connection test, whose steps go to the debug log.</param>
    /// <param name="cursors">The cursors stored when the run started; a commit merges into them.</param>
    public ConnectorSink(ConnectorSinkServices services, IntegrationConnection connection, ConnectorKindProfile profile,
        ConnectorRunMode mode, ConnectorRedactor redactor, IntegrationSyncRun? run,
        IReadOnlyDictionary<string, string>? cursors = null, ConnectorSinkLimits? limits = null)
    {
        _services = services;
        _connection = connection;
        _profile = profile;
        _mode = mode;
        _redactor = redactor;
        _run = run;
        _limits = limits ?? new ConnectorSinkLimits();
        _cursors = cursors is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(cursors, StringComparer.Ordinal);
    }

    // --- what the run did, counted by the host (S2 §2.6) ---------------------------------------------------------------

    public int AssetsWritten { get; private set; }
    public int FindingsWritten { get; private set; }
    public int HostsCreated { get; private set; }
    public int HostsUpdated { get; private set; }
    public int HostsAssignedByRule { get; private set; }
    public int HostsReassignedByRule { get; private set; }
    public int ScoresWritten { get; private set; }
    public int FindingsCreated { get; private set; }
    public int FindingsUpdated { get; private set; }
    public int FindingsClosed { get; private set; }

    /// <summary>Records the host failed to write (a closure the lifecycle refused); the run is then partial.</summary>
    public int FailedRecords { get; private set; }

    /// <summary>Records dropped with a <c>skipped</c> warning; the run is then partial.</summary>
    public int Skipped { get; private set; }

    public int Warnings { get; private set; }

    /// <summary>The first refusal or failed write of the run, redacted. A run that has one fails, whatever the plugin did next.</summary>
    public string? Failure => Volatile.Read(ref _failure);

    /// <summary>A cursor commit found the connection edited or deleted mid-run (S6 §4).</summary>
    public bool ConfigurationChanged { get; private set; }

    /// <summary>Findings, closures and signals written but never flushed by a <see cref="CommitStepAsync"/>.</summary>
    public int Pending => _findings.Count + _closures.Count + _signalPending.Values.Sum(p => p.Count);

    /// <summary>The cursors as last saved.</summary>
    public IReadOnlyDictionary<string, string> Cursors => _cursors;

    // --- lifetime ------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Ends the sink's life (S2 §2.2): every later call throws, and a call still in flight is cancelled and writes nothing
    /// past its next checkpoint (its cursor write also requires the run's row to be Running). Answers whether one was.
    /// </summary>
    public bool Invalidate()
    {
        bool busy;
        lock (_life)
        {
            Volatile.Write(ref _invalid, 1);
            busy = _busy;
        }

        try
        {
            _ended.Cancel();
        }
        catch (AggregateException ex)
        {
            _services.Logger.Warning("Cancelling a connector sink call left running failed ({Type})", ex.GetType().Name);
        }

        return busy;
    }

    /// <summary>
    /// Drops what is buffered: a failed or cancelled run writes none of it (S2 §2.2 item 4). A call still in flight owns
    /// the buffers, so they are left to it; after the run ended nothing flushes them.
    /// </summary>
    public void Discard()
    {
        lock (_life)
            if (_busy) return;

        _findings.Clear();
        _closures.Clear();
        foreach (var pending in _signalPending.Values) pending.Clear();
    }

    /// <summary>Ends the sink; the asset context is disposed now, or by a call still using it when that call exits.</summary>
    public async ValueTask DisposeAsync()
    {
        Invalidate();

        lock (_life)
        {
            if (_busy)
            {
                _disposeOnExit = true;
                return;
            }
        }

        if (_assetDb is not null) await _assetDb.DisposeAsync();
        _assetDb = null;
    }

    private void Enter(string member, bool dataWrite)
    {
        lock (_life)
        {
            if (Volatile.Read(ref _invalid) == 1) throw new ConnectorSinkInvalidatedException();
            if (_busy)
                throw Fail($"{member} was called while another sink call was still running; await each call before the next.");
            _busy = true;
        }

        if (!dataWrite) return;
        if (_mode == ConnectorRunMode.Test)
        {
            Exit();
            throw Fail($"{member} writes data, which a connection test may not do.");
        }

        // A run that already failed writes nothing more: a plugin that swallowed a refusal must not then move a cursor.
        if (Failure is { } failed)
        {
            Exit();
            throw new ConnectorSinkException(failed);
        }
    }

    private void Exit()
    {
        bool dispose;
        lock (_life)
        {
            _busy = false;
            dispose = _disposeOnExit;
            _disposeOnExit = false;
        }

        if (!dispose) return;
        _assetDb?.Dispose();
        _assetDb = null;
    }

    /// <summary>A checkpoint before each write: once the run has ended, a call left running writes nothing more.</summary>
    private void ThrowIfEnded()
    {
        if (Volatile.Read(ref _invalid) == 1) throw new ConnectorSinkInvalidatedException();
    }

    /// <summary>The caller's token, also cancelled when the run ends.</summary>
    private CancellationTokenSource Live(CancellationToken ct) => CancellationTokenSource.CreateLinkedTokenSource(ct, _ended.Token);

    /// <summary>A cancellation caused by the run ending (not by the caller) reads as what it is: the sink is no longer valid.</summary>
    private bool EndedUnder(CancellationToken ct) => _ended.IsCancellationRequested && !ct.IsCancellationRequested;

    /// <summary>Records the run's failure (the first one wins) and builds the exception the plugin receives.</summary>
    private ConnectorSinkException Fail(string message)
    {
        var text = Redact(message) ?? string.Empty;
        Interlocked.CompareExchange(ref _failure, text, null);
        return new ConnectorSinkException(text);
    }

    /// <summary>
    /// The failure the run reports. A wrapper such as EF's <c>DbUpdateException</c> says only "see the inner exception", so
    /// the innermost message (the database's own: the column, the key, the constraint) is part of it, redacted and clipped
    /// like the outer one. The server log gets the same redacted text plus the stack: the raw exception is never logged,
    /// because its message may carry a secret the redaction exists to keep out.
    /// </summary>
    private ConnectorSinkException Failed(string what, Exception ex)
    {
        var root = ex;
        while (root.InnerException is { } inner) root = inner;

        var message = $"{what} failed ({ex.GetType().Name}): {Clip(Redact(ex.Message), ConnectorSinkLimits.MaxMessageValueLength)}";
        if (!ReferenceEquals(root, ex))
            message += $" Cause ({root.GetType().Name}): {Clip(Redact(root.Message), ConnectorSinkLimits.MaxMessageValueLength)}";

        var failure = Fail(message);
        _services.Logger.Error("Connector sink step failed: {Failure}{NewLine}{Stack}", failure.Message, Environment.NewLine,
            Redact(root.StackTrace) ?? string.Empty);
        return failure;
    }

    private void CheckBatch<T>(IReadOnlyList<T>? batch, string member) where T : class
    {
        if (batch is null) throw Fail($"{member} was called without a list.");
        if (batch.Count > _limits.MaxRecordsPerCall)
            throw Fail($"{member} was handed {batch.Count} records; the limit is {_limits.MaxRecordsPerCall} per call.");
        if (batch.Any(r => r is null)) throw Fail($"{member} was handed a null record.");
    }

    // --- progress and warnings -----------------------------------------------------------------------------------------

    public async Task StepAsync(string step, string messageKey, IReadOnlyList<string>? values = null, int? processed = null,
        string? detail = null, CancellationToken ct = default)
    {
        Enter(nameof(StepAsync), dataWrite: false);
        try
        {
            var line = Message(Key(messageKey), values, detail);
            await TrailAsync(StepName(step), line, processed is >= 0 ? processed : null, ct);
        }
        finally
        {
            Exit();
        }
    }

    public void Warn(string messageKey, IReadOnlyList<string>? values = null, string? recordReference = null,
        bool skipped = false)
    {
        Enter(nameof(Warn), dataWrite: false);
        try
        {
            Warning(Key(messageKey), values, recordReference, skipped);
        }
        finally
        {
            Exit();
        }
    }

    /// <summary>Counts every warning, stores the first <see cref="ConnectorSinkLimits.MaxStoredWarnings"/>.</summary>
    private void Warning(string key, IReadOnlyList<string>? values, string? reference, bool skipped)
    {
        Warnings++;
        if (skipped) Skipped++;
        if (Warnings > _limits.MaxStoredWarnings) return;

        var line = Message(key, values, null);
        if (!string.IsNullOrWhiteSpace(reference))
            line += " @ " + Clip(Redact(reference.Trim()), ConnectorSinkLimits.MaxReferenceLength);
        if (skipped) line += " (record skipped)";
        Note("warning", line);
    }

    /// <summary>The run's closing lines: the warnings that were only counted, then the plugin's own messages.</summary>
    internal void Summarize(IReadOnlyList<ConnectorMessage>? messages)
    {
        if (Warnings > _limits.MaxStoredWarnings)
            Note("warning", $"{Warnings - _limits.MaxStoredWarnings} further warning(s) were counted but not stored.");

        foreach (var message in (messages ?? []).Where(m => m is not null).Take(ConnectorSinkLimits.MaxMessageValues))
        {
            var key = Redact(message.Key?.Trim());
            Note("message", Message(key is not null && KeyPattern().IsMatch(key) ? key : ConnectorHostMessages.InvalidMessageKey,
                message.Values, null));
        }
    }

    internal void Note(string step, string line)
    {
        if (_run is not null) _run.Note(step, line);
        else _services.Logger.Debug("Connector {Kind} connection {Connection} test: {Step}: {Line}", _connection.Kind,
            _connection.Id, step, line);
    }

    private async Task TrailAsync(string step, string line, int? processed, CancellationToken ct)
    {
        // A call left running past the end adds nothing to the trail of a run that is already settled.
        if (Volatile.Read(ref _invalid) == 1) return;
        if (_run is not null) await _run.StepAsync(step, line, processed, ct);
        else _services.Logger.Debug("Connector {Kind} connection {Connection} test: {Step}: {Line}", _connection.Kind,
            _connection.Id, step, line);
    }

    /// <summary>A stored message (S2 §2.5): the key, its values as a JSON array, then the detail; each redacted, then clipped.</summary>
    private string Message(string key, IReadOnlyList<string>? values, string? detail)
    {
        var text = new StringBuilder(key);
        if (values is { Count: > 0 })
        {
            var clean = values.Take(ConnectorSinkLimits.MaxMessageValues)
                .Select(v => Clip(Redact(v), ConnectorSinkLimits.MaxMessageValueLength))
                .ToList();
            text.Append(' ').Append(JsonSerializer.Serialize(clean, ValuesJson));
        }

        if (!string.IsNullOrWhiteSpace(detail))
            text.Append(" — ").Append(Clip(Redact(detail.Trim()), ConnectorSinkLimits.MaxDetailLength));

        return Redact(text.ToString()) ?? string.Empty;
    }

    private string Key(string? messageKey)
    {
        var key = Redact(messageKey?.Trim());
        return key is not null && KeyPattern().IsMatch(key)
            ? key
            : throw Fail("A message key must be 1 to 100 letters, digits, '_', '.' or '-'.");
    }

    private string StepName(string? step)
    {
        var name = Redact(step?.Trim());
        return name is not null && StepPattern().IsMatch(name)
            ? name
            : throw Fail("A step name must be 1 to 64 letters, digits, '_', '.' or '-'.");
    }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_.\-]{0,99}$")]
    private static partial Regex KeyPattern();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_.\-]{0,63}$")]
    private static partial Regex StepPattern();

    // --- helpers -------------------------------------------------------------------------------------------------------

    private string? Redact(string? text) => _redactor.Redact(text);

    private DateTime Now() => _services.Time.GetUtcNow().UtcDateTime;

    private static string Clip(string? text, int max)
    {
        text ??= string.Empty;
        return text.Length <= max ? text : text[..(max - 1)] + "…";
    }

    private static string Invariant(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static DateTime Utc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
    };
}
