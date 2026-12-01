using System.Buffers.Text;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Contracts.Secrets;
using Serilog;

namespace ServerServices.Secrets.MachineIdentity;

/// <summary>
/// <see cref="IMachineIdentityProvider"/> over the local FerroGate Machine Identity Agent (MIA): one
/// helper-API exchange per proof, an ephemeral DPoP key per proof, nothing cached (S59 §4.2). The
/// agent identifies this process from the kernel (peer credentials and the executable's SHA-384), so
/// the request carries no credential of NetRisk's at all.
/// </summary>
public sealed partial class FerroGateMachineIdentityProvider : IMachineIdentityProvider
{
    /// <summary>The variable the containers' entrypoint exports in host mode (<c>build/Docker/mia-container.sh</c>).</summary>
    public const string HelperSocketVariable = "FERROGATE_HELPER_SOCKET";

    /// <summary>The lifetime asked of the agent. Minted per login and spent at once, so a minute is ample.</summary>
    internal const uint TokenLifetimeSeconds = 60;

    /// <summary>The whole exchange, connect to last byte: a hung agent must not hold a vault call open.</summary>
    internal static readonly TimeSpan DefaultExchangeTimeout = TimeSpan.FromSeconds(10);

    private const int MaxMethodLength = 16;
    private const int MaxMachineIdLength = 256;

    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly TimeSpan _timeout;

    public FerroGateMachineIdentityProvider(ILogger logger)
        : this(logger, ResolveSocketPath(Environment.GetEnvironmentVariable), TimeProvider.System,
            DefaultExchangeTimeout)
    {
    }

    internal FerroGateMachineIdentityProvider(ILogger logger, string socketPath, TimeProvider time,
        TimeSpan timeout, string? executablePath = null)
    {
        _logger = logger;
        SocketPath = socketPath;
        _time = time;
        _timeout = timeout;
        _self = new Lazy<SelfIdentity>(() => SelfIdentity.Of(executablePath ?? Environment.ProcessPath));
    }

    /// <summary>The helper address this provider dials.</summary>
    internal string SocketPath { get; }

    /// <summary>
    /// <see cref="HelperSocketVariable"/> when set — what the BastionVault CLI and FerroGate's own SDK
    /// read first too — else the agent's well-known default for this platform.
    /// </summary>
    internal static string ResolveSocketPath(Func<string, string?> environment)
    {
        var configured = environment(HelperSocketVariable)?.Trim();

        if (!string.IsNullOrEmpty(configured)) return configured;

        return OperatingSystem.IsMacOS()
            ? "/Library/Application Support/FerroGate/run/mia.sock"
            : "/run/ferrogate/mia.sock";
    }

    public async Task<MachineIdentityProof> ProveAsync(MachineIdentityRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var audience = request.Audience;
        var target = request.HttpTarget ?? audience;
        Validate(audience, target, request.HttpMethod);

        if (OperatingSystem.IsWindows())
            throw Fail(MachineIdentityFailure.Unsupported,
                "This NetRisk server runs on Windows, where the FerroGate agent listens on a named pipe; "
                + "NetRisk only speaks to it over a Unix socket (Linux and macOS).");

        // One deadline for everything this call does, a registration included (S59 §4.5): the Test
        // button and a sync job's credential read must fail fast, never wait on an approval.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(_timeout);

        var key = DpopKey.Generate();
        var frame = MiaHelperProtocol.EncodeTokenRequest(audience, key.Thumbprint, TokenLifetimeSeconds);

        var response = await ExchangeAsync(frame, body => MiaHelperProtocol.DecodeResponse(body), registration: false,
            deadline.Token, ct);

        if (response is MiaHelperResponse.Error { Code: "permission_denied" })
            throw await NotAllowlistedAsync(deadline.Token, ct);

        if (response is MiaHelperResponse.Error refusal) throw Refused(refusal);

        var minted = (MiaHelperResponse.Token)response;

        DateTimeOffset expiresAt;
        try
        {
            expiresAt = DateTimeOffset.FromUnixTimeSeconds(minted.ExpiresAtUnix);
        }
        catch (ArgumentOutOfRangeException)
        {
            throw Fail(MachineIdentityFailure.ProtocolError,
                $"The FerroGate agent at {SocketPath} answered with an unreadable token expiry.");
        }

        var proof = new MachineIdentityProof
        {
            Token = minted.Jws,
            DpopProof = key.Proof(request.HttpMethod, target, _time.GetUtcNow()),
            ExpiresAt = expiresAt,
            MachineId = IssuerOf(minted.Jws)
        };

        Record("admitted", machineId: proof.MachineId);

        _logger.Debug("FerroGate machine token minted for {Audience} as {MachineId}, valid until {ExpiresAt}",
            audience, proof.MachineId ?? "(unnamed)", expiresAt);

        return proof;
    }

    private static void Validate(string audience, string target, string method)
    {
        static bool Usable(string? value) =>
            !string.IsNullOrWhiteSpace(value)
            && Encoding.UTF8.GetByteCount(value) <= MiaHelperProtocol.MaxTokenFieldBytes
            && !value.Any(char.IsControl);

        if (!Usable(audience))
            throw new MachineIdentityException(MachineIdentityFailure.InvalidRequest,
                "A machine token needs an audience: a non-empty single-line value of at most "
                + $"{MiaHelperProtocol.MaxTokenFieldBytes} bytes.");

        if (!Usable(target))
            throw new MachineIdentityException(MachineIdentityFailure.InvalidRequest,
                "The request target a DPoP proof is bound to must be a non-empty single-line value of at "
                + $"most {MiaHelperProtocol.MaxTokenFieldBytes} bytes.");

        if (string.IsNullOrEmpty(method) || method.Length > MaxMethodLength || !method.All(char.IsAsciiLetterUpper))
            throw new MachineIdentityException(MachineIdentityFailure.InvalidRequest,
                "The HTTP method a DPoP proof is bound to must be an upper-case method name such as POST.");
    }

    /// <summary>
    /// One request frame out, one answer frame back, under the caller's <paramref name="deadline"/>.
    /// <paramref name="registration"/> only changes what a silent hang-up or a timeout is said to mean.
    /// </summary>
    private async Task<T> ExchangeAsync<T>(byte[] frame, Func<byte[], T> decode, bool registration,
        CancellationToken deadline, CancellationToken ct)
    {
        UnixDomainSocketEndPoint endpoint;
        try
        {
            endpoint = new UnixDomainSocketEndPoint(SocketPath);
        }
        catch (ArgumentException)
        {
            throw Fail(MachineIdentityFailure.AgentUnavailable,
                $"'{SocketPath}' is not a usable Unix socket path (empty or too long). Point "
                + $"{HelperSocketVariable} at the FerroGate agent's socket.");
        }

        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);

        try
        {
            await socket.ConnectAsync(endpoint, deadline);
        }
        catch (SocketException ex)
        {
            throw ConnectFailure(ex);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw TimedOut(registration);
        }

        await using var stream = new NetworkStream(socket, ownsSocket: false);

        try
        {
            await stream.WriteAsync(frame, deadline);

            var prefix = new byte[4];
            await stream.ReadExactlyAsync(prefix, deadline);

            var body = new byte[MiaHelperProtocol.ReadFrameLength(prefix)];
            await stream.ReadExactlyAsync(body, deadline);

            return decode(body);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw TimedOut(registration);
        }
        catch (EndOfStreamException ex) when (registration)
        {
            // FerroGate's own client reads this the same way (BastionVault mia.rs, frame_io).
            throw Fail(MachineIdentityFailure.ProtocolError,
                "The FerroGate agent closed the connection without answering the registration request: it "
                + "is older than helper protocol v2 (FerroGate MIA 0.29) or could not decode it.", ex);
        }
        catch (EndOfStreamException ex)
        {
            throw Fail(MachineIdentityFailure.ProtocolError,
                $"The FerroGate agent at {SocketPath} closed the connection without answering. Check the "
                + "agent's log (/var/log/ferrogate/mia.log); `mia test` makes the same request.", ex);
        }
        catch (InvalidDataException ex)
        {
            throw Fail(MachineIdentityFailure.ProtocolError,
                $"The FerroGate agent at {SocketPath} answered something NetRisk cannot read: {ex.Message}. "
                + "Check that the agent is FerroGate MIA 0.29 or later (`mia --version`).", ex);
        }
        catch (Exception ex) when (ex is IOException or SocketException)
        {
            throw Fail(MachineIdentityFailure.ProtocolError,
                $"The connection to the FerroGate agent at {SocketPath} failed mid-exchange: {ex.Message}", ex);
        }
    }

    /// <summary>A failed connect, by the reason the kernel gave: each has a different remedy.</summary>
    internal MachineIdentityException ConnectFailure(SocketException ex) => ex.SocketErrorCode switch
    {
        SocketError.AccessDenied => Fail(MachineIdentityFailure.AccessDenied,
            $"This NetRisk process (account '{Environment.UserName}') may not open the FerroGate agent "
            + $"socket {SocketPath}: it is group-owned (mode 0660) and the account is not in its group. "
            + "In the container the entrypoint adds `netrisk` to the socket's gid at start-up, so restart "
            + "the container after the agent's group changed; on a host install run "
            + "`usermod -aG ferrogate-clients <account>` and restart NetRisk. Compare `ls -ln "
            + $"{SocketPath}` with `id`.", ex),

        SocketError.ConnectionRefused => Fail(MachineIdentityFailure.AgentUnavailable,
            $"The FerroGate agent socket {SocketPath} exists but no agent is listening on it (the agent "
            + "stopped and left it behind). Restart the agent on the host (`systemctl restart mia`) and "
            + "check it with `mia test`.", ex),

        _ => Fail(MachineIdentityFailure.AgentUnavailable,
            $"No FerroGate machine identity agent answers at {SocketPath} ({ex.SocketErrorCode}). On the "
            + "host, check it with `systemctl status mia` and `mia test`. In the NetRisk container use "
            + "MIA_MODE=host and mount the host's directory, not the socket "
            + $"(`-v /run/ferrogate:/run/ferrogate-host:ro`), which makes the entrypoint export "
            + $"{HelperSocketVariable}; or set {HelperSocketVariable} to the agent's socket.", ex)
    };

    /// <summary>The agent's own refusal, by its stable opcode (<c>ErrorCode</c> in mia-helper-proto).</summary>
    internal MachineIdentityException Refused(MiaHelperResponse.Error refusal)
    {
        var retry = refusal.RetryAfterSeconds is { } seconds ? $" Retry after {seconds} s." : string.Empty;

        return refusal.Code switch
        {
            // Reached only if a caller bypasses NotAllowlistedAsync; the remedy is the administrator's.
            "permission_denied" => Fail(MachineIdentityFailure.NotAllowlisted,
                NotAllowlistedLead + " " + AdministratorRegisters(), null),

            "no_host_svid" => Fail(MachineIdentityFailure.AgentRefused,
                "The FerroGate agent has no host identity yet (no_host_svid): its attestation to CMIS has "
                + "not completed. Check `mia status` and the agent's log (/var/log/ferrogate/mia.log)." + retry,
                null),

            "crl_stale" => Fail(MachineIdentityFailure.AgentRefused,
                "The FerroGate agent's revocation list from CMIS is stale (crl_stale), so it refuses to mint "
                + "until it fetches a fresh one. Check that the host reaches CMIS (`mia test`)." + retry, null),

            "rate_limited" => Fail(MachineIdentityFailure.AgentRefused,
                "The FerroGate agent is rate limiting this process (rate_limited)." + retry, null),

            "malformed_request" => Fail(MachineIdentityFailure.ProtocolError,
                "The FerroGate agent could not parse NetRisk's token request (malformed_request): the two "
                + "disagree on the helper protocol. Check the agent's version (`mia --version`).", null),

            _ => Fail(MachineIdentityFailure.AgentRefused,
                $"The FerroGate agent refused to mint a token ({refusal.Code}). Check the agent's log "
                + "(/var/log/ferrogate/mia.log)." + retry, null)
        };
    }

    private MachineIdentityException TimedOut(bool registration) =>
        Fail(MachineIdentityFailure.ProtocolError,
            registration
                ? "The FerroGate agent did not answer the registration request within NetRisk's "
                  + $"{_timeout.TotalSeconds:0} s deadline. It may still have recorded it: check "
                  + "`sudo mia app status` on the host."
                : $"The FerroGate agent at {SocketPath} did not answer within {_timeout.TotalSeconds:0} s. "
                  + "Check `mia status` on the host.", null);

    private MachineIdentityException Fail(MachineIdentityFailure reason, string message, Exception? inner = null)
    {
        _logger.Warning("FerroGate machine identity unavailable ({Reason}): {Message}", reason, message);

        return inner is null
            ? new MachineIdentityException(reason, message)
            : new MachineIdentityException(reason, message, inner);
    }

    /// <summary>
    /// The token's <c>iss</c> — the host's SPIFFE ID, which is the machine a vault approves — read
    /// without verification for messages only. Null for anything unreadable or implausible.
    /// </summary>
    internal static string? IssuerOf(string jws)
    {
        var parts = jws.Split('.');
        if (parts.Length != 3) return null;

        try
        {
            using var payload = JsonDocument.Parse(Base64Url.DecodeFromChars(parts[1]));

            if (payload.RootElement.ValueKind != JsonValueKind.Object
                || !payload.RootElement.TryGetProperty("iss", out var iss)
                || iss.ValueKind != JsonValueKind.String)
                return null;

            var value = iss.GetString();

            return string.IsNullOrEmpty(value) || value.Length > MaxMachineIdLength
                   || value.Any(c => c is < '!' or > '~')
                ? null
                : value;
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return null;
        }
    }
}
