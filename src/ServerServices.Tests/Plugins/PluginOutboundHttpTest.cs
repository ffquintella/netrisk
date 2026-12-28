using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Contracts.Data;
using Contracts.Secrets;
using DAL.Enums;
using JetBrains.Annotations;
using Model.Plugins;
using ServerServices.Interfaces;
using ServerServices.Plugins.Approval;
using ServerServices.Plugins.Data;
using Xunit;

namespace ServerServices.Tests.Plugins;

/// <summary>
/// T613 (S79 D3.8): <c>net.outbound</c> is https to exactly the granted hosts, never through a redirect, with one access
/// row per request. The SSRF policy on the resolved address and the client that follows no redirect are
/// <see cref="IOutboundHttpClient"/>'s own, tested with it.
/// </summary>
[TestSubject(typeof(PluginOutboundHttpClient))]
public class PluginOutboundHttpTest
{
    private readonly PluginDataTestKit _kit = new();

    private async Task<PluginQueryInvocation> OpenAsync(PluginCapabilityParameters? grant = null, PluginDataLimits? limits = null)
    {
        await _kit.GrantAsync((PluginCapabilityIds.NetOutbound, grant), (PluginCapabilityIds.HostsRead, null));
        _kit.ActAsGlobalUser("hosts");
        return await _kit.OpenAsync(limits: limits);
    }

    private static PluginHttpRequest Get(string url) => new() { Method = "GET", Url = url };

    [Fact]
    public async Task TheClientIsNullWithoutTheGrant()
    {
        await _kit.GrantAsync((PluginCapabilityIds.HostsRead, null));
        _kit.ActAsGlobalUser("hosts");
        await using var query = await _kit.OpenAsync();

        Assert.Null(query.Http);
    }

    [Fact]
    public async Task EachRequestLeavesAnAccessRow()
    {
        await using var query = await OpenAsync();
        _kit.Network.EnqueueJson("""{ "ok": true }""");
        _kit.Network.EnqueueFailure(503, retryAfter: "7");
        _kit.Network.EnqueueTransportError("unreachable");

        var answered = await query.Http!.SendAsync(new PluginHttpRequest
        {
            Method = "POST", Url = "https://api.example.com/v1/items?q=1", Body = "{}", Headers = { ["X-Example"] = "1" }
        });
        var refused = await query.Http.SendAsync(Get("https://STATUS.example.com:443/"));
        var unreachable = await query.Http.SendAsync(Get("https://api.example.com/"));

        Assert.Equal((200, """{ "ok": true }"""), (answered.StatusCode, answered.Body));
        Assert.Equal((503, TimeSpan.FromSeconds(7)), (refused.StatusCode, refused.RetryAfter));
        Assert.Equal((0, "unreachable"), (unreachable.StatusCode, unreachable.TransportError));

        var sent = _kit.Network.Requests[0];
        Assert.Equal(("POST", "https://api.example.com/v1/items?q=1", "{}", "1", false),
            (sent.Method, sent.Url, sent.Body, sent.Headers["X-Example"], sent.AllowInvalidCertificate));
        Assert.Equal([("api.example.com", 0), ("status.example.com", 0), ("api.example.com", 0)],
            _kit.Rows().Select(r => (r.TargetHost, r.RowCount)));
        Assert.All(_kit.Rows(), r => Assert.Equal(("net.outbound", PluginDataAccessOperation.OutboundHttp, PluginDataAccessOutcome.Allowed),
            (r.Capability, r.Operation, r.Outcome)));
    }

    /// <summary>Exactly a granted name: not a parent, a child, a sibling, a look-alike or an address.</summary>
    [Theory]
    [InlineData("https://other.example.com/", "other.example.com")]
    [InlineData("https://example.com/", "example.com")]
    [InlineData("https://v2.api.example.com/", "v2.api.example.com")]
    [InlineData("https://api.example.com.example.org/", "api.example.com.example.org")]
    [InlineData("https://127.0.0.1/", "127.0.0.1")]
    [InlineData("https://169.254.169.254/latest/meta-data/", "169.254.169.254")]
    [InlineData("https://[::1]/", "::1")]
    [InlineData("https://2130706433/", "127.0.0.1")]
    [InlineData("https://localhost/", null)]
    public async Task AHostNotGrantedIsRefused(string url, string? recorded) => await RefusedAsync(Get(url), recorded);

    /// <summary>A granted name reached any other way than https on 443, without credentials in the URL.</summary>
    [Theory]
    [InlineData("http://api.example.com/", "api.example.com")]
    [InlineData("http://api.example.com:443/", "api.example.com")]
    [InlineData("https://api.example.com:8443/", "api.example.com")]
    [InlineData("https://user:password@api.example.com/", "api.example.com")]
    [InlineData("ftp://api.example.com/", "api.example.com")]
    [InlineData("file:///etc/hosts", null)]
    [InlineData("//api.example.com/", "api.example.com")] // reads as a file share
    [InlineData("api.example.com", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public async Task AnythingButPlainHttpsIsRefused(string? url, string? recorded) => await RefusedAsync(Get(url!), recorded);

    /// <summary>The URL would name the granted server and the header another site on it.</summary>
    [Theory]
    [InlineData("Host")]
    [InlineData("host")]
    [InlineData(" HOST ")]
    public async Task AHostHeaderIsRefused(string header) => await RefusedAsync(
        new PluginHttpRequest { Method = "GET", Url = "https://api.example.com/", Headers = { [header] = "internal.example.com" } },
        "api.example.com");

    private async Task RefusedAsync(PluginHttpRequest request, string? recordedHost)
    {
        await using var query = await OpenAsync();

        var refused = await Assert.ThrowsAsync<PluginCapabilityDeniedException>(() => query.Http!.SendAsync(request));

        Assert.Equal("net.outbound", refused.Capability);
        Assert.Empty(_kit.Network.Requests);
        var row = Assert.Single(_kit.Rows());
        Assert.Equal((PluginDataAccessOutcome.DeniedGrant, recordedHost), (row.Outcome, row.TargetHost));
    }

    /// <summary>The administrator granted one of the two hosts the plugin asked for.</summary>
    [Fact]
    public async Task ANarrowedGrantRefusesTheOtherHost()
    {
        await using var query = await OpenAsync(new PluginCapabilityParameters { Hosts = ["status.example.com"] });

        await Assert.ThrowsAsync<PluginCapabilityDeniedException>(() => query.Http!.SendAsync(Get("https://api.example.com/")));
        Assert.Equal(200, (await query.Http!.SendAsync(Get("https://status.example.com/"))).StatusCode);
    }

    /// <summary>
    /// A redirect is an answer the plugin receives. Following it means asking again, through the same checks: a granted host
    /// cannot send the plugin's request, or the host's, anywhere the administrator did not grant.
    /// </summary>
    [Fact]
    public async Task ARedirectIsNotFollowed()
    {
        await using var query = await OpenAsync();
        _kit.Network.Responses.Enqueue(new OutboundHttpResponse
        {
            StatusCode = 302, Headers = new Dictionary<string, string> { ["location"] = "https://internal.example.com/admin" }
        });

        var response = await query.Http!.SendAsync(Get("https://api.example.com/"));

        Assert.Equal((302, "https://internal.example.com/admin"), (response.StatusCode, response.Headers["location"]));
        Assert.Single(_kit.Network.Requests);
        await Assert.ThrowsAsync<PluginCapabilityDeniedException>(() => query.Http.SendAsync(Get(response.Headers["location"])));
        Assert.Single(_kit.Network.Requests);
    }

    [Fact]
    public async Task ARevokedGrantStopsTheNextRequest()
    {
        await using var query = await OpenAsync();
        await query.Http!.SendAsync(Get("https://api.example.com/"));

        await _kit.Approvals.RevokeAsync(_kit.InstallationId, PluginCapabilityIds.NetOutbound, new PluginApprovalActor(5, "admin5"));

        await Assert.ThrowsAsync<PluginCapabilityDeniedException>(() => query.Http.SendAsync(Get("https://api.example.com/")));
        Assert.Single(_kit.Network.Requests);
    }

    /// <summary>Requests and reads spend one budget, so a query cannot read ten times and send ten times.</summary>
    [Fact]
    public async Task RequestsAndReadsShareTheCallBudget()
    {
        await using var query = await OpenAsync(limits: new PluginDataLimits { Calls = 2 });
        await query.Data.GetHostAsync(1);
        await query.Http!.SendAsync(Get("https://api.example.com/"));

        await Assert.ThrowsAsync<PluginBudgetExceededException>(() => query.Http.SendAsync(Get("https://api.example.com/")));

        Assert.Single(_kit.Network.Requests);
        Assert.Equal(PluginDataAccessOutcome.BudgetExceeded, _kit.Rows().Last().Outcome);
    }

    /// <summary>The plugin's timeout is bounded by the query's time, and the size of an answer by the host.</summary>
    [Theory]
    [InlineData(3600, 10)]
    [InlineData(5, 5)]
    [InlineData(0, 1)]
    public async Task TheRequestIsBounded(int askedSeconds, int givenSeconds)
    {
        await using var query = await OpenAsync();

        await query.Http!.SendAsync(new PluginHttpRequest
        {
            Method = "GET", Url = "https://api.example.com/", Timeout = TimeSpan.FromSeconds(askedSeconds)
        });

        var sent = Assert.Single(_kit.Network.Requests);
        Assert.Equal((TimeSpan.FromSeconds(givenSeconds), 4L * 1024 * 1024), (sent.Timeout, sent.MaxResponseBytes));
    }

    [Fact]
    public async Task AnAnswerOverTheCapIsMarkedTooLarge()
    {
        await using var query = await OpenAsync();
        _kit.Network.Responses.Enqueue(new OutboundHttpResponse { StatusCode = 0, TransportError = "too large", ResponseTooLarge = true });

        var response = await query.Http!.SendAsync(Get("https://api.example.com/"));

        Assert.True(response.TooLarge);
        Assert.False(response.IsRetryable);
    }
}
