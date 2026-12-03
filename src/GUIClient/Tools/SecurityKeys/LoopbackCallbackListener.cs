using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace GUIClient.Tools.SecurityKeys;

/// <summary>What the browser tab shows after the redirect: plain sentences, HTML-encoded here.</summary>
public sealed record CallbackPages(string Title, string Accepted, string Rejected);

/// <summary>
/// The desktop end of the key sign-in's loopback redirect (S60 D5, T439): <c>127.0.0.1</c> only, an ephemeral port, and
/// exactly one accepted request — a <c>GET</c> of <see cref="CallbackPath"/> whose <c>state</c> matches in fixed time
/// and that carries a <c>code</c>. Anything else is answered and ignored. The code is returned, never logged.
/// </summary>
public sealed class LoopbackCallbackListener : IDisposable
{
    public const string CallbackPath = "/netrisk/key-callback";

    /// <summary>A browser's redirect is one request line and a few headers; more is not one.</summary>
    public const int MaxRequestBytes = 8 * 1024;

    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(10);

    private readonly TcpListener _listener;
    private readonly byte[] _state;
    private readonly CallbackPages _pages;
    private int _stopped;

    private LoopbackCallbackListener(TcpListener listener, string state, CallbackPages pages)
    {
        _listener = listener;
        _state = Encoding.UTF8.GetBytes(state);
        _pages = pages;
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        RedirectUri = $"http://127.0.0.1:{Port}{CallbackPath}?state={Uri.EscapeDataString(state)}";
    }

    public int Port { get; }

    /// <summary>The URI the server sends the code to: it appends <c>&amp;code=…</c>.</summary>
    public string RedirectUri { get; }

    /// <summary>Binds <c>127.0.0.1</c> on a port the operating system picks.</summary>
    public static LoopbackCallbackListener Start(string state, CallbackPages pages)
    {
        ArgumentException.ThrowIfNullOrEmpty(state);
        ArgumentNullException.ThrowIfNull(pages);

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return new LoopbackCallbackListener(listener, state, pages);
    }

    /// <summary>Waits for the one request that carries this attempt's state and a code, and returns the code.</summary>
    /// <exception cref="OperationCanceledException">The token was cancelled (the caller's timeout or cancel).</exception>
    public async Task<string> WaitForCodeAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }

            using (client)
            {
                var code = await AnswerAsync(client, cancellationToken);
                if (code == null) continue;

                Stop();
                return code;
            }
        }
    }

    private async Task<string?> AnswerAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using var read = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        read.CancelAfter(ReadTimeout);

        var stream = client.GetStream();
        string? head;
        try
        {
            head = await ReadHeadAsync(stream, read.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null; // a connection that never finished its request
        }
        catch (IOException)
        {
            return null;
        }

        var verdict = Judge(head, out var code);
        try
        {
            await WriteAsync(stream, verdict, cancellationToken);
        }
        catch (IOException)
        {
            // The browser went away after asking; the code it carried is still this attempt's.
        }

        return verdict == HttpStatusCode.OK ? code : null;
    }

    private HttpStatusCode Judge(string? head, out string? code)
    {
        code = null;
        if (head == null) return HttpStatusCode.BadRequest;

        var line = head[..Math.Max(0, head.IndexOf("\r\n", StringComparison.Ordinal))];
        var parts = line.Split(' ');
        if (parts.Length != 3 || !parts[2].StartsWith("HTTP/1.", StringComparison.Ordinal))
            return HttpStatusCode.BadRequest;

        var target = parts[1];
        var query = target.IndexOf('?');
        var path = query < 0 ? target : target[..query];
        if (parts[0] != "GET" || path != CallbackPath) return HttpStatusCode.NotFound;

        var values = ParseQuery(query < 0 ? string.Empty : target[(query + 1)..]);
        if (values == null || !values.TryGetValue("state", out var state) || !values.TryGetValue("code", out var given)
            || string.IsNullOrEmpty(given))
            return HttpStatusCode.BadRequest;

        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(state), _state))
            return HttpStatusCode.BadRequest;

        code = given;
        return HttpStatusCode.OK;
    }

    /// <summary>The query's parameters, or null when one is repeated or malformed (a second state is not a guess).</summary>
    private static Dictionary<string, string>? ParseQuery(string query)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            if (eq <= 0) return null;
            string name, value;
            try
            {
                name = Uri.UnescapeDataString(pair[..eq]);
                value = Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' '));
            }
            catch (UriFormatException)
            {
                return null;
            }

            if (!values.TryAdd(name, value)) return null;
        }

        return values;
    }

    private static async Task<string?> ReadHeadAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[MaxRequestBytes];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length), cancellationToken);
            if (read == 0) return null;
            length += read;

            var text = Encoding.ASCII.GetString(buffer, 0, length);
            if (text.Contains("\r\n\r\n", StringComparison.Ordinal)) return text;
        }

        return null; // over the limit
    }

    private async Task WriteAsync(NetworkStream stream, HttpStatusCode status, CancellationToken cancellationToken)
    {
        var sentence = status == HttpStatusCode.OK ? _pages.Accepted : _pages.Rejected;
        var body = Encoding.UTF8.GetBytes(
            "<!doctype html><html><head><meta charset=\"utf-8\"><title>" + WebUtility.HtmlEncode(_pages.Title) +
            "</title></head><body><p>" + WebUtility.HtmlEncode(sentence) + "</p></body></html>");

        var reason = status switch
        {
            HttpStatusCode.OK => "OK",
            HttpStatusCode.NotFound => "Not Found",
            _ => "Bad Request"
        };
        var head = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {(int)status} {reason}\r\n" +
            "Content-Type: text/html; charset=utf-8\r\n" +
            $"Content-Length: {body.Length}\r\n" +
            "Cache-Control: no-store\r\n" +
            "Referrer-Policy: no-referrer\r\n" +
            "Content-Security-Policy: default-src 'none'\r\n" +
            "X-Content-Type-Options: nosniff\r\n" +
            "Connection: close\r\n\r\n");

        await stream.WriteAsync(head, cancellationToken);
        await stream.WriteAsync(body, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    private void Stop()
    {
        if (Interlocked.Exchange(ref _stopped, 1) == 0) _listener.Stop();
    }

    public void Dispose() => Stop();
}
