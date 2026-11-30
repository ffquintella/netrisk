using Serilog;
using ServerServices.Interfaces;

namespace ServerServices.Security.MasterKey;

/// <summary>One resolution of the master key: whether it is usable, and the non-secret facts that name it.</summary>
public sealed record MasterKeyAvailability(bool IsAvailable, MasterKeyBacking? Backing, string Location, string? KeyId,
    string? Problem)
{
    /// <summary>"ProtectedFile at /var/netrisk/NRServer/secrets/master.key, key id 1a2b3c4d5e6f": never the key.</summary>
    public string Describe() =>
        $"{(Backing is { } b ? b.ToString() : "unknown backing")} at {Location}" +
        (KeyId is null ? string.Empty : $", key id {KeyId}");
}

/// <summary>
/// Resolves the master key without throwing (S57, T402/T400): the plugin-sync provisioner and credential source ask it
/// before they touch <see cref="ISecretProtector"/>, whose constructor throws while a managed key file is missing. And
/// <see cref="CheckAtStartUp"/> is the start-up resolve each host runs, so in managed mode a missing file is reported
/// when the host starts, not at the first credential read. Outside managed mode it resolves nothing at start-up.
/// </summary>
public sealed class MasterKeyStatus(ILogger logger, IMasterKeyProvider provider)
{
    private readonly Lazy<MasterKeyAvailability> _resolution = new(() => Resolve(provider));

    public bool IsExternallyManaged => provider is MasterKeyProvider { IsExternallyManaged: true };

    /// <summary>The key's availability, resolved once. The provider logs its own refusal; this never throws.</summary>
    public MasterKeyAvailability Current => _resolution.Value;

    /// <summary>
    /// In managed mode, resolves the key now. The provider has already logged the one Error naming the file, so a failure
    /// adds only a Warning saying what stands down; the host keeps starting. Returns null outside managed mode.
    /// </summary>
    public MasterKeyAvailability? CheckAtStartUp()
    {
        if (!IsExternallyManaged) return null;

        var availability = Current;
        if (!availability.IsAvailable)
            logger.Warning("The credential encryption key is unavailable ({Key}): every stored credential is unreadable, " +
                           "and plugin sync and its credential provisioning stand down until the key file is mounted " +
                           "and this host restarted", availability.Describe());

        return availability;
    }

    private static MasterKeyAvailability Resolve(IMasterKeyProvider provider)
    {
        try
        {
            var key = provider.GetMasterKey();
            return new MasterKeyAvailability(true, provider.Backing, provider.Location, KeyIdOf(key), null);
        }
        catch (Exception ex)
        {
            return new MasterKeyAvailability(false, SafeBacking(provider), SafeLocation(provider), null, ex.Message);
        }
    }

    /// <summary>The same id the provider logs in managed mode, or null for a key that is not base64 of 32 bytes.</summary>
    private static string? KeyIdOf(string key)
    {
        var bytes = new byte[32];
        try
        {
            return Convert.TryFromBase64String(key.Trim(), bytes, out var written) && written == bytes.Length
                ? ExternallyManagedKeyFile.KeyIdOf(bytes)
                : null;
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private static MasterKeyBacking? SafeBacking(IMasterKeyProvider provider)
    {
        try
        {
            return provider.Backing;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string SafeLocation(IMasterKeyProvider provider)
    {
        try
        {
            return provider.Location;
        }
        catch (Exception)
        {
            return "an unknown location";
        }
    }
}
