using System;
using System.Linq;
using System.Threading.Tasks;
using JetBrains.Annotations;
using Serilog;
using ServerServices.Http;
using ServerServices.Interfaces;
using Xunit;

namespace ServerServices.Tests.Http;

/// <summary>
/// T613 (S79 D3.8): <see cref="OutboundHttpClient.SendAsync"/> answers a redirect as a redirect, observed on a real socket.
/// The plugin client's "no redirects" rests on this: a followed one would leave for a host nobody granted, and past the
/// check that had just approved another.
/// </summary>
[TestSubject(typeof(OutboundHttpClient))]
public class OutboundHttpClientSendRedirectTest
{
    [Theory]
    [InlineData("301 Moved Permanently", 301)]
    [InlineData("302 Found", 302)]
    [InlineData("307 Temporary Redirect", 307)]
    [InlineData("308 Permanent Redirect", 308)]
    public async Task ARedirectIsReturnedAndItsLocationNeverRequested(string status, int code)
    {
        using var server = new LoopbackHttpServer(LoopbackHttpServer.Fixed([], status, extraHeaders: "Location: /elsewhere\r\n"));
        var log = new LoggerConfiguration().CreateLogger();
        using var client = new OutboundHttpClient(log, new OutboundUrlPolicy(log, blockPrivateNetworks: false));

        var response = await client.SendAsync(new OutboundHttpRequest
        {
            Method = "GET", Url = server.Url + "start", Timeout = TimeSpan.FromSeconds(10)
        });

        Assert.Equal(code, response.StatusCode);
        Assert.False(response.IsSuccess);
        Assert.Equal("/elsewhere", response.Headers["location"]);
        Assert.Equal(["GET /start HTTP/1.1"], server.RequestLines.ToArray());
    }
}
