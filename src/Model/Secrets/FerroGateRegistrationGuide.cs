using System;
using System.Collections.Generic;

namespace Model.Secrets;

/// <summary>Where the machine identity shown in a <see cref="FerroGateRegistrationGuide"/> came from.</summary>
public enum FerroGateMachineIdSource
{
    /// <summary>Nothing known: no token was ever minted and the connection names no machine.</summary>
    None = 0,

    /// <summary>The issuer of the last machine token the host's agent minted for this process — authoritative.</summary>
    AgentToken = 1,

    /// <summary>The connection's Machine ID field, as an operator typed it — not verified.</summary>
    Connection = 2
}

/// <summary>
/// What an administrator needs to register this NetRisk API process with the host's FerroGate agent
/// by hand (S59 §4.6, T418): the executable's SHA-384 and uid, the host-copy path, the commands and
/// the CMIS approval values. Identifiers and paths only — nothing here authenticates anything.
/// </summary>
public class FerroGateRegistrationGuide
{
    /// <summary>False where the host cannot speak to a FerroGate agent (Windows).</summary>
    public bool Supported { get; set; }

    /// <summary>Whether this process runs in a container, which is what makes the host copy necessary.</summary>
    public bool RunsInContainer { get; set; }

    /// <summary>The executable the API process runs (in the image, <c>/netrisk/API</c>).</summary>
    public string ExecutablePath { get; set; } = string.Empty;

    /// <summary>Lower-case hex SHA-384 of that executable, or null when it could not be read.</summary>
    public string? Sha384 { get; set; }

    /// <summary>The uid the process runs as, or null where the platform does not say.</summary>
    public int? Uid { get; set; }

    /// <summary>Where the host copy goes (<c>/var/lib/ferrogate-registration/&lt;name&gt;-&lt;12 hex&gt;</c>).</summary>
    public string? HostCopyPath { get; set; }

    public string? MachineId { get; set; }

    public FerroGateMachineIdSource MachineIdSource { get; set; }

    /// <summary>
    /// The last registration state this process learned from its agent: <c>pending</c>, <c>queued</c>,
    /// <c>approved_not_applied</c>, <c>denied</c>, <c>expired</c>, <c>refused</c>, <c>not_eligible</c>,
    /// <c>registration_disabled</c>, <c>rate_limited</c>, <c>no_answer</c>, <c>admitted</c>; null when unknown.
    /// </summary>
    public string? RegistrationState { get; set; }

    public string? RegistrationRequestId { get; set; }

    public DateTime? RegistrationCheckedAt { get; set; }

    /// <summary>The one-line host command (<c>scripts/ops/mia-register-container.sh</c>).</summary>
    public string HostScriptCommand { get; set; } = string.Empty;

    /// <summary>The same steps by hand, in order.</summary>
    public List<string> ManualCommands { get; set; } = [];

    /// <summary>The scope an approver chooses in CMIS. Always "any path" for a container caller.</summary>
    public string ApprovalScope { get; set; } = string.Empty;

    public string ResyncCommand { get; set; } = string.Empty;

    public string DiagnoseCommand { get; set; } = string.Empty;
}
