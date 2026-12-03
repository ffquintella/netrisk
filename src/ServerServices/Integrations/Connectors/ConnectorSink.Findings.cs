using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Contracts.Connectors;
using Contracts.Importers;
using DAL.Entities;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using ServerServices.Importers;
using ServerServices.Interfaces;
using Tools.ExploitationSignals;

namespace ServerServices.Integrations.Connectors;

public sealed partial class ConnectorSink
{
    public const string ConfigurationChangedMessage =
        "The connection's settings or secrets changed while the run was in progress, so its cursor was not saved; " +
        "the next run repeats the step under the new configuration.";

    public const string RunEndedMessage =
        "The run had already been settled when this step committed (it ended, or was reaped as abandoned), so its " +
        "cursor was not saved; the next run repeats the step.";

    private sealed record BufferedFinding(NormalizedFinding Finding, string? AssetExternalId);

    private readonly List<BufferedFinding> _findings = [];
    private readonly List<(string ToolUniqueId, string? Reason)> _closures = [];
    private readonly Dictionary<string, Dictionary<string, double>> _signalMax = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _signalPending = new(StringComparer.OrdinalIgnoreCase);
    private bool _scopeDeclared, _findingsWritten;
    private DateTime? _scanDate;

    public void DeclareFindingsScope(bool isFullScan, DateTime? scanDate = null)
    {
        Enter(nameof(DeclareFindingsScope), dataWrite: true);
        try
        {
            if (isFullScan)
                throw Fail("A full-scan findings scope is refused by connector contract 1: connections of one kind share an " +
                           "import source, so a full scan on one would close the findings of the others.");
            if (_scopeDeclared || _findingsWritten)
                throw Fail("DeclareFindingsScope must be called once, before the first WriteFindingsAsync.");

            _scopeDeclared = true;
            _scanDate = scanDate is { } date ? Utc(date) : null;
        }
        finally
        {
            Exit();
        }
    }

    /// <summary>Buffered for the step (D5: one scan import per run); bounded by the run's buffer cap before anything is ingested.</summary>
    public Task WriteFindingsAsync(IReadOnlyList<ConnectorFinding> findings, CancellationToken ct = default)
    {
        Enter(nameof(WriteFindingsAsync), dataWrite: true);
        try
        {
            CheckBatch(findings, nameof(WriteFindingsAsync));
            if (findings.Any(f => f.Finding is null)) throw Fail("WriteFindingsAsync was handed a record without a finding.");
            if (_findings.Count + findings.Count > _limits.MaxBufferedFindings) throw Fail(BufferFull("findings"));

            _findingsWritten = true;
            foreach (var record in findings)
            {
                var assetId = Redact(record.AssetExternalId?.Trim());
                _findings.Add(new BufferedFinding(Copy(record.Finding),
                    string.IsNullOrEmpty(assetId) || assetId.Length > ConnectorSinkLimits.MaxIdentityLength ? null : assetId));
            }

            FindingsWritten += findings.Count;
            return Task.CompletedTask;
        }
        finally
        {
            Exit();
        }
    }

    /// <summary>Buffered; closed through the lifecycle at the commit, never through ingestion.</summary>
    public Task CloseFindingsAsync(IReadOnlyList<ConnectorFixedFinding> fixedFindings, CancellationToken ct = default)
    {
        Enter(nameof(CloseFindingsAsync), dataWrite: true);
        try
        {
            CheckBatch(fixedFindings, nameof(CloseFindingsAsync));
            if (_closures.Count + fixedFindings.Count > _limits.MaxBufferedFindings) throw Fail(BufferFull("closures"));

            foreach (var record in fixedFindings)
            {
                var id = Redact(record.ToolUniqueId?.Trim());
                if (string.IsNullOrEmpty(id) || id.Length > ConnectorSinkLimits.MaxIdentityLength)
                {
                    Warning(ConnectorHostMessages.ClosureWithoutId, null, id, skipped: true);
                    continue;
                }

                var reason = Redact(record.Reason?.Trim());
                _closures.Add((id, string.IsNullOrEmpty(reason) ? null : Clip(reason, ConnectorSinkLimits.MaxReasonLength)));
            }

            return Task.CompletedTask;
        }
        finally
        {
            Exit();
        }
    }

    /// <summary>
    /// Buffered as the maximum per CVE across the whole run (S2 §2.2). A bad signal is a skipped warning, never a throw;
    /// only the contract's own refusals (mode, concurrency, a closed sink, the per-call limit) throw here.
    /// </summary>
    public Task WriteSignalsAsync(IReadOnlyList<ExploitSignal> signals, CancellationToken ct = default)
    {
        Enter(nameof(WriteSignalsAsync), dataWrite: true);
        try
        {
            CheckBatch(signals, nameof(WriteSignalsAsync));
            foreach (var signal in signals)
            {
                var kind = string.IsNullOrWhiteSpace(signal.Kind) ? ExploitSignalKinds.Epss : signal.Kind.Trim();
                if (!_profile.Signals.ContainsKey(kind))
                {
                    Warning(ConnectorHostMessages.UnknownSignalKind, [Clip(Redact(kind), 64)], signal.Cve, skipped: true);
                    continue;
                }

                // Every v1 signal kind is a probability.
                var cve = CveIds.Normalize(signal.Cve);
                if (cve is null || !double.IsFinite(signal.Value) || signal.Value is < 0 or > 1)
                {
                    Warning(ConnectorHostMessages.InvalidSignal, [kind], Clip(signal.Cve, 64), skipped: true);
                    continue;
                }

                if (!_signalMax.TryGetValue(kind, out var max)) _signalMax[kind] = max = new Dictionary<string, double>(StringComparer.Ordinal);
                if (max.TryGetValue(cve, out var seen) && seen >= signal.Value) continue;

                max[cve] = signal.Value;
                if (!_signalPending.TryGetValue(kind, out var pending)) _signalPending[kind] = pending = new HashSet<string>(StringComparer.Ordinal);
                pending.Add(cve);
            }

            return Task.CompletedTask;
        }
        finally
        {
            Exit();
        }
    }

    /// <summary>
    /// The step-commit protocol (S2 §2.2): ingest, then close, then record the signals; then, only if ingestion and closure
    /// succeeded, save the cursors with a write guarded by the run's <c>config_version</c> (S6 §4).
    /// </summary>
    public async Task CommitStepAsync(string step, IReadOnlyDictionary<string, string>? cursors = null,
        CancellationToken ct = default)
    {
        Enter(nameof(CommitStepAsync), dataWrite: true);
        using var live = Live(ct);
        try
        {
            var name = StepName(step);
            var merged = MergeCursors(cursors);

            // A checkpoint before each stage that writes: a commit the plugin left running past the end stops there.
            if (_findings.Count > 0)
            {
                ThrowIfEnded();
                await IngestAsync(name, live.Token);
            }

            if (_closures.Count > 0)
            {
                ThrowIfEnded();
                await CloseAsync(name, live.Token);
            }

            await RecordSignalsAsync(live.Token);

            if (merged is not null)
            {
                ThrowIfEnded();
                await SaveCursorsAsync(name, merged, live.Token);
            }
        }
        catch (OperationCanceledException) when (EndedUnder(ct))
        {
            throw new ConnectorSinkInvalidatedException();
        }
        catch (Exception ex) when (ex is not ConnectorSinkException and not ConnectorSinkInvalidatedException
                                       and not OperationCanceledException)
        {
            throw Failed("Committing the step", ex);
        }
        finally
        {
            Exit();
        }
    }

    private string BufferFull(string what) =>
        $"The run buffered more than {_limits.MaxBufferedFindings} {what} in one step, the host's limit " +
        "(Connectors:MaxBufferedFindings); nothing of the step was ingested and its cursor did not move. Raise the " +
        "connection's minimum severity or shorten its window.";

    // --- the flush -----------------------------------------------------------------------------------------------------

    private async Task IngestAsync(string step, CancellationToken ct)
    {
        var batch = _findings.ToList();
        ScanImport import;
        try
        {
            await BindToKnownHostsAsync(batch, ct);

            var scanDate = _scanDate ?? Now();
            var parsed = new ImportResult { DetectedTool = _profile.ImportSource, IsFullScan = false, ScanDate = scanDate };
            parsed.Findings.AddRange(batch.Select(WithIdentity));

            import = await _services.Ingestion.IngestAsync(parsed, new ImportIngestionRequest
            {
                Importer = _profile.ImportSource,
                FileName = $"{_profile.Label} {_connection.Name} {scanDate:yyyy-MM-dd HH:mm}",
                EntityId = _connection.EntityId
            }, Throttled(step, ct), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw Failed($"Ingesting the findings of step '{step}'", ex);
        }

        _findings.Clear();
        FindingsCreated += import.NewCount;
        FindingsUpdated += import.UpdatedCount;
        await TrailAsync(step, $"{import.NewCount} finding(s) created, {import.UpdatedCount} updated.", batch.Count, ct);
    }

    /// <summary>
    /// The built-in connector's order of evidence (M58, T281): the host the asset step linked in <c>host_external_ids</c>
    /// lends the finding its address and names, and the asset id rides along so the pipeline matches it before any address.
    /// </summary>
    private async Task BindToKnownHostsAsync(List<BufferedFinding> batch, CancellationToken ct)
    {
        var ids = batch.Select(b => b.AssetExternalId).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (ids.Count == 0) return;

        var provider = _profile.IdentityProvider;
        var hosts = new Dictionary<string, (string? Ip, string? Name, string? Fqdn)>(StringComparer.OrdinalIgnoreCase);
        await using (var db = _services.DalService.GetContext())
        {
            foreach (var slice in ids.Chunk(500))
            {
                var rows = await (from x in db.HostExternalIds.AsNoTracking()
                        where x.Provider == provider && slice.Contains(x.ExternalId)
                        join h in db.Hosts.AsNoTracking() on x.HostId equals h.Id
                        select new { x.ExternalId, h.Ip, h.HostName, h.Fqdn })
                    .ToListAsync(ct);
                foreach (var row in rows) hosts[row.ExternalId] = (row.Ip, row.HostName, row.Fqdn);
            }
        }

        foreach (var (finding, assetId) in batch)
        {
            if (assetId is null || !hosts.TryGetValue(assetId, out var host) || finding.Host is null) continue;
            if (host.Ip is null && host.Name is null && host.Fqdn is null) continue;
            finding.Host.Ip = host.Ip;
            finding.Host.HostName = host.Name ?? finding.Host.HostName;
            finding.Host.Fqdn = host.Fqdn ?? finding.Host.Fqdn;
        }
    }

    private NormalizedFinding WithIdentity(BufferedFinding buffered)
    {
        if (buffered.AssetExternalId is { } id && buffered.Finding.Host is { IsEmpty: false } host)
            buffered.Finding.Host = IdentifiedHost.From(host, _profile.IdentityProvider, id);
        return buffered.Finding;
    }

    /// <summary>
    /// Through the lifecycle (S40 §9.4), never ingestion: a finding already mitigated, suppressed or closed is left alone,
    /// and one NetRisk never imported has nothing to close. One that the lifecycle refuses counts as failed and the step
    /// goes on, as the built-in connector does; a failure to read the targets fails the step.
    /// </summary>
    private async Task CloseAsync(string step, CancellationToken ct)
    {
        var reasons = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (id, reason) in _closures) reasons.TryAdd(id, reason);

        var targets = new List<(int Id, FindingStatus Status, string ToolUniqueId)>();
        try
        {
            await using var db = _services.DalService.GetContext();
            foreach (var slice in reasons.Keys.Chunk(500))
                targets.AddRange((await db.Vulnerabilities.AsNoTracking()
                        .Where(v => v.ImportSource == _profile.ImportSource && v.ToolUniqueId != null &&
                                    slice.Contains(v.ToolUniqueId))
                        .Select(v => new { v.Id, v.LifecycleStatus, v.ToolUniqueId })
                        .ToListAsync(ct))
                    .Select(v => (v.Id, v.LifecycleStatus, v.ToolUniqueId!)));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw Failed($"Reading the findings to close in step '{step}'", ex);
        }

        var closed = 0;
        foreach (var (id, status, toolUniqueId) in targets)
        {
            if (status == FindingStatus.Mitigated || status.IsSuppressed() || !status.IsOpen()) continue;
            ThrowIfEnded();
            try
            {
                var reason = reasons.GetValueOrDefault(toolUniqueId) ?? _profile.DefaultCloseReason;
                await _services.Lifecycle.TransitionAsync(id, FindingStatus.Mitigated, null, FindingStatusChangeSource.Job, reason);
                closed++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                FailedRecords++;
                Warning(ConnectorHostMessages.ClosureFailed, [Invariant(id), ex.GetType().Name], toolUniqueId, skipped: false);
            }
        }

        _closures.Clear();
        FindingsClosed += closed;
        await TrailAsync(step, $"{closed} finding(s) closed as fixed.", reasons.Count, ct);
    }

    /// <summary>A failure here is logged and holds nothing back (S2 §2.2 item 3), as the built-in EPSS step.</summary>
    private async Task RecordSignalsAsync(CancellationToken ct)
    {
        foreach (var (kind, pending) in _signalPending)
        {
            if (pending.Count == 0) continue;
            ThrowIfEnded();

            var max = _signalMax[kind];
            var values = pending.ToDictionary(cve => cve, cve => max[cve], StringComparer.Ordinal);
            pending.Clear();

            try
            {
                var changed = await _profile.Signals[kind](_services.Signals, values, Now(), ct);
                await TrailAsync(kind, $"{kind} recorded for {values.Count} CVE(s); {changed} finding(s) re-projected.", null, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _services.Logger.Error(
                    "Recording the {SignalKind} signals of connector connection {Connection} failed ({Type}); the step went on",
                    kind, _connection.Id, ex.GetType().Name);
                Note(kind, $"Recording the {kind} signals failed ({ex.GetType().Name}); the step was not held back.");
            }
        }
    }

    private Func<ImportProgress, Task> Throttled(string step, CancellationToken ct)
    {
        var lastPercent = -1;
        return progress =>
        {
            var percent = progress.Percent ?? -1;
            if (percent == lastPercent) return Task.CompletedTask;
            lastPercent = percent;
            return TrailAsync(step,
                $"Persisting findings: {percent}% — {progress.Created} created, {progress.Updated} updated, {progress.Skipped} skipped.",
                progress.Processed, ct);
        };
    }

    // --- cursors -------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The stored cursors with <paramref name="cursors"/> merged in, or null when none was given. A cursor is refused, not
    /// redacted, when it carries a secret (it is stored), and refused when it breaks the byte bounds of S6 §4 (the total
    /// is the stored JSON text).
    /// </summary>
    private Dictionary<string, string>? MergeCursors(IReadOnlyDictionary<string, string>? cursors)
    {
        if (cursors is null || cursors.Count == 0) return null;

        var merged = new Dictionary<string, string>(_cursors, StringComparer.Ordinal);
        foreach (var (key, value) in cursors)
        {
            if (key is null || _redactor.ContainsSecret(key) || !CursorKeyPattern().IsMatch(key))
                throw Fail("A cursor key must be 1 to 64 letters, digits, '_', '.' or '-', and never a secret.");
            if (value is null) throw Fail($"The cursor '{key}' has no value.");
            if (_redactor.ContainsSecret(value))
                throw Fail($"The cursor '{key}' contains a secret of the connection and was refused.");

            var bytes = Encoding.UTF8.GetByteCount(value);
            if (bytes > _limits.MaxCursorValueBytes)
                throw Fail($"The cursor '{key}' is {bytes} bytes; the limit is {_limits.MaxCursorValueBytes} bytes per cursor.");
            merged[key] = value;
        }

        var total = Encoding.UTF8.GetByteCount(SerializeCursors(merged));
        if (total > _limits.MaxCursorTotalBytes)
            throw Fail($"The cursors would take {total} bytes; the limit is {_limits.MaxCursorTotalBytes} bytes in total.");
        return merged;
    }

    /// <summary>Keys sorted ordinally, so equal cursors are equal text.</summary>
    public static string SerializeCursors(IReadOnlyDictionary<string, string> cursors) =>
        JsonSerializer.Serialize(new SortedDictionary<string, string>(cursors.ToDictionary(), StringComparer.Ordinal));

    /// <summary>
    /// <c>UPDATE … SET cursors = … WHERE id = ? AND config_version = ? AND</c> the run's log row is still Running (S6 §4).
    /// No row means the connection was edited or deleted mid-run, or the run was already settled (ended, or reaped as
    /// abandoned): nothing is saved, nothing is retried, and the run fails with that cause. The run condition is in the
    /// same statement, so no cursor lands on a run the engine has settled, whatever the in-process checks saw.
    /// </summary>
    private async Task SaveCursorsAsync(string step, Dictionary<string, string> merged, CancellationToken ct)
    {
        var json = SerializeCursors(merged);
        var id = _connection.Id;
        var version = _connection.ConfigVersion;
        var logId = _run?.LogId;
        int rows;

        await using (var db = _services.DalService.GetContext())
        {
            if (db.Database.IsRelational())
            {
                var target = db.IntegrationConnections.Where(c => c.Id == id && c.ConfigVersion == version);
                if (logId is { } log)
                    target = target.Where(_ => db.IntegrationSyncLogs.Any(l => l.Id == log &&
                                                                           l.Status == IntegrationSyncStatus.Running));
                rows = await target.ExecuteUpdateAsync(s => s.SetProperty(c => c.CursorsJson, json), ct);
            }
            else
            {
                var row = await db.IntegrationConnections.FirstOrDefaultAsync(c => c.Id == id && c.ConfigVersion == version, ct);
                var open = logId is not { } log || await db.IntegrationSyncLogs.AnyAsync(
                    l => l.Id == log && l.Status == IntegrationSyncStatus.Running, ct);
                rows = row is null || !open ? 0 : 1;
                if (rows == 1)
                {
                    row!.CursorsJson = json;
                    await db.SaveChangesAsync(ct);
                }
            }

            if (rows == 0 && logId is { } settled &&
                !await db.IntegrationSyncLogs.AnyAsync(l => l.Id == settled && l.Status == IntegrationSyncStatus.Running, ct))
            {
                Interlocked.CompareExchange(ref _failure, RunEndedMessage, null);
                Note(step, "The cursor was not saved: " + RunEndedMessage);
                throw new ConnectorSinkException(RunEndedMessage);
            }
        }

        if (rows == 0)
        {
            ConfigurationChanged = true;
            Interlocked.CompareExchange(ref _failure, ConfigurationChangedMessage, null);
            Note(step, "The cursor was not saved: " + ConfigurationChangedMessage);
            throw new ConnectorConfigurationChangedException(ConfigurationChangedMessage);
        }

        _cursors = merged;
    }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_.\-]{0,63}$")]
    private static partial Regex CursorKeyPattern();

    // --- the copy the buffer keeps ---------------------------------------------------------------------------------------

    /// <summary>
    /// The finding the host buffers: a copy, so the plugin cannot change it after the call, with the host's import source,
    /// a plain host (an identity is the host's to attach), every string redacted and bounded (S2 §2.7).
    /// </summary>
    private NormalizedFinding Copy(NormalizedFinding s)
    {
        var reference = Clip(Redact(s.ToolUniqueId ?? s.RuleId ?? s.Title), ConnectorSinkLimits.MaxReferenceLength);
        string? Short(string field, string? value) => Bounded(field, value, ConnectorSinkLimits.MaxShortLength, reference);
        string? Long(string field, string? value) => Bounded(field, value, ConnectorSinkLimits.MaxTextLength, reference);

        return new NormalizedFinding
        {
            Tool = _profile.ImportSource,
            ToolVersion = Short("toolVersion", s.ToolVersion),
            ToolUniqueId = Short("toolUniqueId", s.ToolUniqueId),
            RuleId = Short("ruleId", s.RuleId),
            Title = Short("title", s.Title) ?? string.Empty,
            Description = Long("description", s.Description),
            Solution = Long("solution", s.Solution),
            Severity = Enum.IsDefined(s.Severity) ? s.Severity : NormalizedSeverity.None,
            RawSeverity = Short("rawSeverity", s.RawSeverity),
            Cves = List("cves", s.Cves, reference),
            Cwes = List("cwes", s.Cwes, reference),
            CvssVector = Short("cvssVector", s.CvssVector),
            CvssBaseScore = Finite(s.CvssBaseScore),
            Cvss3Vector = Short("cvss3Vector", s.Cvss3Vector),
            Cvss3BaseScore = Finite(s.Cvss3BaseScore),
            Cvss3TemporalScore = Finite(s.Cvss3TemporalScore),
            Cvss3ImpactScore = Finite(s.Cvss3ImpactScore),
            Host = s.Host is null ? null : new NormalizedHost
            {
                Ip = Short("host.ip", s.Host.Ip),
                HostName = Short("host.hostName", s.Host.HostName),
                Fqdn = Short("host.fqdn", s.Host.Fqdn),
                MacAddress = Short("host.macAddress", s.Host.MacAddress),
                OperatingSystem = Short("host.operatingSystem", s.Host.OperatingSystem),
                Properties = Long("host.properties", s.Host.Properties),
                ServiceName = Short("host.serviceName", s.Host.ServiceName),
                Port = Short("host.port", s.Host.Port),
                Protocol = Short("host.protocol", s.Host.Protocol)
            },
            Location = Long("location", s.Location),
            Component = Short("component", s.Component),
            ComponentVersion = Short("componentVersion", s.ComponentVersion),
            FixedInVersion = Short("fixedInVersion", s.FixedInVersion),
            FirstSeen = s.FirstSeen,
            LastSeen = s.LastSeen,
            VulnerabilityPublicationDate = s.VulnerabilityPublicationDate,
            PatchPublicationDate = s.PatchPublicationDate,
            ExploitAvailable = s.ExploitAvailable,
            ExploitCodeMaturity = Short("exploitCodeMaturity", s.ExploitCodeMaturity),
            ExploitabilityEasy = Short("exploitabilityEasy", s.ExploitabilityEasy),
            ExploitedByScanner = s.ExploitedByScanner,
            ThreatIntensity = Short("threatIntensity", s.ThreatIntensity),
            ThreatRecency = Short("threatRecency", s.ThreatRecency),
            ThreatSources = Short("threatSources", s.ThreatSources),
            VprScore = Finite(s.VprScore),
            References = List("references", s.References, reference),
            Evidence = Long("evidence", s.Evidence),
            RawStatus = Short("rawStatus", s.RawStatus),
            ToolFields = Fields(s.ToolFields, reference)
        };
    }

    private List<string> List(string field, List<string>? values, string reference)
    {
        var result = new List<string>();
        foreach (var value in values ?? [])
        {
            if (result.Count >= ConnectorSinkLimits.MaxListEntries)
            {
                Warning(ConnectorHostMessages.FieldTruncated, [field, Invariant(ConnectorSinkLimits.MaxListEntries)], reference,
                    skipped: false);
                break;
            }

            if (Bounded(field, value, ConnectorSinkLimits.MaxShortLength, reference) is { } text) result.Add(text);
        }

        return result;
    }

    private Dictionary<string, string> Fields(Dictionary<string, string>? fields, string reference)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in fields ?? [])
        {
            if (result.Count >= ConnectorSinkLimits.MaxToolFields)
            {
                Warning(ConnectorHostMessages.FieldTruncated, ["toolFields", Invariant(ConnectorSinkLimits.MaxToolFields)],
                    reference, skipped: false);
                break;
            }

            var name = Bounded("toolFields.key", key, 128, reference);
            if (string.IsNullOrEmpty(name) || value is null) continue;
            result[name] = Bounded($"toolFields.{name}", value, ConnectorSinkLimits.MaxToolFieldValueLength, reference)!;
        }

        return result;
    }

    private static double? Finite(double? value) => value is { } v && double.IsFinite(v) ? v : null;
}
