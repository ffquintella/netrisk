using Contracts.Connectors;
using Contracts.Secrets;
using Microsoft.Extensions.Configuration;
using ServerServices.Interfaces;
using ILogger = Serilog.ILogger;

namespace ServerServices.Integrations.Connectors;

/// <summary>
/// The connection's credentials for one run (connector spec S2 §4, S4 §5): read through <see cref="ISecretResolver"/> on
/// every call, never <c>ISecretProtector.Unprotect</c>, so a <c>vault:v1:</c>/<c>v2:</c> reference resolves as a value
/// does. Every value handed out joins the run's redaction set. Useless once the run is over.
/// </summary>
public sealed class ConnectorSecrets(
    ILogger logger,
    ISecretResolver resolver,
    IReadOnlyDictionary<string, string> stored,
    ConnectorRedactor redactor,
    int connectionId) : IConnectorSecrets
{
    private int _invalid;

    public async Task<string> GetAsync(string fieldKey, CancellationToken ct = default)
    {
        if (Volatile.Read(ref _invalid) == 1)
            throw new ObjectDisposedException(nameof(ConnectorSecrets), "The connector run has ended.");

        var field = RedactingConnectorLogger.Clip(redactor.Redact(fieldKey ?? string.Empty) ?? string.Empty, 64);
        if (fieldKey is null || !stored.TryGetValue(fieldKey, out var value)) throw new ConnectorSecretMissingException(field);

        string? secret;
        try
        {
            secret = await resolver.ResolveAsync(value, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // The resolver's own text names a vault or a column, never a value, but the plugin needs only the field.
            logger.Warning("Secret field {Field} of connector connection {Connection} did not resolve ({Type})", field,
                connectionId, ex.GetType().Name);
            throw new ConnectorSecretMissingException(field);
        }

        if (string.IsNullOrEmpty(secret)) throw new ConnectorSecretMissingException(field);

        redactor.Add(secret);
        return secret;
    }

    public void Invalidate() => Volatile.Write(ref _invalid, 1);
}

/// <summary>
/// The only network path a connector gets (S2 §3): <see cref="IOutboundHttpClient"/>, so the SSRF destination policy,
/// timeouts and logging apply, with the response cap of the connector's kind — which the plugin cannot raise — and
/// certificate validation always on. A response over the cap comes back <c>TooLarge</c>, which is never retryable.
/// </summary>
public sealed class ConnectorHttpClient(IOutboundHttpClient outbound, long maxResponseBytes) : IPluginHttpClient
{
    public static readonly TimeSpan MinTimeout = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan MaxTimeout = TimeSpan.FromMinutes(10);

    private int _invalid;

    public long MaxResponseBytes { get; } = maxResponseBytes;

    public async Task<PluginHttpResponse> SendAsync(PluginHttpRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (Volatile.Read(ref _invalid) == 1)
            throw new ObjectDisposedException(nameof(ConnectorHttpClient), "The connector run has ended.");

        var timeout = request.Timeout < MinTimeout ? MinTimeout : request.Timeout > MaxTimeout ? MaxTimeout : request.Timeout;
        var response = await outbound.SendAsync(new OutboundHttpRequest
        {
            Method = request.Method,
            Url = request.Url,
            Headers = new Dictionary<string, string>(request.Headers ?? []),
            Body = request.Body,
            ContentType = request.ContentType,
            Timeout = timeout,
            MaxResponseBytes = MaxResponseBytes,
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

    public void Invalidate() => Volatile.Write(ref _invalid, 1);
}

/// <summary>The operator's settings for connector runs (S2 §2.7, S4 §6), under <c>Connectors</c> in the configuration.</summary>
public sealed class ConnectorRunOptions
{
    public const string Section = "Connectors";

    /// <summary>The run's findings buffer cap (<c>Connectors:MaxBufferedFindings</c>), default 500 000.</summary>
    public int MaxBufferedFindings { get; init; } = new ConnectorSinkLimits().MaxBufferedFindings;

    /// <summary>Connector kind → response cap in bytes (<c>Connectors:&lt;kind&gt;:MaxResponseBytes</c>).</summary>
    public IReadOnlyDictionary<string, long> MaxResponseBytesByKind { get; init; } =
        new Dictionary<string, long>(StringComparer.Ordinal);

    /// <summary>The configured cap of the kind, else the one the host ships for it (64 MiB for <c>tenable-vm</c>, else 16 MiB).</summary>
    public long MaxResponseBytesFor(ConnectorKindProfile profile) =>
        MaxResponseBytesByKind.TryGetValue(profile.Kind, out var bytes) && bytes > 0 ? bytes : profile.DefaultMaxResponseBytes;

    public ConnectorSinkLimits Limits() => new() { MaxBufferedFindings = MaxBufferedFindings };

    public static ConnectorRunOptions FromConfiguration(IConfiguration configuration)
    {
        var section = configuration.GetSection(Section);
        var caps = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var kind in section.GetChildren())
            if (long.TryParse(kind["MaxResponseBytes"], out var bytes) && bytes > 0)
                caps[kind.Key] = bytes;

        return new ConnectorRunOptions
        {
            MaxBufferedFindings = int.TryParse(section[nameof(MaxBufferedFindings)], out var cap) && cap > 0
                ? cap
                : new ConnectorSinkLimits().MaxBufferedFindings,
            MaxResponseBytesByKind = caps
        };
    }
}
