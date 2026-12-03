namespace ServerServices.Interfaces;

/// <summary>
/// The single outbound HTTP seam every Track 4 integration goes through — notification channels,
/// issue trackers, Vision One, SecurityScorecard.
///
/// One narrow abstraction rather than <c>HttpClient</c> injected everywhere, for one reason that
/// matters more than the others: a test must never be able to reach a real host. With this, faking
/// Slack is a dictionary lookup; with <c>HttpClient</c> it is a custom message handler per test, and
/// the first provider that news up its own client silently starts making real requests.
/// </summary>
public interface IOutboundHttpClient
{
    Task<OutboundHttpResponse> SendAsync(OutboundHttpRequest request, CancellationToken ct = default);

    /// <summary>
    /// GETs a binary body into <see cref="OutboundDownloadRequest.DestinationPath"/> (T397, S57). Same guarantees as
    /// <see cref="SendAsync"/>: the URL policy before connecting, no redirects, the cap enforced while reading. The body is
    /// written to an owner-only temporary file beside the destination and renamed into place only when complete, so the
    /// destination either holds the whole 2xx body or does not exist. Failures are results, never exceptions.
    /// </summary>
    Task<OutboundDownloadResponse> DownloadToFileAsync(OutboundDownloadRequest request, CancellationToken ct = default);
}

/// <summary>One outbound request. Deliberately dumb — no auth logic, no retries, no serialization policy.</summary>
public class OutboundHttpRequest
{
    public required string Method { get; init; }

    public required string Url { get; init; }

    /// <summary>Header name → value. Authorization belongs here; the provider builds it.</summary>
    public Dictionary<string, string> Headers { get; init; } = new();

    /// <summary>Request body, already serialized. Null for GET/DELETE.</summary>
    public string? Body { get; init; }

    public string ContentType { get; init; } = "application/json";

    /// <summary>Per-request timeout. Integrations talk to third parties; a hung call must not hold a job forever.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The default response cap: 16 MiB.
    ///
    /// Chosen against what actually comes back through this seam, which is JSON from a paged
    /// third-party API — a Jira issue page, a Vision One vulnerability page, a SecurityScorecard
    /// issue list, an OIDC discovery document, a vault secret. The largest of those is low
    /// single-digit MiB, so 16 MiB is roughly an order of magnitude of headroom and no legitimate
    /// integration will ever meet it. It is deliberately far below the 128 MiB a general-purpose
    /// vault SDK defaults to: that budget is sized for a backup snapshot, and nothing here reads
    /// one. The number is also a UTF-16 string in the end, so the real ceiling per in-flight
    /// request is about double it, and a background-job host runs several at once.
    /// </summary>
    public const long DefaultMaxResponseBytes = 16L * 1024 * 1024;

    private readonly long _maxResponseBytes = DefaultMaxResponseBytes;

    /// <summary>
    /// Largest response body this request will read, in bytes.
    ///
    /// Enforced while reading rather than after: a check on the finished string is not a limit, it
    /// is a report that the allocation already happened. The destination of an outbound call is
    /// operator-configured and the SSRF policy bounds *where* it goes, not how much it sends back,
    /// so without this a misconfigured — or hostile — remote is an unbounded allocation in the API
    /// and background-job hosts. A response past the cap is reported the same way an unreachable
    /// host is: status 0 with <see cref="OutboundHttpResponse.TransportError"/> set.
    ///
    /// Must be positive.
    /// </summary>
    public long MaxResponseBytes
    {
        get => _maxResponseBytes;
        init => _maxResponseBytes = value > 0
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value), value,
                "The maximum response size must be positive.");
    }

    /// <summary>
    /// Send this one request without validating the server certificate.
    ///
    /// Per request rather than per client because the alternative — a process-wide switch — is what
    /// operators do when the product gives them nothing, and it disables validation for every
    /// integration at once. Only a caller that has an operator's explicit, recorded decision behind
    /// it may set this; the SSRF destination policy still applies either way.
    /// </summary>
    public bool AllowInvalidCertificate { get; init; }

    /// <summary>
    /// When set, the server is authenticated by its leaf certificate's SHA-256 alone (S57 decision 3): a match is
    /// accepted despite an untrusted chain or a name mismatch, nothing else is. HTTPS only, and never together with
    /// <see cref="AllowInvalidCertificate"/>; either combination is refused before connecting.
    /// </summary>
    public ServerServices.Http.LeafCertificatePins? CertificatePins { get; init; }
}

/// <summary>One bounded binary download. GET only; there is deliberately no switch that disables validation.</summary>
public class OutboundDownloadRequest
{
    public required string Url { get; init; }

    public Dictionary<string, string> Headers { get; init; } = new();

    /// <summary>Where the complete body lands. Its directory must exist and the file must not.</summary>
    public required string DestinationPath { get; init; }

    private readonly long _maxBytes;

    /// <summary>Largest body accepted, enforced while reading (and up front from <c>Content-Length</c>). Positive.</summary>
    public required long MaxBytes
    {
        get => _maxBytes;
        init => _maxBytes = value > 0
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value), value, "The maximum download size must be positive.");
    }

    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>As <see cref="OutboundHttpRequest.CertificatePins"/>.</summary>
    public ServerServices.Http.LeafCertificatePins? CertificatePins { get; init; }
}

/// <summary>
/// A download's outcome. A 2xx status means the whole body is at <see cref="FilePath"/>: a 2xx whose body could not be
/// kept (over the cap, cut off, unwritable) is reported as status 0, so <see cref="OutboundHttpResponse.IsSuccess"/>
/// never describes a missing or partial file.
/// </summary>
public class OutboundDownloadResponse : OutboundHttpResponse
{
    /// <summary>The destination's full path, set only when the body was written.</summary>
    public string? FilePath { get; init; }

    public long BytesWritten { get; init; }

    /// <summary>The body was larger than <see cref="OutboundDownloadRequest.MaxBytes"/>; nothing was kept.</summary>
    public bool ExceededSizeLimit { get; init; }
}

/// <summary>
/// One outbound response, including transport failures.
///
/// A failed connection is a response with <see cref="StatusCode"/> 0 rather than an exception,
/// because every caller has to handle "the provider said no" and "the provider was unreachable" the
/// same way — record it on the delivery row and retry — and modelling one as a return value and the
/// other as a throw doubles every call site.
/// </summary>
public class OutboundHttpResponse
{
    /// <summary>HTTP status, or 0 when the request never got an answer.</summary>
    public int StatusCode { get; init; }

    public string? Body { get; init; }

    /// <summary>Response headers, lower-cased names. <c>retry-after</c> is the one providers actually use.</summary>
    public Dictionary<string, string> Headers { get; init; } = new();

    /// <summary>Transport-level failure message when <see cref="StatusCode"/> is 0.</summary>
    public string? TransportError { get; init; }

    /// <summary>The request carried pins and the server's leaf certificate matched none of them.</summary>
    public bool CertificatePinMismatch { get; init; }

    /// <summary>
    /// The body exceeded <see cref="OutboundHttpRequest.MaxResponseBytes"/> and was abandoned (status 0). Lets a caller tell
    /// "too large" from "unreachable": a retry of the former reads the same oversized body again (connector spec S2 §3).
    /// </summary>
    public bool ResponseTooLarge { get; init; }

    /// <summary>
    /// SHA-256 of the leaf certificate the server presented, colon-separated uppercase hex, when the request carried pins.
    /// A fingerprint is not a secret.
    /// </summary>
    public string? PresentedCertificateSha256 { get; init; }

    public bool IsSuccess => StatusCode is >= 200 and < 300;

    /// <summary>
    /// True for the statuses where trying again later is reasonable: rate limiting, gateway errors,
    /// and a request that never arrived. A 400 or a 403 is a configuration problem, and retrying it
    /// three times only delays the operator finding out.
    /// </summary>
    public bool IsRetryable =>
        StatusCode == 0 || StatusCode == 408 || StatusCode == 429 || StatusCode >= 500;

    /// <summary>
    /// The provider's requested back-off, when it sent one. Slack and GitHub both do, and honouring
    /// it is the difference between a rate limit that clears and one that keeps being re-triggered.
    /// </summary>
    public TimeSpan? RetryAfter
    {
        get
        {
            if (!Headers.TryGetValue("retry-after", out var value)) return null;
            if (int.TryParse(value, out var seconds) && seconds >= 0) return TimeSpan.FromSeconds(seconds);
            return DateTimeOffset.TryParse(value, out var when) && when > DateTimeOffset.UtcNow
                ? when - DateTimeOffset.UtcNow
                : null;
        }
    }
}
