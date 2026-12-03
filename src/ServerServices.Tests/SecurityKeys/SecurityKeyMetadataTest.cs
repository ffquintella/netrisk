using System;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using JetBrains.Annotations;
using ServerServices.Security;
using ServerServices.Tests.Mock;
using Xunit;

namespace ServerServices.Tests.SecurityKeys;

/// <summary>
/// S60 T442: the FIDO metadata (MDS3) blob that an AAGUID allow-list rests on. It is trusted only when its x5c chain
/// builds to the pinned root and its JWS signature verifies; anything else leaves the service unloaded, and an unloaded
/// service lists no model. The blobs here are signed by a throwaway test PKI, not the FIDO Alliance's.
/// </summary>
[TestSubject(typeof(Mds3BlobMetadataService))]
public sealed class SecurityKeyMetadataTest : IDisposable
{
    private static readonly Guid Model = Guid.Parse("ee882879-721c-4913-9775-3dfcce97072a");
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    private readonly ECDsa _rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly ECDsa _leafKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly X509Certificate2 _root;
    private readonly X509Certificate2 _leaf;
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"netrisk-mds-{Guid.NewGuid():N}.jwt");

    public SecurityKeyMetadataTest()
    {
        _root = Root("CN=Test FIDO Root", _rootKey);
        _leaf = Leaf(_root, _leafKey, Now.AddDays(-1), Now.AddYears(1));
    }

    private static X509Certificate2 Root(string subject, ECDsa key)
    {
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        return request.CreateSelfSigned(Now.AddYears(-1), Now.AddYears(5));
    }

    private static X509Certificate2 Leaf(X509Certificate2 issuer, ECDsa key, DateTimeOffset from, DateTimeOffset to)
    {
        var request = new CertificateRequest("CN=Test MDS Signer", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        return request.Create(issuer, from, to, RandomNumberGenerator.GetBytes(8));
    }

    private static string B64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string Payload(Guid model) => JsonSerializer.Serialize(new
    {
        legalHeader = "test",
        no = 42,
        nextUpdate = "2027-01-01",
        entries = new[]
        {
            new { aaguid = model.ToString(), timeOfLastStatusChange = "2026-01-01" }
        }
    });

    private string Blob(string? payload = null, string alg = "ES256", X509Certificate2? signer = null, ECDsa? key = null,
        bool withChain = true)
    {
        var header = withChain
            ? JsonSerializer.Serialize(new { alg, typ = "JWT", x5c = new[] { Convert.ToBase64String((signer ?? _leaf).RawData) } })
            : JsonSerializer.Serialize(new { alg, typ = "JWT" });
        var input = B64Url(Encoding.UTF8.GetBytes(header)) + "." + B64Url(Encoding.UTF8.GetBytes(payload ?? Payload(Model)));
        var signature = (key ?? _leafKey).SignData(Encoding.ASCII.GetBytes(input), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return input + "." + B64Url(signature);
    }

    private Mds3BlobMetadataService Service(string? blob)
    {
        if (blob != null) File.WriteAllText(_path, blob);
        return new Mds3BlobMetadataService(_path, _root, Serilog.Core.Logger.None, new StoppedClock(Now));
    }

    [Fact]
    public void ABlobSignedUnderThePinnedRootLoadsItsModels()
    {
        var service = Service(Blob());

        var status = service.Load();

        Assert.True(status.Loaded, status.Error);
        Assert.Equal(1, status.Entries);
        Assert.Equal(42, status.Number);
        Assert.Equal(Model, service.Find(Model)!.AaGuid);
        Assert.Null(service.Find(Guid.NewGuid()));
        Assert.False(service.ConformanceTesting());
    }

    [Fact]
    public void ABlobUnderAnotherRootIsRefused()
    {
        using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var otherRoot = Root("CN=Not The FIDO Root", otherKey);
        using var signerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var signer = Leaf(otherRoot, signerKey, Now.AddDays(-1), Now.AddYears(1));

        var service = Service(Blob(signer: signer, key: signerKey));

        Assert.False(service.Load().Loaded);
        Assert.Null(service.Find(Model));
    }

    [Fact]
    public void ATamperedPayloadIsRefused()
    {
        var parts = Blob().Split('.');
        var tampered = parts[0] + "." + B64Url(Encoding.UTF8.GetBytes(Payload(Guid.NewGuid()))) + "." + parts[2];

        var status = Service(tampered).Load();

        Assert.False(status.Loaded);
        Assert.Contains("signature", status.Error);
    }

    [Fact]
    public void ABlobSignedByAKeyOtherThanTheCertificatesIsRefused()
    {
        using var impostor = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        Assert.False(Service(Blob(key: impostor)).Load().Loaded);
    }

    [Theory]
    [InlineData("none")]
    [InlineData("HS256")]
    public void AnUnsupportedAlgorithmIsRefused(string alg) =>
        Assert.False(Service(Blob(alg: alg)).Load().Loaded);

    [Fact]
    public void ABlobWithoutAChainIsRefused() =>
        Assert.False(Service(Blob(withChain: false)).Load().Loaded);

    [Fact]
    public void ASignerOutsideItsValidityIsRefused()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var expired = Leaf(_root, key, Now.AddMonths(-6), Now.AddDays(-1));

        Assert.False(Service(Blob(signer: expired, key: key)).Load().Loaded);
    }

    [Fact]
    public void AMissingOrMalformedFileLeavesTheServiceUnloaded()
    {
        var missing = Service(null).Load();
        Assert.False(missing.Loaded);
        Assert.Contains("does not exist", missing.Error);

        Assert.False(Service("not a jws").Load().Loaded);
        Assert.False(new Mds3BlobMetadataService(null, _root, Serilog.Core.Logger.None, new StoppedClock(Now)).Load().Loaded);
    }

    [Fact]
    public void ThePinnedProductionRootIsGlobalSignRootR3()
    {
        using var root = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(Mds3BlobMetadataService.FidoMdsRootCertificate));

        Assert.Contains("GlobalSign Root CA - R3", root.Subject);
        Assert.Equal(root.Subject, root.Issuer);
        Assert.Equal("D69B561148F01C77C54578C10926DF5B856976AD", root.Thumbprint);
    }

    public void Dispose()
    {
        if (File.Exists(_path)) File.Delete(_path);
        _root.Dispose();
        _leaf.Dispose();
        _rootKey.Dispose();
        _leafKey.Dispose();
    }
}
