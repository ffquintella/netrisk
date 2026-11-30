using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using JetBrains.Annotations;
using Serilog;
using ServerServices.Http;
using ServerServices.Interfaces;
using Xunit;

namespace ServerServices.Tests.Http;

/// <summary>
/// T397 (S57): <see cref="OutboundHttpClient.DownloadToFileAsync"/> keeps the seam's guarantees on the binary path,
/// observed against a real socket: the cap holds while reading, a redirect is not followed, the URL policy runs before any
/// connection, and the destination holds the whole body or nothing.
/// </summary>
[TestSubject(typeof(OutboundHttpClient))]
public class OutboundHttpClientDownloadTest : IDisposable
{
    private static readonly ILogger Log = new LoggerConfiguration().CreateLogger();

    private readonly string _directory = Directory.CreateTempSubdirectory("nr-download-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch (IOException) { }
        GC.SuppressFinalize(this);
    }

    private static OutboundHttpClient Client(bool blockPrivateNetworks = false) =>
        new(Log, new OutboundUrlPolicy(Log, blockPrivateNetworks));

    private string Destination => Path.Combine(_directory, "package.zip");

    private OutboundDownloadRequest Request(string url, long maxBytes = 1024 * 1024) => new()
    {
        Url = url, DestinationPath = Destination, MaxBytes = maxBytes, Timeout = TimeSpan.FromSeconds(10)
    };

    private void AssertNothingWasKept() =>
        Assert.Empty(Directory.EnumerateFileSystemEntries(_directory));

    [Fact]
    public async Task WritesTheWholeBodyToTheDestination()
    {
        var body = RandomNumberGenerator.GetBytes(300_000);
        using var server = new LoopbackHttpServer(LoopbackHttpServer.Fixed(body, declareLength: false));
        using var client = Client();

        var response = await client.DownloadToFileAsync(Request(server.Url, maxBytes: body.Length));

        Assert.Equal(200, response.StatusCode);
        Assert.True(response.IsSuccess);
        Assert.Equal(Path.GetFullPath(Destination), response.FilePath);
        Assert.Equal(body.Length, response.BytesWritten);
        Assert.Equal(body, await File.ReadAllBytesAsync(Destination));
        Assert.Equal([Path.GetFullPath(Destination)], Directory.GetFiles(_directory).Select(Path.GetFullPath));
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Destination));
    }

    /// <summary>A body with no declared length is abandoned one read past the cap: nothing is kept, not even a part file.</summary>
    [Fact]
    public async Task StopsReadingAtTheCap()
    {
        using var server = new LoopbackHttpServer(LoopbackHttpServer.Fixed(new byte[8 * 1024 * 1024], declareLength: false));
        using var client = Client();

        var response = await client.DownloadToFileAsync(Request(server.Url, maxBytes: 64 * 1024));

        Assert.Equal(0, response.StatusCode);
        Assert.True(response.ExceededSizeLimit);
        Assert.Null(response.FilePath);
        Assert.Contains("limit", response.TransportError!, StringComparison.OrdinalIgnoreCase);
        AssertNothingWasKept();
    }

    [Fact]
    public async Task RefusesADeclaredLengthOverTheCapBeforeReading()
    {
        using var server = new LoopbackHttpServer(LoopbackHttpServer.Fixed(new byte[200_000]));
        using var client = Client();

        var response = await client.DownloadToFileAsync(Request(server.Url, maxBytes: 199_999));

        Assert.Equal(0, response.StatusCode);
        Assert.True(response.ExceededSizeLimit);
        AssertNothingWasKept();
    }

    [Fact]
    public async Task AcceptsABodyExactlyAtTheCap()
    {
        var body = RandomNumberGenerator.GetBytes(4096);
        using var server = new LoopbackHttpServer(LoopbackHttpServer.Fixed(body, declareLength: false));
        using var client = Client();

        var response = await client.DownloadToFileAsync(Request(server.Url, maxBytes: 4096));

        Assert.True(response.IsSuccess);
        Assert.Equal(body, await File.ReadAllBytesAsync(Destination));
    }

    /// <summary>A 302 is answered as a 302: the Location is never requested and nothing is written.</summary>
    [Fact]
    public async Task RefusesARedirect()
    {
        using var server = new LoopbackHttpServer(async (line, output, ct) =>
        {
            var status = line.Contains("/elsewhere") ? "200 OK" : "302 Found";
            await LoopbackHttpServer.Fixed("payload"u8.ToArray(), status, extraHeaders: "Location: /elsewhere\r\n")(line, output, ct);
        });
        using var client = Client();

        var response = await client.DownloadToFileAsync(Request(server.Url + "start"));

        Assert.Equal(302, response.StatusCode);
        Assert.False(response.IsSuccess);
        Assert.Null(response.FilePath);
        Assert.Equal(["GET /start HTTP/1.1"], server.RequestLines.ToArray());
        AssertNothingWasKept();
    }

    [Fact]
    public async Task ANonSuccessStatusWritesNothing()
    {
        using var server = new LoopbackHttpServer(LoopbackHttpServer.Fixed("{\"error\":\"x\"}"u8.ToArray(), "404 Not Found"));
        using var client = Client();

        var response = await client.DownloadToFileAsync(Request(server.Url));

        Assert.Equal(404, response.StatusCode);
        Assert.Null(response.FilePath);
        AssertNothingWasKept();
    }

    /// <summary>The policy runs before connecting: a refused destination never sees a connection.</summary>
    [Theory]
    [InlineData(true, "LOOPBACK")]
    [InlineData(false, "http://169.254.169.254/latest/meta-data/")]
    [InlineData(false, "file:///etc/passwd")]
    public async Task AppliesTheUrlPolicy(bool blockPrivateNetworks, string url)
    {
        using var server = new LoopbackHttpServer(LoopbackHttpServer.Fixed("payload"u8.ToArray()));
        using var client = Client(blockPrivateNetworks);

        var response = await client.DownloadToFileAsync(Request(url == "LOOPBACK" ? server.Url : url));

        Assert.Equal(0, response.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace(response.TransportError));
        Assert.Equal(0, server.Connections);
        AssertNothingWasKept();
    }

    [Fact]
    public async Task NeverOverwritesAnExistingDestination()
    {
        await File.WriteAllTextAsync(Destination, "already here");
        using var server = new LoopbackHttpServer(LoopbackHttpServer.Fixed("payload"u8.ToArray()));
        using var client = Client();

        var response = await client.DownloadToFileAsync(Request(server.Url));

        Assert.Equal(0, response.StatusCode);
        Assert.Equal("already here", await File.ReadAllTextAsync(Destination));
        Assert.Equal(0, server.Connections);
    }

    [Fact]
    public async Task AnUnreachableHostIsAResultNotAnException()
    {
        int port;
        using (var probe = new LoopbackHttpServer(LoopbackHttpServer.Fixed([]))) port = probe.Port;
        using var client = Client();

        var response = await client.DownloadToFileAsync(Request($"http://127.0.0.1:{port}/"));

        Assert.Equal(0, response.StatusCode);
        Assert.True(response.IsRetryable);
        AssertNothingWasKept();
    }

    [Fact]
    public async Task SendsTheRequestHeaders()
    {
        string? seen = null;
        using var server = new LoopbackHttpServer(async (line, output, ct) =>
        {
            seen = line;
            await LoopbackHttpServer.Fixed("x"u8.ToArray(), "304 Not Modified")(line, output, ct);
        });
        using var client = Client();

        var request = Request(server.Url + "plugins/sync/packages/ABC");
        request.Headers["Authorization"] = "Bearer nrk_test_value";
        var response = await client.DownloadToFileAsync(request);

        Assert.Equal(304, response.StatusCode);
        Assert.Null(response.FilePath);
        Assert.Equal("GET /plugins/sync/packages/ABC HTTP/1.1", seen);
        Assert.Contains("Authorization: Bearer nrk_test_value\r\n", Assert.Single(server.RequestHeads));
    }

    [Fact]
    public void ANonPositiveCapIsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Request("http://127.0.0.1/", maxBytes: 0));
    }
}
