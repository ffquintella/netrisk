using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Fido2NetLib.Cbor;
using Fido2NetLib.Objects;

namespace ServerServices.Tests.SecurityKeys;

/// <summary>
/// A software stand-in for a FIDO2 key: a P-256 key pair answering the options NetRisk issues with "none" attestation.
/// It is what lets the ceremonies run end to end through fido2-net-lib in a test. It is NOT a real authenticator: no
/// PIN, no hardware, no browser; the flags it reports are whatever the test sets.
/// </summary>
public sealed class SoftwareAuthenticator : IDisposable
{
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public byte[] CredentialId { get; } = RandomNumberGenerator.GetBytes(16);

    public Guid AaGuid { get; init; } = Guid.Empty;

    public string RelyingPartyId { get; init; } = "localhost";

    public string Origin { get; init; } = "https://localhost";

    public uint SignCount { get; set; }

    public string CredentialIdBase64Url => Base64Url(CredentialId);

    /// <summary>Answers a registration's options (<c>navigator.credentials.create</c>).</summary>
    public string Register(string optionsJson, bool userVerified = true, bool backupEligible = false,
        string? origin = null)
    {
        var flags = AuthenticatorFlags.UP | AuthenticatorFlags.AT;
        if (userVerified) flags |= AuthenticatorFlags.UV;
        if (backupEligible) flags |= AuthenticatorFlags.BE;

        var attested = new AttestedCredentialData(AaGuid, CredentialId, new CredentialPublicKey(_key, COSE.Algorithm.ES256));
        var authData = new AuthenticatorData(RpIdHash(), flags, SignCount, attested, null).ToByteArray();
        var attestationObject = new CborMap
        {
            { "fmt", "none" },
            { "attStmt", new CborMap() },
            { "authData", authData }
        }.Encode();

        return JsonSerializer.Serialize(new
        {
            id = CredentialIdBase64Url,
            rawId = CredentialIdBase64Url,
            type = "public-key",
            response = new
            {
                attestationObject = Base64Url(attestationObject),
                clientDataJSON = Base64Url(ClientData("webauthn.create", optionsJson, origin)),
                transports = new[] { "usb" }
            },
            clientExtensionResults = new { }
        });
    }

    /// <summary>Answers an assertion's options (<c>navigator.credentials.get</c>) as the user <paramref name="userId"/>.</summary>
    public string Assert(string optionsJson, int userId, bool userVerified = true, uint? signCount = null,
        string? origin = null, bool crossOrigin = false)
    {
        SignCount = signCount ?? SignCount + 1;

        var flags = AuthenticatorFlags.UP;
        if (userVerified) flags |= AuthenticatorFlags.UV;

        var authData = new AuthenticatorData(RpIdHash(), flags, SignCount, null, null).ToByteArray();
        var clientData = ClientData("webauthn.get", optionsJson, origin, crossOrigin);
        var signed = new byte[authData.Length + 32];
        authData.CopyTo(signed, 0);
        SHA256.HashData(clientData).CopyTo(signed, authData.Length);
        var signature = _key.SignData(signed, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);

        return JsonSerializer.Serialize(new
        {
            id = CredentialIdBase64Url,
            rawId = CredentialIdBase64Url,
            type = "public-key",
            response = new
            {
                authenticatorData = Base64Url(authData),
                clientDataJSON = Base64Url(clientData),
                signature = Base64Url(signature),
                userHandle = Base64Url(Encoding.UTF8.GetBytes(userId.ToString()))
            },
            clientExtensionResults = new { }
        });
    }

    /// <summary>The <c>challenge</c> of an options document, as the browser would read it.</summary>
    public static string ChallengeOf(string optionsJson)
    {
        using var document = JsonDocument.Parse(optionsJson);
        return document.RootElement.GetProperty("challenge").GetString()!;
    }

    private byte[] ClientData(string type, string optionsJson, string? origin, bool crossOrigin = false) =>
        JsonSerializer.SerializeToUtf8Bytes(new
        {
            type,
            challenge = ChallengeOf(optionsJson),
            origin = origin ?? Origin,
            crossOrigin
        });

    private byte[] RpIdHash() => SHA256.HashData(Encoding.UTF8.GetBytes(RelyingPartyId));

    public static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public void Dispose() => _key.Dispose();
}
