using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using GUIClient.Agents;
using JetBrains.Annotations;
using NetRisk.McpBridge;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// T670: the bridge says "NetRisk is not running" only when the call never reached NetRisk. Once the call was sent, a
/// connection that closes without an answer, a time-out or a broken answer leaves the outcome unknown — a change may have
/// been written — and the agent is told exactly that. A call the MCP client cancels is abandoned towards NetRisk too, so
/// the user stops being asked about it. Every listener here is bound to 127.0.0.1 inside this process.
/// </summary>
[TestSubject(typeof(StdioBridge))]
public class AgentStdioBridgeFailureTest
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private const string ToolCall =
        "{\"jsonrpc\":\"2.0\",\"id\":9,\"method\":\"tools/call\",\"params\":{\"name\":\"create_person\"," +
        "\"arguments\":{\"name\":\"Pessoa Teste Alfa\",\"parent_id\":1}}}";

    private static AgentDiscoveryInfo At(int port) =>
        new($"http://127.0.0.1:{port}/mcp", AgentRig.LaunchToken, Environment.ProcessId, DateTimeOffset.UtcNow);

    /// <summary>
    /// The symptom "not running" on a write that NetRisk received: the GUI closed the connection without answering (it
    /// did whenever the call was cancelled). The bridge must not claim NetRisk was not there.
    /// </summary>
    [Fact]
    public async Task TestAConnectionClosedAfterTheCallWasSentIsNotReportedAsNotRunning()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            await ReadRequestAsync(client.GetStream());
            client.Client.Shutdown(SocketShutdown.Both); // the call arrived; no answer comes back
        });
        var output = new MemoryStream();
        using var bridge = new StdioBridge(() => (At(((IPEndPoint)listener.LocalEndpoint).Port), null),
            new StringReader(""), output, TextWriter.Null);

        await bridge.ForwardAsync(ToolCall, CancellationToken.None).WaitAsync(Patience);
        await server.WaitAsync(Patience);

        var error = Assert.Single(Lines(output))["error"]!;
        Assert.Equal(StdioBridge.NoAnswerMessage, (string?)error["message"]);
        Assert.NotEqual(StdioBridge.NotRunningMessage, (string?)error["message"]);
    }

    /// <summary>A time-out after the call was sent: the outcome is unknown, not "NetRisk is not running".</summary>
    [Fact]
    public async Task TestACallThatTimedOutAfterItWasSentIsReportedAsUnanswered()
    {
        var output = new MemoryStream();
        using var bridge = new StdioBridge(() => (At(1), null), new StringReader(""), output, TextWriter.Null,
            new TimingOutHandler());

        await bridge.ForwardAsync(ToolCall, CancellationToken.None).WaitAsync(Patience);

        var line = Assert.Single(Lines(output));
        Assert.Equal(9, (int)line["id"]!);
        Assert.Equal(StdioBridge.NoAnswerMessage, (string?)line["error"]!["message"]);
    }

    /// <summary>An answer that breaks off half-way used to escape the bridge, leaving the call with no reply at all.</summary>
    [Fact]
    public async Task TestAnAnswerThatBreaksOffIsReportedAsUnansweredInsteadOfLeavingTheCallWithoutReply()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            await ReadRequestAsync(stream);
            var head = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: 400\r\n" +
                                               "Connection: close\r\n\r\n{\"jsonrpc\":\"2.0\",\"id\":9,");
            await stream.WriteAsync(head);
            await stream.FlushAsync();
            client.Client.Shutdown(SocketShutdown.Both);
        });
        var output = new MemoryStream();
        using var bridge = new StdioBridge(() => (At(((IPEndPoint)listener.LocalEndpoint).Port), null),
            new StringReader(""), output, TextWriter.Null);

        await bridge.ForwardAsync(ToolCall, CancellationToken.None).WaitAsync(Patience);
        await server.WaitAsync(Patience);

        var line = Assert.Single(Lines(output));
        Assert.Equal(9, (int)line["id"]!);
        Assert.Equal(StdioBridge.NoAnswerMessage, (string?)line["error"]!["message"]);
    }

    /// <summary>Nothing listening: the call never left, and "not running" is the truth.</summary>
    [Fact]
    public async Task TestACallThatCouldNotConnectStillSaysNotRunning()
    {
        int port;
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
        }
        var output = new MemoryStream();
        using var bridge = new StdioBridge(() => (At(port), null), new StringReader(""), output, TextWriter.Null);

        await bridge.ForwardAsync(ToolCall, CancellationToken.None).WaitAsync(Patience);

        Assert.Equal(StdioBridge.NotRunningMessage, (string?)Assert.Single(Lines(output))["error"]!["message"]);
    }

    /// <summary>
    /// The MCP client gave up on a call (notifications/cancelled): the bridge used to keep it open, so NetRisk kept the
    /// agent's approval waiting — "busy" for the agent's next change. The call is abandoned and nothing is answered for it.
    /// </summary>
    [Fact]
    public async Task TestACallTheClientCancelsIsAbandonedTowardsNetRiskAndAnsweredWithNothing()
    {
        var handler = new HangingHandler();
        var output = new MemoryStream();
        using var bridge = new StdioBridge(() => (At(1), null), new StringReader(""), output, TextWriter.Null, handler);

        var call = bridge.ForwardAsync(ToolCall, CancellationToken.None);
        await handler.Received.Task.WaitAsync(Patience);
        await bridge.ForwardAsync(
            "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/cancelled\",\"params\":{\"requestId\":9,\"reason\":\"user stopped\"}}",
            CancellationToken.None).WaitAsync(Patience);
        await handler.Cancelled.Task.WaitAsync(Patience);
        await call.WaitAsync(Patience);

        Assert.Empty(Lines(output));
    }

    /// <summary>Reads the call (stands in for it reaching the GUI's endpoint): through the head and its Content-Length.</summary>
    private static async Task ReadRequestAsync(NetworkStream stream)
    {
        var buffer = new byte[64 * 1024];
        var filled = 0;
        while (true)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(filled));
            if (read == 0) return;
            filled += read;
            var text = Encoding.ASCII.GetString(buffer, 0, filled);
            var end = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (end < 0) continue;
            var length = text[..end].Split("\r\n")
                .Where(l => l.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                .Select(l => int.Parse(l["Content-Length:".Length..].Trim())).FirstOrDefault();
            if (filled - (end + 4) >= length) return;
        }
    }

    /// <summary>Reads the call, then fails the way HttpClient's own time-out does.</summary>
    private sealed class TimingOutHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            await request.Content!.ReadAsByteArrayAsync(cancellationToken);
            throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout elapsing.",
                new TimeoutException());
        }
    }

    /// <summary>Holds a tools/call until it is cancelled; answers anything else 202, as the endpoint does a notification.</summary>
    private sealed class HangingHandler : HttpMessageHandler
    {
        public TaskCompletionSource Received { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            if (!body.Contains("\"tools/call\"", StringComparison.Ordinal)) return new HttpResponseMessage(HttpStatusCode.Accepted);
            Received.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                Cancelled.TrySetResult();
                throw;
            }
            return new HttpResponseMessage(HttpStatusCode.Accepted);
        }
    }

    private static JsonObject[] Lines(MemoryStream output) =>
        Encoding.UTF8.GetString(output.ToArray())
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => JsonNode.Parse(l)!.AsObject())
            .ToArray();
}
