using System.Security.Cryptography;
using System.Text;
using Contracts.Secrets;

namespace ServerServices.Secrets.MachineIdentity;

/// <summary>
/// The agent refused this process because its executable is not on the allowlist: ask the agent to
/// have it approved (helper protocol v2 <c>RegisterSelf</c>, FerroGate F19), and say where that stands.
/// NetRisk never approves anything — an approver in CMIS does (S59 §4.5).
/// </summary>
public sealed partial class FerroGateMachineIdentityProvider : IFerroGateRegistrationState
{
    /// <summary>The first sentence of every allowlist refusal.</summary>
    internal const string NotAllowlistedLead =
        "The FerroGate agent refused this process (permission_denied): its executable is not on the "
        + "host's allowlist, which denies every caller it does not list.";

    /// <summary>The note shown to the approver (at most 200 characters, no personal data).</summary>
    internal const string RegistrationReason =
        "NetRisk needs FerroGate machine tokens to log in to a secret vault (FerroGate machine identity "
        + "on a vault connection).";

    /// <summary>How long a registration the agent refused outright is not asked again.</summary>
    internal static readonly TimeSpan RefusalQuietPeriod = TimeSpan.FromHours(1);

    private readonly Lazy<SelfIdentity> _self;
    private readonly Lock _memoLock = new();
    private (string Message, DateTimeOffset Until)? _refusalMemo;

    /// <summary>
    /// This executable as the registration sees it. <see cref="RequestId"/> is derived from its
    /// SHA-384, so every attempt for one binary carries the same idempotency id and the agent answers
    /// with the request it already holds — no second request, no budget spent (F19 ledger
    /// <c>by_caller_id</c>). A new binary (an upgrade) gets a new id, hence a new request.
    /// </summary>
    internal sealed record SelfIdentity(byte[] RequestId, string? Sha384Hex, string? Path, int? Uid)
    {
        /// <summary>The first 12 hex digits, as <c>mia allowlist-diagnose</c> and the host-copy name show them.</summary>
        internal string? Sha384Prefix => Sha384Hex?[..12];

        internal static SelfIdentity Of(string? path)
        {
            byte[] sha384;
            try
            {
                using var stream = File.OpenRead(path ?? throw new FileNotFoundException());
                sha384 = SHA384.HashData(stream);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Unreadable: still one id for the life of this process.
                return new SelfIdentity(RandomNumberGenerator.GetBytes(MiaHelperProtocol.IdLength), null, path,
                    CurrentUid());
            }

            var hex = Convert.ToHexStringLower(sha384);
            var id = SHA256.HashData(Encoding.ASCII.GetBytes("netrisk/mia-register-self/v1:" + hex))
                [..MiaHelperProtocol.IdLength];

            return new SelfIdentity(id, hex, path, CurrentUid());
        }

        /// <summary>The real uid from <c>/proc/self/status</c> (Linux); null where there is none.</summary>
        private static int? CurrentUid()
        {
            try
            {
                var line = File.ReadLines("/proc/self/status").FirstOrDefault(l => l.StartsWith("Uid:"));
                var field = line?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).ElementAtOrDefault(1);
                return int.TryParse(field, out var uid) ? uid : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    /// <summary>The idempotency id this process registers under (tests compare it across attempts).</summary>
    internal byte[] RegistrationRequestId => _self.Value.RequestId;

    private (string State, string? RequestId, DateTimeOffset At)? _lastRegistration;
    private string? _lastMachineId;

    SelfIdentity IFerroGateRegistrationState.Self => _self.Value;

    (string State, string? RequestId, DateTimeOffset At)? IFerroGateRegistrationState.LastRegistration
    {
        get { lock (_memoLock) return _lastRegistration; }
    }

    string? IFerroGateRegistrationState.LastMachineId
    {
        get { lock (_memoLock) return _lastMachineId; }
    }

    /// <summary>Remembers what the agent last said about this executable, for the registration guide.</summary>
    private void Record(string state, string? requestId = null, string? machineId = null)
    {
        lock (_memoLock)
        {
            _lastRegistration = (state, requestId, _time.GetUtcNow());
            if (machineId is not null) _lastMachineId = machineId;
        }
    }

    /// <summary>
    /// Asks for approval once per call — free on the agent's side after the first — and returns the
    /// refusal to throw, whose message says where the request stands. Never throws itself.
    /// </summary>
    private async Task<MachineIdentityException> NotAllowlistedAsync(CancellationToken deadline,
        CancellationToken ct)
    {
        lock (_memoLock)
        {
            if (_refusalMemo is { } memo && _time.GetUtcNow() < memo.Until)
                return Fail(MachineIdentityFailure.NotAllowlisted, memo.Message);
        }

        var self = _self.Value;
        string outcome;

        try
        {
            var frame = MiaHelperProtocol.EncodeRegisterSelf(self.RequestId, RegistrationReason);
            var answer = await ExchangeAsync(frame, body => MiaHelperProtocol.DecodeRegistration(body), registration: true,
                deadline, ct);
            outcome = Describe(answer, self);
        }
        catch (MachineIdentityException ex)
        {
            // The token request reached the agent, so this is a hang-up, a timeout or an old agent.
            Record("no_answer");
            outcome = $"NetRisk asked the agent to register it, without an answer: {ex.Message} "
                      + AdministratorRegisters();
        }

        return Fail(MachineIdentityFailure.NotAllowlisted, NotAllowlistedLead + " " + outcome);
    }

    /// <summary>Where the request stands, in the operator's words, with the one next step.</summary>
    private string Describe(MiaRegistrationResponse answer, SelfIdentity self)
    {
        var binary = self.Sha384Prefix is { } prefix ? $" (binary SHA-384 {prefix}…)" : string.Empty;
        const string Sync = "the agent applies an approval on its next allowlist sync (every 300 s), or at "
                            + "once with `sudo mia resync-allowlist --reload` on the host";

        switch (answer)
        {
            case MiaRegistrationResponse.AlreadyApproved approved:
                Record("approved_not_applied", approved.ApprovalId);
                return $"Its registration is already approved in CMIS (approval {approved.ApprovalId}), but the "
                       + $"agent has not applied it yet: {Sync}.";

            case MiaRegistrationResponse.Submitted s:
            {
                var id = s.RequestId ?? s.LocalId;
                var retry = s.RetryAfterSeconds is { } secs ? $" Retry after {secs} s." : string.Empty;
                var follow = $"Follow it with `sudo mia app status {id}`.";
                Record(s.State is "approved" or "auto_approved" ? "approved_not_applied" : s.State, id);

                return s.State switch
                {
                    "pending" => $"NetRisk asked the agent to have it approved: request {id}{binary} is pending "
                                 + $"approval in CMIS. An approver decides it there; {Sync}. {follow}",
                    "queued" => $"NetRisk asked the agent to have it approved: request {id}{binary} is queued on "
                                + "the host and reaches CMIS on the agent's next sync (CMIS unreachable, no host "
                                + $"identity yet, or CMIS still in legacy allowlist mode). {follow}",
                    "approved" or "auto_approved" =>
                        $"Its registration (request {id}) is approved in CMIS"
                        + (s.ApprovalId is { } a ? $" (approval {a})" : string.Empty)
                        + $", but the agent has not applied it yet: {Sync}.{retry}",
                    "denied" => $"An approver denied its registration in CMIS (request {id}){binary}.{retry} "
                                + "NetRisk does not ask again; an approver must reverse that decision. "
                                + follow,
                    "expired" => $"Its registration request {id} expired in CMIS before anyone decided. NetRisk "
                                 + "does not ask again for this executable. " + AdministratorRegisters(),
                    "refused" => $"CMIS refused the registration request {id} itself. "
                                 + AdministratorRegisters(),
                    _ => $"Its registration request {id} is in state '{s.State}'. {follow}"
                };
            }

            case MiaRegistrationResponse.Error e:
                return Refusal(e);

            default:
                return AdministratorRegisters();
        }
    }

    /// <summary>A registration the agent refused; the outright ones are remembered so they are not resent.</summary>
    private string Refusal(MiaRegistrationResponse.Error e)
    {
        var retry = e.RetryAfterSeconds is { } secs ? TimeSpan.FromSeconds(secs) : TimeSpan.FromMinutes(1);

        var (message, quiet) = e.Code switch
        {
            "file_not_eligible" => (
                "NetRisk asked the agent to register it, and the agent cannot (file_not_eligible): NetRisk "
                + "runs outside the agent's mount namespace — in a container — and FerroGate registers only "
                + "callers that share it (FerroGate docs/mia.md, app registration). " + AdministratorRegisters(),
                RefusalQuietPeriod),
            "registration_disabled" => (
                "NetRisk asked the agent to register it, but registration is switched off on this agent "
                + "(`[registration] enable = false`). " + AdministratorRegisters(), RefusalQuietPeriod),
            "server_unsupported" => (
                "NetRisk asked the agent to register it, and the agent or its CMIS does not support that here "
                + "(server_unsupported). " + AdministratorRegisters(), RefusalQuietPeriod),
            "permission_denied" => (
                "NetRisk asked the agent to register it, and the agent could not authenticate this process for "
                + "registration (its log says why). " + AdministratorRegisters(), RefusalQuietPeriod),
            "rate_limited" => (
                $"NetRisk asked the agent to register it, and the agent is rate limiting registrations; "
                + $"NetRisk asks again after {retry.TotalSeconds:0} s.", retry),
            _ => ($"NetRisk asked the agent to register it, and the agent refused ({e.Code}). "
                  + AdministratorRegisters(), TimeSpan.FromMinutes(5))
        };

        Record(e.Code == "file_not_eligible" ? "not_eligible" : e.Code);

        lock (_memoLock)
        {
            _refusalMemo = (NotAllowlistedLead + " " + message, _time.GetUtcNow() + quiet);
        }

        return message;
    }

    /// <summary>The administrator's way in, when the process cannot register itself.</summary>
    internal string AdministratorRegisters()
    {
        var self = _self.Value;
        var exe = self.Path ?? "<this process's executable>";
        var uid = self.Uid?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "<uid>";

        return "An administrator registers it on the host: `sudo mia app register --exe /proc/<host pid>/root"
               + $"{exe} --for-user {uid}`, then approves the request in CMIS with an any-path scope (a "
               + "container caller never matches a path); or enables `allowlist.propose` on the agent, which "
               + "reports this denied caller to CMIS as an observed request. Check with "
               + $"`sudo mia allowlist-diagnose --exe /proc/<host pid>/root{exe} --uid {uid}`.";
    }
}
