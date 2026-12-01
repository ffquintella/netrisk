using System.Globalization;
using Model.Secrets;

namespace ServerServices.Secrets.MachineIdentity;

/// <summary>What the FerroGate provider knows about this process's registration (S59 §4.6, T418).</summary>
internal interface IFerroGateRegistrationState
{
    /// <summary>This executable: path, SHA-384, uid. Computed once per process, streamed.</summary>
    FerroGateMachineIdentityProvider.SelfIdentity Self { get; }

    /// <summary>What the agent last said about it, or null before any machine-token request.</summary>
    (string State, string? RequestId, DateTimeOffset At)? LastRegistration { get; }

    /// <summary>The issuer of the last token minted for this process: the host's SPIFFE id.</summary>
    string? LastMachineId { get; }
}

/// <summary>
/// Builds the manual-registration guide from facts the server already holds. Pure, so every value and
/// every command is checked in a test; the commands follow <c>scripts/ops/mia-register-container.sh</c>
/// (T417), whose host-copy name is <c>&lt;dir&gt;/&lt;basename&gt;-&lt;first 12 hex&gt;</c>.
/// </summary>
internal static class FerroGateRegistrationGuideBuilder
{
    /// <summary>The script's default host directory (<c>DIR=</c> in mia-register-container.sh).</summary>
    internal const string HostCopyDirectory = "/var/lib/ferrogate-registration";

    /// <summary>A placeholder the operator replaces: the server cannot know its container's name.</summary>
    internal const string ContainerPlaceholder = "<container>";

    internal static FerroGateRegistrationGuide Build(FerroGateMachineIdentityProvider.SelfIdentity? self,
        (string State, string? RequestId, DateTimeOffset At)? last, string? agentMachineId,
        string? connectionMachineId, bool runsInContainer, bool supported)
    {
        var path = self?.Path ?? "/netrisk/API";
        var sha = self?.Sha384Hex;
        var uid = self?.Uid?.ToString(CultureInfo.InvariantCulture) ?? "<uid>";
        var name = Path.GetFileName(path);
        var hostCopy = sha is null ? null : $"{HostCopyDirectory}/{name}-{sha[..12]}";
        var target = runsInContainer ? hostCopy ?? $"{HostCopyDirectory}/{name}-<first 12 hex>" : path;

        var (machineId, source) = !string.IsNullOrWhiteSpace(agentMachineId)
            ? (agentMachineId, FerroGateMachineIdSource.AgentToken)
            : !string.IsNullOrWhiteSpace(connectionMachineId)
                ? (connectionMachineId.Trim(), FerroGateMachineIdSource.Connection)
                : (null, FerroGateMachineIdSource.None);

        var manual = runsInContainer
            ? new List<string>
            {
                $"sudo mkdir -p {HostCopyDirectory}",
                $"sudo docker cp {ContainerPlaceholder}:{path} {target}",
                $"sha384sum {target}",
                $"sudo chown root:root {target} && sudo chmod 755 {target}",
                $"sudo mia app register --exe {target} --for-user {uid}"
            }
            : [$"sudo mia app register --exe {path} --for-user {uid}"];

        return new FerroGateRegistrationGuide
        {
            Supported = supported,
            RunsInContainer = runsInContainer,
            ExecutablePath = path,
            Sha384 = sha,
            Uid = self?.Uid,
            HostCopyPath = runsInContainer ? hostCopy : null,
            MachineId = machineId,
            MachineIdSource = source,
            RegistrationState = last?.State,
            RegistrationRequestId = last?.RequestId,
            RegistrationCheckedAt = last?.At.UtcDateTime,
            HostScriptCommand = runsInContainer
                ? $"sudo scripts/ops/mia-register-container.sh {ContainerPlaceholder} --exe {path} --user {uid}"
                : manual[0],
            ManualCommands = manual,
            ApprovalScope = "any path",
            ResyncCommand = "sudo mia resync-allowlist --reload",
            DiagnoseCommand = $"sudo mia allowlist-diagnose --exe {target} --uid {uid}"
        };
    }

    /// <summary>Docker writes <c>/.dockerenv</c>, Podman <c>/run/.containerenv</c>.</summary>
    internal static bool InContainer() => File.Exists("/.dockerenv") || File.Exists("/run/.containerenv");
}
