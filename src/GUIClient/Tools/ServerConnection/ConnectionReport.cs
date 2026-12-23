using System;
using System.Collections.Generic;
using System.Linq;
using ClientServices.Interfaces;
using Tools.Security;

namespace GUIClient.Tools.ServerConnection;

/// <summary>The steps between this computer and the NetRisk API, in the order they are checked.</summary>
public enum ConnectionStage
{
    Url,
    Dns,
    Tcp,
    Tls,
    Ping
}

public enum ConnectionStageStatus
{
    Passed,

    /// <summary>The step works, but over something the user should know about (plain http, an accepted invalid certificate).</summary>
    Warning,
    Failed,
    Skipped
}

/// <summary>
/// What a step found. Each value but <see cref="ViaProxy"/> and <see cref="NotReached"/> has a cause and a fix in the
/// resource files; see <see cref="ConnectionDiagnosticsText"/>.
/// </summary>
public enum ConnectionFinding
{
    UrlMalformed,
    DnsNotFound,
    DnsUnavailable,
    TcpRefused,
    TcpTimeout,
    TcpUnreachable,
    TcpFailed,
    PlainHttp,
    CertificateUntrusted,
    CertificateExpired,
    CertificateNameMismatch,

    /// <summary>The certificate was refused during the HTTP step, which does not see why (a proxied connection).</summary>
    CertificateRejected,

    /// <summary>The certificate does not validate and the installation's opt-in let it through.</summary>
    CertificateAccepted,
    TlsFailed,
    HttpTimeout,
    HttpNotNetRisk,
    HttpRedirected,
    HttpServerUnavailable,
    HttpStatus,
    HttpFailed,
    ProxyAuthenticationRequired,
    ProxyFailed,

    /// <summary>Not tested directly: the connection goes through the system proxy.</summary>
    ViaProxy,

    /// <summary>Not tested: an earlier step failed.</summary>
    NotReached
}

/// <summary>One step's result. <paramref name="Detail"/> is technical, redacted, and may be null.</summary>
public sealed record ConnectionStageResult(
    ConnectionStage Stage,
    ConnectionStageStatus Status,
    IReadOnlyList<ConnectionFinding> Findings,
    string? Detail,
    TimeSpan Elapsed);

/// <summary>The connection parameters the client has: the server address and the certificate opt-in.</summary>
public sealed record ConnectionSettings(string Url, bool AllowInvalidCertificate)
{
    /// <summary>The store key every caller reads the server address from.</summary>
    public const string UrlKey = "Server";

    /// <summary>The store key of the opt-in <see cref="ServerCertificatePolicy"/> resolves.</summary>
    public const string AllowInvalidCertificateKey = "AllowInvalidCertificate";

    /// <summary>What the client connects with, resolved the way <c>RestService</c> resolves it.</summary>
    public static ConnectionSettings FromStore(IMutableConfigurationService store, bool applicationAllowsInvalidCertificate) =>
        new(store.GetConfigurationValue(UrlKey) ?? string.Empty,
            ServerCertificatePolicy.Resolve(store.GetConfigurationValue(AllowInvalidCertificateKey),
                applicationAllowsInvalidCertificate));
}

/// <summary>A complete run over <paramref name="Settings"/>.</summary>
public sealed record ConnectionReport(
    ConnectionSettings Settings,
    DateTime StartedAtUtc,
    IReadOnlyList<ConnectionStageResult> Stages)
{
    public ConnectionStageResult? FirstFailure =>
        Stages.FirstOrDefault(s => s.Status == ConnectionStageStatus.Failed);

    public bool Succeeded => Stages.Count > 0 && FirstFailure is null;
}
