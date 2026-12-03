using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Fido2NetLib;
using Fido2NetLib.Serialization;
using Microsoft.Extensions.Configuration;
using ILogger = Serilog.ILogger;

namespace ServerServices.Security;

/// <summary>The outcome of loading the metadata blob: what the startup check reports and refuses on.</summary>
public sealed record SecurityKeyMetadataStatus(bool Loaded, string? Error, int Entries, int? Number, string? NextUpdate);

/// <summary>
/// FIDO metadata (MDS3) for the AAGUID allow-list (S60 T442). It is the <see cref="IMetadataService"/> Fido2 asks during
/// registration, so the library checks an attestation chain against the roots listed for the model, and NetRisk asks it
/// too, because the library treats a missing entry as "nothing to check" rather than as a refusal.
/// </summary>
public interface ISecurityKeyMetadataService : IMetadataService
{
    /// <summary>Loads and verifies the blob once; later calls return the same status.</summary>
    SecurityKeyMetadataStatus Load();

    /// <summary>The verified entry for a model, or null when there is none (or no verified blob).</summary>
    MetadataBLOBPayloadEntry? Find(Guid aaguid);
}

/// <summary>
/// Reads an MDS3 blob from <c>authentication:securityKey:metadataPath</c> (an offline deployment's copy) and verifies it as
/// the FIDO Alliance publishes it: a JWS whose <c>x5c</c> chain must end at the pinned GlobalSign Root CA - R3, the root
/// Fido2 4.3.3 pins for the same blob. Revocation is not checked: a blob on disk has no reachable CRL.
/// </summary>
public sealed class Mds3BlobMetadataService : ISecurityKeyMetadataService
{
    /// <summary>GlobalSign Root CA - R3 (SHA-256 CB:B5:22:D7:…:C5:3B), copied from Fido2 4.3.3's own pin. Public, not a secret.</summary>
    internal const string FidoMdsRootCertificate =
        "MIIDXzCCAkegAwIBAgILBAAAAAABIVhTCKIwDQYJKoZIhvcNAQELBQAwTDEgMB4GA1UECxMXR2xvYmFsU2lnbiBSb290IENBIC0gUjMxEzARBgNVBAoTCkdsb2Jh" +
        "bFNpZ24xEzARBgNVBAMTCkdsb2JhbFNpZ24wHhcNMDkwMzE4MTAwMDAwWhcNMjkwMzE4MTAwMDAwWjBMMSAwHgYDVQQLExdHbG9iYWxTaWduIFJvb3QgQ0Eg" +
        "LSBSMzETMBEGA1UEChMKR2xvYmFsU2lnbjETMBEGA1UEAxMKR2xvYmFsU2lnbjCCASIwDQYJKoZIhvcNAQEBBQADggEPADCCAQoCggEBAMwldpB5BngiFvXA" +
        "g7aEyiie/QV2EcWtiHL8RgJDx7KKnQRfJMsuS+FggkbhUqsMgUdwbN1k0ev1LKMPgj0MK66X17YUhhB5uzsTgHeMCOFJ0mpiLx9e+pZo34knlTifBtc+ycsm" +
        "WQ1z3rDI6SYOgxXG71uL0gRgykmmKPZpO/bLyCiR5Z2KYVc3rHQU3HTgOu5yLy6c+9C7v/U9AOEGM+iCK65TpjoWc4zdQQ4gOsC0p6Hpsk+QLjJg6VfLuQSS" +
        "aGjlOCZgdbKfd/+RFO+uIEn8rUAVSNECMWEZXriX7613t2Saer9fwRPvm2L7DWzgVGkWqQPabumDk3F2xmmFghcCAwEAAaNCMEAwDgYDVR0PAQH/BAQDAgEG" +
        "MA8GA1UdEwEB/wQFMAMBAf8wHQYDVR0OBBYEFI/wS3+oLkUkrk1Q+mOai97i3Ru8MA0GCSqGSIb3DQEBCwUAA4IBAQBLQNvAUKr+yAzv95ZURUm7lgAJQayz" +
        "E4aGKAczymvmdLm6AC2upArT9fHxD4q/c2dKg8dEe3jgr25sbwMpjjM5RcOO5LlXbKr8EpbsU8Yt5CRsuZRj+9xTaGdWPoO4zzUhw8lo/s7awlOqzJCK6fBd" +
        "RoyV3XpYKBovHd7NADdBj+1EbddTKJd+82cEHhXXipa0095MJ6RMG3NzdvQXmcIfeg7jLQitChws/zyrVQ4PkX4268NXSb7hLi18YIvDQVETI53O9zJrlAGo" +
        "mecsMx86OyXShkDOOyyGeMlhLxS67ttVb9+E7gUJTb0o2HLO02JQZR7rkpeDMdmztcpHWD9f";

    /// <summary>A blob is a few megabytes today; anything far larger is not one.</summary>
    internal const long MaxBlobBytes = 64L * 1024 * 1024;

    private readonly string? _path;
    private readonly X509Certificate2 _root;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private SecurityKeyMetadataStatus? _status;
    private Dictionary<Guid, MetadataBLOBPayloadEntry> _entries = new();

    public Mds3BlobMetadataService(IConfiguration configuration, ILogger logger)
        : this(SecurityKeyPolicy.From(configuration).MetadataPath,
            X509CertificateLoader.LoadCertificate(Convert.FromBase64String(FidoMdsRootCertificate)), logger, TimeProvider.System)
    {
    }

    /// <summary>Test seam: a blob signed under a test root, and a clock.</summary>
    internal Mds3BlobMetadataService(string? path, X509Certificate2 root, ILogger logger, TimeProvider time)
    {
        _path = path;
        _root = root;
        _logger = logger;
        _time = time;
    }

    public SecurityKeyMetadataStatus Load()
    {
        lock (_gate)
        {
            if (_status != null) return _status;

            try
            {
                if (_path == null) return _status = new SecurityKeyMetadataStatus(false, "No metadata path is configured.", 0, null, null);

                var info = new FileInfo(_path);
                if (!info.Exists) return _status = Failed($"The metadata blob '{_path}' does not exist.");
                if (info.Length > MaxBlobBytes) return _status = Failed($"The metadata blob '{_path}' is larger than {MaxBlobBytes} bytes.");

                var payload = VerifyBlob(File.ReadAllText(_path).Trim(), _root, _time.GetUtcNow().UtcDateTime);

                _entries = (payload.Entries ?? [])
                    .Where(e => e.AaGuid is { } g && g != Guid.Empty)
                    .GroupBy(e => e.AaGuid!.Value)
                    .ToDictionary(g => g.Key, g => g.First());

                if (DateTime.TryParse(payload.NextUpdate, CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var next)
                    && next < _time.GetUtcNow().UtcDateTime)
                    _logger.Warning("The FIDO metadata blob {Path} (number {Number}) was due for replacement on {NextUpdate}; " +
                                    "statuses it lists may be stale", _path, payload.Number, payload.NextUpdate);

                _logger.Information("Loaded FIDO metadata blob {Path}: number {Number}, {Count} authenticator models",
                    _path, payload.Number, _entries.Count);

                return _status = new SecurityKeyMetadataStatus(true, null, _entries.Count, payload.Number, payload.NextUpdate);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException
                                           or JsonException or FormatException or InvalidDataException)
            {
                return _status = Failed($"The metadata blob '{_path}' could not be verified: {ex.Message}");
            }
        }
    }

    public MetadataBLOBPayloadEntry? Find(Guid aaguid)
    {
        if (!Load().Loaded) return null;
        return _entries.GetValueOrDefault(aaguid);
    }

    public Task<MetadataBLOBPayloadEntry?> GetEntryAsync(Guid aaguid, CancellationToken cancellationToken = default) =>
        Task.FromResult(Find(aaguid));

    /// <summary>Never conformance mode: that mode relaxes checks for the FIDO test tool.</summary>
    public bool ConformanceTesting() => false;

    private SecurityKeyMetadataStatus Failed(string error)
    {
        _logger.Error("FIDO metadata: {Error}", error);
        return new SecurityKeyMetadataStatus(false, error, 0, null, null);
    }

    /// <summary>
    /// Verifies the JWS (signature by the <c>x5c</c> leaf, chain to <paramref name="root"/> and only to it) and returns the
    /// payload. Throws <see cref="InvalidDataException"/> on any failure.
    /// </summary>
    internal static MetadataBLOBPayload VerifyBlob(string jws, X509Certificate2 root, DateTime atUtc)
    {
        var parts = jws.Split('.');
        if (parts.Length != 3) throw new InvalidDataException("The blob is not a compact JWS.");

        using var header = JsonDocument.Parse(FromBase64Url(parts[0]));
        var alg = header.RootElement.TryGetProperty("alg", out var algElement) ? algElement.GetString() : null;
        if (!header.RootElement.TryGetProperty("x5c", out var x5c) || x5c.ValueKind != JsonValueKind.Array || x5c.GetArrayLength() == 0)
            throw new InvalidDataException("The blob header carries no x5c certificate chain.");

        var certificates = x5c.EnumerateArray()
            .Select(c => X509CertificateLoader.LoadCertificate(Convert.FromBase64String(c.GetString() ?? string.Empty)))
            .ToList();

        try
        {
            var leaf = certificates[0];
            using (var chain = new X509Chain())
            {
                chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                chain.ChainPolicy.CustomTrustStore.Add(root);
                chain.ChainPolicy.ExtraStore.AddRange(certificates.Skip(1).ToArray());
                chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                chain.ChainPolicy.VerificationTime = atUtc;

                if (!chain.Build(leaf))
                    throw new InvalidDataException("The blob's certificate chain does not verify: " +
                        string.Join("; ", chain.ChainStatus.Select(s => s.StatusInformation.Trim())));

                var top = chain.ChainElements[^1].Certificate;
                if (!top.RawDataMemory.Span.SequenceEqual(root.RawDataMemory.Span))
                    throw new InvalidDataException("The blob's certificate chain does not end at the pinned FIDO root.");
            }

            var signingInput = Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]);
            if (!VerifySignature(leaf, alg, signingInput, FromBase64Url(parts[2])))
                throw new InvalidDataException($"The blob's signature ({alg ?? "no alg"}) does not verify.");

            return JsonSerializer.Deserialize(FromBase64Url(parts[1]), FidoModelSerializerContext.Default.MetadataBLOBPayload)
                   ?? throw new InvalidDataException("The blob's payload is empty.");
        }
        finally
        {
            foreach (var certificate in certificates) certificate.Dispose();
        }
    }

    private static bool VerifySignature(X509Certificate2 leaf, string? alg, byte[] data, byte[] signature)
    {
        var hash = alg switch
        {
            "RS256" or "ES256" or "PS256" => HashAlgorithmName.SHA256,
            "RS384" or "ES384" or "PS384" => HashAlgorithmName.SHA384,
            "RS512" or "ES512" or "PS512" => HashAlgorithmName.SHA512,
            _ => throw new InvalidDataException($"The blob's algorithm '{alg}' is not supported.")
        };

        if (alg!.StartsWith("ES", StringComparison.Ordinal))
        {
            using var ecdsa = leaf.GetECDsaPublicKey() ?? throw new InvalidDataException("The blob signer has no EC key.");
            return ecdsa.VerifyData(data, signature, hash, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }

        using var rsa = leaf.GetRSAPublicKey() ?? throw new InvalidDataException("The blob signer has no RSA key.");
        var padding = alg.StartsWith("PS", StringComparison.Ordinal) ? RSASignaturePadding.Pss : RSASignaturePadding.Pkcs1;
        return rsa.VerifyData(data, signature, hash, padding);
    }

    private static byte[] FromBase64Url(string value)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        padded += new string('=', (4 - padded.Length % 4) % 4);
        return Convert.FromBase64String(padded);
    }
}

/// <summary>
/// The API's startup refusal (T442): every <see cref="SecurityKeyPolicy.Validate"/> error, plus, when an allow-list is
/// configured, a blob that does not load and verify, or an allowed model the blob does not list.
/// </summary>
public static class SecurityKeyStartupCheck
{
    public static IReadOnlyList<string> Validate(SecurityKeyPolicy policy, ISecurityKeyMetadataService metadata)
    {
        var errors = new List<string>(policy.Validate());
        if (!policy.RequiresVerifiedAttestation || policy.MetadataPath == null) return errors;

        var status = metadata.Load();
        if (!status.Loaded)
        {
            errors.Add(status.Error ?? "The FIDO metadata blob could not be loaded.");
            return errors;
        }

        foreach (var aaguid in policy.AllowedAaguids.Where(a => metadata.Find(a) == null))
            errors.Add($"{SecurityKeyPolicy.AllowedAaguidsKey}: the metadata blob has no entry for {aaguid}, so its " +
                       "attestation could never be verified.");

        return errors;
    }

    /// <summary>Throws when <see cref="Validate"/> finds anything: the API must not start on that configuration.</summary>
    public static void EnsureValid(SecurityKeyPolicy policy, ISecurityKeyMetadataService metadata, ILogger logger)
    {
        foreach (var warning in policy.Warnings) logger.Warning("Security-key policy: {Warning}", warning);

        var errors = Validate(policy, metadata);
        if (errors.Count == 0) return;

        foreach (var error in errors) logger.Fatal("Security-key policy: {Error}", error);
        throw new InvalidOperationException("The security-key policy is inconsistent and the API will not start: " +
                                            string.Join(" ", errors));
    }
}
