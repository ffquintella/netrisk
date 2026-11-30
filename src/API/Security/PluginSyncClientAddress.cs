using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using ILogger = Serilog.ILogger;

namespace API.Security;

/// <summary>
/// <c>PluginSync:AllowedClientCidrs</c> (T396, S57 Q1; FGV §5.3.5 "IP filter where possible"): comma-separated networks
/// (<c>172.18.0.0/16</c>) or single addresses allowed to call the sync actions. Empty means no filter. Parsed once; a
/// malformed entry makes the policy refuse every address, because dropping the entry could leave an empty list, which
/// would mean no filter at all.
/// </summary>
public sealed class PluginSyncClientAddressPolicy
{
    public const string SettingKey = "PluginSync:AllowedClientCidrs";

    private readonly IReadOnlyList<IPNetwork>? _allowed;
    private readonly bool _invalid;

    public PluginSyncClientAddressPolicy(IConfiguration configuration, ILogger logger)
    {
        var configured = configuration[SettingKey];
        if (string.IsNullOrWhiteSpace(configured)) return;

        var allowed = new List<IPNetwork>();
        foreach (var entry in configured.Split(',').Select(e => e.Trim()))
        {
            if (TryParseEntry(entry, out var network))
            {
                allowed.Add(network);
                continue;
            }

            _invalid = true;
            logger.Error("{Setting} has an entry that is not a network or an address ({Entry}); every plugin sync " +
                         "request is refused until it is corrected", SettingKey, entry);
            break;
        }

        _allowed = allowed;
    }

    /// <summary>Whether a request from <paramref name="remote"/> may reach the sync actions.</summary>
    public bool Allows(IPAddress? remote)
    {
        if (_invalid) return false;
        if (_allowed is null) return true;
        if (remote is null) return false;

        var address = remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote;
        return _allowed.Any(n => n.Contains(address));
    }

    /// <summary>
    /// A canonical CIDR or a bare address as a host route. <c>10.0.0.5/8</c> is refused rather than read as
    /// <c>10.0.0.0/8</c>: whether /8 or the host was meant is the operator's to say.
    /// </summary>
    private static bool TryParseEntry(string entry, out IPNetwork network)
    {
        network = default;
        var slash = entry.IndexOf('/');

        if (!IPAddress.TryParse(slash < 0 ? entry : entry[..slash], out var address)) return false;

        if (slash < 0)
        {
            network = new IPNetwork(address, address.GetAddressBytes().Length * 8);
            return true;
        }

        return IPNetwork.TryParse(entry, out network) && network.BaseAddress.Equals(address);
    }
}

/// <summary>
/// Answers 403 to a source address <see cref="PluginSyncClientAddressPolicy"/> does not allow. Fails closed when the
/// policy is not registered.
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public sealed class RequirePluginSyncClientAddressAttribute : Attribute, IAsyncAuthorizationFilter
{
    public Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var http = context.HttpContext;
        var policy = http.RequestServices.GetService<PluginSyncClientAddressPolicy>();
        var remote = http.Connection.RemoteIpAddress;

        if (policy is not null && policy.Allows(remote)) return Task.CompletedTask;

        Serilog.Log.Warning("Refused a plugin sync request from {Address}: the source is outside {Setting}",
            remote?.ToString() ?? "(unknown)", PluginSyncClientAddressPolicy.SettingKey);

        context.Result = new ObjectResult(new
        {
            error = "client_address_not_allowed",
            message = "Plugin sync is not available from this address."
        }) { StatusCode = StatusCodes.Status403Forbidden };

        return Task.CompletedTask;
    }
}
