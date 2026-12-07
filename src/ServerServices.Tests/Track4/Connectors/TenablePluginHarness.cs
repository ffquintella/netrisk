using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DAL.Context;
using DAL.Entities;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Model.Integrations;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using ServerServices.Integrations;
using ServerServices.Integrations.Connectors;
using ServerServices.Integrations.Tenable;
using ServerServices.Interfaces;
using ServerServices.Services;
using ServerServices.Tests.Track4.Tenable;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Track4.Connectors;

/// <summary>The real <c>TenablePlugin.dll</c>, staged by ServerServices.Tests.csproj from its own repository (plugin T22).</summary>
internal static class TenablePluginArtifact
{
    public const string PluginName = "TenablePlugin";
    public const string StagedDirectory = "PluginFixtures.Tenable";

    public static string Staged => Path.Combine(AppContext.BaseDirectory, StagedDirectory, PluginName + ".dll");

    /// <summary>Skips, never passes, when the artifact is missing: these tests prove nothing without the real plugin.</summary>
    public static void RequireStaged() =>
        Assert.SkipUnless(File.Exists(Staged),
            $"The real {PluginName}.dll is not staged in {StagedDirectory}: run `make build` in " +
            "netrisk-plugin-tenable-integration (or build ServerServices.Tests with -p:BuildTenablePlugin=true), then rebuild.");

    /// <summary>Copies the plugin and its deps.json into the host's plugins root, as `make install` does.</summary>
    public static void Install()
    {
        var destination = Path.Combine(PluginsService.PluginsRoot, "Integrations");
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(Path.GetDirectoryName(Staged)!))
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
    }
}

/// <summary>The real clock, with timers that fire at once: the plugin's retry and poll waits are recorded, never slept.</summary>
internal sealed class InstantTime : TimeProvider
{
    public ConcurrentQueue<TimeSpan> Waits { get; } = new();

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        if (dueTime != Timeout.InfiniteTimeSpan) Waits.Enqueue(dueTime);
        // Fired just after CreateTimer returns, so Task.Delay has its timer before it completes.
        var timer = new Timer(_ => callback(state), null, TimeSpan.FromMilliseconds(1), Timeout.InfiniteTimeSpan);
        return new Fired(timer);
    }

    private sealed class Fired(Timer timer) : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => true;
        public void Dispose() => timer.Dispose();
        public ValueTask DisposeAsync() => timer.DisposeAsync();
    }
}

/// <summary>
/// A Tenable that answers by method and exact path, records every request, and enforces each request's
/// <c>MaxResponseBytes</c> the way <c>OutboundHttpClient</c> does (status 0, <c>ResponseTooLarge</c>).
/// </summary>
internal sealed class ScriptedTenable : IOutboundHttpClient
{
    private readonly Dictionary<string, Queue<OutboundHttpResponse>> _answers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, OutboundHttpResponse> _last = new(StringComparer.Ordinal);

    public List<OutboundHttpRequest> Requests { get; } = [];

    /// <summary>Runs before each request is answered (a mid-run edit of the connection, say).</summary>
    public Func<OutboundHttpRequest, Task>? OnRequest { get; set; }

    /// <summary>Answers an unscripted path; 404 so a missing script fails loudly.</summary>
    public OutboundHttpResponse Default { get; set; } = new() { StatusCode = 404, Body = """{"error":"unscripted"}""" };

    public void Reset()
    {
        _answers.Clear();
        _last.Clear();
        Requests.Clear();
        OnRequest = null;
    }

    /// <summary>The answers of <paramref name="method"/> <paramref name="path"/> in order; the last one repeats.</summary>
    public ScriptedTenable On(string method, string path, params OutboundHttpResponse[] answers)
    {
        _answers[method + " " + path] = new Queue<OutboundHttpResponse>(answers);
        return this;
    }

    public ScriptedTenable Json(string method, string path, string body, int status = 200) =>
        On(method, path, new OutboundHttpResponse { StatusCode = status, Body = body });

    /// <summary>The probe's three reads, all answering 200.</summary>
    public ScriptedTenable Probe() =>
        Json("GET", "/session", "{}").Json("GET", "/vulns/export/status", """{"exports":[]}""")
            .Json("GET", "/assets/export/status", """{"exports":[]}""");

    /// <summary>A finished asset export (v2) of the given chunks, numbered from 1.</summary>
    public ScriptedTenable Assets(string uuid, params string[] chunks) => Export("/assets/v2/export", "/assets/export", uuid, chunks);

    /// <summary>A finished vulnerability export of the given chunks, numbered from 1.</summary>
    public ScriptedTenable Vulns(string uuid, params string[] chunks) => Export("/vulns/export", "/vulns/export", uuid, chunks);

    private ScriptedTenable Export(string start, string root, string uuid, string[] chunks)
    {
        Json("POST", start, TenableFixtures.Started(uuid));
        Json("GET", $"{root}/{uuid}/status", TenableFixtures.Status("FINISHED", Enumerable.Range(1, chunks.Length).ToArray()));
        for (var i = 0; i < chunks.Length; i++) Json("GET", $"{root}/{uuid}/chunks/{i + 1}", chunks[i]);
        return this;
    }

    public IEnumerable<OutboundHttpRequest> To(string method, string path) =>
        Requests.Where(r => r.Method == method && new Uri(r.Url).AbsolutePath == path);

    public async Task<OutboundHttpResponse> SendAsync(OutboundHttpRequest request, CancellationToken ct = default)
    {
        lock (Requests) Requests.Add(request);
        if (OnRequest is { } hook) await hook(request);

        var key = request.Method + " " + new Uri(request.Url).AbsolutePath;
        OutboundHttpResponse answer;
        lock (_answers)
        {
            if (_answers.TryGetValue(key, out var queue) && queue.Count > 0) _last[key] = answer = queue.Dequeue();
            else answer = _last.TryGetValue(key, out var last) ? last : Default;
        }

        if (answer.Body is { } body && Encoding.UTF8.GetByteCount(body) > request.MaxResponseBytes)
            return new OutboundHttpResponse
            {
                StatusCode = 0, ResponseTooLarge = true,
                TransportError = $"The response exceeded the {request.MaxResponseBytes} byte limit for this request."
            };

        return answer;
    }

    public Task<OutboundDownloadResponse> DownloadToFileAsync(OutboundDownloadRequest request, CancellationToken ct = default) =>
        throw new InvalidOperationException("Tenable never downloads a file.");

    public static OutboundHttpResponse Status(int status, string? body = null, string? retryAfter = null)
    {
        var response = new OutboundHttpResponse { StatusCode = status, Body = body };
        if (retryAfter is not null) response.Headers["retry-after"] = retryAfter;
        return response;
    }
}

/// <summary>
/// One isolated host for one engine: its own in-memory database and services, a scripted Tenable, a capturing logger.
/// The parity tests build two from the same seed and run the built-in connector in one and the real plugin in the other.
/// </summary>
internal sealed class TenableWorld : InMemoryServiceTestBase
{
    public const string ConnectionName = "Tenable FGV";
    public const int Acme = 7, Law = 8, Medicine = 9;

    public TenableWorld()
    {
        Logger = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(new Capture(Events)).CreateLogger();
        Arrange(ctx =>
        {
            foreach (var id in new[] { Acme, Law, Medicine })
                ctx.Entities.Add(new DAL.Entities.Entity
                {
                    Id = id, DefinitionName = "organizationUnit", DefinitionVersion = "1", Status = "active"
                });

            // Each world starts as an install on the built-in engine, as schema version 126 left one that had built-in
            // connections: since T428 a switch nobody set is the plugin's. PluginAsync moves it on from there.
            ctx.Settings.Add(new DAL.Entities.Setting
            {
                Name = SettingsConnectorEngineSwitch.Key(ConnectorIntegrationKinds.TenableVm),
                Value = ConnectorEngineRules.Text(ConnectorEngine.Builtin)
            });
        });
    }

    public ScriptedTenable Http { get; } = new();
    public InstantTime Time { get; } = new();
    public List<string> Events { get; } = [];
    public ILogger Logger { get; }

    /// <summary>The built-in engine's own back-off waits (its delay is a delegate, not a clock).</summary>
    public ConcurrentQueue<TimeSpan> BuiltInWaits { get; } = new();

    public T Service<T>() where T : notnull => GetService<T>();
    public void Arrange(Action<AuditableContext> seed) => Seed(seed);
    public AuditableContext Db() => OpenContext();

    // --- the built-in engine ---------------------------------------------------------------------------------------------

    public TenableService BuiltIn()
    {
        var dal = GetService<IDalService>();
        var client = new TenableClient(Logger, Http)
        {
            DelayAsync = (wait, _) =>
            {
                BuiltInWaits.Enqueue(wait);
                return Task.CompletedTask;
            }
        };
        return new TenableService(Logger, dal, GetService<ISecretProtector>(), GetService<ISecretResolver>(), client,
            GetService<IFindingIngestionService>(), GetService<IFindingLifecycleService>(), Tracker(),
            GetService<IExploitationSignalsSyncService>(), new SettingsConnectorEngineSwitch(dal));
    }

    public static TenableConnectionUpsert BuiltInUpsert(bool acr = true, bool aes = true) =>
        new(ConnectionName, TenableProduct.VulnerabilityManagement, null, Acme, true, 24, true, true, acr, aes, 1, 90, false,
            false, TenableFixtures.AccessKey, TenableFixtures.SecretKey, null, null, false, false);

    // --- the generic engine with the real plugin --------------------------------------------------------------------------

    public sealed record PluginEngine(
        IPluginsService Plugins,
        ConnectorConnectionService Connections,
        ConnectorSyncService Sync,
        ConnectorRunExecutor Executor);

    /// <summary>
    /// Loads the staged plugin off disk through the real <see cref="PluginsService"/>, enables it, moves the
    /// <c>tenable-vm</c> switch builtin → paused → plugin, and wires the real connection service, engine and executor.
    /// </summary>
    public async Task<PluginEngine> PluginAsync(ConnectorRunOptions? options = null)
    {
        var dal = GetService<IDalService>();
        var plugins = GetService<IPluginsService>();
        await plugins.LoadPluginsAsync();
        await plugins.SetPluginEnabledStatusAsync(TenablePluginArtifact.PluginName, true);

        var engineSwitch = new SettingsConnectorEngineSwitch(dal);
        await engineSwitch.TransitionAsync(ConnectorIntegrationKinds.TenableVm, ConnectorEngine.Builtin, ConnectorEngine.Paused);
        await engineSwitch.TransitionAsync(ConnectorIntegrationKinds.TenableVm, ConnectorEngine.Paused, ConnectorEngine.Plugin);

        var executor = new ConnectorRunExecutor(Logger, dal, GetService<ISecretResolver>(), Http,
            GetService<IFindingIngestionService>(), GetService<IFindingLifecycleService>(),
            GetService<IExploitationSignalsSyncService>(), options, Time);
        var connections = new ConnectorConnectionService(Logger, dal, plugins, engineSwitch, GetService<ISecretProtector>(),
            GetService<ISecretResolver>(), executor);
        var sync = new ConnectorSyncService(Logger, dal, Tracker(), plugins, engineSwitch, executor);
        return new PluginEngine(plugins, connections, sync, executor);
    }

    /// <summary>The built-in connection's options as the plugin's settings (what adoption writes, S6).</summary>
    public static ConnectorConnectionUpsert PluginUpsert(bool acr = true, bool aes = true,
        string access = TenableFixtures.AccessKey, string secret = TenableFixtures.SecretKey) => new()
    {
        Kind = ConnectorIntegrationKinds.TenableVm, Name = ConnectionName, EntityId = Acme, Enabled = true,
        SyncIntervalHours = 24,
        Settings = new Dictionary<string, string?>
        {
            ["sync_assets"] = "true", ["sync_findings"] = "true", ["min_severity"] = "1", ["initial_window_days"] = "90",
            ["collect_acr"] = acr ? "true" : "false", ["collect_aes"] = aes ? "true" : "false",
            ["include_unlicensed"] = "false"
        },
        Secrets = new Dictionary<string, ConnectorSecretInput>
        {
            ["access_key"] = new() { Value = access },
            ["secret_key"] = new() { Value = secret }
        }
    };

    private IntegrationSyncTracker Tracker() =>
        new(Logger, GetService<IDalService>(), GetService<IIntegrationSyncNotifier>());

    /// <summary>Every event as rendered, with its properties and exception, so a key anywhere in it is found.</summary>
    private sealed class Capture(List<string> events) : ILogEventSink
    {
        public void Emit(LogEvent logEvent)
        {
            lock (events)
                events.Add(logEvent.RenderMessage() + " " + string.Join(" ", logEvent.Properties.Values) + " " + logEvent.Exception);
        }
    }
}

/// <summary>
/// Row-by-row, column-by-column comparison of two databases. Every mapped column of the entity is compared (from the EF
/// model, so a column added later is compared too); only values the two runs' clocks produce may differ, by minutes.
/// </summary>
internal static partial class ParityDiff
{
    public static readonly TimeSpan ClockTolerance = TimeSpan.FromMinutes(5);

    public static Dictionary<string, Dictionary<string, object?>> Rows<T>(AuditableContext db, IEnumerable<T> rows,
        Func<T, string> key, params string[] ignore) where T : class
    {
        var columns = db.Model.FindEntityType(typeof(T))!.GetProperties()
            .Where(p => p.PropertyInfo is not null && !ignore.Contains(p.Name))
            .ToList();
        var result = new Dictionary<string, Dictionary<string, object?>>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            var name = key(row);
            var unique = name;
            for (var n = 2; result.ContainsKey(unique); n++) unique = $"{name}#{n}";
            result[unique] = columns.ToDictionary(c => c.Name, c => c.PropertyInfo!.GetValue(row));
        }

        return result;
    }

    /// <summary>Fails with every undocumented difference and every documented one that no longer occurs, in full.</summary>
    public static void AssertOnlyDocumented(IEnumerable<string> documented, List<string> actual)
    {
        var expected = documented.ToList();
        var unexpected = actual.Except(expected).ToList();
        var gone = expected.Except(actual).ToList();
        Assert.True(unexpected.Count == 0 && gone.Count == 0,
            "Undocumented differences:\n  " + string.Join("\n  ", unexpected) +
            "\nDocumented differences that no longer occur:\n  " + string.Join("\n  ", gone));
    }

    private static readonly string[] HostOwnRows =
        [nameof(TenableConnection), nameof(IntegrationConnection), nameof(IntegrationConnectionSecret), nameof(Setting)];

    /// <summary>Every row of every table a Tenable run writes, then the run's log row and the connection's last-sync columns.</summary>
    public static List<string> Worlds(TenableWorld builtIn, TenableWorld plugin)
    {
        using var a = builtIn.Db();
        using var b = plugin.Db();
        var lines = new List<string>();

        void Table<T>(string name, Func<Microsoft.EntityFrameworkCore.DbContext, IQueryable<T>> rows, Func<T, string> key,
            params string[] ignore) where T : class =>
            lines.AddRange(ParityDiff.Compare(name, ParityDiff.Rows(a, rows(a).AsNoTracking().ToList(), key, ignore),
                ParityDiff.Rows(b, rows(b).AsNoTracking().ToList(), key, ignore)));

        Table("hosts", db => db.Set<Host>(), h => h.Id.ToString(CultureInfo.InvariantCulture));
        Table("host_external_ids", db => db.Set<HostExternalId>(), x => $"{x.Provider}|{x.ExternalId}");
        Table("hosts_services", db => db.Set<DAL.Entities.HostsService>(), s => s.Id.ToString(CultureInfo.InvariantCulture));
        Table("vulnerabilities", db => db.Set<Vulnerability>(), v => v.ToolUniqueId ?? "#" + v.Id);
        Table("scan_imports", db => db.Set<ScanImport>(), s => s.Id.ToString(CultureInfo.InvariantCulture));
        Table("finding_status_histories", db => db.Set<FindingStatusHistory>(), h => h.Id.ToString(CultureInfo.InvariantCulture));
        Table("vendor_scores", db => db.Set<VendorScore>(), s => s.Id.ToString(CultureInfo.InvariantCulture));
        Table("epss_scores", db => db.Set<EpssScore>(), e => $"{e.CveId}|{e.Source}");
        Table("audit_logs", db => db.Set<AuditLog>().Where(l => !HostOwnRows.Contains(l.EntityType)).OrderBy(l => l.Id),
            l => $"{l.EntityType}#{l.EntityId}.{l.Field}", nameof(AuditLog.Id), nameof(AuditLog.OccurredAt),
            nameof(AuditLog.CorrelationId));

        // The legacy row-change audit, minus the same connection rows and the sync log (compared as a table below). Keyed
        // by the row it audits: the order of rows saved in one batch is the change tracker's, not data.
        // A column only the clock moved is taken out of each audit first (WithoutClockOnlyColumns): whether a
        // second-resolution stamp such as EpssScore.AsOf changed between two runs depends on whether they straddled a second.
        Table("audits", db => db.Set<Audit>().Where(l => !HostOwnRows.Contains(l.TableName) && l.TableName != nameof(IntegrationSyncLog))
            .OrderBy(l => l.Id).AsNoTracking().AsEnumerable().Select(WithoutClockOnlyColumns).AsQueryable(),
            l => $"{l.TableName}.{l.Type}{l.PrimaryKey}", nameof(Audit.Id), nameof(Audit.DateTime));

        // The trail and summary are text by design (keys vs English, documented); every other column of the row must agree.
        Table("integration_sync_logs", db => db.Set<IntegrationSyncLog>(), l => l.Id.ToString(CultureInfo.InvariantCulture),
            nameof(IntegrationSyncLog.Summary), nameof(IntegrationSyncLog.ProgressLog));

        // Any other table: a write the column diff above does not cover still shows up as a different row count.
        Type[] compared =
        [
            typeof(Host), typeof(HostExternalId), typeof(DAL.Entities.HostsService), typeof(Vulnerability), typeof(ScanImport),
            typeof(FindingStatusHistory), typeof(VendorScore), typeof(EpssScore), typeof(AuditLog), typeof(Audit), typeof(IntegrationSyncLog),
            typeof(TenableConnection), typeof(IntegrationConnection), typeof(IntegrationConnectionSecret), typeof(Setting)
        ];
        foreach (var type in a.Model.GetEntityTypes().Where(t => !t.IsOwned() && !t.HasSharedClrType && t.FindPrimaryKey() is not null)
                     .Select(t => t.ClrType).Distinct().Except(compared))
        {
            var (x, y) = (CountOf(a, type), CountOf(b, type));
            if (x != y) lines.Add($"rows[{type.Name}]: built-in={x} plugin={y}");
        }

        var builtInConnection = a.TenableConnections.AsNoTracking().Single();
        var pluginConnection = b.IntegrationConnections.AsNoTracking().Single();
        if (builtInConnection.LastSyncStatus != pluginConnection.LastSyncStatus)
            lines.Add($"connection.LastSyncStatus: built-in={builtInConnection.LastSyncStatus} plugin={pluginConnection.LastSyncStatus}");
        if (builtInConnection.LastSyncError != pluginConnection.LastSyncError)
            lines.Add($"connection.LastSyncError: built-in={builtInConnection.LastSyncError} plugin={pluginConnection.LastSyncError}");

        return lines.Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// The audit without the columns whose old and new values are both readings of the run's clock. Such a column is in the
    /// audit only when the two readings differ, which for a stamp truncated to the second is a matter of timing: a run that
    /// crosses a second boundary lists it and one that does not leaves it out, with the same data either way. A column
    /// whose value moved from or to anything that is not a clock reading is kept.
    /// </summary>
    public static Audit WithoutClockOnlyColumns(Audit audit)
    {
        if (audit.OldValues is null || audit.NewValues is null) return audit;

        System.Text.Json.Nodes.JsonObject? before, after;
        System.Text.Json.Nodes.JsonArray? columns;
        try
        {
            before = System.Text.Json.Nodes.JsonNode.Parse(audit.OldValues) as System.Text.Json.Nodes.JsonObject;
            after = System.Text.Json.Nodes.JsonNode.Parse(audit.NewValues) as System.Text.Json.Nodes.JsonObject;
            columns = System.Text.Json.Nodes.JsonNode.Parse(audit.AffectedColumns) as System.Text.Json.Nodes.JsonArray;
        }
        catch (System.Text.Json.JsonException)
        {
            return audit;
        }

        if (before is null || after is null || columns is null) return audit;

        static bool IsClock(System.Text.Json.Nodes.JsonNode? node) =>
            node is System.Text.Json.Nodes.JsonValue value && value.TryGetValue<string>(out var text) &&
            Clocked(text) == "<clock>";

        var clockOnly = before.Select(p => p.Key)
            .Where(name => after.ContainsKey(name) && IsClock(before[name]) && IsClock(after[name]))
            .ToList();
        if (clockOnly.Count == 0) return audit;

        foreach (var name in clockOnly)
        {
            before.Remove(name);
            after.Remove(name);
        }

        var kept = new System.Text.Json.Nodes.JsonArray(columns
            .Where(c => c is null || !clockOnly.Contains(c.ToString()))
            .Select(c => c?.DeepClone()).ToArray());

        return new Audit
        {
            Id = audit.Id, UserId = audit.UserId, Type = audit.Type, TableName = audit.TableName, DateTime = audit.DateTime,
            OldValues = before.ToJsonString(), NewValues = after.ToJsonString(), AffectedColumns = kept.ToJsonString(),
            PrimaryKey = audit.PrimaryKey
        };
    }

    private static readonly System.Reflection.MethodInfo SetOf = typeof(DbContext).GetMethods()
        .Single(m => m.Name == nameof(DbContext.Set) && m.IsGenericMethodDefinition && m.GetParameters().Length == 0);

    /// <summary>The rows of <paramref name="type"/>; -1 when the in-memory provider cannot query it (a view, say).</summary>
    private static int CountOf(DbContext db, Type type)
    {
        try
        {
            return ((IQueryable<object>)SetOf.MakeGenericMethod(type).Invoke(db, null)!).Count();
        }
        catch (Exception)
        {
            return -1;
        }
    }

    /// <summary>One line per row present on one side only, and per column whose values differ.</summary>
    public static IEnumerable<string> Compare(string table, Dictionary<string, Dictionary<string, object?>> builtIn,
        Dictionary<string, Dictionary<string, object?>> plugin)
    {
        foreach (var key in builtIn.Keys.Union(plugin.Keys).Order(StringComparer.Ordinal))
        {
            if (!plugin.TryGetValue(key, out var p))
            {
                yield return $"{table}[{key}]: only in the built-in run";
                continue;
            }

            if (!builtIn.TryGetValue(key, out var b))
            {
                yield return $"{table}[{key}]: only in the plugin run";
                continue;
            }

            foreach (var column in b.Keys.Order(StringComparer.Ordinal))
                if (!Same(b[column], p[column]))
                    yield return b[column] is string x && p[column] is string y
                        ? $"{table}[{key}].{column}: built-in={Around(x, y)} plugin={Around(y, x)}"
                        : $"{table}[{key}].{column}: built-in={Show(b[column])} plugin={Show(p[column])}";
        }
    }

    public static bool Same(object? a, object? b) => (a, b) switch
    {
        (DateTime x, DateTime y) => (x - y).Duration() <= ClockTolerance,
        (string x, string y) => Clocked(x) == Clocked(y),
        _ => Equals(a, b)
    };

    /// <summary>A text with the run's clock readings (an audit snapshot's dates, a file name's minute) replaced.</summary>
    private static string Clocked(string text)
    {
        var now = DateTime.UtcNow;

        // A stamp without a zone may be local (DateTime.Now) or UTC written unspecified: either reading may be the clock.
        bool Near(string value, DateTimeStyles assume) =>
            DateTime.TryParse(value, CultureInfo.InvariantCulture, assume | DateTimeStyles.AdjustToUniversal, out var at) &&
            (at - now).Duration() <= ClockTolerance;

        return MinuteStamp().Replace(IsoInstant().Replace(text, m =>
            Near(m.Value, DateTimeStyles.AssumeLocal) || Near(m.Value, DateTimeStyles.AssumeUniversal) ? "<clock>" : m.Value),
            "<minute>");
    }

    public static string Show(object? value) => value switch
    {
        null => "null",
        DateTime d => d.ToString("O"),
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        string s => "\"" + (s.Length > 120 ? s[..120] + "…" : s) + "\"",
        _ => value.ToString() ?? "null"
    };

    /// <summary>The text around the first character where two strings part, so a long value's difference is visible.</summary>
    private static string Around(string text, string other)
    {
        var at = 0;
        while (at < text.Length && at < other.Length && text[at] == other[at]) at++;
        var start = Math.Max(0, at - 40);
        return "\"…" + text[start..Math.Min(text.Length, at + 60)] + "…\"";
    }

    /// <summary>The <c>yyyy-MM-dd HH:mm</c> a scan import's file name and its history justification carry.</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"\d{4}-\d{2}-\d{2} \d{2}:\d{2}")]
    private static partial System.Text.RegularExpressions.Regex MinuteStamp();

    [System.Text.RegularExpressions.GeneratedRegex(@"\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d+)?(Z|[+-]\d{2}:\d{2})?")]
    private static partial System.Text.RegularExpressions.Regex IsoInstant();
}
