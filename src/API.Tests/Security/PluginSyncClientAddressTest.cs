using System.Collections.Generic;
using System.Net;
using System.Threading.Tasks;
using API.Security;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Xunit;

namespace API.Tests.Security;

/// <summary>
/// T396 (S57 Q1, FGV §5.3.5 "IP filter where possible"): <c>PluginSync:AllowedClientCidrs</c>. Empty means no filter; a
/// set filter answers 403 to any other source; a malformed entry refuses every sync request rather than being dropped,
/// because dropping it could leave an empty list, which means no filter at all.
/// </summary>
[TestSubject(typeof(PluginSyncClientAddressPolicy))]
public class PluginSyncClientAddressTest
{
    private readonly List<LogEvent> _events = new();

    private PluginSyncClientAddressPolicy Policy(string? cidrs)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [PluginSyncClientAddressPolicy.SettingKey] = cidrs })
            .Build();
        var logger = new LoggerConfiguration().WriteTo.Sink(new CollectingSink(_events)).CreateLogger();
        return new PluginSyncClientAddressPolicy(config, logger);
    }

    [Theory]
    [InlineData(null, "203.0.113.9", true)]
    [InlineData("", "203.0.113.9", true)]
    [InlineData("  ", "203.0.113.9", true)]
    [InlineData("172.18.0.0/16", "172.18.4.2", true)]
    [InlineData("172.18.0.0/16", "172.19.0.2", false)]
    [InlineData("172.18.0.0/16", "::ffff:172.18.4.2", true)]
    [InlineData("10.0.0.0/8, 192.168.1.10", "192.168.1.10", true)]
    [InlineData("10.0.0.0/8, 192.168.1.10", "192.168.1.11", false)]
    [InlineData("fd00::/8", "fd12::1", true)]
    [InlineData("fd00::/8", "10.0.0.1", false)]
    public void AllowsOnlyTheConfiguredNetworks(string? cidrs, string address, bool allowed)
    {
        Assert.Equal(allowed, Policy(cidrs).Allows(IPAddress.Parse(address)));
    }

    [Fact]
    public void AnUnknownAddressIsRefusedWhenAFilterIsSet()
    {
        Assert.False(Policy("10.0.0.0/8").Allows(null));
        Assert.True(Policy(null).Allows(null));
    }

    [Theory]
    [InlineData("10.0.0.0/33")]
    [InlineData("not-an-address")]
    [InlineData("10.0.0.5/8")]
    [InlineData("10.0.0.0/8,,192.168.0.0/16")]
    public void AMalformedEntryRefusesEverySyncRequestAndIsLoggedOnce(string cidrs)
    {
        var policy = Policy(cidrs);

        Assert.False(policy.Allows(IPAddress.Parse("10.1.2.3")));
        Assert.False(policy.Allows(IPAddress.Parse("192.168.1.1")));
        var error = Assert.Single(_events, e => e.Level == LogEventLevel.Error);
        Assert.Contains(PluginSyncClientAddressPolicy.SettingKey, error.RenderMessage());
    }

    [Theory]
    [InlineData("10.9.8.7", null)]
    [InlineData("192.168.5.5", StatusCodes.Status403Forbidden)]
    public async Task TheFilterAnswers403ToAnyOtherSource(string remote, int? expected)
    {
        var services = new ServiceCollection().AddSingleton(Policy("10.0.0.0/8")).BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };
        http.Connection.RemoteIpAddress = IPAddress.Parse(remote);
        var context = new AuthorizationFilterContext(new ActionContext(http, new RouteData(), new ActionDescriptor()), []);

        await new RequirePluginSyncClientAddressAttribute().OnAuthorizationAsync(context);

        Assert.Equal(expected, (context.Result as ObjectResult)?.StatusCode);
    }

    /// <summary>Without the policy registered the filter cannot decide, so it refuses (fail closed).</summary>
    [Fact]
    public async Task TheFilterFailsClosedWithoutThePolicy()
    {
        var http = new DefaultHttpContext { RequestServices = new ServiceCollection().BuildServiceProvider() };
        http.Connection.RemoteIpAddress = IPAddress.Loopback;
        var context = new AuthorizationFilterContext(new ActionContext(http, new RouteData(), new ActionDescriptor()), []);

        await new RequirePluginSyncClientAddressAttribute().OnAuthorizationAsync(context);

        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<ObjectResult>(context.Result).StatusCode);
    }

    private sealed class CollectingSink(List<LogEvent> events) : ILogEventSink
    {
        public void Emit(LogEvent logEvent) => events.Add(logEvent);
    }
}
