using Model.Plugins;

namespace ServerServices.Interfaces;

/// <summary>
/// The API's provisioning check for the plugin-sync credential (S57 Q1, A2, T402): run at start-up and every 6 hours, it
/// keeps exactly one good <c>plugins:sync</c> token acting as <c>svc-netrisk-jobs</c>, stored as ciphertext for the job
/// host. Never returns or logs the token.
/// </summary>
public interface IPluginSyncCredentialService
{
    Task<PluginSyncProvisioningResult> CheckAsync(CancellationToken ct = default);

    /// <summary>The non-secret state row, or null when none is stored.</summary>
    Task<PluginSyncTokenState?> ReadStateAsync(CancellationToken ct = default);
}

public enum PluginSyncProvisioningOutcome
{
    /// <summary>The stored token is good; nothing was written.</summary>
    Unchanged,

    /// <summary>The stored token is good and the rotated-out one's grace had passed, so it was revoked.</summary>
    PreviousRevoked,

    /// <summary>A new token was issued because there was none or the stored one was not usable (revoked at once).</summary>
    Issued,

    /// <summary>A new token replaced one with 30 days or less left, which keeps working for the grace period.</summary>
    Rotated,

    /// <summary><c>PluginSync:AutoProvision=false</c>: the sync tokens were revoked and none issued.</summary>
    Disabled,

    /// <summary>The master key is unavailable; nothing was read or written.</summary>
    KeyUnavailable,

    /// <summary>The service user is disabled or locked out; a new token would be refused too, so none was issued.</summary>
    ServiceUserDisabled,

    /// <summary>The <c>plugins_sync</c> permission is not in the database (older than version 118).</summary>
    PermissionMissing
}

/// <param name="KeyId">The current token's public key id, when there is one.</param>
/// <param name="Reason">Why a stored token was not kept, or why nothing could be done.</param>
/// <param name="RevokedKeyIds">The public key ids this check revoked.</param>
public sealed record PluginSyncProvisioningResult(
    PluginSyncProvisioningOutcome Outcome,
    string? KeyId = null,
    string? Reason = null,
    IReadOnlyList<string>? RevokedKeyIds = null);
