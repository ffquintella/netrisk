using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using GUIClient.Tools.ServerConnection;
using JetBrains.Annotations;
using Xunit;

namespace GUIClient.Tests.Tools.ServerConnection;

/// <summary>
/// T700: each step of the connection check, over loopback servers and an injected name resolution; no test leaves this
/// machine. The proxy is always given, so a proxy configured on the build host changes nothing.
/// </summary>
[TestSubject(typeof(ConnectionDiagnostics))]
public class ConnectionDiagnosticsTest
{
    private static readonly WebProxy NoProxy = new();
    private static readonly string Pong = LoopbackServer.Http(200, "Pong", "Content-Type: text/plain");
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static ConnectionDiagnostics Diagnostics(TimeSpan? timeout = null, IWebProxy? proxy = null,
        Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null) =>
        new(timeout ?? TimeSpan.FromSeconds(20), proxy ?? NoProxy, resolve ?? ((_, _) => Task.FromResult(new[] { IPAddress.Loopback })));

    private static Task<ConnectionReport> RunAsync(string url, bool allowInvalid = false, ConnectionDiagnostics? diagnostics = null) =>
        (diagnostics ?? Diagnostics()).RunAsync(new ConnectionSettings(url, allowInvalid), null, Token);

    private static ConnectionStageResult Stage(ConnectionReport report, ConnectionStage stage) =>
        report.Stages.Single(s => s.Stage == stage);

    /// <summary>The run stopped at <paramref name="stage"/>, for one reason, and nothing after it was tried.</summary>
    private static void AssertStoppedAt(ConnectionReport report, ConnectionStage stage, ConnectionFinding finding)
    {
        Assert.False(report.Succeeded);
        Assert.Equal(stage, report.FirstFailure!.Stage);
        Assert.Equal([finding], report.FirstFailure.Findings);
        Assert.Equal(Enum.GetValues<ConnectionStage>(), report.Stages.Select(s => s.Stage));
        Assert.All(report.Stages.Where(s => s.Stage > stage), s =>
        {
            Assert.Equal(ConnectionStageStatus.Skipped, s.Status);
            Assert.Equal([ConnectionFinding.NotReached], s.Findings);
        });
    }

    // ---- address and DNS -------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("")]
    [InlineData("app.example.com")]
    [InlineData("ftp://app.example.com")]
    [InlineData("https://")]
    public async Task AMalformedAddressStopsBeforeAnythingIsLookedUp(string url)
    {
        var report = await RunAsync(url, diagnostics: Diagnostics(resolve: (_, _) => throw new InvalidOperationException("looked up")));

        AssertStoppedAt(report, ConnectionStage.Url, ConnectionFinding.UrlMalformed);
    }

    [Theory]
    [InlineData(SocketError.HostNotFound, ConnectionFinding.DnsNotFound)]
    [InlineData(SocketError.NoData, ConnectionFinding.DnsNotFound)]
    [InlineData(SocketError.TryAgain, ConnectionFinding.DnsUnavailable)]
    public async Task AFailedLookupTellsAnUnknownNameFromADeadResolver(SocketError error, ConnectionFinding finding)
    {
        var report = await RunAsync("https://app.example.com:5443",
            diagnostics: Diagnostics(resolve: (_, _) => throw new SocketException((int)error)));

        AssertStoppedAt(report, ConnectionStage.Dns, finding);
        Assert.Contains("app.example.com", Stage(report, ConnectionStage.Dns).Detail);
    }

    [Fact]
    public async Task ALookupThatNeverAnswersEndsAtTheStageTimeoutEvenIfItIgnoresItsToken()
    {
        var never = new TaskCompletionSource<IPAddress[]>();

        var report = await RunAsync("https://app.example.com",
            diagnostics: Diagnostics(TimeSpan.FromMilliseconds(200), resolve: (_, _) => never.Task));

        AssertStoppedAt(report, ConnectionStage.Dns, ConnectionFinding.DnsUnavailable);
        Assert.InRange(Stage(report, ConnectionStage.Dns).Elapsed, TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task AnAddressThatIsAnIpNeedsNoLookup()
    {
        using var server = new LoopbackServer(Pong);

        var report = await RunAsync($"http://127.0.0.1:{server.Port}",
            diagnostics: Diagnostics(resolve: (_, _) => throw new InvalidOperationException("looked up")));

        Assert.True(report.Succeeded);
        Assert.Equal("127.0.0.1", Stage(report, ConnectionStage.Dns).Detail);
    }

    // ---- TCP -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AClosedPortIsReportedAsRefused()
    {
        var report = await RunAsync($"https://app.example.com:{LoopbackServer.ClosedPort()}");

        AssertStoppedAt(report, ConnectionStage.Tcp, ConnectionFinding.TcpRefused);
    }

    /// <summary>The errors a loopback connection cannot be made to raise.</summary>
    [Theory]
    [InlineData(SocketError.ConnectionRefused, ConnectionFinding.TcpRefused)]
    [InlineData(SocketError.TimedOut, ConnectionFinding.TcpTimeout)]
    [InlineData(SocketError.HostUnreachable, ConnectionFinding.TcpUnreachable)]
    [InlineData(SocketError.NetworkUnreachable, ConnectionFinding.TcpUnreachable)]
    [InlineData(SocketError.AccessDenied, ConnectionFinding.TcpFailed)]
    public void ASocketErrorMapsToItsFinding(SocketError error, ConnectionFinding finding) =>
        Assert.Equal(finding, ConnectionDiagnostics.FindingFor(error));

    // ---- TLS -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AnUntrustedCertificateStopsTheRunBeforeAnyRequestIsSent()
    {
        using var server = new LoopbackServer(Pong, LoopbackServer.SelfSigned("app.example.com", Now.AddDays(-1), Now.AddDays(30)));

        var report = await RunAsync($"https://app.example.com:{server.Port}");

        AssertStoppedAt(report, ConnectionStage.Tls, ConnectionFinding.CertificateUntrusted);
        Assert.Contains("CN=app.example.com", Stage(report, ConnectionStage.Tls).Detail);
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task TheOptInLetsAnInvalidCertificateThroughAndStillSaysSo()
    {
        using var server = new LoopbackServer(Pong, LoopbackServer.SelfSigned("app.example.com", Now.AddDays(-1), Now.AddDays(30)));

        var report = await RunAsync($"https://app.example.com:{server.Port}", allowInvalid: true);

        // The HTTP step resolves the name itself, so only the TLS step is asserted for a name that is not on this machine.
        var tls = Stage(report, ConnectionStage.Tls);
        Assert.Equal(ConnectionStageStatus.Warning, tls.Status);
        Assert.Equal([ConnectionFinding.CertificateAccepted, ConnectionFinding.CertificateUntrusted], tls.Findings);
    }

    [Fact]
    public async Task WithTheOptInARunOverTlsReachesTheApi()
    {
        using var server = new LoopbackServer(Pong, LoopbackServer.SelfSigned("localhost", Now.AddDays(-1), Now.AddDays(30)));

        Assert.True((await RunAsync($"https://localhost:{server.Port}", allowInvalid: true)).Succeeded);
        Assert.False((await RunAsync($"https://localhost:{server.Port}", allowInvalid: false)).Succeeded);
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task AnExpiredCertificateIsReportedAsExpired()
    {
        using var server = new LoopbackServer(Pong, LoopbackServer.SelfSigned("app.example.com", Now.AddDays(-30), Now.AddDays(-2)));

        var tls = Stage(await RunAsync($"https://app.example.com:{server.Port}"), ConnectionStage.Tls);

        Assert.Equal(ConnectionStageStatus.Failed, tls.Status);
        Assert.Contains(ConnectionFinding.CertificateExpired, tls.Findings);
        Assert.DoesNotContain(ConnectionFinding.CertificateNameMismatch, tls.Findings);
    }

    [Fact]
    public async Task ACertificateForAnotherNameIsReportedAsAMismatch()
    {
        using var server = new LoopbackServer(Pong, LoopbackServer.SelfSigned("other.example.com", Now.AddDays(-1), Now.AddDays(30)));

        var tls = Stage(await RunAsync($"https://app.example.com:{server.Port}"), ConnectionStage.Tls);

        Assert.Equal(ConnectionStageStatus.Failed, tls.Status);
        Assert.Contains(ConnectionFinding.CertificateNameMismatch, tls.Findings);
        Assert.DoesNotContain(ConnectionFinding.CertificateExpired, tls.Findings);
    }

    [Fact]
    public async Task HttpsToAPortThatDoesNotSpeakItIsNotACertificateProblem()
    {
        using var server = new LoopbackServer(string.Empty);

        var report = await RunAsync($"https://app.example.com:{server.Port}", diagnostics: Diagnostics(TimeSpan.FromSeconds(3)));

        AssertStoppedAt(report, ConnectionStage.Tls, ConnectionFinding.TlsFailed);
    }

    /// <summary>Every problem is listed: correcting one only to meet the next is a wasted visit to the administrator.</summary>
    [Theory]
    [InlineData(SslPolicyErrors.None, X509ChainStatusFlags.NoError)]
    [InlineData(SslPolicyErrors.RemoteCertificateNameMismatch, X509ChainStatusFlags.NoError,
        ConnectionFinding.CertificateNameMismatch)]
    [InlineData(SslPolicyErrors.RemoteCertificateChainErrors, X509ChainStatusFlags.NotTimeValid,
        ConnectionFinding.CertificateExpired)]
    [InlineData(SslPolicyErrors.RemoteCertificateChainErrors, X509ChainStatusFlags.UntrustedRoot,
        ConnectionFinding.CertificateUntrusted)]
    [InlineData(SslPolicyErrors.RemoteCertificateChainErrors, X509ChainStatusFlags.PartialChain,
        ConnectionFinding.CertificateUntrusted)]
    [InlineData(SslPolicyErrors.RemoteCertificateChainErrors, X509ChainStatusFlags.NoError,
        ConnectionFinding.CertificateUntrusted)]
    [InlineData(SslPolicyErrors.RemoteCertificateNotAvailable, X509ChainStatusFlags.NoError,
        ConnectionFinding.CertificateUntrusted)]
    [InlineData(SslPolicyErrors.RemoteCertificateNameMismatch | SslPolicyErrors.RemoteCertificateChainErrors,
        X509ChainStatusFlags.NotTimeValid | X509ChainStatusFlags.UntrustedRoot,
        ConnectionFinding.CertificateNameMismatch, ConnectionFinding.CertificateExpired, ConnectionFinding.CertificateUntrusted)]
    public void CertificateErrorsMapToEveryProblemTheyName(SslPolicyErrors errors, X509ChainStatusFlags chain,
        params ConnectionFinding[] expected) =>
        Assert.Equal(expected, ConnectionDiagnostics.CertificateProblems(errors, chain));

    // ---- the API's answer ------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("")]
    [InlineData("/")]
    public async Task AServerThatAnswersPongPassesAndIsAskedOnlyThatAnonymously(string suffix)
    {
        using var server = new LoopbackServer(Pong);
        var seen = new List<ConnectionStage>();

        var report = await Diagnostics().RunAsync(
            new ConnectionSettings($"http://user:secret@127.0.0.1:{server.Port}{suffix}", false), s => seen.Add(s.Stage), Token);

        Assert.True(report.Succeeded);
        Assert.Equal(Enum.GetValues<ConnectionStage>(), seen);
        Assert.Equal(ConnectionStageStatus.Passed, Stage(report, ConnectionStage.Ping).Status);
        Assert.Equal([ConnectionFinding.PlainHttp], Stage(report, ConnectionStage.Tls).Findings);

        var request = Assert.Single(server.Requests);
        Assert.StartsWith("GET /System/Ping HTTP/1.1\r\n", request);
        Assert.DoesNotContain("Authorization", request, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Cookie", request, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret", request);
    }

    [Theory]
    [InlineData(200, ConnectionFinding.HttpNotNetRisk)]
    [InlineData(404, ConnectionFinding.HttpNotNetRisk)]
    [InlineData(407, ConnectionFinding.ProxyAuthenticationRequired)]
    [InlineData(500, ConnectionFinding.HttpStatus)]
    [InlineData(502, ConnectionFinding.HttpServerUnavailable)]
    [InlineData(503, ConnectionFinding.HttpServerUnavailable)]
    [InlineData(504, ConnectionFinding.HttpServerUnavailable)]
    public async Task AnyOtherAnswerIsNamedAndItsBodyIsNeverQuoted(int status, ConnectionFinding finding)
    {
        using var server = new LoopbackServer(LoopbackServer.Http(status, "<html>session=abc123</html>", "Content-Type: text/html"));

        var report = await RunAsync($"http://127.0.0.1:{server.Port}");

        AssertStoppedAt(report, ConnectionStage.Ping, finding);
        Assert.Contains(status.ToString(), report.FirstFailure!.Detail);
        Assert.DoesNotContain("abc123", report.FirstFailure.Detail);
    }

    [Fact]
    public async Task ARedirectIsReportedWithoutItsQueryAndIsNotFollowed()
    {
        using var target = new LoopbackServer(Pong);
        using var server = new LoopbackServer(LoopbackServer.Http(302, "", $"Location: http://127.0.0.1:{target.Port}/signin?state=abc123"));

        var report = await RunAsync($"http://127.0.0.1:{server.Port}");

        AssertStoppedAt(report, ConnectionStage.Ping, ConnectionFinding.HttpRedirected);
        Assert.Contains($"http://127.0.0.1:{target.Port}/signin", report.FirstFailure!.Detail);
        Assert.DoesNotContain("abc123", report.FirstFailure.Detail);
        Assert.Empty(target.Requests);
    }

    [Fact]
    public async Task AServerThatAcceptsAndSaysNothingTimesOut()
    {
        using var server = new LoopbackServer(answer: null);

        var report = await RunAsync($"http://127.0.0.1:{server.Port}", diagnostics: Diagnostics(TimeSpan.FromSeconds(1)));

        AssertStoppedAt(report, ConnectionStage.Ping, ConnectionFinding.HttpTimeout);
    }

    [Fact]
    public async Task AServerThatHangsUpIsAnInterruptedConnection()
    {
        using var server = new LoopbackServer(string.Empty);

        AssertStoppedAt(await RunAsync($"http://127.0.0.1:{server.Port}"), ConnectionStage.Ping, ConnectionFinding.HttpFailed);
    }

    // ---- proxy -----------------------------------------------------------------------------------------------------

    /// <summary>Behind a proxy this computer may be unable to resolve the server at all; that is not a failure.</summary>
    [Fact]
    public async Task ThroughAProxyTheDirectStepsAreSkippedAndTheAnswerDecides()
    {
        using var proxy = new LoopbackServer(Pong);

        var report = await RunAsync("http://app.example.com", diagnostics: Diagnostics(
            proxy: new WebProxy($"http://127.0.0.1:{proxy.Port}"),
            resolve: (_, _) => throw new SocketException((int)SocketError.HostNotFound)));

        Assert.True(report.Succeeded);
        Assert.All(new[] { ConnectionStage.Dns, ConnectionStage.Tcp, ConnectionStage.Tls }, stage =>
        {
            Assert.Equal(ConnectionStageStatus.Skipped, Stage(report, stage).Status);
            Assert.Equal([ConnectionFinding.ViaProxy], Stage(report, stage).Findings);
        });
        Assert.StartsWith("GET http://app.example.com/System/Ping", Assert.Single(proxy.Requests));
    }

    [Fact]
    public async Task AProxyThatCannotBeReachedIsNotBlamedOnTheServer()
    {
        var report = await RunAsync("http://app.example.com",
            diagnostics: Diagnostics(proxy: new WebProxy($"http://127.0.0.1:{LoopbackServer.ClosedPort()}")));

        AssertStoppedAt(report, ConnectionStage.Ping, ConnectionFinding.ProxyFailed);
    }

    // ---- cancellation and the probe --------------------------------------------------------------------------------

    [Fact]
    public async Task CancellingEndsTheRunInsteadOfReportingAFailure()
    {
        using var server = new LoopbackServer(answer: null);
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Diagnostics().RunAsync(new ConnectionSettings($"http://127.0.0.1:{server.Port}", false), null, cancel.Token));
    }

    [Fact]
    public async Task TheProbePassesOnPongWithOneRequest()
    {
        using var server = new LoopbackServer(Pong);

        var probe = await Diagnostics().ProbeAsync(new ConnectionSettings($"http://127.0.0.1:{server.Port}", false),
            TimeSpan.FromSeconds(10), Token);

        Assert.Equal(ConnectionStageStatus.Passed, probe.Status);
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task TheProbeFailsWithinItsOwnTimeout()
    {
        using var server = new LoopbackServer(answer: null);

        var probe = await Diagnostics().ProbeAsync(new ConnectionSettings($"http://127.0.0.1:{server.Port}", false),
            TimeSpan.FromMilliseconds(300), Token);

        Assert.Equal([ConnectionFinding.HttpTimeout], probe.Findings);
        Assert.True(probe.Elapsed < TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task TheProbeRefusesAnInvalidCertificateUnlessTheInstallationOptedIn()
    {
        using var server = new LoopbackServer(Pong, LoopbackServer.SelfSigned("localhost", Now.AddDays(-1), Now.AddDays(30)));
        var url = $"https://localhost:{server.Port}";

        var refused = await Diagnostics().ProbeAsync(new ConnectionSettings(url, false), TimeSpan.FromSeconds(10), Token);
        Assert.Equal([ConnectionFinding.CertificateRejected], refused.Findings);
        Assert.Empty(server.Requests);

        var accepted = await Diagnostics().ProbeAsync(new ConnectionSettings(url, true), TimeSpan.FromSeconds(10), Token);
        Assert.Equal(ConnectionStageStatus.Passed, accepted.Status);
    }

    [Fact]
    public async Task TheProbeOfAMalformedAddressFailsOnTheAddress()
    {
        var probe = await Diagnostics().ProbeAsync(new ConnectionSettings("app.example.com", false), TimeSpan.FromSeconds(1), Token);

        Assert.Equal(ConnectionStage.Url, probe.Stage);
        Assert.Equal([ConnectionFinding.UrlMalformed], probe.Findings);
    }
}
