using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using Tools.Security;

namespace GUIClient.Tools.ServerConnection;

public interface IConnectionDiagnostics
{
    /// <summary>
    /// Checks every step in order and stops at the first that fails; the rest are reported as not reached.
    /// <paramref name="onStage"/> is called on the caller's context as each step ends.
    /// </summary>
    /// <exception cref="OperationCanceledException"><paramref name="cancellation"/> was cancelled.</exception>
    Task<ConnectionReport> RunAsync(ConnectionSettings settings, Action<ConnectionStageResult>? onStage = null,
        CancellationToken cancellation = default);

    /// <summary>One request to <c>/System/Ping</c>: whether the client can work, not why it cannot.</summary>
    Task<ConnectionStageResult> ProbeAsync(ConnectionSettings settings, TimeSpan timeout,
        CancellationToken cancellation = default);
}

/// <summary>
/// Finds where the connection to the NetRisk API stops: address, DNS, TCP, TLS, then the API's own answer (T700).
///
/// Nothing here carries a credential: the only request is an anonymous <c>GET /System/Ping</c>. Certificates are judged
/// by <see cref="ServerCertificatePolicy"/> as in <c>RestService</c>, so a run succeeds only where the client itself
/// would connect. Redirects are not followed, as in <c>RestService</c>: an address that redirects does not work for the
/// client even when a browser gets through.
///
/// It uses <see cref="HttpClient"/> directly, not <c>IOutboundHttpClient</c>: that SSRF policy is the server's, and
/// refuses the private addresses a self-hosted NetRisk is normally reached at.
/// </summary>
public sealed class ConnectionDiagnostics : IConnectionDiagnostics
{
    /// <summary>How long each step may take in a full run.</summary>
    public static readonly TimeSpan DefaultStageTimeout = TimeSpan.FromSeconds(10);

    /// <summary>How long the start-up and login probes may take.</summary>
    public static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(5);

    /// <summary>"Pong" is four bytes; whatever else answers is not read further than this.</summary>
    private const int MaxAnswerBytes = 256;

    private readonly TimeSpan _stageTimeout;
    private readonly IWebProxy _proxy;
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _resolve;

    /// <param name="proxy">The proxy the client's requests use; the system's by default.</param>
    /// <param name="resolve">Name resolution; the system's by default.</param>
    public ConnectionDiagnostics(TimeSpan? stageTimeout = null, IWebProxy? proxy = null,
        Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null)
    {
        _stageTimeout = stageTimeout ?? DefaultStageTimeout;
        _proxy = proxy ?? HttpClient.DefaultProxy;
        _resolve = resolve ?? Dns.GetHostAddressesAsync;
    }

    private sealed record Outcome(ConnectionStageStatus Status, IReadOnlyList<ConnectionFinding> Findings, string? Detail)
    {
        public static Outcome Passed(string? detail) => new(ConnectionStageStatus.Passed, [], detail);

        public static Outcome Failed(ConnectionFinding finding, string? detail = null) =>
            new(ConnectionStageStatus.Failed, [finding], detail);
    }

    public async Task<ConnectionReport> RunAsync(ConnectionSettings settings,
        Action<ConnectionStageResult>? onStage = null, CancellationToken cancellation = default)
    {
        var startedAt = DateTime.UtcNow;
        var stages = new List<ConnectionStageResult>();

        // False when the run has to stop here.
        bool Add(ConnectionStageResult result)
        {
            stages.Add(result);
            onStage?.Invoke(result);
            return result.Status != ConnectionStageStatus.Failed;
        }

        ConnectionReport Finish()
        {
            foreach (var stage in Enum.GetValues<ConnectionStage>().Skip(stages.Count))
                Add(Skipped(stage, ConnectionFinding.NotReached));
            return new ConnectionReport(settings, startedAt, stages);
        }

        if (!Add(CheckUrl(settings.Url))) return Finish();
        var uri = new Uri(settings.Url.Trim());

        // Off the caller's thread: an automatic proxy script may take seconds to answer.
        var proxy = await Task.Run(() => ProxyFor(uri), cancellation);
        if (proxy != null)
        {
            // This computer may be unable to resolve or reach the server on its own and still work through the proxy.
            var through = $"{proxy.Host}:{proxy.Port}";
            Add(Skipped(ConnectionStage.Dns, ConnectionFinding.ViaProxy, through));
            Add(Skipped(ConnectionStage.Tcp, ConnectionFinding.ViaProxy, through));
            Add(Skipped(ConnectionStage.Tls, ConnectionFinding.ViaProxy, through));
        }
        else
        {
            IPAddress[] addresses = [];
            if (!Add(await TimedAsync(ConnectionStage.Dns, _stageTimeout, ConnectionFinding.DnsUnavailable,
                    async token =>
                    {
                        var (outcome, found) = await ResolveAsync(uri.IdnHost, token);
                        addresses = found;
                        return outcome;
                    }, cancellation))) return Finish();

            using var connection = new TcpClient();
            if (!Add(await TimedAsync(ConnectionStage.Tcp, _stageTimeout, ConnectionFinding.TcpTimeout,
                    token => ConnectAsync(connection, addresses, uri.Port, token), cancellation))) return Finish();

            if (!Add(await TimedAsync(ConnectionStage.Tls, _stageTimeout, ConnectionFinding.TlsFailed,
                    token => HandshakeAsync(connection, uri, settings.AllowInvalidCertificate, token), cancellation)))
                return Finish();
        }

        Add(await PingStageAsync(uri, settings.AllowInvalidCertificate, _stageTimeout, cancellation));
        return Finish();
    }

    public Task<ConnectionStageResult> ProbeAsync(ConnectionSettings settings, TimeSpan timeout,
        CancellationToken cancellation = default)
    {
        var address = CheckUrl(settings.Url);
        return address.Status == ConnectionStageStatus.Failed
            ? Task.FromResult(address)
            : PingStageAsync(new Uri(settings.Url.Trim()), settings.AllowInvalidCertificate, timeout, cancellation);
    }

    // ---- steps -----------------------------------------------------------------------------------------------------

    private static ConnectionStageResult CheckUrl(string? url) =>
        ManagedServerUrl.IsWellFormed(url)
            ? new ConnectionStageResult(ConnectionStage.Url, ConnectionStageStatus.Passed, [],
                ConnectionRedaction.Url(url), TimeSpan.Zero)
            : new ConnectionStageResult(ConnectionStage.Url, ConnectionStageStatus.Failed,
                [ConnectionFinding.UrlMalformed], null, TimeSpan.Zero);

    private async Task<(Outcome Outcome, IPAddress[] Addresses)> ResolveAsync(string host, CancellationToken token)
    {
        if (IPAddress.TryParse(host, out var literal)) return (Outcome.Passed(literal.ToString()), [literal]);

        try
        {
            var addresses = await _resolve(host, token);
            return addresses.Length == 0
                ? (Outcome.Failed(ConnectionFinding.DnsNotFound, host), [])
                : (Outcome.Passed(string.Join(", ", addresses.Select(a => a.ToString()))), addresses);
        }
        catch (SocketException ex)
        {
            var finding = ex.SocketErrorCode is SocketError.HostNotFound or SocketError.NoData
                ? ConnectionFinding.DnsNotFound
                : ConnectionFinding.DnsUnavailable;
            return (Outcome.Failed(finding, $"{host}: {ex.SocketErrorCode}"), []);
        }
    }

    private static async Task<Outcome> ConnectAsync(TcpClient connection, IPAddress[] addresses, int port,
        CancellationToken token)
    {
        try
        {
            await connection.ConnectAsync(addresses, port, token);
            return Outcome.Passed(connection.Client.RemoteEndPoint?.ToString());
        }
        catch (SocketException ex)
        {
            return Outcome.Failed(FindingFor(ex.SocketErrorCode), $"{Port(port)}: {ex.SocketErrorCode}");
        }
    }

    private static async Task<Outcome> HandshakeAsync(TcpClient connection, Uri uri, bool allowInvalidCertificate,
        CancellationToken token)
    {
        if (uri.Scheme != Uri.UriSchemeHttps)
            return new Outcome(ConnectionStageStatus.Warning, [ConnectionFinding.PlainHttp], null);

        IReadOnlyList<ConnectionFinding> problems = [];
        string? certificate = null;

        // A callback is the only way to learn what the platform objected to. The decision itself stays with
        // ServerCertificatePolicy, the one place that makes it.
        await using var tls = new SslStream(connection.GetStream(), leaveInnerStreamOpen: true,
            (_, presented, chain, errors) =>
            {
                certificate = Describe(presented);
                problems = CertificateProblems(errors,
                    chain?.ChainStatus.Aggregate(X509ChainStatusFlags.NoError, (all, one) => all | one.Status)
                    ?? X509ChainStatusFlags.NoError);
                return ServerCertificatePolicy.ShouldAccept(errors, allowInvalidCertificate);
            });

        try
        {
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = uri.IdnHost }, token);

            return problems.Count == 0
                ? Outcome.Passed($"{tls.SslProtocol}; {certificate}")
                : new Outcome(ConnectionStageStatus.Warning,
                    [ConnectionFinding.CertificateAccepted, .. problems], certificate);
        }
        catch (AuthenticationException) when (problems.Count > 0)
        {
            return new Outcome(ConnectionStageStatus.Failed, problems, certificate);
        }
        catch (Exception ex) when (ex is AuthenticationException or IOException)
        {
            return Outcome.Failed(ConnectionFinding.TlsFailed, Explain(ex));
        }
    }

    private Task<ConnectionStageResult> PingStageAsync(Uri uri, bool allowInvalidCertificate, TimeSpan timeout,
        CancellationToken cancellation) =>
        TimedAsync(ConnectionStage.Ping, timeout, ConnectionFinding.HttpTimeout,
            token => PingAsync(uri, allowInvalidCertificate, token), cancellation);

    private async Task<Outcome> PingAsync(Uri uri, bool allowInvalidCertificate, CancellationToken token)
    {
        using var handler = new HttpClientHandler { AllowAutoRedirect = false, Proxy = _proxy, UseProxy = true };

        // Null while validation is on, which leaves it to the platform. See ServerCertificatePolicy.CreateCallback.
        var callback = ServerCertificatePolicy.CreateCallback(allowInvalidCertificate,
            message => Log.Warning("{Message}", message));
        if (callback != null)
            handler.ServerCertificateCustomValidationCallback =
                (_, certificate, chain, errors) => callback(handler, certificate, chain, errors);

        using var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        try
        {
            using var response = await http.GetAsync(PingAddress(uri), HttpCompletionOption.ResponseHeadersRead, token);
            return await JudgeAsync(response, token);
        }
        catch (HttpRequestException ex)
        {
            return FromHttpFailure(ex, viaProxy: ProxyFor(uri) != null);
        }
    }

    // ---- judgements ------------------------------------------------------------------------------------------------

    private static async Task<Outcome> JudgeAsync(HttpResponseMessage response, CancellationToken token)
    {
        var status = $"HTTP {(int)response.StatusCode}";

        switch (response.StatusCode)
        {
            case HttpStatusCode.OK:
                // The body is never quoted: whatever answered may have put a session of its own in it.
                return await ReadAnswerAsync(response, token) == "Pong"
                    ? Outcome.Passed(status)
                    : Outcome.Failed(ConnectionFinding.HttpNotNetRisk,
                        $"{status} {response.Content.Headers.ContentType?.MediaType}".TrimEnd());

            case HttpStatusCode.NotFound:
                return Outcome.Failed(ConnectionFinding.HttpNotNetRisk, status);

            case HttpStatusCode.ProxyAuthenticationRequired:
                return Outcome.Failed(ConnectionFinding.ProxyAuthenticationRequired, status);

            case HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout:
                return Outcome.Failed(ConnectionFinding.HttpServerUnavailable, status);

            case >= HttpStatusCode.MultipleChoices and < HttpStatusCode.BadRequest:
                // Where to, without the query: a login page's query carries its state.
                var target = response.Headers.Location is { } location
                    ? ConnectionRedaction.Url(new Uri(response.RequestMessage!.RequestUri!, location).AbsoluteUri)
                    : null;
                return Outcome.Failed(ConnectionFinding.HttpRedirected, target is null ? status : $"{status} -> {target}");

            default:
                return Outcome.Failed(ConnectionFinding.HttpStatus, status);
        }
    }

    private static async Task<string> ReadAnswerAsync(HttpResponseMessage response, CancellationToken token)
    {
        await using var body = await response.Content.ReadAsStreamAsync(token);
        var buffer = new byte[MaxAnswerBytes];
        var read = await body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, token);
        return Encoding.UTF8.GetString(buffer, 0, read).Trim().Trim('"');
    }

    private static Outcome FromHttpFailure(HttpRequestException ex, bool viaProxy)
    {
        if (ex.InnerException is AuthenticationException)
            return Outcome.Failed(ConnectionFinding.CertificateRejected, Explain(ex));

        var finding = ex.HttpRequestError switch
        {
            HttpRequestError.ProxyTunnelError when ex.StatusCode == HttpStatusCode.ProxyAuthenticationRequired =>
                ConnectionFinding.ProxyAuthenticationRequired,
            HttpRequestError.ProxyTunnelError => ConnectionFinding.ProxyFailed,

            // Through a proxy these are about reaching the proxy, not the server.
            HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError when viaProxy =>
                ConnectionFinding.ProxyFailed,
            HttpRequestError.NameResolutionError => ConnectionFinding.DnsNotFound,
            HttpRequestError.ConnectionError when ex.InnerException is SocketException socket =>
                FindingFor(socket.SocketErrorCode),
            HttpRequestError.SecureConnectionError => ConnectionFinding.TlsFailed,
            HttpRequestError.InvalidResponse => ConnectionFinding.HttpNotNetRisk,
            _ => ConnectionFinding.HttpFailed
        };
        return Outcome.Failed(finding, Explain(ex));
    }

    /// <summary>What the platform's validator objected to, as findings a person can act on. Every problem, not the first.</summary>
    public static IReadOnlyList<ConnectionFinding> CertificateProblems(SslPolicyErrors errors, X509ChainStatusFlags chain)
    {
        var problems = new List<ConnectionFinding>();
        if (errors == SslPolicyErrors.None) return problems;

        if (errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch))
            problems.Add(ConnectionFinding.CertificateNameMismatch);

        if (errors.HasFlag(SslPolicyErrors.RemoteCertificateChainErrors))
        {
            const X509ChainStatusFlags validity =
                X509ChainStatusFlags.NotTimeValid | X509ChainStatusFlags.CtlNotTimeValid;

            var expired = (chain & validity) != 0;
            if (expired) problems.Add(ConnectionFinding.CertificateExpired);
            if (!expired || (chain & ~validity) != 0) problems.Add(ConnectionFinding.CertificateUntrusted);
        }

        // RemoteCertificateNotAvailable: the server presented nothing to judge.
        if (problems.Count == 0) problems.Add(ConnectionFinding.CertificateUntrusted);
        return problems;
    }

    /// <summary>What a refused or failed connection attempt means.</summary>
    public static ConnectionFinding FindingFor(SocketError error) => error switch
    {
        SocketError.ConnectionRefused => ConnectionFinding.TcpRefused,
        SocketError.TimedOut => ConnectionFinding.TcpTimeout,
        SocketError.HostUnreachable or SocketError.NetworkUnreachable or SocketError.HostDown or SocketError.NetworkDown =>
            ConnectionFinding.TcpUnreachable,
        _ => ConnectionFinding.TcpFailed
    };

    // ---- helpers ---------------------------------------------------------------------------------------------------

    /// <summary>Runs one step off the caller's thread within <paramref name="timeout"/>, which holds even if the step ignores its token.</summary>
    private static async Task<ConnectionStageResult> TimedAsync(ConnectionStage stage, TimeSpan timeout,
        ConnectionFinding onTimeout, Func<CancellationToken, Task<Outcome>> step, CancellationToken cancellation)
    {
        var watch = Stopwatch.StartNew();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(timeout);

        Outcome outcome;
        try
        {
            var token = limit.Token;
            outcome = await Task.Run(() => step(token), token).WaitAsync(token);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            outcome = Outcome.Failed(onTimeout, FormattableString.Invariant($"> {timeout.TotalSeconds:0.#} s"));
        }

        return new ConnectionStageResult(stage, outcome.Status, outcome.Findings, outcome.Detail, watch.Elapsed);
    }

    private static ConnectionStageResult Skipped(ConnectionStage stage, ConnectionFinding why, string? detail = null) =>
        new(stage, ConnectionStageStatus.Skipped, [why], detail, TimeSpan.Zero);

    private Uri? ProxyFor(Uri uri)
    {
        if (_proxy.IsBypassed(uri)) return null;
        var proxy = _proxy.GetProxy(uri);
        return proxy == null || proxy == uri ? null : proxy;
    }

    /// <summary>Built from its parts, so a trailing slash is not doubled and no user name or query is sent.</summary>
    private static Uri PingAddress(Uri server) =>
        new UriBuilder(server.Scheme, server.IdnHost, server.Port, server.AbsolutePath.TrimEnd('/') + "/System/Ping").Uri;

    private static string Port(int port) => FormattableString.Invariant($"port {port}");

    private static string Describe(X509Certificate? presented)
    {
        if (presented == null) return string.Empty;
        using var certificate = new X509Certificate2(presented);
        return $"Subject: {certificate.Subject}; Issuer: {certificate.Issuer}; " +
               $"NotBefore: {Day(certificate.NotBefore)}; NotAfter: {Day(certificate.NotAfter)}; " +
               $"SHA-256: {certificate.GetCertHashString(HashAlgorithmName.SHA256)}";
    }

    private static string Day(DateTime date) =>
        date.ToUniversalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Explain(Exception ex)
    {
        while (ex.InnerException != null) ex = ex.InnerException;
        return ConnectionRedaction.Text(ex.Message);
    }
}
