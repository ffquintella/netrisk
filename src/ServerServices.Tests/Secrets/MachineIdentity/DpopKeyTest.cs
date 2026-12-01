using System;
using System.Buffers.Text;
using System.Text;
using System.Text.Json;
using JetBrains.Annotations;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using ServerServices.Secrets.MachineIdentity;
using Xunit;

namespace ServerServices.Tests.Secrets.MachineIdentity;

/// <summary>
/// The DPoP proof in the profile FerroGate's verifier accepts (<c>ferro-child-verify</c>
/// <c>verify_dpop_proof</c>), and the RFC 7638 thumbprint the agent binds a token to. The known
/// answers are RFC 8037 Appendix A, whose thumbprint FerroGate's own <c>jwk_thumbprint_ed25519</c>
/// was run against and agrees with.
/// </summary>
[TestSubject(typeof(DpopKey))]
public class DpopKeyTest
{
    // RFC 8037 Appendix A.1/A.3: the example Ed25519 key and its JWK thumbprint.
    private const string Rfc8037D = "nWGxne_9WmC6hEr0kuwsxERJxWl7MmkZcDusAxyuf2A";
    private const string Rfc8037X = "11qYAYKxCrfVS_7TyWQHOg7hcvPapiMlrwIaaPcHURo";
    private const string Rfc8037Thumbprint = "kPrK_qmxVWaYVA9wwBF6Iuo3vVzz7TxHCTwXBygrS4k";

    private static readonly DateTimeOffset Now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void TheThumbprintIsRfc7638AsFerroGateComputesIt()
    {
        Assert.Equal(Rfc8037Thumbprint, DpopKey.ThumbprintOf(Rfc8037X));
    }

    [Fact]
    public void AKnownSeedGivesTheRfcPublicKeyAndThumbprint()
    {
        var key = DpopKey.FromSeed(Base64Url.DecodeFromChars(Rfc8037D));

        Assert.Equal(Rfc8037X, key.PublicKeyX);
        Assert.Equal(Rfc8037Thumbprint, key.Thumbprint);
    }

    [Fact]
    public void TheProofIsTheFerroGateProfileAndVerifiesUnderItsOwnKey()
    {
        var key = DpopKey.Generate();

        var proof = key.Proof("POST", "https://vault.example.com", Now);

        var parts = proof.Split('.');
        Assert.Equal(3, parts.Length);

        using var header = JsonDocument.Parse(Base64Url.DecodeFromChars(parts[0]));
        Assert.Equal("dpop+jwt", header.RootElement.GetProperty("typ").GetString());
        Assert.Equal("EdDSA", header.RootElement.GetProperty("alg").GetString());

        var jwk = header.RootElement.GetProperty("jwk");
        Assert.Equal("OKP", jwk.GetProperty("kty").GetString());
        Assert.Equal("Ed25519", jwk.GetProperty("crv").GetString());

        // The thumbprint the agent was told is the thumbprint of the key in the proof: this equality
        // is what the relying party checks against the token's cnf.jkt.
        var x = jwk.GetProperty("x").GetString()!;
        Assert.Equal(key.Thumbprint, DpopKey.ThumbprintOf(x));

        using var claims = JsonDocument.Parse(Base64Url.DecodeFromChars(parts[1]));
        Assert.Equal("POST", claims.RootElement.GetProperty("htm").GetString());
        Assert.Equal("https://vault.example.com", claims.RootElement.GetProperty("htu").GetString());
        Assert.Equal(Now.ToUnixTimeSeconds(), claims.RootElement.GetProperty("iat").GetInt64());
        Assert.Equal(32, claims.RootElement.GetProperty("jti").GetString()!.Length);

        var verifier = new Ed25519Signer();
        verifier.Init(false, new Ed25519PublicKeyParameters(Base64Url.DecodeFromChars(x)));
        var input = Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]);
        verifier.BlockUpdate(input, 0, input.Length);
        Assert.True(verifier.VerifySignature(Base64Url.DecodeFromChars(parts[2])));
    }

    [Fact]
    public void ATamperedProofDoesNotVerify()
    {
        var key = DpopKey.Generate();
        var parts = key.Proof("POST", "https://vault.example.com", Now).Split('.');

        var forged = Base64Url.EncodeToString(Encoding.UTF8.GetBytes(
            $$"""{"jti":"00","htm":"POST","htu":"https://evil.example.com","iat":{{Now.ToUnixTimeSeconds()}}}"""));

        var verifier = new Ed25519Signer();
        verifier.Init(false, new Ed25519PublicKeyParameters(Base64Url.DecodeFromChars(key.PublicKeyX)));
        var input = Encoding.ASCII.GetBytes(parts[0] + "." + forged);
        verifier.BlockUpdate(input, 0, input.Length);

        Assert.False(verifier.VerifySignature(Base64Url.DecodeFromChars(parts[2])));
    }

    [Fact]
    public void EveryKeyAndEveryProofIsFresh()
    {
        var first = DpopKey.Generate();
        var second = DpopKey.Generate();
        Assert.NotEqual(first.Thumbprint, second.Thumbprint);

        static string Jti(string proof)
        {
            using var claims = JsonDocument.Parse(Base64Url.DecodeFromChars(proof.Split('.')[1]));
            return claims.RootElement.GetProperty("jti").GetString()!;
        }

        Assert.NotEqual(Jti(first.Proof("POST", "https://a", Now)), Jti(first.Proof("POST", "https://a", Now)));
    }

    [Theory]
    [InlineData("", "https://a")]
    [InlineData("POST", "")]
    public void RefusesAProofWithNoMethodOrTarget(string method, string target)
    {
        Assert.ThrowsAny<ArgumentException>(() => DpopKey.Generate().Proof(method, target, Now));
    }
}
