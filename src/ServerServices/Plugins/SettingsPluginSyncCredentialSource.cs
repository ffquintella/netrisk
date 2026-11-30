using DAL.Entities;
using Microsoft.EntityFrameworkCore;
using Model.Exceptions;
using Model.Plugins;
using Model.Secrets;
using ServerServices.Interfaces;
using ServerServices.Security.MasterKey;
using ServerServices.Services;
using Tools.Security;

namespace ServerServices.Plugins;

/// <summary>
/// The job host's plugin-sync credential (T400, S57 Q1 "How the job host reads it"): the API's
/// <c>plugins_sync_token</c> row, decrypted with <see cref="ISecretProtector"/> on every pass and never cached, with the
/// expiry from <c>plugins_sync_token_state</c>. Every failure is a state, never an exception, and names the master-key
/// backing and location, never the ciphertext. A vault reference is refused: resolving one needs the vault plugin this
/// credential downloads, and the API writes the value itself.
/// </summary>
public sealed class SettingsPluginSyncCredentialSource(IDalService dal, MasterKeyStatus masterKey,
    Lazy<ISecretProtector> protector) : IPluginSyncCredentialSource
{
    private const string Replaced = "the API's next provisioning check replaces it";

    public async Task<PluginSyncCredential> ReadAsync(CancellationToken ct = default)
    {
        var key = masterKey.Current;
        if (!key.IsAvailable)
            return PluginSyncCredential.Undecryptable(
                $"the credential encryption key is unavailable ({key.Describe()}); mount the same key file as the API",
                null, "key-unavailable");

        List<Setting> rows;
        await using (var db = dal.GetContext(withIdentity: false))
        {
            rows = await db.Settings.AsNoTracking()
                .Where(s => s.Name == PluginSyncToken.TokenSetting || s.Name == PluginSyncToken.StateSetting)
                .ToListAsync(ct);
        }

        var ciphertext = rows.FirstOrDefault(r => r.Name == PluginSyncToken.TokenSetting)?.Value;
        if (string.IsNullOrEmpty(ciphertext))
            return PluginSyncCredential.Absent(
                $"the API has not provisioned it ({PluginSyncToken.TokenSetting} is empty); it does so at start-up " +
                "unless PluginSync:AutoProvision is false", key.KeyId);

        // Changes with the ciphertext, so the receiver logs a failure once per stored value; the hash is not the value.
        var failureId = HashTool.CreateSha256(ciphertext)[..16];

        if (SecretReference.IsReference(ciphertext))
            return PluginSyncCredential.Undecryptable(
                "the stored value is a vault reference, which this credential never is: resolving it would need the " +
                $"vault plugin this credential downloads; {Replaced}", key.KeyId, failureId);

        if (!protector.Value.LooksProtected(ciphertext))
            return PluginSyncCredential.Undecryptable($"the stored value is not ciphertext; {Replaced}", key.KeyId, failureId);

        string? token;
        try
        {
            token = protector.Value.Unprotect(ciphertext);
        }
        catch (SecretProtectionException)
        {
            return PluginSyncCredential.Undecryptable(
                $"it does not decrypt with this host's credential encryption key ({key.Describe()}); the API and this " +
                "host must mount the same key file", key.KeyId, failureId);
        }

        if (SecretReference.IsReference(token))
            return PluginSyncCredential.Undecryptable(
                $"the decrypted value is a vault reference, which this credential never is; {Replaced}", key.KeyId, failureId);

        if (!TryKeyId(token, out var keyId))
            return PluginSyncCredential.Undecryptable($"the decrypted value is not an API token; {Replaced}", key.KeyId,
                failureId);

        var state = PluginSyncTokenState.Parse(rows.FirstOrDefault(r => r.Name == PluginSyncToken.StateSetting)?.Value);
        var expires = string.Equals(state?.KeyId, keyId, StringComparison.Ordinal) ? state!.ExpiresAtUtc : null;

        return PluginSyncCredential.Usable(token!, keyId, key.KeyId, expires);
    }

    /// <summary>The public key id of <c>nrk_&lt;keyId&gt;_&lt;secret&gt;</c>, the documented token shape.</summary>
    private static bool TryKeyId(string? token, out string keyId)
    {
        keyId = string.Empty;
        if (token is null || !token.StartsWith(ApiToken.SecretPrefix, StringComparison.Ordinal)) return false;

        var body = token[ApiToken.SecretPrefix.Length..];
        var separator = body.IndexOf('_');
        if (separator <= 0 || separator == body.Length - 1) return false;

        keyId = body[..separator];
        return true;
    }
}
