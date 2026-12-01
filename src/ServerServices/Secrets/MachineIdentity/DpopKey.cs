using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;

namespace ServerServices.Secrets.MachineIdentity;

/// <summary>
/// An ephemeral Ed25519 DPoP key (RFC 9449) in the one profile FerroGate's verifier accepts
/// (<c>ferro-child-verify</c>: <c>typ=dpop+jwt</c>, <c>alg=EdDSA</c>, an OKP/Ed25519 <c>jwk</c>, claims
/// <c>jti</c>, <c>htm</c>, <c>htu</c>, <c>iat</c>). One key per proof request, never stored or logged:
/// the agent binds the token to <see cref="Thumbprint"/>, the relying party checks the proof's key
/// against it, so a token copied without this key is useless.
/// </summary>
internal sealed class DpopKey
{
    private readonly Ed25519PrivateKeyParameters _private;

    private DpopKey(Ed25519PrivateKeyParameters privateKey)
    {
        _private = privateKey;
        PublicKeyX = Base64Url.EncodeToString(privateKey.GeneratePublicKey().GetEncoded());
        Thumbprint = ThumbprintOf(PublicKeyX);
    }

    /// <summary>The public key as the JWK <c>x</c> member (base64url, no padding).</summary>
    internal string PublicKeyX { get; }

    /// <summary>The RFC 7638 thumbprint of the public JWK: what the agent writes into the token's <c>cnf.jkt</c>.</summary>
    internal string Thumbprint { get; }

    /// <summary>A fresh key from the operating system's CSPRNG. The seed buffer is zeroed after use.</summary>
    internal static DpopKey Generate()
    {
        var seed = RandomNumberGenerator.GetBytes(Ed25519PrivateKeyParameters.KeySize);
        try
        {
            return new DpopKey(new Ed25519PrivateKeyParameters(seed));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(seed);
        }
    }

    /// <summary>A key from a known seed. Tests only: production keys come from <see cref="Generate"/>.</summary>
    internal static DpopKey FromSeed(ReadOnlySpan<byte> seed) => new(new Ed25519PrivateKeyParameters(seed.ToArray()));

    /// <summary>
    /// RFC 7638 over the required members in lexicographic order with no whitespace,
    /// <c>{"crv":"Ed25519","kty":"OKP","x":"…"}</c>, SHA-256, base64url without padding — the same
    /// bytes as FerroGate's <c>jwk_thumbprint_ed25519</c>.
    /// </summary>
    internal static string ThumbprintOf(string x)
    {
        var canonical = $$"""{"crv":"Ed25519","kty":"OKP","x":"{{x}}"}""";
        return Base64Url.EncodeToString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    /// <summary>A compact DPoP proof JWS for one request, issued at <paramref name="issuedAt"/>.</summary>
    internal string Proof(string httpMethod, string httpTarget, DateTimeOffset issuedAt)
    {
        ArgumentException.ThrowIfNullOrEmpty(httpMethod);
        ArgumentException.ThrowIfNullOrEmpty(httpTarget);

        var header = Json(w =>
        {
            w.WriteString("typ", "dpop+jwt");
            w.WriteString("alg", "EdDSA");
            w.WriteStartObject("jwk");
            w.WriteString("kty", "OKP");
            w.WriteString("crv", "Ed25519");
            w.WriteString("x", PublicKeyX);
            w.WriteEndObject();
        });

        var claims = Json(w =>
        {
            w.WriteString("jti", Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)));
            w.WriteString("htm", httpMethod);
            w.WriteString("htu", httpTarget);
            w.WriteNumber("iat", issuedAt.ToUnixTimeSeconds());
        });

        var signingInput = Base64Url.EncodeToString(header) + "." + Base64Url.EncodeToString(claims);
        var input = Encoding.ASCII.GetBytes(signingInput);

        var signer = new Ed25519Signer();
        signer.Init(true, _private);
        signer.BlockUpdate(input, 0, input.Length);

        return signingInput + "." + Base64Url.EncodeToString(signer.GenerateSignature());
    }

    private static byte[] Json(Action<Utf8JsonWriter> body)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            body(writer);
            writer.WriteEndObject();
        }
        return buffer.ToArray();
    }
}
