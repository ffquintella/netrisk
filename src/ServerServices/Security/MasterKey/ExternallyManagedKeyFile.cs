using System.Security.Cryptography;
using Model.Exceptions;
using Serilog;

namespace ServerServices.Security.MasterKey;

/// <summary>
/// T405 (S57): the master key as one externally managed file, the same file mounted read-only into the API, job-host and
/// console containers so all three decrypt the same ciphertext. Read only: nothing here creates, writes or replaces a key,
/// and no hardware store or environment variable is consulted. Every failure throws
/// <see cref="MasterKeyUnavailableException"/> naming the path, and neither the key nor the file's content is logged.
/// </summary>
internal sealed class ExternallyManagedKeyFile
{
    private const int KeyBytes = 32;

    /// <summary>A key file is 44 base64 characters and a newline; anything this large is not one, so it is not read.</summary>
    private const long MaxFileBytes = 4096;

    private const UnixFileMode OtherThanOwner =
        UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
        UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    private readonly string? _settingError;

    private ExternallyManagedKeyFile(string path, string? settingError)
    {
        Path = path;
        _settingError = settingError;
    }

    /// <summary>The one file read, <c>&lt;secrets folder&gt;/master.key</c>: <c>/var/netrisk/NRServer/secrets/master.key</c> on Linux.</summary>
    public string Path { get; }

    /// <summary>
    /// Null when the setting is absent, empty or false, which keeps today's chain. A value that is neither true nor false
    /// is managed mode with an error: it fails closed rather than quietly meaning "create a key".
    /// </summary>
    public static ExternallyManagedKeyFile? From(string? setting, string secretsFolder)
    {
        if (string.IsNullOrWhiteSpace(setting)) return null;

        var path = System.IO.Path.Combine(secretsFolder, ProtectedFileMasterKeyStore.FileName);
        if (bool.TryParse(setting.Trim(), out var managed)) return managed ? new ExternallyManagedKeyFile(path, null) : null;

        return new ExternallyManagedKeyFile(path,
            $"{MasterKeyProvider.ManagedSetting} is '{setting.Trim()}', which is neither true nor false. Refusing to resolve "
            + $"the credential encryption key rather than guess whether to read {path} or create a key");
    }

    /// <summary>First 12 lowercase hex characters of the SHA-256 of the key bytes. Not secret: 48 bits of a hash of 256.</summary>
    public static string KeyIdOf(ReadOnlySpan<byte> key) => Convert.ToHexStringLower(SHA256.HashData(key))[..12];

    /// <summary>The key exactly as the protected-file store has always returned it (trimmed text), or a throw.</summary>
    public string Read(ILogger logger)
    {
        if (_settingError is not null) throw Refuse(logger, _settingError);

        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(MasterKeyProvider.EnvironmentVariable)))
            throw Refuse(logger,
                $"{MasterKeyProvider.ManagedSetting} is true and {MasterKeyProvider.EnvironmentVariable} is also set. "
                + $"Refusing to guess which key is meant: unset the variable, the key is the file {Path}");

        string content;
        try
        {
            var file = new FileInfo(Path);
            if (!file.Exists) throw Refuse(logger, Refusal("is missing"));
            if (file.Length > MaxFileBytes) throw Refuse(logger, Refusal("does not hold a base64-encoded 32-byte key"));
            content = File.ReadAllText(Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw Refuse(logger, Refusal($"is unreadable ({ex.GetType().Name})"), ex);
        }

        // Trimmed text, not a re-encoding: an adopted key must derive exactly what the protected-file store derived.
        var key = content.Trim();
        if (key.Length == 0) throw Refuse(logger, Refusal("is empty"));

        var bytes = new byte[KeyBytes];
        try
        {
            if (!Convert.TryFromBase64String(key, bytes, out var written) || written != KeyBytes)
                throw Refuse(logger, Refusal("does not hold a base64-encoded 32-byte key"));

            WarnOnWeakMode(logger);
            logger.Information(
                "The credential encryption key is read from the externally managed file {Location} ({Setting}), key id {KeyId}",
                Path, MasterKeyProvider.ManagedSetting, KeyIdOf(bytes));
            return key;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private string Refusal(string problem) =>
        $"{MasterKeyProvider.ManagedSetting} is true and the master key file {Path} {problem}. Refusing to create a key: "
        + "a new key would silently orphan every stored credential. Check the key-file mount (dockerapp_netrisk)";

    /// <summary>Logs the refusal once, as an Error, and returns the exception to throw.</summary>
    private static MasterKeyUnavailableException Refuse(ILogger logger, string message, Exception? inner = null)
    {
        logger.Error(inner, "{Refusal}", message);
        return inner is null
            ? new MasterKeyUnavailableException(message + ".")
            : new MasterKeyUnavailableException(message + ".", inner);
    }

    /// <summary>
    /// Reported, not refused: a read-only bind mount's mode is the host's to fix. The owner is not checked (.NET exposes
    /// no file owner), but a file with no group or other access that this process can read is its own, unless it is root.
    /// </summary>
    private void WarnOnWeakMode(ILogger logger)
    {
        if (OperatingSystem.IsWindows()) return;

        UnixFileMode mode;
        try
        {
            mode = File.GetUnixFileMode(Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        if ((mode & OtherThanOwner) == 0) return;

        logger.Warning(
            "The master key file {Location} has mode {Mode}: users other than its owner can read or change it. It should "
            + "be 0600 or 0400 and owned by the NetRisk process user; fix it on the host (dockerapp_netrisk)",
            Path, Convert.ToString((int)mode, 8).PadLeft(4, '0'));
    }
}
