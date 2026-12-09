using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.EntityFrameworkCore;
using ServerServices.Integrations.Connectors;
using ServerServices.Integrations.Tenable;
using ServerServices.Interfaces;
using ServerServices.Tests.Secrets;
using ServerServices.Tests.Track4.Tenable;
using Xunit;

namespace ServerServices.Tests.Track4.Connectors;

/// <summary>
/// Plugin repo T22: the host paths only fakes had exercised, run end to end with the real <c>TenablePlugin.dll</c> loaded
/// off disk through <see cref="PluginsService"/> — the Test-mode probe, a failing step, a connection edited mid-run, a
/// credential in an error the plugin throws, retried 429/5xx answers, and a response over the kind's cap — each compared
/// with the built-in connector where the built-in has the same path.
/// </summary>
[Collection(PluginDirectoryCollection.Name)]
[TestSubject(typeof(ConnectorRunExecutor))]
public class TenablePluginEndToEndTest : IDisposable
{
    private static readonly string Header =
        $"accessKey={TenableFixtures.AccessKey}; secretKey={TenableFixtures.SecretKey};";

    private readonly TenableWorld _builtIn = new();
    private readonly TenableWorld _plugin = new();

    public TenablePluginEndToEndTest() => PluginDirectoryCollection.Clear();

    public void Dispose()
    {
        PluginDirectoryCollection.Clear();
        GC.SuppressFinalize(this);
    }

    private async Task<(TenableService BuiltIn, int A, TenableWorld.PluginEngine Engine, int B)> BothAsync(
        ConnectorRunOptions? options = null)
    {
        TenablePluginArtifact.RequireStaged();
        TenablePluginArtifact.Install();
        var builtIn = _builtIn.BuiltIn();
        var engine = await _plugin.PluginAsync(options);
        var a = (await builtIn.CreateConnectionAsync(TenableWorld.BuiltInUpsert())).Id;
        var b = (await engine.Connections.CreateConnectionAsync(TenableWorld.PluginUpsert())).Id;
        return (builtIn, a, engine, b);
    }

    private static IntegrationSyncLog LastLog(TenableWorld world)
    {
        using var db = world.Db();
        return db.IntegrationSyncLogs.AsNoTracking().OrderByDescending(l => l.Id).First();
    }

    private static IntegrationConnection Connection(TenableWorld world)
    {
        using var db = world.Db();
        return db.IntegrationConnections.AsNoTracking().Single();
    }

    private static Dictionary<string, string> Cursors(TenableWorld world) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(Connection(world).CursorsJson)!;

    // --- Test mode ---------------------------------------------------------------------------------------------------------

    public static TheoryData<string> Probes() => new() { "passes", "unauthenticated", "no-vulns-privilege" };

    private static void ScriptProbe(ScriptedTenable http, string scenario)
    {
        http.Probe();
        if (scenario == "unauthenticated")
            http.Json("GET", "/session", $$"""{"error":"bad header {{Header}}"}""", 401);
        if (scenario == "no-vulns-privilege")
            http.Json("GET", "/vulns/export/status", """{"error":"Forbidden"}""", 403);
    }

    [Theory]
    [MemberData(nameof(Probes))]
    public async Task TestTheProbeRunsTheRealPluginInTestModeWritesNothingAndAgreesWithTheBuiltIn(string scenario)
    {
        var (builtIn, a, engine, b) = await BothAsync();
        ScriptProbe(_builtIn.Http, scenario);
        ScriptProbe(_plugin.Http, scenario);

        var expected = await builtIn.TestConnectionAsync(a);
        var actual = await engine.Connections.TestConnectionAsync(b);

        Assert.Equal(expected.Success, actual.Success);
        Assert.Equal(expected.Steps.Select(s => (s.StepKey, s.Passed, s.Detail)), actual.Steps.Select(s => (s.StepKey, s.Passed, s.Detail)));
        // A built-in step that had a key keeps it; a passing one that had none now carries one (documented, T14).
        foreach (var (was, now) in expected.Steps.Zip(actual.Steps))
            if (was.MessageKey is null)
                Assert.True(was.Passed && now.MessageKey!.StartsWith("TenableTest_"), now.MessageKey);
            else
                Assert.Equal(was.MessageKey, now.MessageKey);

        // The plugin's string table passed the host's bounds (T28), so every step reads as text, never as its key.
        var kind = Assert.Single(await engine.Connections.GetKindsAsync(), k => k.Kind == ConnectorIntegrationKinds.TenableVm);
        Assert.Null(kind.StringsProblem);
        Assert.All(actual.Steps, s => Assert.False(string.IsNullOrEmpty(s.Text) || s.Text == s.MessageKey, s.Text));

        Assert.Equal(_builtIn.Http.Requests.Select(r => (r.Method, r.Url, r.Headers["X-ApiKeys"])),
            _plugin.Http.Requests.Select(r => (r.Method, r.Url, r.Headers["X-ApiKeys"])));
        Assert.All(_plugin.Http.Requests, r => Assert.Equal("GET", r.Method));
        Assert.DoesNotContain(actual.Steps, s => TenableFixtures.Leaks(s.Detail) || TenableFixtures.Leaks(s.Text));

        await using var db = _plugin.Db();
        Assert.Empty(db.Hosts);
        Assert.Empty(db.IntegrationSyncLogs);
        Assert.Equal("{}", db.IntegrationConnections.Single().CursorsJson);
    }

    /// <summary>
    /// T494: a key whose stored value carries surrounding whitespace — a vault secret written with a trailing newline, which
    /// no operator sees and a curl with the copied key does not send — reaches Tenable exactly as typed keys do. Before the
    /// fix the newline went into <c>X-ApiKeys</c>, where HttpClient sends it raw (a CR/LF splits the header), and Tenable
    /// answered 401 to keys it accepts. Seeded as ciphertext because the typed path refuses such a value at save; the host
    /// trims after <see cref="ISecretResolver"/>, so a vault reference takes the same path.
    /// </summary>
    [Fact]
    public async Task TestAKeyWithSurroundingWhitespaceReachesTenableTrimmedAndTheProbePasses()
    {
        TenablePluginArtifact.RequireStaged();
        TenablePluginArtifact.Install();
        var engine = await _plugin.PluginAsync();
        var id = (await engine.Connections.CreateConnectionAsync(TenableWorld.PluginUpsert())).Id;
        var protector = _plugin.Service<ISecretProtector>();
        _plugin.Arrange(ctx =>
        {
            ctx.IntegrationConnectionSecrets.Single(s => s.FieldKey == "access_key").EncryptedValue =
                protector.Protect(" " + TenableFixtures.AccessKey + "\r\n")!;
            ctx.IntegrationConnectionSecrets.Single(s => s.FieldKey == "secret_key").EncryptedValue =
                protector.Protect(TenableFixtures.SecretKey + "\n")!;
        });
        _plugin.Http.Probe();

        var result = await engine.Connections.TestConnectionAsync(id);

        Assert.NotEmpty(_plugin.Http.Requests);
        Assert.All(_plugin.Http.Requests, r => Assert.Equal(Header, r.Headers["X-ApiKeys"]));
        Assert.True(result.Success, string.Join(" | ", result.Steps.Select(s => $"{s.StepKey}: {s.Detail}")));
        // The operator can find out why without the value: the field is named, the key is not.
        Assert.Contains(_plugin.Events, e => e.Contains("surrounding whitespace") && e.Contains("access_key"));
        Assert.Contains(_plugin.Events, e => e.Contains("surrounding whitespace") && e.Contains("secret_key"));
        Assert.DoesNotContain(_plugin.Events, TenableFixtures.Leaks);
    }

    // --- a failing step ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestAFailingStepKeepsItsCursorDiscardsItsBufferAndAgreesWithTheBuiltIn()
    {
        var (builtIn, a, engine, b) = await BothAsync();
        foreach (var http in new[] { _builtIn.Http, _plugin.Http })
            http.Assets("assets-1", TenableFixtures.Chunk(TenableFixtures.Asset("a-1"), TenableFixtures.Asset("a-2", host: "db-02", ip: "10.0.0.6")))
                .Vulns("vulns-1", TenableFixtures.Chunk(TenableFixtures.Vuln("f-1", assetUuid: "a-1")), "[]")
                .Json("GET", "/vulns/export/vulns-1/chunks/2", """{"error":"gone"}""", 404);

        await builtIn.QueueSyncAsync(a);
        await builtIn.RunPendingAsync(DateTime.UtcNow);
        await engine.Connections.QueueSyncAsync(b);
        await engine.Sync.RunPendingAsync(DateTime.UtcNow);

        // The only difference is the stored error: the generic engine names the exception type first (S2 §2.7).
        var was = LastLog(_builtIn).ErrorMessage!;
        var now = LastLog(_plugin).ErrorMessage!;
        Assert.Equal("The connector failed: TenableRequestException: " + was, now);
        Assert.Equal("Reading vulnerabilities chunk 2 failed: Tenable does not know this resource (404). gone", was);
        Assert.All(ParityDiff.Worlds(_builtIn, _plugin), line =>
            Assert.True(line.StartsWith("integration_sync_logs[1].ErrorMessage:") || line.StartsWith("connection.LastSyncError:"), line));

        // The asset step committed; the findings step's chunk 1 was buffered and discarded with it.
        await using var db = _plugin.Db();
        Assert.Equal(2, db.Hosts.Count());
        Assert.Empty(db.Vulnerabilities);
        Assert.Equal(["assets_cursor"], Cursors(_plugin).Keys);
        Assert.Equal(IntegrationSyncStatus.Failed, LastLog(_plugin).Status);
        await using var builtInDb = _builtIn.Db();
        Assert.Null(builtInDb.TenableConnections.Single().FindingsCursor);
    }

    // --- a connection edited while it runs (S6 §4) -------------------------------------------------------------------------

    [Fact]
    public async Task TestAConnectionEditedMidRunKeepsItsCursorAndTheNextRunRepeatsTheStepUnderTheNewSettings()
    {
        TenablePluginArtifact.RequireStaged();
        TenablePluginArtifact.Install();
        var engine = await _plugin.PluginAsync();
        var id = (await engine.Connections.CreateConnectionAsync(TenableWorld.PluginUpsert())).Id;
        void Script() => _plugin.Http
            .Assets("assets-1", TenableFixtures.Chunk(TenableFixtures.Asset("a-1")))
            .Vulns("vulns-1", TenableFixtures.Chunk(TenableFixtures.Vuln("f-1", assetUuid: "a-1"),
                TenableFixtures.Vuln("f-2", assetUuid: "a-1", cves: "\"CVE-2024-0002\"")));
        Script();

        // An operator raises the minimum severity while the findings export is being requested.
        var edited = false;
        _plugin.Http.OnRequest = async request =>
        {
            if (edited || request.Method != "POST" || !request.Url.EndsWith("/vulns/export")) return;
            edited = true;
            var upsert = TenableWorld.PluginUpsert();
            upsert.Settings!["min_severity"] = "2";
            upsert.Secrets = null;
            await engine.Connections.UpdateConnectionAsync(id, upsert);
        };

        await engine.Connections.QueueSyncAsync(id);
        await engine.Sync.RunPendingAsync(DateTime.UtcNow);

        var failed = LastLog(_plugin);
        Assert.Equal((IntegrationSyncStatus.Failed, ConnectorSink.ConfigurationChangedMessage), (failed.Status, failed.ErrorMessage));
        Assert.Equal(2, Connection(_plugin).ConfigVersion);
        Assert.Equal(["assets_cursor"], Cursors(_plugin).Keys);
        await using (var db = _plugin.Db())
            Assert.Equal(2, db.Vulnerabilities.Count()); // ingested before the guarded cursor write; the repeat dedups them

        _plugin.Http.Reset();
        Script();
        await engine.Connections.QueueSyncAsync(id);
        await engine.Sync.RunPendingAsync(DateTime.UtcNow);

        var repeated = LastLog(_plugin);
        Assert.Equal((IntegrationSyncStatus.Succeeded, 0, 3), (repeated.Status, repeated.CreatedCount, repeated.UpdatedCount));
        Assert.Equal(["assets_cursor", "findings_cursor"], Cursors(_plugin).Keys.Order(StringComparer.Ordinal));
        var body = JsonDocument.Parse(_plugin.Http.To("POST", "/vulns/export").Single().Body!).RootElement;
        Assert.Equal("medium", body.GetProperty("filters").GetProperty("severity")[0].GetString());
    }

    // --- redaction of what the plugin throws (S5 SEC-1, SEC-9) ---------------------------------------------------------------

    private const string Access = "AK+7f3c/9e1d=2b4a&x";
    private const string Secret = "SK&0a2b\"4c6d/é9+z";

    /// <summary>Encodings the plugin's own redaction (raw values only) lets through, so only the host can remove them.</summary>
    public static TheoryData<string, int, string?, string?, string> Leaky() => new()
    {
        { "url-encoded key", 400, Error("refused accessKey%3D" + Uri.EscapeDataString(Access)), null, "accessKey%3D[redacted]" },
        { "base64 key", 400, Error("bad credential " + Convert.ToBase64String(Encoding.UTF8.GetBytes(Secret))), null,
            "bad credential [redacted]" },
        { "json-escaped key in a transport error", 0, null, "TLS failure near " + JsonEncodedText.Encode(Secret).Value,
            "TLS failure near [redacted]" },
        { "the raw header", 401, Error($"bad header accessKey={Access}; secretKey={Secret};"), null, "bad header [redacted]" }
    };

    private static string Error(string text) => JsonSerializer.Serialize(new { error = text });

    [Theory]
    [MemberData(nameof(Leaky))]
    public async Task TestACredentialInAnErrorThePluginThrowsIsRedactedByTheHostEverywhere(string form, int status,
        string? body, string? transport, string redacted)
    {
        TenablePluginArtifact.RequireStaged();
        TenablePluginArtifact.Install();
        var engine = await _plugin.PluginAsync();
        var id = (await engine.Connections.CreateConnectionAsync(TenableWorld.PluginUpsert(access: Access, secret: Secret))).Id;
        _plugin.Http.On("POST", "/assets/v2/export", new OutboundHttpResponse { StatusCode = status, Body = body, TransportError = transport });

        await engine.Connections.QueueSyncAsync(id);
        await engine.Sync.RunPendingAsync(DateTime.UtcNow);

        var log = LastLog(_plugin);
        var connection = Connection(_plugin);
        Assert.Equal(IntegrationSyncStatus.Failed, log.Status);
        Assert.Contains(redacted, log.ErrorMessage);
        Assert.Equal($"accessKey={Access}; secretKey={Secret};", _plugin.Http.Requests[0].Headers["X-ApiKeys"]);

        var forms = ConnectorRedactor.FormsOf(Access).Concat(ConnectorRedactor.FormsOf(Secret)).Distinct().ToList();
        bool Leaks(string? text) => text is not null && forms.Any(f => text.Contains(f, StringComparison.Ordinal));
        Assert.False(Leaks(log.ErrorMessage) || Leaks(log.Summary) || Leaks(log.ProgressLog), $"sync log ({form})");
        Assert.False(Leaks(connection.LastSyncError) || Leaks(connection.SettingsJson) || Leaks(connection.CursorsJson),
            $"connection ({form})");
        Assert.False(_plugin.Events.Any(Leaks), $"log event ({form})");
    }

    // --- retries ----------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestRetriedAnswersHonourRetryAfterCappedAtFiveMinutesInBothEngines()
    {
        var (builtIn, _, engine, _) = await BothAsync();
        foreach (var http in new[] { _builtIn.Http, _plugin.Http })
            http.Assets("assets-1", TenableFixtures.Chunk(TenableFixtures.Asset("a-1")))
                .Vulns("vulns-1", TenableFixtures.Chunk(TenableFixtures.Vuln("f-1", assetUuid: "a-1")))
                .On("POST", "/vulns/export", ScriptedTenable.Status(429, retryAfter: "7"), ScriptedTenable.Status(503),
                    ScriptedTenable.Status(429, retryAfter: "600"),
                    new OutboundHttpResponse { StatusCode = 200, Body = TenableFixtures.Started("vulns-1") });

        // Scheduled runs this time: a new connection is due at once on both engines.
        await builtIn.RunPendingAsync(DateTime.UtcNow);
        await engine.Sync.RunPendingAsync(DateTime.UtcNow);

        TimeSpan[] waits = [TimeSpan.FromSeconds(7), TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(5)];
        Assert.Equal(waits, _builtIn.BuiltInWaits);
        Assert.Equal(waits, _plugin.Time.Waits);
        Assert.Equal(4, _plugin.Http.To("POST", "/vulns/export").Count());
        Assert.Equal((IntegrationSyncStatus.Succeeded, IntegrationSyncStatus.Succeeded), (LastLog(_builtIn).Status, LastLog(_plugin).Status));
        ParityDiff.AssertOnlyDocumented([], ParityDiff.Worlds(_builtIn, _plugin));
    }

    // --- documented differences, each shown on its own --------------------------------------------------------------------------

    [Fact]
    public async Task TestATagOverItsColumnIsTruncatedWithAWarningWhereTheBuiltInDroppedIt()
    {
        var (builtIn, a, engine, b) = await BothAsync();
        var value = new string('x', 300);
        foreach (var http in new[] { _builtIn.Http, _plugin.Http })
            http.Assets("assets-1", TenableFixtures.Chunk(TenableFixtures.Asset("a-1", tags: TenableFixtures.Tag("BU", value))))
                .Vulns("vulns-1", "[]");

        await builtIn.QueueSyncAsync(a);
        await builtIn.RunPendingAsync(DateTime.UtcNow);
        await engine.Connections.QueueSyncAsync(b);
        await engine.Sync.RunPendingAsync(DateTime.UtcNow);

        // S2 §2.7 bounds a tag by truncation with a warning that skips nothing; the built-in normaliser dropped it.
        var tagsColumn = $"host_external_ids[{TenableService.ProviderName}|a-1].Tags:";
        var lines = ParityDiff.Worlds(_builtIn, _plugin);
        Assert.Contains(lines, l => l.StartsWith(tagsColumn));
        Assert.All(lines, l => Assert.True(l.StartsWith(tagsColumn) || l.StartsWith("audits[HostExternalId.Create"), l));
        await using var db = _plugin.Db();
        var tags = JsonSerializer.Deserialize<string[]>(db.HostExternalIds.Single().Tags!)!;
        Assert.Equal(("BU: " + value)[..Model.Integrations.VendorTagText.MaxLength], Assert.Single(tags));
        Assert.Equal(IntegrationSyncStatus.Succeeded, LastLog(_plugin).Status);
        Assert.Contains(ConnectorHostMessages.FieldTruncated, LastLog(_plugin).ProgressLog);
    }

    [Fact]
    public async Task TestAnOutOfRangeUnixDateAndANonFiniteEpssAreDroppedWhereTheBuiltInFailedTheStep()
    {
        var (builtIn, a, engine, b) = await BothAsync();
        var record = System.Text.Json.Nodes.JsonNode.Parse(TenableFixtures.Vuln("f-1", epss: null))!;
        record["first_found"] = 99_999_999_999_999;
        record["plugin"]!["epss_score"] = "NaN";
        foreach (var http in new[] { _builtIn.Http, _plugin.Http })
            http.Assets("assets-1", "[]").Vulns("vulns-1", "[" + record.ToJsonString() + "]");

        await builtIn.QueueSyncAsync(a);
        await builtIn.RunPendingAsync(DateTime.UtcNow);
        await engine.Connections.QueueSyncAsync(b);
        await engine.Sync.RunPendingAsync(DateTime.UtcNow);

        // The built-in normaliser threw on the date (DateTimeOffset.FromUnixTimeSeconds) and lost the whole step.
        Assert.Equal(IntegrationSyncStatus.Failed, LastLog(_builtIn).Status);
        await using (var db = _builtIn.Db()) Assert.Empty(db.Vulnerabilities);

        // The plugin drops the date (the import time stands in, as for a record without one) and the NaN, nothing else.
        Assert.Equal(IntegrationSyncStatus.Succeeded, LastLog(_plugin).Status);
        await using var pluginDb = _plugin.Db();
        var finding = pluginDb.Vulnerabilities.Single();
        Assert.True(ParityDiff.Same(DateTime.UtcNow, finding.FirstDetection), finding.FirstDetection.ToString("O"));
        Assert.Empty(pluginDb.EpssScores);
    }

    // --- the per-kind response cap (S2 §3) -------------------------------------------------------------------------------------

    [Fact]
    public async Task TestAResponseOverTheKindsCapFailsTheStepAtOnceAndMovesNoCursor()
    {
        const long cap = 4096;
        TenablePluginArtifact.RequireStaged();
        TenablePluginArtifact.Install();
        var engine = await _plugin.PluginAsync(new ConnectorRunOptions
        {
            MaxResponseBytesByKind = new Dictionary<string, long> { [ConnectorIntegrationKinds.TenableVm] = cap }
        });
        var id = (await engine.Connections.CreateConnectionAsync(TenableWorld.PluginUpsert())).Id;
        var assets = Enumerable.Range(1, 20).Select(i => TenableFixtures.Asset($"a-{i}", host: $"host-{i}", ip: $"10.0.1.{i}")).ToArray();
        Assert.True(Encoding.UTF8.GetByteCount(TenableFixtures.Chunk(assets)) > cap);
        _plugin.Http.Assets("assets-1", TenableFixtures.Chunk(assets));

        await engine.Connections.QueueSyncAsync(id);
        await engine.Sync.RunPendingAsync(DateTime.UtcNow);

        var log = LastLog(_plugin);
        Assert.Equal(IntegrationSyncStatus.Failed, log.Status);
        Assert.Contains("Reading assets chunk 1 failed", log.ErrorMessage);
        Assert.Contains("Connectors:tenable-vm:MaxResponseBytes", log.ErrorMessage);
        Assert.Single(_plugin.Http.To("GET", "/assets/export/assets-1/chunks/1"));
        Assert.Empty(_plugin.Time.Waits);
        Assert.All(_plugin.Http.Requests, r => Assert.Equal((cap, false), (r.MaxResponseBytes, r.AllowInvalidCertificate)));
        Assert.Equal("{}", Connection(_plugin).CursorsJson);
        await using var db = _plugin.Db();
        Assert.Empty(db.Hosts);
    }
}
