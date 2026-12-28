using System.Net;
using Contracts.Secrets;
using ServerServices.Interfaces;
using ServerServices.Plugins.Manifest;

namespace ServerServices.Plugins.Data;

/// <summary>
/// The <see cref="IPluginHttpClient"/> of a plugin that holds <c>net.outbound</c> (S79 D3.8, T613): the product's own
/// outbound client — so the SSRF policy on the resolved address, the size cap and certificate validation apply, and a
/// redirect is an answer and never followed — limited to <c>https</c> on port 443 of exactly the hosts the administrator
/// granted, with one access row per request. Covered by <c>PluginOutboundHttpTest</c>.
/// </summary>
internal sealed class PluginOutboundHttpClient(PluginDataSession session, IOutboundHttpClient outbound) : IPluginHttpClient
{
    private static readonly TimeSpan MinTimeout = TimeSpan.FromSeconds(1);

    public Task<PluginHttpResponse> SendAsync(PluginHttpRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Everything checked is copied first: the plugin keeps the request and could change its headers while this runs.
        var headers = new Dictionary<string, string>(request.Headers ?? [], StringComparer.OrdinalIgnoreCase);
        var url = Uri.TryCreate(request.Url, UriKind.Absolute, out var parsed) ? parsed : null;

        return session.SendAsync(RecordedHost(url),
            grant => url is not null && IsPlainHttps(url) && grant.Hosts?.Contains(url.IdnHost, StringComparer.Ordinal) == true
                     // A Host header would send the request to a granted server under another site's name.
                     && !headers.Keys.Any(h => h.Trim().Equals("Host", StringComparison.OrdinalIgnoreCase)),
            token => ForwardAsync(url!, request, headers, token), ct);
    }

    private async Task<PluginHttpResponse> ForwardAsync(Uri url, PluginHttpRequest request, Dictionary<string, string> headers,
        CancellationToken ct)
    {
        var longest = session.Limits.Duration;
        var response = await outbound.SendAsync(new OutboundHttpRequest
        {
            Method = request.Method,
            Url = url.AbsoluteUri,
            Headers = headers,
            Body = request.Body,
            ContentType = request.ContentType,
            Timeout = request.Timeout < MinTimeout ? MinTimeout : request.Timeout > longest ? longest : request.Timeout,
            MaxResponseBytes = session.Limits.MaxResponseBytes,
            AllowInvalidCertificate = false
        }, ct);

        return new PluginHttpResponse
        {
            StatusCode = response.StatusCode,
            Body = response.Body,
            Headers = new Dictionary<string, string>(response.Headers),
            TransportError = response.TransportError,
            TooLarge = response.ResponseTooLarge,
            RetryAfter = response.RetryAfter
        };
    }

    private static bool IsPlainHttps(Uri url) =>
        url.Scheme == Uri.UriSchemeHttps && url.Port == 443 && url.UserInfo.Length == 0;

    /// <summary>
    /// The host an access row names: a DNS name or an address, never anything else the plugin wrote in a URL. The path, the
    /// query and the credentials are never recorded.
    /// </summary>
    private static string? RecordedHost(Uri? url)
    {
        if (url is null || string.IsNullOrEmpty(url.IdnHost)) return null;
        return IPAddress.TryParse(url.IdnHost, out var address)
            ? address.ToString()
            : PluginCapabilityRules.NormaliseHost(url.IdnHost, out _);
    }
}
