using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using JetBrains.Annotations;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using ServerServices.Http;
using ServerServices.Interfaces;
using Xunit;

namespace ServerServices.Tests.Http;

/// <summary>
/// T397 (S57 decision 3): the leaf-certificate SHA-256 pin on <see cref="OutboundHttpClient"/>, observed against real TLS
/// handshakes with self-signed certificates no store trusts.
/// </summary>
[TestSubject(typeof(LeafCertificatePins))]
public class CertificatePinTest : IDisposable
{
    private readonly List<LogEvent> _events = new();
    private readonly ILogger _log;
    private readonly string _directory = Directory.CreateTempSubdirectory("nr-pin-").FullName;

    public CertificatePinTest() =>
        _log = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(new CollectingSink(_events)).CreateLogger();

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch (IOException) { }
        GC.SuppressFinalize(this);
    }

    private OutboundHttpClient Client() => new(_log, new OutboundUrlPolicy(_log, blockPrivateNetworks: false));

    private static string Hex(X509Certificate2 certificate) => Convert.ToHexString(SHA256.HashData(certificate.RawData));

    private static string Colons(string hex) => string.Join(':', Enumerable.Range(0, hex.Length / 2).Select(i => hex.Substring(i * 2, 2)));

    private static string OtherPin() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    private static LeafCertificatePins Pins(string configured)
    {
        Assert.True(LeafCertificatePins.TryParse(configured, out var pins, out var error), error);
        return pins!;
    }

    private static LoopbackHttpServer Server(X509Certificate2 certificate) =>
        new(LoopbackHttpServer.Fixed("{}"u8.ToArray()), certificate);

    private static Task<OutboundHttpResponse> Get(OutboundHttpClient client, string url, LeafCertificatePins? pins,
        bool allowInvalid = false) =>
        client.SendAsync(new OutboundHttpRequest
        {
            Method = "GET", Url = url, Timeout = TimeSpan.FromSeconds(10), CertificatePins = pins,
            AllowInvalidCertificate = allowInvalid,
            Headers = { ["Authorization"] = "Bearer nrk_KEYID_supersecretvalue" }
        });

    // --- the handshake -----------------------------------------------------------------------------------------------

    /// <summary>[R] A self-signed leaf whose hash is not pinned is refused, and the caller learns what was presented.</summary>
    [Fact]
    public async Task APinMismatchIsRefused()
    {
        var certificate = LoopbackHttpServer.SelfSigned();
        var presented = Hex(certificate);
        using var server = Server(certificate);
        using var client = Client();

        var response = await Get(client, server.Url, Pins(OtherPin()));

        Assert.Equal(0, response.StatusCode);
        Assert.True(response.CertificatePinMismatch);
        Assert.Equal(Colons(presented), response.PresentedCertificateSha256);
        Assert.Contains("pin", response.TransportError!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("supersecretvalue", response.TransportError!, StringComparison.Ordinal);
    }

    /// <summary>
    /// One Error naming the host and both fingerprints, once per distinct presented certificate; the request's headers
    /// never appear in any event.
    /// </summary>
    [Fact]
    public async Task AMismatchIsLoggedOnceWithBothFingerprintsAndNothingElse()
    {
        var certificate = LoopbackHttpServer.SelfSigned();
        var presented = Colons(Hex(certificate));
        var expected = OtherPin();
        using var server = Server(certificate);
        using var client = Client();

        await Get(client, server.Url, Pins(expected));
        await Get(client, server.Url, Pins(expected));

        var error = Assert.Single(_events, e => e.Level >= LogEventLevel.Error);
        var line = error.RenderMessage();
        Assert.Contains(presented, line, StringComparison.Ordinal);
        Assert.Contains(Colons(expected), line, StringComparison.Ordinal);
        Assert.Contains("127.0.0.1", line, StringComparison.Ordinal);
        Assert.DoesNotContain(_events, e => e.Level == LogEventLevel.Warning && e.RenderMessage().Contains("127.0.0.1"));
        Assert.DoesNotContain(_events, e => e.RenderMessage().Contains("supersecretvalue", StringComparison.Ordinal) ||
                                            e.Properties.Values.Any(v => v.ToString().Contains("supersecretvalue")));
    }

    [Fact]
    public async Task AMatchingPinIsAcceptedDespiteAnUntrustedChainOrNameMismatch()
    {
        var certificate = LoopbackHttpServer.SelfSigned("api.example.test", includeLoopback: false);
        var pin = Hex(certificate);
        using var server = Server(certificate);
        using var client = Client();

        var withoutPin = await Get(client, server.Url, null);
        var pinned = await Get(client, server.Url, Pins(pin.ToLowerInvariant()));

        Assert.Equal(0, withoutPin.StatusCode);
        Assert.Equal(200, pinned.StatusCode);
        Assert.Equal("{}", pinned.Body);
        Assert.False(pinned.CertificatePinMismatch);
        Assert.Equal(Colons(pin), pinned.PresentedCertificateSha256);
    }

    [Fact]
    public async Task EitherOfTwoPinsIsAcceptedAndAThirdIsRejected()
    {
        var certificate = LoopbackHttpServer.SelfSigned();
        var pin = Colons(Hex(certificate));
        using var server = Server(certificate);
        using var client = Client();

        Assert.Equal(200, (await Get(client, server.Url, Pins($"{pin},{OtherPin()}"))).StatusCode);
        Assert.Equal(200, (await Get(client, server.Url, Pins($"{OtherPin()}, {pin}"))).StatusCode);
        Assert.True((await Get(client, server.Url, Pins($"{OtherPin()},{OtherPin()}"))).CertificatePinMismatch);

        Assert.False(LeafCertificatePins.TryParse($"{pin},{OtherPin()},{OtherPin()}", out var three, out var error));
        Assert.Null(three);
        Assert.Contains("two", error!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task WithoutAPinTheTrustStoreDecides()
    {
        using var server = Server(LoopbackHttpServer.SelfSigned());
        using var client = Client();

        var response = await Get(client, server.Url, null);

        Assert.Equal(0, response.StatusCode);
        Assert.False(response.CertificatePinMismatch);
        Assert.Null(response.PresentedCertificateSha256);
        Assert.Contains("certificate", response.TransportError!, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The pin also guards the binary path: a mismatch downloads nothing, a match downloads the body.</summary>
    [Fact]
    public async Task TheDownloadIsPinnedToo()
    {
        var certificate = LoopbackHttpServer.SelfSigned();
        var pin = Hex(certificate);
        using var server = Server(certificate);
        using var client = Client();

        var refused = await client.DownloadToFileAsync(new OutboundDownloadRequest
        {
            Url = server.Url, DestinationPath = Path.Combine(_directory, "a.zip"), MaxBytes = 1024,
            CertificatePins = Pins(OtherPin())
        });
        var accepted = await client.DownloadToFileAsync(new OutboundDownloadRequest
        {
            Url = server.Url, DestinationPath = Path.Combine(_directory, "b.zip"), MaxBytes = 1024,
            CertificatePins = Pins(pin)
        });

        Assert.True(refused.CertificatePinMismatch);
        Assert.Null(refused.FilePath);
        Assert.True(accepted.IsSuccess);
        Assert.Equal(["b.zip"], Directory.GetFiles(_directory).Select(Path.GetFileName));
    }

    /// <summary>No switch disables validation on a pinned request, and a pin over plain HTTP authenticates nothing.</summary>
    [Fact]
    public async Task APinnedRequestMustUseHttpsAndCannotDisableValidation()
    {
        var certificate = LoopbackHttpServer.SelfSigned();
        var pins = Pins(Hex(certificate));
        using var tls = Server(certificate);
        using var plain = new LoopbackHttpServer(LoopbackHttpServer.Fixed("{}"u8.ToArray()));
        using var client = Client();

        var overHttp = await Get(client, plain.Url, pins);
        var relaxed = await Get(client, tls.Url, Pins(OtherPin()), allowInvalid: true);
        var download = await client.DownloadToFileAsync(new OutboundDownloadRequest
        {
            Url = plain.Url, DestinationPath = Path.Combine(_directory, "c.zip"), MaxBytes = 1024, CertificatePins = pins
        });

        Assert.Equal(0, overHttp.StatusCode);
        Assert.Equal(0, relaxed.StatusCode);
        Assert.Equal(0, download.StatusCode);
        Assert.Equal(0, plain.Connections);
        Assert.Equal(0, tls.Connections);
        Assert.Empty(Directory.GetFiles(_directory));
    }

    // --- parsing -----------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    [InlineData("0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDE")]
    [InlineData("0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0")]
    [InlineData("0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEG")]
    [InlineData("0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF,")]
    [InlineData("0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF,,0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF")]
    [InlineData("0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF;0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF")]
    [InlineData("A,B,C")]
    public void AnInvalidPinStringIsRejected(string configured)
    {
        Assert.False(LeafCertificatePins.TryParse(configured, out var pins, out var error));
        Assert.Null(pins);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void ColonsCaseAndSpacesAreIgnored()
    {
        var hex = OtherPin();
        var pins = Pins($" {Colons(hex).ToLowerInvariant()} ");

        Assert.Equal([Colons(hex)], pins.Fingerprints);
        Assert.True(pins.Matches(Convert.FromHexString(hex)));
        Assert.False(pins.Matches(RandomNumberGenerator.GetBytes(32)));
        Assert.False(pins.Matches(Convert.FromHexString(hex).AsSpan(0, 31)));
    }

    /// <summary>The comparison goes through <see cref="CryptographicOperations.FixedTimeEquals"/> and nothing else.</summary>
    [Fact]
    public void ComparesTheHashInFixedTime()
    {
        var matches = typeof(LeafCertificatePins).GetMethod(nameof(LeafCertificatePins.Matches),
            [typeof(ReadOnlySpan<byte>)])!;

        var called = CalledMethods(matches);

        Assert.Contains(called, m => m.DeclaringType == typeof(CryptographicOperations) &&
                                     m.Name == nameof(CryptographicOperations.FixedTimeEquals));
        Assert.DoesNotContain(called, m => m.Name is "SequenceEqual" or "Equals" or "op_Equality" or "CompareTo" or "Compare");
    }

    /// <summary>The methods a method's IL calls, read from its call and callvirt tokens.</summary>
    private static List<MethodBase> CalledMethods(MethodInfo method)
    {
        var il = method.GetMethodBody()!.GetILAsByteArray()!;
        var called = new List<MethodBase>();

        for (var i = 0; i + 4 < il.Length; i++)
        {
            if (il[i] is not (0x28 or 0x6F)) continue;
            try
            {
                var resolved = method.Module.ResolveMethod(BitConverter.ToInt32(il, i + 1));
                if (resolved is not null) called.Add(resolved);
            }
            catch (ArgumentException)
            {
                // Not a method token: a byte that only looks like a call opcode.
            }
        }

        return called;
    }

    private sealed class CollectingSink(List<LogEvent> events) : ILogEventSink
    {
        public void Emit(LogEvent logEvent)
        {
            lock (events) events.Add(logEvent);
        }
    }
}
