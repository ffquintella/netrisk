using System.Text.Json;
using System.Text.Json.Serialization;

namespace Model.Plugins;

/// <summary>
/// The auto-provisioned plugin-sync credential (S57 Q1, A2, T402): its two <c>settings</c> rows, the service identity it
/// acts as, and its lifetime. The API writes both rows in one transaction; the job host reads them on every pass.
/// </summary>
public static class PluginSyncToken
{
    /// <summary><c>ISecretProtector</c> ciphertext of the full token; empty when none is provisioned.</summary>
    public const string TokenSetting = "plugins_sync_token";

    /// <summary>JSON <see cref="PluginSyncTokenState"/>: nothing secret.</summary>
    public const string StateSetting = "plugins_sync_token_state";

    public const string ServiceLogin = "svc-netrisk-jobs";
    public const string ServiceRoleName = "plugin-sync-service";
    public const string TokenName = "plugin-sync (auto-provisioned)";

    /// <summary>FGV §5.3.8: system credentials rotate every six months.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(180);

    /// <summary>A token with less than this left is replaced.</summary>
    public static readonly TimeSpan RotateBefore = TimeSpan.FromDays(30);

    /// <summary>How long a rotated-out token keeps working, so a job host switches before it dies.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromHours(24);

    public const int RateLimitPerMinute = 30;

    /// <summary>What <c>ApiTokensController.Revoke</c> says when an administrator revokes the current sync token.</summary>
    public const string RevokedNote =
        "This is the plugin-sync service token; the API will issue a replacement at its next check. To stop plugin " +
        "sync, set PluginSync:AutoProvision=false on the API.";
}

/// <summary>The non-secret <c>plugins_sync_token_state</c> row. Wire names are pinned: two hosts read it.</summary>
public sealed class PluginSyncTokenState
{
    [JsonPropertyName("tokenId")]
    public int? TokenId { get; set; }

    /// <summary>The token's public key id, documented as safe to log.</summary>
    [JsonPropertyName("keyId")]
    public string? KeyId { get; set; }

    [JsonPropertyName("expiresAtUtc")]
    public DateTime? ExpiresAtUtc { get; set; }

    [JsonPropertyName("provisionedAtUtc")]
    public DateTime? ProvisionedAtUtc { get; set; }

    /// <summary>The token a rotation replaced, revoked once <see cref="PreviousRevokeAfterUtc"/> has passed.</summary>
    [JsonPropertyName("previousTokenId")]
    public int? PreviousTokenId { get; set; }

    [JsonPropertyName("previousRevokeAfterUtc")]
    public DateTime? PreviousRevokeAfterUtc { get; set; }

    public string ToJson() => JsonSerializer.Serialize(this);

    /// <summary>The state, or null for an empty, missing or unreadable row.</summary>
    public static PluginSyncTokenState? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;

        try
        {
            return JsonSerializer.Deserialize<PluginSyncTokenState>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
