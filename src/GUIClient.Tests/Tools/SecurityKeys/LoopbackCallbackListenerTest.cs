using System;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GUIClient.Tools.SecurityKeys;
using JetBrains.Annotations;
using Xunit;

namespace GUIClient.Tests.Tools.SecurityKeys;

/// <summary>
/// S60 D5, T439: the desktop's loopback end accepts exactly one request — a GET of the callback path whose state matches
/// — and answers everything else without giving up the wait.
/// </summary>
[TestSubject(typeof(LoopbackCallbackListener))]
public class LoopbackCallbackListenerTest
{
    private const string State = "the-state_123";
    private static readonly CallbackPages Pages = new("NetRisk", "Signed in <b>ok</b>", "Not this sign-in");

    private static CancellationToken Timeout(int seconds = 10) => new CancellationTokenSource(TimeSpan.FromSeconds(seconds)).Token;

    internal static async Task<string> SendAsync(int port, string request)
    {
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", port);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(request));
        var buffer = new byte[16 * 1024];
        var total = new StringBuilder();
        int read;
        while ((read = await stream.ReadAsync(buffer)) > 0) total.Append(Encoding.UTF8.GetString(buffer, 0, read));
        return total.ToString();
    }

    private static string Get(string target) => $"GET {target} HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n";

    [Fact]
    public void TestTheRedirectIsTheLoopbackAddressOnAnEphemeralPort()
    {
        using var listener = LoopbackCallbackListener.Start(State, Pages);

        Assert.True(listener.Port > 0);
        Assert.Equal($"http://127.0.0.1:{listener.Port}/netrisk/key-callback?state={State}", listener.RedirectUri);
    }

    [Fact]
    public async Task TestTheMatchingCallbackReturnsTheCodeAndShowsTheEncodedPage()
    {
        using var listener = LoopbackCallbackListener.Start(State, Pages);
        var waiting = listener.WaitForCodeAsync(Timeout());

        var answer = await SendAsync(listener.Port, Get($"/netrisk/key-callback?state={State}&code=c0de%2Fx"));

        Assert.Equal("c0de/x", await waiting);
        Assert.StartsWith("HTTP/1.1 200", answer);
        Assert.Contains("Signed in &lt;b&gt;ok&lt;/b&gt;", answer);
        Assert.Contains("Cache-Control: no-store", answer);
        Assert.Contains("Referrer-Policy: no-referrer", answer);
    }

    [Theory]
    [InlineData("/netrisk/key-callback?state=wrong&code=c")]
    [InlineData("/netrisk/key-callback?code=c")]
    [InlineData("/netrisk/key-callback?state=" + State)]
    [InlineData("/netrisk/key-callback?state=" + State + "&state=" + State + "&code=c")]
    [InlineData("/netrisk/key-callback?state=" + State + "&code=")]
    public async Task TestACallbackWithoutTheStateAndACodeIsRefusedAndTheWaitGoesOn(string target)
    {
        using var listener = LoopbackCallbackListener.Start(State, Pages);
        var waiting = listener.WaitForCodeAsync(Timeout());

        var refused = await SendAsync(listener.Port, Get(target));

        Assert.StartsWith("HTTP/1.1 400", refused);
        Assert.Contains("Not this sign-in", refused);
        Assert.False(waiting.IsCompleted);

        await SendAsync(listener.Port, Get($"/netrisk/key-callback?state={State}&code=right"));
        Assert.Equal("right", await waiting);
    }

    [Theory]
    [InlineData("GET /favicon.ico HTTP/1.1\r\n\r\n")]
    [InlineData("GET /netrisk/other?state=" + State + "&code=c HTTP/1.1\r\n\r\n")]
    [InlineData("POST /netrisk/key-callback?state=" + State + "&code=c HTTP/1.1\r\nContent-Length: 0\r\n\r\n")]
    public async Task TestAnotherPathOrMethodIsNotFoundAndTheWaitGoesOn(string request)
    {
        using var listener = LoopbackCallbackListener.Start(State, Pages);
        var waiting = listener.WaitForCodeAsync(Timeout());

        Assert.StartsWith("HTTP/1.1 404", await SendAsync(listener.Port, request));
        Assert.False(waiting.IsCompleted);

        await SendAsync(listener.Port, Get($"/netrisk/key-callback?state={State}&code=right"));
        Assert.Equal("right", await waiting);
    }

    [Fact]
    public async Task TestAnOversizedRequestIsNotACallback()
    {
        using var listener = LoopbackCallbackListener.Start(State, Pages);
        var waiting = listener.WaitForCodeAsync(Timeout());

        var huge = $"GET /netrisk/key-callback?state={State}&code=c HTTP/1.1\r\nX-Pad: " +
                   new string('a', LoopbackCallbackListener.MaxRequestBytes) + "\r\n\r\n";
        try
        {
            Assert.StartsWith("HTTP/1.1 400", await SendAsync(listener.Port, huge));
        }
        catch (System.IO.IOException)
        {
            // The listener closed with the rest of the request unread, so the peer may see a reset instead of the 400.
        }

        Assert.False(waiting.IsCompleted);

        await SendAsync(listener.Port, Get($"/netrisk/key-callback?state={State}&code=right"));
        Assert.Equal("right", await waiting);
    }

    [Fact]
    public async Task TestOnlyOneCallbackIsAcceptedThenTheListenerCloses()
    {
        using var listener = LoopbackCallbackListener.Start(State, Pages);
        var waiting = listener.WaitForCodeAsync(Timeout());
        await SendAsync(listener.Port, Get($"/netrisk/key-callback?state={State}&code=first"));
        Assert.Equal("first", await waiting);

        await Assert.ThrowsAnyAsync<SocketException>(() =>
            SendAsync(listener.Port, Get($"/netrisk/key-callback?state={State}&code=second")));
    }

    [Fact]
    public async Task TestCancellingTheWaitEndsIt()
    {
        using var listener = LoopbackCallbackListener.Start(State, Pages);
        using var cancel = new CancellationTokenSource();
        var waiting = listener.WaitForCodeAsync(cancel.Token);

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
    }

    [Fact]
    public void TestAnEmptyStateIsRejected() =>
        Assert.ThrowsAny<ArgumentException>(() => LoopbackCallbackListener.Start("", Pages));
}
