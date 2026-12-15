using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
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
/// The parity run of plugin spec S5 §3 (plugin repo T22): the same recorded Tenable v1/v2 export, through the built-in
/// connector in one database and through the generic engine with the real <c>TenablePlugin.dll</c> loaded off disk in
/// another, from the same seed. Every column of every row the runs write is compared; the only differences allowed are
/// the ones listed in <see cref="Run1Documented"/>, each an intended change of S3 §6 or S2.
/// </summary>
[Collection(PluginDirectoryCollection.Name)]
[TestSubject(typeof(ConnectorRunExecutor))]
public partial class TenablePluginParityTest : IDisposable
{
    private static readonly string Header =
        $"accessKey={TenableFixtures.AccessKey}; secretKey={TenableFixtures.SecretKey};";

    private readonly TenableWorld _builtIn = new();
    private readonly TenableWorld _plugin = new();

    public TenablePluginParityTest() => PluginDirectoryCollection.Clear();

    public void Dispose()
    {
        PluginDirectoryCollection.Clear();
        GC.SuppressFinalize(this);
    }

    // --- the recorded export ---------------------------------------------------------------------------------------------

    /// <summary>Hosts the identity chain must find: by Tenable id, MAC, FQDN, hostname and IP; two already attributed.</summary>
    private static void SeedHosts(TenableWorld world) => world.Arrange(ctx =>
    {
        var at = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
        Host H(int id, string name, string? ip = null, string? mac = null, string? fqdn = null, int? entity = null,
            int? criticality = null) => new()
        {
            Id = id, HostName = name, Ip = ip, MacAddress = mac, Fqdn = fqdn, EntityId = entity, Criticality = criticality,
            Source = "manual", RegistrationDate = at, Status = 1
        };
        ctx.Hosts.AddRange(H(1, "by-id", criticality: 2), H(2, "by-mac", mac: "AA:AA:AA:AA:AA:AA", entity: TenableWorld.Medicine),
            H(3, "by-fqdn", fqdn: "f3.corp.example", entity: TenableWorld.Medicine), H(4, "web-04"), H(5, "by-ip", ip: "10.9.9.5"));
        ctx.HostExternalIds.Add(new HostExternalId
        {
            HostId = 1, Provider = TenableService.ProviderName, ExternalId = "a-1", FirstSeenAt = at, LastSeenAt = at, CreatedAt = at
        });
    });

    private static void SeedRules(TenableWorld world, int connectionId) => world.Arrange(ctx =>
    {
        VendorEntityMapping Rule(string value, int priority, RestampPolicy policy) => new()
        {
            Provider = IntegrationKind.Tenable, ConnectionId = connectionId, MatchKind = VendorMatchKind.TenableTag,
            MatchValue = value, EntityId = TenableWorld.Law, Priority = priority, RestampPolicy = policy, Enabled = true,
            CreatedAt = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc)
        };
        ctx.VendorEntityMappings.AddRange(Rule("BU: Law", 1, RestampPolicy.OnlyUnassigned),
            Rule("BU: Follow", 2, RestampPolicy.FollowMapping));
    });

    private static void ScriptRun1(ScriptedTenable http) => http
        .Assets("assets-1",
            TenableFixtures.Chunk(
                TenableFixtures.Asset("a-1", host: "elsewhere", ip: "10.9.9.5", acr: 9, aes: 820, tags: TenableFixtures.Tag("BU", "Law")),
                TenableFixtures.Asset("a-2", host: "x2", ip: "10.1.1.2", mac: "aa:aa:aa:aa:aa:aa", acr: 3, aes: 100,
                    tags: TenableFixtures.Tag("BU", "Follow")),
                TenableFixtures.Asset("a-3", host: "f3", ip: "10.1.1.3", tags: TenableFixtures.Tag("BU", "Law")),
                TenableFixtures.Asset("a-4", host: "web-04", ip: "10.1.1.4", mac: "00:aa:bb:cc:dd:04")),
            TenableFixtures.Chunk(
                TenableFixtures.Asset("a-5", host: "x5", ip: "10.9.9.5", acr: null, aes: null),
                TenableFixtures.Asset("a-6", host: "new-06", ip: "10.1.1.6", tags: "\"bu:  law\", \"Owner: SecOps\""),
                TenableFixtures.Asset("a-7", host: "gone-07", ip: "10.1.1.7", deleted: "2026-11-01T00:00:00Z"),
                TenableFixtures.Asset("a-8", host: "v1-08", ip: "10.1.1.8", acr: 4, aes: 1200, v1Names: true),
                """{"hostnames":["anon-01"],"ipv4s":["10.3.3.3"]}"""))
        .Vulns("vulns-1",
            TenableFixtures.Chunk(
                TenableFixtures.Vuln("f-1", assetUuid: "a-1", ip: "10.9.9.5", host: "elsewhere", vprV2: "9.1"),
                TenableFixtures.Vuln("f-2", assetUuid: "a-6", ip: "10.1.1.6", host: "new-06", severityId: 4, epss: "37",
                    cves: "\"CVE-2024-0002\""),
                TenableFixtures.Vuln("f-2b", assetUuid: "a-4", ip: "10.1.1.4", host: "web-04", severityId: 2, epss: "0.5",
                    cves: "\"CVE-2024-0002\"", pluginId: 19507),
                TenableFixtures.Vuln("f-3", assetUuid: "a-1", ip: "10.9.9.5", host: "elsewhere", severityId: 1, epss: null,
                    cves: "\"CVE-2024-0003\"", pluginId: 19508),
                TenableFixtures.Vuln("f-4", assetUuid: "a-5", ip: "10.9.9.5", host: "x5", severityId: 0, epss: null, cves: "",
                    pluginId: 19509, cvss3: null)),
            TenableFixtures.Chunk(V1Record("reopened", 1731801600), CvssOnly, WordOnly, Orphan,
                TenableFixtures.Vuln("f-8", assetUuid: "a-99", ip: "10.2.2.2", host: "ghost-99", severityId: 2, epss: null,
                    cves: "", pluginId: 19510)));

    private static void ScriptRun2(ScriptedTenable http) => http
        .Assets("assets-2",
            TenableFixtures.Chunk(
                TenableFixtures.Asset("a-1", host: "elsewhere", ip: "10.9.9.5", acr: 9, aes: 640, tags: TenableFixtures.Tag("BU", "Law")),
                TenableFixtures.Asset("a-6", host: "new-06", ip: "10.1.1.6", tags: "\"bu:  law\", \"Owner: SecOps\"")))
        .Vulns("vulns-2",
            TenableFixtures.Chunk(
                TenableFixtures.Vuln("f-1", state: "FIXED", assetUuid: "a-1", ip: "10.9.9.5", host: "elsewhere", vprV2: "9.1"),
                TenableFixtures.Vuln("f-3", state: "FIXED", assetUuid: "a-1", ip: "10.9.9.5", host: "elsewhere", severityId: 1,
                    epss: null, cves: "\"CVE-2024-0003\"", pluginId: 19508),
                TenableFixtures.Vuln("f-4", state: "FIXED", assetUuid: "a-5", ip: "10.9.9.5", host: "x5", severityId: 0,
                    epss: null, cves: "", pluginId: 19509, cvss3: null),
                TenableFixtures.Vuln("f-5", state: "FIXED", assetUuid: "a-5", ip: "10.9.9.5", host: "x5"),
                TenableFixtures.Vuln("f-2", assetUuid: "a-6", ip: "10.1.1.6", host: "new-06", severityId: 4, epss: "0.61",
                    cves: "\"CVE-2024-0002\"")),
            TenableFixtures.Chunk(V1Record("REOPENED", 1732406400)));

    /// <summary>v1 spellings: no finding_id (the fallback identity), Unix-second dates, a string EPSS, a lower-case CVE.</summary>
    private static string V1Record(string state, long lastFound) => $$$"""
        {"asset":{"uuid":"a-8","hostname":"v1-08","ipv4":"10.1.1.8","operating_system":"Ubuntu 22.04"},
         "plugin":{"id":"10001","name":"SSH weak algorithms","synopsis":"weak ciphers","cvss_base_score":5.0,
                   "cvss_vector":"AV:N/AC:L/Au:N/C:P/I:N/A:N","vpr":{"score":5.5,"drivers":{"exploit_code_maturity":"UNPROVEN"}},
                   "cve":["cve-2023-48795"],"epss":"0.9"},
         "port":{"port":22,"protocol":"TCP","service":"ssh"},
         "state":"{{{state}}}","severity":"medium","first_found":1727740800,"last_found":{{{lastFound}}}}
        """;

    private const string CvssOnly = """
        {"finding_id":"f-6","asset":{"uuid":"a-5","hostname":"x5","ipv4":"10.9.9.5"},
         "plugin":{"id":20001,"name":"CVSS only","cvss3_base_score":9.8},"port":{"port":0},"state":"OPEN",
         "first_found":"2026-10-05T00:00:00Z","last_found":"2026-11-15T00:00:00Z"}
        """;

    private const string WordOnly = """
        {"finding_id":"f-7","asset":{"uuid":"a-5","hostname":"x5","ipv4":"10.9.9.5"},
         "plugin":{"id":20002,"name":"Word only"},"severity":"critical","state":"OPEN",
         "first_found":"2026-10-06T00:00:00Z","last_found":"2026-11-15T00:00:00Z"}
        """;

    /// <summary>Neither finding_id nor plugin id with asset uuid: no identity.</summary>
    private const string Orphan = """{"plugin":{"name":"orphan"},"state":"OPEN","severity":"low"}""";

    /// <summary>
    /// What may differ after run 1, each with its reason (plugin repo docs/parity-report.md): a record without an identity
    /// (one finding, one asset) is a skipped warning that makes the run partial (S3 §6, S2 §2.6 O2.6), where the built-in
    /// normaliser dropped it silently.
    /// </summary>
    private static readonly string[] Run1Documented =
    [
        "connection.LastSyncStatus: built-in=Succeeded plugin=PartiallySucceeded",
        "integration_sync_logs[1].SkippedCount: built-in=0 plugin=2",
        "integration_sync_logs[1].Status: built-in=Succeeded plugin=PartiallySucceeded"
    ];

    // --- the parity run ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestTheSameRecordedExportPersistsTheSameOutcomeThroughTheBuiltInAndThePlugin()
    {
        TenablePluginArtifact.RequireStaged();
        TenablePluginArtifact.Install();

        SeedHosts(_builtIn);
        SeedHosts(_plugin);
        var builtIn = _builtIn.BuiltIn();
        var engine = await _plugin.PluginAsync();
        var a = (await builtIn.CreateConnectionAsync(TenableWorld.BuiltInUpsert())).Id;
        var b = (await engine.Connections.CreateConnectionAsync(TenableWorld.PluginUpsert())).Id;
        Assert.Equal(a, b);
        SeedRules(_builtIn, a);
        SeedRules(_plugin, b);

        // Run 1: the first, full sync.
        ScriptRun1(_builtIn.Http);
        ScriptRun1(_plugin.Http);
        var before = DateTime.UtcNow;
        await builtIn.QueueSyncAsync(a);
        await builtIn.RunPendingAsync(DateTime.UtcNow);
        await engine.Connections.QueueSyncAsync(b);
        await engine.Sync.RunPendingAsync(DateTime.UtcNow);

        ParityDiff.AssertOnlyDocumented(Run1Documented, ParityDiff.Worlds(_builtIn, _plugin));
        AssertTheRequestsAgree(window: 90, before);
        AssertTheSummariesCarryTheSameCounts();
        var cursors1 = AssertTheCursorsAgree();

        // Between the runs an analyst marks f-4 a false positive; a FIXED record must then leave it alone.
        foreach (var world in new[] { _builtIn, _plugin })
        {
            int f4;
            await using (var db = world.Db()) f4 = db.Vulnerabilities.Single(v => v.ToolUniqueId == "f-4").Id;
            await world.Service<IFindingLifecycleService>().TransitionAsync(f4, FindingStatus.FalsePositive, null,
                FindingStatusChangeSource.Manual, "Not applicable to this asset.");
        }

        // Run 2: incremental, from each engine's own cursors; closes, reopens and moves a reading.
        _builtIn.Http.Reset();
        _plugin.Http.Reset();
        ScriptRun2(_builtIn.Http);
        ScriptRun2(_plugin.Http);
        await builtIn.QueueSyncAsync(a);
        await builtIn.RunPendingAsync(DateTime.UtcNow);
        await engine.Connections.QueueSyncAsync(b);
        await engine.Sync.RunPendingAsync(DateTime.UtcNow);

        ParityDiff.AssertOnlyDocumented(Run1Documented.Where(l => !l.StartsWith("connection.")),
            ParityDiff.Worlds(_builtIn, _plugin));
        AssertTheIncrementalRequestsUseTheStoredCursors(cursors1);
        AssertTheSummariesCarryTheSameCounts();
        AssertTheCursorsAgree();
        AssertTheOutcomeIsTheExpectedOne();
    }

    // --- requests, cursors, summaries -------------------------------------------------------------------------------------

    /// <summary>
    /// Same calls, in the same order, with the same bodies, keys, headers, timeout and certificate rule. The one documented
    /// difference is the response cap: the built-in client asked 64 MiB for chunks only, the generic engine applies the
    /// kind's 64 MiB to every call of the run (S2 §3).
    /// </summary>
    private void AssertTheRequestsAgree(int window, DateTime before)
    {
        Assert.Equal(Calls(_builtIn.Http), Calls(_plugin.Http));

        foreach (var world in new[] { _builtIn, _plugin })
        {
            var since = Filter(world.Http.To("POST", "/vulns/export").Single(), "since")!.Value;
            var expected = new DateTimeOffset(before.AddDays(-window)).ToUnixTimeSeconds();
            Assert.InRange(since, expected - 1, expected + 300);
            Assert.Null(Filter(world.Http.To("POST", "/assets/v2/export").Single(), "updated_at"));
        }

        Assert.All(_plugin.Http.Requests, r => Assert.Equal(TenableClient.ChunkMaxBytes, r.MaxResponseBytes));
        Assert.All(_builtIn.Http.Requests, r => Assert.Equal(
            r.Url.Contains("/chunks/") ? TenableClient.ChunkMaxBytes : OutboundHttpRequest.DefaultMaxResponseBytes,
            r.MaxResponseBytes));
    }

    private static List<string> Calls(ScriptedTenable http) => http.Requests.Select(r =>
    {
        var uri = new Uri(r.Url);
        var body = r.Body is null ? "" : NormalizedBody(r.Body);
        return $"{r.Method} {uri.Scheme}://{uri.Host}{uri.AbsolutePath} {body} keys={r.Headers.GetValueOrDefault("X-ApiKeys") == Header} " +
               $"accept={r.Headers.GetValueOrDefault("Accept")} headers={r.Headers.Count} timeout={r.Timeout.TotalSeconds} " +
               $"cert={r.AllowInvalidCertificate} type={r.ContentType}";
    }).ToList();

    /// <summary>The body with the two clock-derived filters replaced; they are asserted against each engine's own clock.</summary>
    private static string NormalizedBody(string body)
    {
        var node = JsonNode.Parse(body)!;
        if (node["filters"] is JsonObject filters)
        {
            if (filters.ContainsKey("since")) filters["since"] = "<since>";
            if (filters.ContainsKey("updated_at")) filters["updated_at"] = "<updated_at>";
        }

        return node.ToJsonString();
    }

    private static long? Filter(OutboundHttpRequest request, string name) =>
        JsonNode.Parse(request.Body!)!["filters"]?[name]?.GetValue<long>();

    /// <summary>Both cursors set by both engines to the request time; the plugin's in the ISO-8601 second encoding (S3 §4).</summary>
    private (DateTime Assets, DateTime Findings, DateTime PluginAssets, DateTime PluginFindings) AssertTheCursorsAgree()
    {
        using var a = _builtIn.Db();
        using var b = _plugin.Db();
        var builtIn = a.TenableConnections.AsNoTracking().Single();
        var stored = JsonSerializer.Deserialize<Dictionary<string, string>>(
            b.IntegrationConnections.AsNoTracking().Single().CursorsJson)!;

        Assert.Equal(["assets_cursor", "findings_cursor"], stored.Keys.Order(StringComparer.Ordinal));
        var parsed = stored.ToDictionary(kv => kv.Key, kv =>
        {
            Assert.Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z$", kv.Value);
            return DateTime.ParseExact(kv.Value, "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
        });

        Assert.True(ParityDiff.Same(builtIn.AssetsCursor, parsed["assets_cursor"]));
        Assert.True(ParityDiff.Same(builtIn.FindingsCursor, parsed["findings_cursor"]));
        return (builtIn.AssetsCursor!.Value, builtIn.FindingsCursor!.Value, parsed["assets_cursor"], parsed["findings_cursor"]);
    }

    private void AssertTheIncrementalRequestsUseTheStoredCursors(
        (DateTime Assets, DateTime Findings, DateTime PluginAssets, DateTime PluginFindings) cursors)
    {
        Assert.Equal(Calls(_builtIn.Http), Calls(_plugin.Http));

        static long Unix(DateTime at) => new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)).ToUnixTimeSeconds();
        Assert.Equal(Unix(cursors.Assets), Filter(_builtIn.Http.To("POST", "/assets/v2/export").Single(), "updated_at"));
        Assert.Equal(Unix(cursors.Findings), Filter(_builtIn.Http.To("POST", "/vulns/export").Single(), "since"));
        Assert.Equal(Unix(cursors.PluginAssets), Filter(_plugin.Http.To("POST", "/assets/v2/export").Single(), "updated_at"));
        Assert.Equal(Unix(cursors.PluginFindings), Filter(_plugin.Http.To("POST", "/vulns/export").Single(), "since"));
    }

    /// <summary>
    /// The counts the built-in summary gave an operator — hosts created and updated, attributed and reattributed by rule,
    /// readings opened, findings created, updated and closed — are in the generic summary too, with the same values.
    /// </summary>
    private void AssertTheSummariesCarryTheSameCounts()
    {
        using var a = _builtIn.Db();
        using var b = _plugin.Db();
        var builtIn = a.IntegrationSyncLogs.AsNoTracking().OrderByDescending(l => l.Id).First().Summary ?? "";
        var plugin = b.IntegrationSyncLogs.AsNoTracking().OrderByDescending(l => l.Id).First().Summary ?? "";
        var x = BuiltInSummary().Match(builtIn);
        var y = PluginSummary().Match(plugin);
        Assert.True(x.Success, builtIn);
        Assert.True(y.Success, plugin);

        static int N(System.Text.RegularExpressions.Match m, string group) =>
            m.Groups[group].Success ? int.Parse(m.Groups[group].Value, CultureInfo.InvariantCulture) : 0;
        Assert.True(y.Groups["hc"].Success, "The generic summary does not say what happened to hosts: " + plugin);
        Assert.Equal(
            (N(x, "assets"), N(x, "hc"), N(x, "hu"), N(x, "ar"), N(x, "rr"), N(x, "sc"), N(x, "fc"), N(x, "fu"), N(x, "cl")),
            (N(y, "assets"), N(y, "hc"), N(y, "hu"), N(y, "ar"), N(y, "rr"), N(y, "sc"), N(y, "c") - N(y, "hc"),
                N(y, "u") - N(y, "hu"), N(y, "cl")));
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^(?<assets>\d+) asset\(s\): (?<hc>\d+) host\(s\) created, (?<hu>\d+) updated" +
        @"(?:, (?<ar>\d+) attributed and (?<rr>\d+) reattributed by rule)?, (?<sc>\d+) reading\(s\) opened; " +
        @"(?<fc>\d+) finding\(s\) created, (?<fu>\d+) updated, (?<cl>\d+) closed as fixed\.$")]
    private static partial System.Text.RegularExpressions.Regex BuiltInSummary();

    [System.Text.RegularExpressions.GeneratedRegex(@"^(?<assets>\d+) asset\(s\) and (?<records>\d+) finding record\(s\) received; " +
        @"(?<c>\d+) created, (?<u>\d+) updated, (?<cl>\d+) closed, (?<f>\d+) failed, (?<s>\d+) skipped\." +
        @"(?: Hosts: (?<hc>\d+) created, (?<hu>\d+) updated, (?<ar>\d+) attributed and (?<rr>\d+) reattributed by rule; " +
        @"(?<sc>\d+) reading\(s\) opened\.)?$")]
    private static partial System.Text.RegularExpressions.Regex PluginSummary();

    /// <summary>The agreed outcome is also the right one: equal and wrong would pass a diff.</summary>
    private void AssertTheOutcomeIsTheExpectedOne()
    {
        using var db = _plugin.Db();
        var external = db.HostExternalIds.AsNoTracking().ToDictionary(x => x.ExternalId, x => x.HostId);
        Assert.Equal([1, 2, 3, 4, 5], new[] { "a-1", "a-2", "a-3", "a-4", "a-5" }.Select(id => external[id]));
        Assert.DoesNotContain("a-7", external.Keys);
        Assert.True(db.HostExternalIds.All(x => x.Provider == TenableService.ProviderName));

        var hosts = db.Hosts.AsNoTracking().ToDictionary(h => h.Id);
        Assert.Equal(("by-id", (int?)2, (int?)TenableWorld.Law), (hosts[1].HostName, hosts[1].Criticality, hosts[1].EntityId));
        Assert.Equal((int?)TenableWorld.Law, hosts[2].EntityId);
        Assert.Equal((int?)TenableWorld.Medicine, hosts[3].EntityId);
        Assert.Equal("10.1.1.4", hosts[4].Ip);
        Assert.Equal((int?)TenableWorld.Law, db.Hosts.Single(h => h.HostName == "new-06.corp.example").EntityId);
        Assert.Equal((int?)TenableWorld.Acme, db.Hosts.Single(h => h.HostName == "v1-08").EntityId);

        var findings = db.Vulnerabilities.AsNoTracking().ToDictionary(v => v.ToolUniqueId!);
        Assert.True(findings.Values.All(v => v.ImportSource == "tenable-vm"));
        Assert.Equal(["a-8:10001:22", "f-1", "f-2", "f-2b", "f-3", "f-4", "f-6", "f-7", "f-8"], findings.Keys.Order(StringComparer.Ordinal));
        Assert.Equal((FindingStatus.Mitigated, FindingStatus.Mitigated, FindingStatus.FalsePositive, FindingStatus.Active),
            (findings["f-1"].LifecycleStatus, findings["f-3"].LifecycleStatus, findings["f-4"].LifecycleStatus,
                findings["f-2"].LifecycleStatus));
        Assert.Equal((0.61, 0.9), (db.EpssScores.Single(e => e.CveId == "CVE-2024-0002").Score,
            db.EpssScores.Single(e => e.CveId == "CVE-2023-48795").Score));
        // A changed AES opens a row, an unchanged ACR extends its own; 1200 is outside AES's scale and is no reading.
        Assert.Equal([640.0, 820.0], db.VendorScores.Where(s => s.Source == VendorScoreSource.TenableAes && s.HostId == 1)
            .Select(s => s.Value).AsEnumerable().Order());
        Assert.Single(db.VendorScores.Where(s => s.Source == VendorScoreSource.TenableAcr && s.HostId == 1));
        Assert.DoesNotContain(db.VendorScores, s => s.Source == VendorScoreSource.TenableAes && s.Value > 1000);
    }
}
