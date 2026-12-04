using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.Extensions.Configuration;
using Model.Exceptions;
using ServerServices.ExploitationSignals;
using ServerServices.Interfaces;
using ServerServices.Services;
using ServerServices.Tests.ServiceTests;
using Xunit;
using ILogger = Serilog.ILogger;

namespace ServerServices.Tests.Track9;

/// <summary>Synthetic ATT&amp;CK STIX bundles for the server tests: a collection and N attack-patterns T1000…</summary>
internal static class AttackBundles
{
    public static string Uuid(int n) => $"00000000-0000-4000-8000-{n:D12}";

    public static string Pattern(int n, string? name = null, bool revoked = false, bool deprecated = false,
        string? id = null) =>
        $$"""
          {"type":"attack-pattern","id":"attack-pattern--{{Uuid(n)}}","modified":"2025-04-15T19:58:00.000Z",
           "name":"{{name ?? $"Technique {n}"}}","revoked":{{(revoked ? "true" : "false")}},
           "x_mitre_deprecated":{{(deprecated ? "true" : "false")}},
           "kill_chain_phases":[{"kill_chain_name":"mitre-attack","phase_name":"execution"}],
           "external_references":[{"source_name":"mitre-attack","external_id":"{{id ?? $"T{1000 + n}"}}"}]}
          """;

    public static string RevokedBy(int source, int target) =>
        $$"""{"type":"relationship","relationship_type":"revoked-by","source_ref":"attack-pattern--{{Uuid(source)}}","target_ref":"attack-pattern--{{Uuid(target)}}"}""";

    public static string Json(string version, IEnumerable<int> techniques, params string[] extra) =>
        $$"""
          {"type":"bundle","id":"bundle--{{Uuid(0)}}","objects":[
           {"type":"x-mitre-collection","id":"x-mitre-collection--1f5f1533-f617-4ca8-9ab4-6a02367fa019",
            "x_mitre_version":"{{version}}","modified":"2025-04-25T14:00:00.000Z"},
           {{string.Join(",\n", techniques.Select(n => Pattern(n)).Concat(extra))}}]}
          """;

    public static byte[] Bytes(string version, int count = 520, params string[] extra) =>
        Encoding.UTF8.GetBytes(Json(version, Enumerable.Range(0, count), extra));

    public static string Sha256(byte[] body) => Convert.ToHexString(SHA256.HashData(body)).ToLowerInvariant();

    public static string Index(string version) =>
        $$"""
          {"id":"x-mitre-collection-index--1","name":"MITRE ATT&CK","collections":[
           {"id":"x-mitre-collection--1f5f1533-f617-4ca8-9ab4-6a02367fa019","name":"Enterprise ATT&CK",
            "versions":[{"version":"{{version}}","url":"https://example.invalid/e.json","modified":"2026-11-05T15:11:27.678Z"}]}]}
          """;
}

/// <summary>
/// S62 §5, §7, §13 (T466) — the ATT&amp;CK catalogue sync and offline import, against the real service and database,
/// over a scripted <see cref="IOutboundHttpClient"/>: no test reaches a real host or reads the real bundle. Each case of
/// the risk table is here: HTTPS only, the 128 MiB ceiling, a malformed or short bundle, a downgrade, the shrink guard,
/// the pin, idempotence, the temporary file deleted even on failure, and every failure recorded.
/// </summary>
[TestSubject(typeof(AttackCatalogueSyncService))]
public class AttackCatalogueSyncInMemoryTest : InMemoryServiceTestBase, IDisposable
{
    private static readonly DateTime T0 = new(2026, 12, 7, 5, 30, 0, DateTimeKind.Utc);

    private DateTime _now = T0;
    private readonly string _temp = Directory.CreateTempSubdirectory("netrisk-attack-test-").FullName;
    private readonly AttackFeed _feed = new();

    public void Dispose()
    {
        if (Directory.Exists(_temp)) Directory.Delete(_temp, recursive: true);
    }

    /// <summary>The index answer and the bundle answer, scripted; every request and destination recorded.</summary>
    private sealed class AttackFeed : IOutboundHttpClient
    {
        public List<OutboundHttpRequest> Requests { get; } = new();
        public List<OutboundDownloadRequest> Downloads { get; } = new();
        public OutboundHttpResponse Index { get; set; } = new() { StatusCode = 404 };
        public Func<OutboundDownloadRequest, OutboundDownloadResponse>? Download { get; set; }

        public Task<OutboundHttpResponse> SendAsync(OutboundHttpRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.FromResult(Index);
        }

        public Task<OutboundDownloadResponse> DownloadToFileAsync(OutboundDownloadRequest request,
            CancellationToken ct = default)
        {
            Downloads.Add(request);
            return Task.FromResult(Download?.Invoke(request) ?? new OutboundDownloadResponse { StatusCode = 404 });
        }

        /// <summary>A 200 that lands the body at the destination, as the real client does.</summary>
        public void Serve(byte[] body) => Download = request =>
        {
            File.WriteAllBytes(request.DestinationPath, body);
            return new OutboundDownloadResponse
            {
                StatusCode = 200, FilePath = Path.GetFullPath(request.DestinationPath), BytesWritten = body.Length
            };
        };
    }

    private static IConfiguration Config(params (string Key, string? Value)[] values)
    {
        var settings = new Dictionary<string, string?> { [AttackCatalogueSyncService.EnabledKey] = "true" };
        foreach (var (key, value) in values) settings[key] = value;
        return new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
    }

    private AttackCatalogueSyncService Sync(IConfiguration? configuration = null) =>
        new(GetService<ILogger>(), GetService<IDalService>(), _feed, configuration ?? Config())
        {
            Clock = () => _now,
            TempDirectory = () => _temp
        };

    private List<AttackCatalogueTechnique> Rows()
    {
        using var db = OpenContext();
        return db.AttackTechniques.OrderBy(t => t.TechniqueId).ToList();
    }

    private List<ExploitationSignalSync> Runs()
    {
        using var db = OpenContext();
        return db.ExploitationSignalSyncs.OrderBy(r => r.Id).ToList();
    }

    private async Task AppliedAsync(string version, int count = 520)
    {
        _feed.Serve(AttackBundles.Bytes(version, count));
        var run = await Sync().SyncAsync();
        Assert.Equal(SignalSyncOutcome.Succeeded, run!.Outcome);
    }

    private void AssertTempEmpty() => Assert.Empty(Directory.EnumerateFileSystemEntries(_temp));

    // --- switches and URL ---------------------------------------------------------------------------

    [Fact]
    public async Task TestTheFeedIsOffByDefaultAndThenDownloadsNothing()
    {
        var unset = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build();
        var masterOff = Config((ExploitationSignalsSyncService.EnabledKey, "false"));
        var notBoolean = Config((AttackCatalogueSyncService.EnabledKey, "yes please"));

        foreach (var configuration in new[] { unset, masterOff, notBoolean })
        {
            Assert.False(Sync(configuration).Enabled);
            Assert.Null(await Sync(configuration).SyncAsync());
        }

        Assert.Empty(_feed.Requests);
        Assert.Empty(_feed.Downloads);
        Assert.Empty(Runs());
        Assert.True(Sync().Enabled);
    }

    [Theory]
    [InlineData("http://raw.githubusercontent.com/mitre-attack/attack-stix-data/master/enterprise-attack/enterprise-attack.json")]
    [InlineData("ftp://mirror.example.test/enterprise-attack.json")]
    [InlineData("/enterprise-attack.json")]
    [InlineData("file:///etc/passwd")]
    public async Task TestTheUrlMustBeAbsoluteHttps(string url)
    {
        var run = await Sync(Config((AttackCatalogueSyncService.UrlKey, url))).SyncAsync();

        Assert.Equal(SignalSyncOutcome.Unavailable, run!.Outcome);
        Assert.Contains("HTTPS", run.Error);
        Assert.DoesNotContain(url, run.Error);
        Assert.Empty(_feed.Downloads);
        Assert.Equal(ExploitationSignalFeed.MitreAttack, Assert.Single(Runs()).Feed);
    }

    // --- a good run -----------------------------------------------------------------------------------

    [Fact]
    public async Task TestAValidBundleIsAppliedThroughABoundedDownloadAndRecorded()
    {
        var body = AttackBundles.Bytes("17.1", 520,
            AttackBundles.Pattern(900, "Revoked One", revoked: true), AttackBundles.Pattern(901, "Replacement"),
            AttackBundles.RevokedBy(900, 901), AttackBundles.Pattern(902, "Old One", deprecated: true),
            AttackBundles.Pattern(903, "Bad\\u200Bname"));
        _feed.Serve(body);

        var run = await Sync().SyncAsync();

        Assert.Equal(SignalSyncOutcome.Succeeded, run!.Outcome);
        Assert.Equal((ExploitationSignalFeed.MitreAttack, "17.1", 523, 523, 1), (run.Feed, run.CatalogueVersion,
            run.Received, run.Added, run.Discarded));
        Assert.Equal(AttackBundles.Sha256(body), run.ContentSha256);
        Assert.Null(run.Error);

        var download = Assert.Single(_feed.Downloads);
        Assert.Equal(AttackCatalogueSyncService.DefaultUrl, download.Url);
        Assert.Equal(128L * 1024 * 1024, download.MaxBytes);
        Assert.Equal(TimeSpan.FromMinutes(5), download.Timeout);
        // The destination is ours: in the server's temporary directory, named by us, never by the network.
        Assert.Equal(_temp, Path.GetDirectoryName(download.DestinationPath));
        Assert.StartsWith(AttackCatalogueSyncService.TempFilePrefix, Path.GetFileName(download.DestinationPath));
        AssertTempEmpty();

        var rows = Rows();
        Assert.Equal(523, rows.Count);
        var revoked = rows.Single(r => r.TechniqueId == "T1900");
        Assert.Equal((true, "T1901"), (revoked.Revoked, revoked.RevokedByTechniqueId));
        Assert.True(rows.Single(r => r.TechniqueId == "T1902").Deprecated);
        Assert.All(rows, r => Assert.Equal((AttackDomain.Enterprise, "17.1", T0, (DateTime?)null, (DateTime?)null),
            (r.Domain, r.AttackVersion, r.CreatedAt, r.UpdatedAt, r.MissingSince)));

        var stored = Assert.Single(Runs());
        Assert.Equal((AttackBundles.Sha256(body), 1, SignalSyncOutcome.Succeeded),
            (stored.ContentSha256, stored.DiscardedCount, stored.Outcome));
    }

    // --- refusals: nothing applied, every one recorded -------------------------------------------------

    [Fact]
    public async Task TestABundleOverTheCeilingIsRefused()
    {
        await AppliedAsync("17.0");
        _feed.Download = request => new OutboundDownloadResponse
        {
            StatusCode = 0, ExceededSizeLimit = true,
            TransportError = $"The response exceeded the {request.MaxBytes} byte limit for this request."
        };
        _now = T0.AddDays(7);

        var run = await Sync().SyncAsync();

        Assert.Equal(SignalSyncOutcome.Malformed, run!.Outcome);
        Assert.Contains("128 MiB", run.Error);
        Assert.Equal(128L * 1024 * 1024, _feed.Downloads[^1].MaxBytes);
        Assert.All(Rows(), r => Assert.Null(r.UpdatedAt));
        AssertTempEmpty();
    }

    public static TheoryData<string> BadBundles() => new()
    {
        "<html>Rate limited</html>",
        """{"type":"bundle","objects":[{"type":"x-mitre-collection","x_mitre_version":"18.0"},""",
        AttackBundles.Json("18.0", Enumerable.Range(0, 520)).Replace("\"bundle\"", "\"report\""),
        AttackBundles.Json("eighteen", Enumerable.Range(0, 520))
    };

    [Theory]
    [MemberData(nameof(BadBundles))]
    public async Task TestAMalformedBundleChangesNothingAndIsRecorded(string body)
    {
        await AppliedAsync("17.0");
        _feed.Serve(Encoding.UTF8.GetBytes(body));
        _now = T0.AddDays(7);

        var run = await Sync().SyncAsync();

        Assert.Equal(SignalSyncOutcome.Malformed, run!.Outcome);
        Assert.False(string.IsNullOrWhiteSpace(run.Error));
        Assert.DoesNotContain("Rate limited", run.Error);
        Assert.All(Rows(), r => Assert.Equal(("17.0", (DateTime?)null, (DateTime?)null),
            (r.AttackVersion, r.UpdatedAt, r.MissingSince)));
        Assert.Equal([SignalSyncOutcome.Succeeded, SignalSyncOutcome.Malformed], Runs().Select(r => r.Outcome));
        AssertTempEmpty();
    }

    [Fact]
    public async Task TestABundleWithFewerThan500TechniquesIsRefused()
    {
        _feed.Serve(AttackBundles.Bytes("17.1", 499));

        var run = await Sync().SyncAsync();

        Assert.Equal(SignalSyncOutcome.Malformed, run!.Outcome);
        Assert.Contains("499", run.Error);
        Assert.Equal(499, run.Received);
        Assert.Empty(Rows());
    }

    [Fact]
    public async Task TestADowngradeIsRefusedByTheSync()
    {
        await AppliedAsync("17.1");
        _feed.Serve(AttackBundles.Bytes("17.0", 530));
        _now = T0.AddDays(7);

        var run = await Sync().SyncAsync();

        Assert.Equal(SignalSyncOutcome.Malformed, run!.Outcome);
        Assert.Contains("17.0", run.Error);
        Assert.Contains("17.1", run.Error);
        Assert.Equal(520, Rows().Count);
        Assert.All(Rows(), r => Assert.Equal("17.1", r.AttackVersion));
    }

    [Fact]
    public async Task TestTheVersionsCompareAsIntegersNotText()
    {
        await AppliedAsync("17.9");
        _feed.Serve(AttackBundles.Bytes("17.10"));
        _now = T0.AddDays(7);

        var run = await Sync().SyncAsync();

        Assert.Equal(SignalSyncOutcome.Succeeded, run!.Outcome);
        Assert.All(Rows(), r => Assert.Equal("17.10", r.AttackVersion));
    }

    // --- the shrink guard ---------------------------------------------------------------------------

    [Fact]
    public async Task TestABundleThatLosesTooManyRowsIsHeldButItsUpsertsApply()
    {
        await AppliedAsync("17.0", 520);
        // 520 present: the guard is max(5, 5) = 5; ten fewer is past it.
        _feed.Serve(AttackBundles.Bytes("17.1", 510));
        _now = T0.AddDays(7);

        var run = await Sync().SyncAsync();

        Assert.Equal(SignalSyncOutcome.DelistingHeld, run!.Outcome);
        Assert.Equal((10, 0, 510), (run.DelistingsHeld, run.Delisted, run.Updated));
        Assert.Contains("10", run.Error);

        var rows = Rows();
        Assert.Equal(520, rows.Count);
        Assert.All(rows, r => Assert.Null(r.MissingSince));
        Assert.Equal(510, rows.Count(r => r.AttackVersion == "17.1" && r.UpdatedAt == T0.AddDays(7)));

        // A later bundle within the guard marks, and never deletes.
        _feed.Serve(AttackBundles.Bytes("17.2", 517));
        _now = T0.AddDays(14);

        var marked = await Sync().SyncAsync();

        Assert.Equal(SignalSyncOutcome.Succeeded, marked!.Outcome);
        Assert.Equal(3, marked.Delisted);
        rows = Rows();
        Assert.Equal(520, rows.Count);
        Assert.Equal(["T1517", "T1518", "T1519"], rows.Where(r => r.MissingSince == T0.AddDays(14)).Select(r => r.TechniqueId));
    }

    // --- the pin ------------------------------------------------------------------------------------

    [Fact]
    public async Task TestTheRightPinIsAccepted()
    {
        var body = AttackBundles.Bytes("17.1");
        _feed.Serve(body);

        var run = await Sync(Config((AttackCatalogueSyncService.Sha256Key, AttackBundles.Sha256(body).ToUpperInvariant())))
            .SyncAsync();

        Assert.Equal(SignalSyncOutcome.Succeeded, run!.Outcome);
        Assert.Equal(520, Rows().Count);
    }

    [Fact]
    public async Task TestAWrongPinIsRefusedAndNothingApplied()
    {
        _feed.Serve(AttackBundles.Bytes("17.1"));

        var run = await Sync(Config((AttackCatalogueSyncService.Sha256Key, new string('a', 64)))).SyncAsync();

        Assert.Equal(SignalSyncOutcome.Malformed, run!.Outcome);
        Assert.Contains("pin", run.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Rows());
        AssertTempEmpty();
    }

    [Theory]
    [InlineData("not-a-digest")]
    [InlineData("abc")]
    public async Task TestAPinThatIsNotADigestIsAConfigurationError(string pin)
    {
        _feed.Serve(AttackBundles.Bytes("17.1"));

        var run = await Sync(Config((AttackCatalogueSyncService.Sha256Key, pin))).SyncAsync();

        Assert.Equal(SignalSyncOutcome.Unavailable, run!.Outcome);
        Assert.Contains(AttackCatalogueSyncService.Sha256Key, run.Error);
        Assert.Empty(_feed.Downloads);
    }

    // --- idempotence and the index ------------------------------------------------------------------

    [Fact]
    public async Task TestASecondRunOfTheSameVersionChangesNothing()
    {
        await AppliedAsync("17.1");
        var before = Rows();
        _now = T0.AddDays(7);

        // The index cannot be read: the bundle is downloaded and its own version decides.
        _feed.Index = new OutboundHttpResponse { StatusCode = 200, Body = "<html>not json</html>" };
        var again = await Sync().SyncAsync();

        Assert.Equal(SignalSyncOutcome.Unchanged, again!.Outcome);
        Assert.Equal(2, _feed.Downloads.Count);
        AssertTempEmpty();

        // The index names the applied version: nothing is downloaded at all.
        _feed.Index = new OutboundHttpResponse { StatusCode = 200, Body = AttackBundles.Index("17.1") };
        var third = await Sync().SyncAsync();

        Assert.Equal((SignalSyncOutcome.Unchanged, "17.1"), (third!.Outcome, third.CatalogueVersion));
        Assert.Equal(2, _feed.Downloads.Count);
        Assert.Equal(AttackCatalogueSyncService.DefaultIndexUrl, _feed.Requests[^1].Url);

        var after = Rows();
        Assert.Equal(before.Select(r => (r.Id, r.UpdatedAt, r.AttackVersion, r.StixModifiedAt)),
            after.Select(r => (r.Id, r.UpdatedAt, r.AttackVersion, r.StixModifiedAt)));
        Assert.All(after, r => Assert.Null(r.UpdatedAt));
        Assert.Equal([SignalSyncOutcome.Succeeded, SignalSyncOutcome.Unchanged, SignalSyncOutcome.Unchanged],
            Runs().Select(r => r.Outcome));
    }

    [Fact]
    public async Task TestAnIndexNamingANewerVersionLeadsToTheDownload()
    {
        await AppliedAsync("17.0");
        _feed.Index = new OutboundHttpResponse { StatusCode = 200, Body = AttackBundles.Index("17.1") };
        _feed.Serve(AttackBundles.Bytes("17.1"));
        _now = T0.AddDays(7);

        var run = await Sync().SyncAsync();

        Assert.Equal((SignalSyncOutcome.Succeeded, 520), (run!.Outcome, run.Updated));
        Assert.Equal(2, _feed.Downloads.Count);
    }

    /// <summary>A mirror's index location is not guessed: without the index key no index request is made.</summary>
    [Fact]
    public async Task TestAMirrorIsReadWithoutGuessingItsIndex()
    {
        const string mirror = "https://attack-mirror.example.test/enterprise-attack.json";
        _feed.Serve(AttackBundles.Bytes("17.1"));

        await Sync(Config((AttackCatalogueSyncService.UrlKey, mirror))).SyncAsync();
        await Sync(Config((AttackCatalogueSyncService.UrlKey, mirror))).SyncAsync();

        Assert.Empty(_feed.Requests);
        Assert.All(_feed.Downloads, d => Assert.Equal(mirror, d.Url));

        await Sync(Config((AttackCatalogueSyncService.UrlKey, mirror),
            (AttackCatalogueSyncService.IndexUrlKey, "https://attack-mirror.example.test/index.json"))).SyncAsync();

        Assert.Equal("https://attack-mirror.example.test/index.json", Assert.Single(_feed.Requests).Url);
    }

    // --- failures and the temporary file ------------------------------------------------------------

    [Theory]
    [InlineData(0, "No such host is known (attack-mirror.corp.internal:443)")]
    [InlineData(503, null)]
    [InlineData(302, null)]
    public async Task TestAnUnreachableBundleIsRecordedWithoutTheTransportDetail(int status, string? transport)
    {
        _feed.Download = _ => new OutboundDownloadResponse { StatusCode = status, TransportError = transport };

        var run = await Sync().SyncAsync();

        Assert.Equal(SignalSyncOutcome.Unavailable, run!.Outcome);
        Assert.False(string.IsNullOrWhiteSpace(run.Error));
        Assert.True(run.Error!.Length <= AttackCatalogueSyncService.MaxErrorLength);
        Assert.DoesNotContain("internal", run.Error);
        Assert.Equal(SignalSyncOutcome.Unavailable, Assert.Single(Runs()).Outcome);
        Assert.Empty(Rows());
    }

    [Fact]
    public async Task TestTheTemporaryFileIsDeletedWhenTheRunThrows()
    {
        _feed.Download = request =>
        {
            File.WriteAllBytes(request.DestinationPath, AttackBundles.Bytes("17.1"));
            throw new IOException("disk went away");
        };

        await Assert.ThrowsAsync<IOException>(() => Sync().SyncAsync());

        AssertTempEmpty();
    }

    // --- the offline import ---------------------------------------------------------------------------

    private string WriteFile(byte[] body, string name = "enterprise-attack.json")
    {
        var path = Path.Combine(_temp, name);
        File.WriteAllBytes(path, body);
        return path;
    }

    [Fact]
    public async Task TestTheImportAppliesALocalFileAndRecordsTheRunLikeTheJob()
    {
        var body = AttackBundles.Bytes("17.1");
        var path = WriteFile(body);

        var run = await Sync(new ConfigurationBuilder().Build()).ImportFileAsync(path, AttackBundles.Sha256(body), false);

        Assert.Equal((SignalSyncOutcome.Succeeded, ExploitationSignalFeed.MitreAttack, 520), (run.Outcome, run.Feed, run.Added));
        Assert.Equal(AttackBundles.Sha256(body), run.ContentSha256);
        Assert.Empty(_feed.Downloads);
        Assert.True(File.Exists(path));
        Assert.Equal(520, Rows().Count);
    }

    [Fact]
    public async Task TestTheImportRefusesAFileWhoseDigestDiffers()
    {
        var path = WriteFile(AttackBundles.Bytes("17.1"));

        var run = await Sync().ImportFileAsync(path, new string('0', 64), false);

        Assert.Equal(SignalSyncOutcome.Malformed, run.Outcome);
        Assert.Empty(Rows());
    }

    [Fact]
    public async Task TestTheImportAllowsADowngradeOnlyWhenAsked()
    {
        await AppliedAsync("17.1");
        var path = WriteFile(AttackBundles.Bytes("16.1"));
        _now = T0.AddDays(1);

        var refused = await Sync().ImportFileAsync(path, null, allowDowngrade: false);
        var allowed = await Sync().ImportFileAsync(path, null, allowDowngrade: true);

        Assert.Equal(SignalSyncOutcome.Malformed, refused.Outcome);
        Assert.Equal(SignalSyncOutcome.Succeeded, allowed.Outcome);
        Assert.Contains("--allow-downgrade", allowed.Error);
        Assert.All(Rows(), r => Assert.Equal("16.1", r.AttackVersion));
    }

    [Fact]
    public async Task TestTheImportRefusesALinkAMissingFileAndADirectory()
    {
        var target = WriteFile(AttackBundles.Bytes("17.1"));
        var link = Path.Combine(_temp, "link.json");
        File.CreateSymbolicLink(link, target);

        var viaLink = await Sync().ImportFileAsync(link, null, false);
        var missing = await Sync().ImportFileAsync(Path.Combine(_temp, "absent.json"), null, false);
        var directory = await Sync().ImportFileAsync(_temp, null, false);

        Assert.All(new[] { viaLink, missing, directory }, r => Assert.Equal(SignalSyncOutcome.Unavailable, r.Outcome));
        Assert.Contains("link", viaLink.Error);
        Assert.DoesNotContain(_temp, viaLink.Error + missing.Error + directory.Error);
        Assert.Empty(Rows());
    }

    [Fact]
    public async Task TestTheImportRefusesAFileOverTheCeilingBeforeReadingIt()
    {
        var path = Path.Combine(_temp, "huge.json");
        await using (var file = new FileStream(path, FileMode.CreateNew))
            file.SetLength(AttackCatalogueSyncService.MaxBundleBytes + 1);

        var run = await Sync().ImportFileAsync(path, null, false);

        Assert.Equal(SignalSyncOutcome.Malformed, run.Outcome);
        Assert.Contains("128 MiB", run.Error);
        Assert.Null(run.ContentSha256);
    }

    [Theory]
    [InlineData("xyz")]
    [InlineData("0123")]
    public async Task TestTheImportRefusesADigestThatIsNotOne(string sha256)
    {
        var path = WriteFile(AttackBundles.Bytes("17.1"));

        await Assert.ThrowsAsync<InvalidParameterException>(() => Sync().ImportFileAsync(path, sha256, false));
        Assert.Empty(Runs());
    }

    // --- hostile versions, and what a file may be (review of M72) ---------------------------------------

    /// <summary>Fills with zeros without end and says it is seekable with length 0, as /dev/zero does. Stops a runaway read.</summary>
    private sealed class EndlessZeroStream : Stream
    {
        public const long Runaway = 1L << 30;

        public long BytesRead { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => 0;
        public override long Position { get; set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (BytesRead > Runaway) throw new InvalidOperationException("runaway read");
            Array.Clear(buffer, offset, count);
            BytesRead += count;
            return count;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (BytesRead > Runaway) throw new InvalidOperationException("runaway read");
            buffer.Span.Clear();
            BytesRead += buffer.Length;
            return ValueTask.FromResult(buffer.Length);
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>A pipe: readable once, no length, no seek.</summary>
    private sealed class PipeLikeStream(byte[] data) : Stream
    {
        private readonly MemoryStream _inner = new(data);

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class ThrowingStream(Exception failure) : MemoryStream(new byte[16])
    {
        public override int Read(byte[] buffer, int offset, int count) => throw failure;
        public override int Read(Span<byte> buffer) => throw failure;

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            throw failure;
    }

    private const string ArabicIndicVersion = "\u0661\u0667.\u0661";
    private const string FullwidthVersion = "\uFF11\uFF17.\uFF11";

    [Theory]
    [InlineData(ArabicIndicVersion)]
    [InlineData(FullwidthVersion)]
    public async Task TestABundleVersionInNonAsciiDigitsIsRecordedMalformedAndNothingIsApplied(string version)
    {
        await AppliedAsync("17.0");
        _feed.Serve(AttackBundles.Bytes(version));
        _now = T0.AddDays(7);

        var run = await Sync().SyncAsync();

        Assert.Equal(SignalSyncOutcome.Malformed, run!.Outcome);
        Assert.Contains("version", run.Error);
        Assert.DoesNotContain(version, run.Error);
        Assert.All(Rows(), r => Assert.Equal(("17.0", (DateTime?)null), (r.AttackVersion, r.UpdatedAt)));
        Assert.Equal([SignalSyncOutcome.Succeeded, SignalSyncOutcome.Malformed], Runs().Select(r => r.Outcome));
        AssertTempEmpty();
    }

    [Theory]
    [InlineData(ArabicIndicVersion)]
    [InlineData(FullwidthVersion)]
    public async Task TestAnImportedVersionInNonAsciiDigitsIsRecordedMalformedAndNothingIsApplied(string version)
    {
        var path = WriteFile(AttackBundles.Bytes(version));

        var run = await Sync().ImportFileAsync(path, null, false);

        Assert.Equal(SignalSyncOutcome.Malformed, run.Outcome);
        Assert.DoesNotContain(version, run.Error);
        Assert.Empty(Rows());
        Assert.Equal(SignalSyncOutcome.Malformed, Assert.Single(Runs()).Outcome);
    }

    [Theory]
    [InlineData(ArabicIndicVersion)]
    [InlineData(FullwidthVersion)]
    public async Task TestAnIndexVersionInNonAsciiDigitsIsIgnoredAndTheBundleDecides(string version)
    {
        await AppliedAsync("17.0");
        _feed.Index = new OutboundHttpResponse { StatusCode = 200, Body = AttackBundles.Index(version) };
        _feed.Serve(AttackBundles.Bytes("17.1"));
        _now = T0.AddDays(7);

        var run = await Sync().SyncAsync();

        Assert.Equal((SignalSyncOutcome.Succeeded, "17.1"), (run!.Outcome, run.CatalogueVersion));
        Assert.Equal(2, _feed.Downloads.Count);
        Assert.Equal([SignalSyncOutcome.Succeeded, SignalSyncOutcome.Succeeded], Runs().Select(r => r.Outcome));
    }

    [Fact]
    public async Task TestAStreamThatCannotSeekIsRefusedAsNotARegularFileAndRecorded()
    {
        var service = Sync();
        service.OpenFile = _ => new PipeLikeStream(AttackBundles.Bytes("17.1"));

        var run = await service.ImportFileAsync(WriteFile(AttackBundles.Bytes("17.1")), null, false);

        Assert.Equal(SignalSyncOutcome.Unavailable, run.Outcome);
        Assert.Contains("regular file", run.Error);
        Assert.Empty(Rows());
        Assert.Equal(SignalSyncOutcome.Unavailable, Assert.Single(Runs()).Outcome);
    }

    [Fact]
    public async Task TestAnEndlessStreamIsReadNoFurtherThanTheCeilingAndRefused()
    {
        var endless = new EndlessZeroStream();
        var service = Sync();
        service.OpenFile = _ => endless;

        var run = await service.ImportFileAsync(WriteFile(AttackBundles.Bytes("17.1")), null, false);

        Assert.Equal(SignalSyncOutcome.Malformed, run.Outcome);
        Assert.Contains("128 MiB", run.Error);
        Assert.True(endless.BytesRead <= AttackCatalogueSyncService.MaxBundleBytes + 1 + 81_920,
            $"read {endless.BytesRead} bytes");
        Assert.Empty(Rows());
        Assert.Equal(SignalSyncOutcome.Malformed, Assert.Single(Runs()).Outcome);
    }

    [Fact]
    public async Task TestAnOpenThatNeverReturnsIsGivenUpOnAndRecorded()
    {
        using var release = new ManualResetEventSlim();
        var service = Sync();
        service.OpenTimeout = TimeSpan.FromMilliseconds(100);
        service.OpenFile = _ =>
        {
            release.Wait(TimeSpan.FromSeconds(5));
            return new MemoryStream(AttackBundles.Bytes("17.1"));
        };

        var run = await service.ImportFileAsync(WriteFile(AttackBundles.Bytes("17.1")), null, false);
        release.Set();

        Assert.Equal(SignalSyncOutcome.Unavailable, run.Outcome);
        Assert.Contains("regular file", run.Error);
        Assert.Empty(Rows());
    }

    [Fact]
    public async Task TestAReadThatFailsIsRecordedUnavailableWithoutTheExceptionText()
    {
        var service = Sync();
        service.OpenFile = _ => new ThrowingStream(new IOException("device /secret/mount went away"));

        var run = await service.ImportFileAsync(WriteFile(AttackBundles.Bytes("17.1")), null, false);

        Assert.Equal(SignalSyncOutcome.Unavailable, run.Outcome);
        Assert.DoesNotContain("secret", run.Error);
        Assert.Equal(SignalSyncOutcome.Unavailable, Assert.Single(Runs()).Outcome);
    }

    [Fact]
    public async Task TestAnUnexpectedFailureWhileReadingIsRecordedMalformedWithoutTheExceptionText()
    {
        var service = Sync();
        service.OpenFile = _ => new ThrowingStream(new InvalidOperationException("boom at /secret/path"));

        var run = await service.ImportFileAsync(WriteFile(AttackBundles.Bytes("17.1")), null, false);

        Assert.Equal(SignalSyncOutcome.Malformed, run.Outcome);
        Assert.DoesNotContain("secret", run.Error);
        Assert.DoesNotContain("boom", run.Error);
        Assert.Empty(Rows());
        Assert.Equal(SignalSyncOutcome.Malformed, Assert.Single(Runs()).Outcome);
    }

    [Fact]
    public void TestTheServiceIsInTheSharedGraph() =>
        Assert.IsType<AttackCatalogueSyncService>(GetService<IAttackCatalogueSyncService>());
}
