using DAL.Context;
using Model.Plugins;
using ServerServices.Plugins.Manifest;

namespace ServerServices.Plugins.Approval;

/// <summary>Which host a <see cref="Services.PluginsService"/> serves: only the API ever writes approval state (S79 D2.8).</summary>
public enum PluginHostRole
{
    Api = 0,
    JobHost = 1
}

/// <summary>Who made an approval change: an administrator, or the host itself (<c>system</c>) for the load gate.</summary>
/// <param name="SessionJti">The bearer session of the request, when it has one: a security-key proof is bound to it (T620).</param>
public sealed record PluginApprovalActor(int? UserId, string Name, string? SessionJti = null, string? ClientAddress = null)
{
    public static PluginApprovalActor System { get; } = new(null, AuditableContext.SystemActor);
}

/// <summary>A manifest package on disk, as the installer or the load pass read it.</summary>
public sealed record PluginPackageCandidate(
    PluginManifest Manifest,
    string ManifestJson,
    string ManifestSha256,
    string PackageSha256,
    bool SignatureTrusted,
    string? SignatureThumbprint,
    string InstallDirectory);

/// <summary>What registering a package produced: the request to show, and whether the package is already active.</summary>
public sealed record PluginRegistration(PluginApprovalRequestView Request, bool IsActive);

/// <summary>
/// The file-side work a decision leaves to <see cref="Services.PluginsService"/>: directories to remove (a rejected
/// package, a superseded version), whether the plugin must be switched off (a revoked one), and the directory an
/// approval made active, whose legacy copies (D2.9) are retired so the two never load under one name.
/// </summary>
public sealed record PluginApprovalOutcome(
    PluginApprovalResult Result,
    string PluginName,
    IReadOnlyList<string> DirectoriesToRemove,
    bool DisablePlugin,
    string? ActivatedDirectory = null);

/// <summary>What an installation was approved as: the gate compares the files on disk with these (S79 D2.8).</summary>
public sealed record PluginBinding(
    int InstallationId,
    string PluginKey,
    string PluginName,
    string PluginVersion,
    string ManifestSha256,
    string PackageSha256,
    string? SignatureThumbprint,
    string InstallDirectory);

/// <summary>
/// An active installation as the plugin data reader needs it (S79 D3, T611). A class and not a record: the salt keys every
/// caller pseudonym of the plugin, and a record would print it.
/// </summary>
public sealed class PluginActiveInstallation
{
    public required int InstallationId { get; init; }

    public required string PluginKey { get; init; }

    public required string PluginName { get; init; }

    /// <summary>Never sent to a client, to the plugin or to a log.</summary>
    public required string CallerSalt { get; init; }

    /// <summary>The manifest as it was approved, not as the file on disk reads now.</summary>
    public required PluginManifest Manifest { get; init; }
}

/// <summary>What the files of an installation directory hash to now.</summary>
public sealed record PluginBindingObservation(string? ManifestSha256, string? PackageSha256, string? SignatureThumbprint);

/// <summary>
/// Install-time granular approval of manifest plugins (S79 D2, T605). Database only: it never touches the plugins
/// directory and never loads an assembly; <see cref="Services.PluginsService"/> does both from what this returns.
/// Every refusal is a <see cref="Model.Exceptions.PluginApprovalRefusedException"/>, and every change commits in one save
/// with its <c>plugin_grant_events</c> rows (<c>PluginGrantRecorder</c>).
/// </summary>
public interface IPluginApprovalService
{
    /// <summary>Registers a package as pending, or carries an upgrade with no delta over (D2.5). Idempotent per package.</summary>
    Task<PluginRegistration> RegisterAsync(PluginPackageCandidate candidate, PluginApprovalActor actor);

    Task<IReadOnlyList<PluginApprovalRequestView>> GetPendingAsync();

    Task<PluginApprovalRequestView> GetRequestAsync(int installationId);

    /// <summary>
    /// Checks <paramref name="decision"/> exactly as <see cref="DecideAsync"/> would and, when it approves, issues the
    /// security-key challenge that only this administrator can answer and only for this decision (T620). Changes nothing.
    /// </summary>
    Task<PluginApprovalProofChallenge> BeginDecisionProofAsync(int installationId, PluginApprovalDecision decision,
        PluginApprovalActor actor);

    /// <summary>
    /// Decides a pending installation (D2.4). A decision that approves needs <see cref="PluginApprovalDecision.Proof"/>;
    /// one that ends in a rejection does not (T620).
    /// </summary>
    Task<PluginApprovalOutcome> DecideAsync(int installationId, PluginApprovalDecision decision, PluginApprovalActor actor);

    Task<PluginApprovalOutcome> RejectAsync(int installationId, PluginApprovalActor actor);

    /// <summary>Revokes one capability, or every one with <see cref="PluginRevokeRequest.All"/> (D2.6).</summary>
    Task<PluginApprovalOutcome> RevokeAsync(int installationId, string capability, PluginApprovalActor actor);

    Task<PluginGrantEventPage> GetHistoryAsync(string pluginKey, int page, int pageSize);

    /// <summary>What was read through <paramref name="pluginKey"/>, over every installation of it, newest first (T612).</summary>
    Task<PluginDataAccessPage> GetAccessLogAsync(string pluginKey, int page, int pageSize);

    /// <summary>The active installation of <paramref name="pluginKey"/> with its approved manifest, or null.</summary>
    Task<PluginActiveInstallation?> GetActiveInstallationAsync(string pluginKey);

    /// <summary>
    /// Every active installation, one per plugin key, by plugin name. One whose stored manifest does not read is logged and
    /// left out, so a single bad row does not empty everybody's list.
    /// </summary>
    Task<IReadOnlyList<PluginActiveInstallation>> GetActiveInstallationsAsync();

    /// <summary>
    /// What an installation may do at this moment: each granted capability with its granted parameters. Null when it is no
    /// longer active, which is not the same as an active one with nothing granted. A grant whose parameters are missing or
    /// do not read is left out, so it grants nothing rather than everything it does not say.
    /// </summary>
    Task<IReadOnlyDictionary<string, PluginCapabilityParameters>?> GetGrantsInForceAsync(int installationId);

    /// <summary>The active installation of <paramref name="pluginKey"/>, or null: what the load gate may load.</summary>
    Task<PluginBinding?> GetActiveBindingAsync(string pluginKey);

    /// <summary>Any installation's binding, whatever its state (for "Verify again").</summary>
    Task<PluginBinding?> GetBindingAsync(int installationId);

    /// <summary>
    /// The newest live installation recorded in <paramref name="directoryName"/>, of any plugin, or null. The load pass
    /// registers what it finds on disk only where nothing is recorded or the files still match the record (D2.8).
    /// </summary>
    Task<PluginBinding?> GetBindingByDirectoryAsync(string directoryName);

    /// <summary>The API's half of a failed gate check: the active installation becomes <c>BindingBroken</c>.</summary>
    Task MarkBindingBrokenAsync(int installationId, string what);

    /// <summary>"Verify again": restores a <c>BindingBroken</c> installation whose files match the approval again.</summary>
    Task<PluginApprovalOutcome> RestoreBindingAsync(int installationId, PluginBindingObservation observed, PluginApprovalActor actor);

    /// <summary>Why <paramref name="pluginName"/> may not be switched on, or null (a legacy plugin, or an active one).</summary>
    Task<string?> GetEnableRefusalAsync(string pluginName);

    /// <summary>Records the enabled switch of an active manifest plugin; a legacy plugin records nothing.</summary>
    Task RecordSwitchAsync(string pluginName, bool enabled, PluginApprovalActor actor);

    /// <summary>Marks every live installation of <paramref name="pluginName"/> uninstalled.</summary>
    Task MarkUninstalledAsync(string pluginName, PluginApprovalActor actor);
}
