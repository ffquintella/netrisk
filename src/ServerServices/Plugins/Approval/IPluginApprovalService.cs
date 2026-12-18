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
public sealed record PluginApprovalActor(int? UserId, string Name)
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

    Task<PluginApprovalOutcome> DecideAsync(int installationId, PluginApprovalDecision decision, PluginApprovalActor actor);

    Task<PluginApprovalOutcome> RejectAsync(int installationId, PluginApprovalActor actor);

    /// <summary>Revokes one capability, or every one with <see cref="PluginRevokeRequest.All"/> (D2.6).</summary>
    Task<PluginApprovalOutcome> RevokeAsync(int installationId, string capability, PluginApprovalActor actor);

    Task<PluginGrantEventPage> GetHistoryAsync(string pluginKey, int page, int pageSize);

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
