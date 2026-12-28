using DAL.Enums;

namespace Model.Plugins;

/// <summary>The closed capability vocabulary of manifest schema 1 (S79 D1.3). Anything else is <em>unknown</em>.</summary>
public static class PluginCapabilityIds
{
    public const string UiNavigation = "ui.navigation";
    public const string UiWindows = "ui.windows";
    public const string RisksRead = "data.risks.read";
    public const string VulnerabilitiesRead = "data.vulnerabilities.read";
    public const string IncidentsRead = "data.incidents.read";
    public const string HostsRead = "data.hosts.read";
    public const string PermissionsRead = "data.permissions.read";
    public const string NetOutbound = "net.outbound";

    public static readonly IReadOnlyList<string> All =
        [UiNavigation, UiWindows, RisksRead, VulnerabilitiesRead, IncidentsRead, HostsRead, PermissionsRead, NetOutbound];

    /// <summary>The four record families a <c>data.*.read</c> grant may read; <see cref="PermissionsRead"/> is not one.</summary>
    public static readonly IReadOnlyList<string> RecordReads = [RisksRead, VulnerabilitiesRead, IncidentsRead, HostsRead];

    public static bool IsKnown(string? capability) => capability is not null && All.Contains(capability);

    public static bool IsRecordRead(string? capability) => capability is not null && RecordReads.Contains(capability);

    /// <summary>Any data read together with <see cref="NetOutbound"/> needs the high-risk acknowledgement (S79 D2.3).</summary>
    public static bool IsDataRead(string? capability) => IsRecordRead(capability) || capability == PermissionsRead;
}

/// <summary>
/// A capability's parameters, as requested by a manifest or as granted by an administrator (S79 D1.3, D1.4). Every member
/// is optional; which ones apply depends on the capability. A grant is always ⊆ the request.
/// </summary>
public sealed class PluginCapabilityParameters
{
    /// <summary><c>ui.navigation</c>: the navigation item ids.</summary>
    public List<string>? Items { get; set; }

    /// <summary><c>ui.windows</c>: the window ids.</summary>
    public List<string>? Windows { get; set; }

    /// <summary><c>ui.windows</c>: the exact DNS names a <c>link</c> component may open (at most 5).</summary>
    public List<string>? LinkHosts { get; set; }

    /// <summary><c>data.*.read</c>: <c>summary</c> or <c>detail</c>.</summary>
    public string? FieldSet { get; set; }

    /// <summary><c>data.*.read</c>: 1–500, clamped to the host cap.</summary>
    public int? MaxRows { get; set; }

    /// <summary><c>data.*.read</c>: the administrator's entity restriction (never in a manifest; at most 50).</summary>
    public List<int>? EntityIds { get; set; }

    /// <summary><c>data.permissions.read</c>: <c>self</c>, the only value of schema 1.</summary>
    public string? Subject { get; set; }

    /// <summary><c>net.outbound</c>: the exact https host names (at most 5).</summary>
    public List<string>? Hosts { get; set; }
}

/// <summary>How a capability of an upgrade compares with the active installation's grant (S79 D2.3, D2.5).</summary>
public enum PluginCapabilityDelta
{
    /// <summary>A first installation (or a downgrade, which is a full review): nothing to compare with.</summary>
    FirstReview = 0,
    New = 1,
    Widened = 2,
    Unchanged = 3,
    NoLongerRequested = 4
}

/// <summary>One capability as the approval dialog shows it.</summary>
public sealed class PluginCapabilityRequestView
{
    public string Capability { get; set; } = string.Empty;

    /// <summary>False for a name this host's vocabulary lacks: shown as "not supported", recorded as denied.</summary>
    public bool Known { get; set; }

    public bool Required { get; set; }

    public PluginCapabilityParameters? Requested { get; set; }

    /// <summary>What the active installation grants today (upgrades), or what this one grants once decided.</summary>
    public PluginCapabilityParameters? Granted { get; set; }

    public PluginCapabilityDelta Delta { get; set; }

    /// <summary>Whether the administrator decides it; an unchanged capability of an upgrade is carried over instead.</summary>
    public bool NeedsDecision { get; set; }

    public PluginCapabilityDecision Decision { get; set; }

    /// <summary>The publisher's own explanation, sanitised: shown in a box captioned as the publisher's text.</summary>
    public string? PublisherWhy { get; set; }
}

/// <summary>Which data families one declared window reads, so a denial's effect is visible before it is made.</summary>
public sealed class PluginWindowReadsView
{
    public string WindowId { get; set; } = string.Empty;

    public string? Title { get; set; }

    public List<string> Reads { get; set; } = new();
}

/// <summary>Who signed a package, as verified by the host (never as the package declares it).</summary>
public sealed class PluginSignerView
{
    public bool Signed { get; set; }

    public bool Trusted { get; set; }

    public string? Thumbprint { get; set; }
}

/// <summary>Everything an administrator needs to decide one pending manifest plugin (S79 D2.3).</summary>
public sealed class PluginApprovalRequestView
{
    public int InstallationId { get; set; }

    public string PluginKey { get; set; } = string.Empty;

    public string PluginName { get; set; } = string.Empty;

    public string PluginVersion { get; set; } = string.Empty;

    /// <summary>The publisher the package declares (unverified).</summary>
    public string? DeclaredPublisher { get; set; }

    public PluginSignerView Signer { get; set; } = new();

    public string PackageSha256 { get; set; } = string.Empty;

    /// <summary>The digest of the manifest shown; the decision must name it back.</summary>
    public string ManifestSha256 { get; set; } = string.Empty;

    public int ManifestSchema { get; set; }

    public string? Description { get; set; }

    public PluginInstallationState State { get; set; }

    /// <summary>The active version this would replace, when it is an upgrade or a downgrade.</summary>
    public string? UpgradeFromVersion { get; set; }

    public bool IsDowngrade { get; set; }

    public List<PluginCapabilityRequestView> Capabilities { get; set; } = new();

    public List<PluginWindowReadsView> Windows { get; set; } = new();

    /// <summary>The package is not signed by a trusted publisher: approving it needs the unsigned acknowledgement.</summary>
    public bool RequiresUnsignedAcknowledgement { get; set; }

    /// <summary>A required capability this host does not know: the package can only be rejected.</summary>
    public bool CanBeApproved { get; set; }

    public DateTime CreatedAt { get; set; }
}

/// <summary>One administrator decision on one requested capability.</summary>
public sealed class PluginCapabilityDecisionInput
{
    public string Capability { get; set; } = string.Empty;

    public bool Grant { get; set; }

    /// <summary>The granted parameters; null grants exactly what was requested.</summary>
    public PluginCapabilityParameters? Parameters { get; set; }
}

/// <summary>The body of <c>POST /PluginApprovals/{installationId}/decision</c> (S79 D2.4).</summary>
public sealed class PluginApprovalDecision
{
    /// <summary>The manifest digest the dialog displayed: a decision on any other manifest is refused.</summary>
    public string ManifestSha256 { get; set; } = string.Empty;

    public List<PluginCapabilityDecisionInput> Decisions { get; set; } = new();

    public bool AcknowledgeUnsigned { get; set; }

    public bool AcknowledgeHighRisk { get; set; }

    public bool EnableNow { get; set; }

    /// <summary>
    /// The administrator's security-key answer to the challenge issued for this very decision (T620). Needed by every
    /// decision that approves; ignored by one that ends in a rejection.
    /// </summary>
    public PluginApprovalProof? Proof { get; set; }
}

/// <summary>A security key's answer to one <see cref="PluginApprovalProofChallenge"/> (S79 D2.4, T620). Single-use.</summary>
public sealed class PluginApprovalProof
{
    public string Id { get; set; } = string.Empty;

    /// <summary>The WebAuthn assertion, as the authenticator response JSON.</summary>
    public string Assertion { get; set; } = string.Empty;
}

/// <summary>What <c>POST /PluginApprovals/{installationId}/decision/proof</c> answers for a decision the server checked.</summary>
public sealed class PluginApprovalProofChallenge
{
    /// <summary>False when the decision ends in a rejection, which only narrows and so needs no key.</summary>
    public bool Required { get; set; }

    /// <summary>Sent back as <see cref="PluginApprovalProof.Id"/>. Never logged.</summary>
    public string? ProofId { get; set; }

    /// <summary>The <c>PublicKeyCredentialRequestOptions</c> JSON the key answers.</summary>
    public string? OptionsJson { get; set; }

    public int ExpiresInSeconds { get; set; }
}

/// <summary>The body of <c>POST /PluginApprovals/{installationId}/revoke</c>: one capability, or <c>all</c>.</summary>
public sealed class PluginRevokeRequest
{
    public const string All = "all";

    public string Capability { get; set; } = string.Empty;
}

/// <summary>The outcome of a decision, a rejection, a revocation or a verification.</summary>
public sealed class PluginApprovalResult
{
    public int InstallationId { get; set; }

    public string PluginKey { get; set; } = string.Empty;

    public PluginInstallationState State { get; set; }

    public string Message { get; set; } = string.Empty;
}

/// <summary>A refusal the API returns with 403, 404, 409 or 422: a stable code and a sentence.</summary>
public sealed class PluginApprovalError
{
    public string Code { get; set; } = string.Empty;

    public string Message { get; set; } = string.Empty;
}

/// <summary>One row of a plugin's approval history (<c>plugin_grant_events</c>).</summary>
public sealed class PluginGrantEventView
{
    public long Id { get; set; }

    public int InstallationId { get; set; }

    public string PluginKey { get; set; } = string.Empty;

    public string? PluginVersion { get; set; }

    public PluginGrantEventKind Event { get; set; }

    public string? Capability { get; set; }

    public string? Parameters { get; set; }

    public string Actor { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; }
}

/// <summary>A page of a plugin's approval history, newest first.</summary>
public sealed class PluginGrantEventPage
{
    public List<PluginGrantEventView> Items { get; set; } = new();

    public int Page { get; set; }

    public int PageSize { get; set; }

    public int Total { get; set; }
}

/// <summary>
/// What the desktop client gets back from an approval call: the result, or the server's refusal with its code and its
/// sentence, which the dialog shows as it is.
/// </summary>
public sealed class PluginApprovalResponse
{
    public PluginApprovalResult? Result { get; init; }

    public PluginApprovalError? Error { get; init; }

    public bool Success => Result is not null;
}

/// <summary>What the desktop client gets back when it asks for a decision's challenge: the challenge, or the refusal.</summary>
public sealed class PluginApprovalProofResponse
{
    public PluginApprovalProofChallenge? Challenge { get; init; }

    public PluginApprovalError? Error { get; init; }
}
