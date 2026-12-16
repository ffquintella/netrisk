using System;
using System.Formats.Cbor;
using System.Text.Json;
using GUIClient.Tools.SecurityKeys;
using JetBrains.Annotations;
using Xunit;

namespace GUIClient.Tests.Tools.SecurityKeys;

/// <summary>
/// T446: the server's options in, the browser's credential JSON out. The option documents below are what Fido2NetLib 4.3.3
/// emits for NetRisk's settings (captured from the library); <c>NativeClientMessagesFido2Test</c> in ServerServices.Tests
/// runs the JSON this class writes through the real verification.
/// </summary>
[TestSubject(typeof(WebAuthnMessages))]
public class WebAuthnMessagesTest
{
    internal const string CreationOptions =
        "{\"rp\":{\"id\":\"netrisk.example\",\"name\":\"NetRisk\"},\"user\":{\"name\":\"pat\",\"id\":\"Nw\",\"displayName\":\"Pat\"}," +
        "\"challenge\":\"2r3NkXZk9YdMXITele4gbA\",\"pubKeyCredParams\":[{\"type\":\"public-key\",\"alg\":-8}," +
        "{\"type\":\"public-key\",\"alg\":-7},{\"type\":\"public-key\",\"alg\":-257}],\"timeout\":120000," +
        "\"attestation\":\"none\",\"attestationFormats\":[],\"authenticatorSelection\":{\"authenticatorAttachment\":" +
        "\"cross-platform\",\"residentKey\":\"required\",\"requireResidentKey\":true,\"userVerification\":\"required\"}," +
        "\"hints\":[],\"excludeCredentials\":[{\"type\":\"public-key\",\"id\":\"AQIDBA\"}]}";

    internal const string ProofOptions =
        "{\"challenge\":\"1I8OUw3TntwG1p-dIl_uRQ\",\"timeout\":120000,\"rpId\":\"netrisk.example\"," +
        "\"allowCredentials\":[{\"type\":\"public-key\",\"id\":\"CQk\"}],\"userVerification\":\"required\",\"hints\":[]}";

    internal const string SignInOptions =
        "{\"challenge\":\"6UkVEzK5Iq4eoXGRqHv3hg\",\"timeout\":120000,\"rpId\":\"netrisk.example\"," +
        "\"allowCredentials\":[],\"userVerification\":\"required\",\"hints\":[]}";

    [Fact]
    public void TheUsernamelessOptionsListNoCredential()
    {
        var options = WebAuthnMessages.ParseAssertionOptions(SignInOptions);

        Assert.Equal(("6UkVEzK5Iq4eoXGRqHv3hg", "netrisk.example"), (options.Challenge, options.RelyingPartyId));
        Assert.Empty(options.AllowCredentials);
    }

    [Fact]
    public void AProofListsTheAccountsKeys() =>
        Assert.Equal([9, 9], Assert.Single(WebAuthnMessages.ParseAssertionOptions(ProofOptions).AllowCredentials));

    [Fact]
    public void TheCreationOptionsKeepTheServersAlgorithmOrderAndExclusions()
    {
        var options = WebAuthnMessages.ParseCreationOptions(CreationOptions);

        Assert.Equal(("netrisk.example", "NetRisk"), (options.RelyingPartyId, options.RelyingPartyName));
        Assert.Equal("7"u8.ToArray(), options.UserId);
        Assert.Equal(("pat", "Pat"), (options.UserName, options.UserDisplayName));
        Assert.Equal([-8, -7, -257], options.Algorithms);
        Assert.Equal([1, 2, 3, 4], Assert.Single(options.ExcludeCredentials));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"rpId\":\"x\"}")]
    [InlineData("{\"challenge\":\"abc\",\"allowCredentials\":[{\"type\":\"public-key\"}]}")]
    [InlineData("{\"challenge\":\"abc\",\"allowCredentials\":[{\"id\":\"%%%\"}]}")]
    public void MalformedAssertionOptionsAreAFormatException(string json) =>
        Assert.Throws<FormatException>(() => WebAuthnMessages.ParseAssertionOptions(json));

    [Theory]
    [InlineData("{\"challenge\":\"abc\",\"user\":{\"id\":\"Nw\"},\"pubKeyCredParams\":[{\"alg\":-7}]}")]
    [InlineData("{\"challenge\":\"abc\",\"rp\":{\"id\":\"a.b\"},\"pubKeyCredParams\":[{\"alg\":-7}]}")]
    [InlineData("{\"challenge\":\"abc\",\"rp\":{\"id\":\"a.b\"},\"user\":{\"id\":\"Nw\"},\"pubKeyCredParams\":[]}")]
    [InlineData("{\"rp\":{\"id\":\"a.b\"},\"user\":{\"id\":\"Nw\"},\"pubKeyCredParams\":[{\"alg\":-7}]}")]
    public void MalformedCreationOptionsAreAFormatException(string json) =>
        Assert.Throws<FormatException>(() => WebAuthnMessages.ParseCreationOptions(json));

    [Fact]
    public void AnAssertionIsWrittenAsTheCeremonyPageWroteIt()
    {
        var json = WebAuthnMessages.AssertionJson(new SecurityKeyAssertion([1, 2], [3, 4], [5, 6], [7]), [8, 9]);

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.Equal(("AQI", "AQI", "public-key"), (root.GetProperty("id").GetString(),
            root.GetProperty("rawId").GetString(), root.GetProperty("type").GetString()));
        var response = root.GetProperty("response");
        Assert.Equal("AwQ", response.GetProperty("authenticatorData").GetString());
        Assert.Equal("CAk", response.GetProperty("clientDataJSON").GetString());
        Assert.Equal("BQY", response.GetProperty("signature").GetString());
        Assert.Equal("Bw", response.GetProperty("userHandle").GetString());
    }

    [Fact]
    public void AnAssertionWithoutAUserHandleOmitsIt()
    {
        using var document = JsonDocument.Parse(
            WebAuthnMessages.AssertionJson(new SecurityKeyAssertion([1], [2], [3], null), [4]));

        Assert.False(document.RootElement.GetProperty("response").TryGetProperty("userHandle", out _));
    }

    [Fact]
    public void TheAttestationObjectNamesCtapsFieldsAndCopiesTheStatement()
    {
        var statement = new byte[] { 0xA1, 0x63, (byte)'a', (byte)'l', (byte)'g', 0x26 };
        var attestation = new SecurityKeyAttestation([1, 2], "packed", [3, 4, 5], statement);

        var reader = new CborReader(WebAuthnMessages.AttestationObject(attestation), CborConformanceMode.Lax);
        Assert.Equal(3, reader.ReadStartMap());
        Assert.Equal("fmt", reader.ReadTextString());
        Assert.Equal("packed", reader.ReadTextString());
        Assert.Equal("attStmt", reader.ReadTextString());
        Assert.Equal(statement, reader.ReadEncodedValue().ToArray());
        Assert.Equal("authData", reader.ReadTextString());
        Assert.Equal([3, 4, 5], reader.ReadByteString());
        reader.ReadEndMap();

        using var document = JsonDocument.Parse(WebAuthnMessages.AttestationJson(attestation, [6]));
        Assert.Equal("usb", document.RootElement.GetProperty("response").GetProperty("transports")[0].GetString());
    }
}
