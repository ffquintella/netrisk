using System.Security.Cryptography;
using System.Text;

namespace ServerServices.Interfaces;

/// <summary>
/// Supplies the plugin sync receiver's API credential (S57 Q1, A2). Read fresh on every pass and once more after a 401,
/// never cached across passes, so a rotated token is picked up on the next pass. The job host's implementation (T400)
/// decrypts <c>settings.plugins_sync_token</c>; it reports a decrypt failure as a state, never as an exception.
/// </summary>
public interface IPluginSyncCredentialSource
{
    Task<PluginSyncCredential> ReadAsync(CancellationToken ct = default);
}

public enum PluginSyncCredentialState
{
    Usable,
    Absent,
    Undecryptable
}

/// <summary>
/// One reading of the credential. The token is held in a private field and only ever leaves as a request header, so
/// neither <see cref="ToString"/> nor a structured logger's destructuring can print it.
/// </summary>
public sealed class PluginSyncCredential
{
    private readonly string? _token;

    private PluginSyncCredential(PluginSyncCredentialState state, string? token, string? keyId, string? masterKeyId,
        string? detail, string? failureId, DateTime? expiresAtUtc = null)
    {
        State = state;
        _token = token;
        KeyId = keyId;
        MasterKeyId = masterKeyId;
        Detail = detail;
        FailureId = failureId;
        ExpiresAtUtc = expiresAtUtc;
    }

    public PluginSyncCredentialState State { get; }

    /// <summary>The token's public key id (safe to log).</summary>
    public string? KeyId { get; }

    /// <summary>The non-secret id of the master key the credential was (or could not be) decrypted with.</summary>
    public string? MasterKeyId { get; }

    /// <summary>Why the credential is not usable: names the master-key backing and location, never the ciphertext.</summary>
    public string? Detail { get; }

    /// <summary>Changes when the stored ciphertext changes, so the receiver logs a decrypt failure once per ciphertext.</summary>
    public string? FailureId { get; }

    /// <summary>
    /// The token's expiry as the API recorded it beside the ciphertext (<c>plugins_sync_token_state</c>), or null. Read
    /// with the token on every pass, so a rotation shows even when the manifest answers 304.
    /// </summary>
    public DateTime? ExpiresAtUtc { get; }

    public bool IsUsable => State == PluginSyncCredentialState.Usable && !string.IsNullOrEmpty(_token);

    public static PluginSyncCredential Usable(string token, string? keyId, string? masterKeyId = null,
        DateTime? expiresAtUtc = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        return new PluginSyncCredential(PluginSyncCredentialState.Usable, token, keyId, masterKeyId, null, null,
            expiresAtUtc);
    }

    public static PluginSyncCredential Absent(string detail, string? masterKeyId = null) =>
        new(PluginSyncCredentialState.Absent, null, null, masterKeyId, detail, null);

    public static PluginSyncCredential Undecryptable(string detail, string? masterKeyId = null, string? failureId = null) =>
        new(PluginSyncCredentialState.Undecryptable, null, null, masterKeyId, detail, failureId);

    /// <summary>Adds the <c>Authorization</c> header. The only way the token leaves this object.</summary>
    public void ApplyTo(IDictionary<string, string> headers)
    {
        if (!IsUsable) throw new InvalidOperationException("The plugin sync credential is not usable.");
        headers["Authorization"] = "Bearer " + _token;
    }

    /// <summary>Whether both readings hold the same token, compared in fixed time.</summary>
    public bool HasSameTokenAs(PluginSyncCredential other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (_token is null || other._token is null) return _token is null && other._token is null;

        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(_token), Encoding.UTF8.GetBytes(other._token));
    }

    public override string ToString() => $"PluginSyncCredential({State}, key {KeyId ?? "none"})";
}
