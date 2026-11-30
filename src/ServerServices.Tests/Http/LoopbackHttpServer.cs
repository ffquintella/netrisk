using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ServerServices.Tests.Http;

/// <summary>
/// A socket on 127.0.0.1 answering each connection with a scripted raw HTTP/1.1 response, optionally over TLS with a
/// certificate no store trusts. It records every request line and counts connections, so a test can prove a request was
/// never sent (URL policy) or that a redirect was not followed.
/// </summary>
public sealed class LoopbackHttpServer : IDisposable
{
    private readonly TcpListener _listener;
    private readonly X509Certificate2? _certificate;
    private readonly Func<string, Stream, CancellationToken, Task> _respond;
    private readonly CancellationTokenSource _stop = new();
    private int _connections;

    /// <param name="respond">Writes the raw response for a request line (e.g. <c>GET /x HTTP/1.1</c>).</param>
    /// <param name="certificate">Serve TLS with this certificate (it must carry its private key).</param>
    public LoopbackHttpServer(Func<string, Stream, CancellationToken, Task> respond, X509Certificate2? certificate = null)
    {
        _respond = respond;
        _certificate = certificate;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();

        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        Url = $"{(certificate is null ? "http" : "https")}://127.0.0.1:{Port}/";

        _ = Task.Run(AcceptAsync);
    }

    public int Port { get; }

    public string Url { get; }

    public int Connections => Volatile.Read(ref _connections);

    public ConcurrentQueue<string> RequestLines { get; } = new();

    /// <summary>Every request head (request line and headers) as received.</summary>
    public ConcurrentQueue<string> RequestHeads { get; } = new();

    /// <summary>Answers every request with <paramref name="status"/> and <paramref name="body"/>.</summary>
    public static Func<string, Stream, CancellationToken, Task> Fixed(byte[] body, string status = "200 OK",
        bool declareLength = true, string extraHeaders = "") =>
        async (_, output, ct) =>
        {
            var head = $"HTTP/1.1 {status}\r\nContent-Type: application/octet-stream\r\n{extraHeaders}" +
                       (declareLength ? $"Content-Length: {body.Length}\r\n" : string.Empty) +
                       "Connection: close\r\n\r\n";
            await output.WriteAsync(Encoding.ASCII.GetBytes(head), ct);
            await output.WriteAsync(body, ct);
            await output.FlushAsync(ct);
        };

    /// <summary>
    /// A certificate for <paramref name="dnsName"/> only, self-signed, so a connection to 127.0.0.1 has both an untrusted
    /// chain and a name mismatch unless <paramref name="includeLoopback"/>.
    /// </summary>
    public static X509Certificate2 SelfSigned(string dnsName = "localhost", bool includeLoopback = true)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={dnsName}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(dnsName);
        if (includeLoopback) san.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(san.Build());

        using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));

        // Round-tripped through PKCS#12: an ephemeral key cannot serve TLS on macOS.
        return X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pfx), null);
    }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stop.Token);
            }
            catch (Exception)
            {
                return;
            }

            Interlocked.Increment(ref _connections);
            _ = Task.Run(() => ServeAsync(client));
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                Stream stream = client.GetStream();
                if (_certificate is not null)
                {
                    var tls = new SslStream(stream, false);
                    await tls.AuthenticateAsServerAsync(_certificate);
                    stream = tls;
                }

                await using (stream)
                {
                    var head = await ReadHeadAsync(stream);
                    var requestLine = head.Split("\r\n", 2)[0];
                    RequestLines.Enqueue(requestLine);
                    RequestHeads.Enqueue(head);
                    await _respond(requestLine, stream, _stop.Token);
                }
            }
            catch (Exception)
            {
                // A client that refuses the handshake or walks away mid-body is what several tests are about.
            }
        }
    }

    private static async Task<string> ReadHeadAsync(Stream stream)
    {
        var head = new StringBuilder();
        var one = new byte[1];
        while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal) && head.Length < 16384)
        {
            if (await stream.ReadAsync(one) == 0) break;
            head.Append((char)one[0]);
        }

        return head.ToString();
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
        _certificate?.Dispose();
        _stop.Dispose();
    }
}
