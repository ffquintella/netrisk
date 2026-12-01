using System;
using System.IO;
using JetBrains.Annotations;
using ServerServices.Secrets.MachineIdentity;
using Xunit;

namespace ServerServices.Tests.Secrets.MachineIdentity;

/// <summary>
/// The helper-API v1 wire format, against bytes produced by FerroGate's own <c>mia-helper-proto</c>
/// (<c>encode_frame</c> of a <c>HelperReq</c> and of every <c>HelperResp</c> variant, body only,
/// FerroGate 0.30.41). Matching them byte for byte is the evidence that the two sides agree (S59 §8).
/// </summary>
[TestSubject(typeof(MiaHelperProtocol))]
public class MiaHelperProtocolTest
{
    // HelperReq { audience: "https://vault.example.com", dpop_jkt: "kPrK_…S4k", ttl_secs: 60 }.
    private const string ReferenceRequest =
        "a36861756469656e6365781968747470733a2f2f7661756c742e6578616d706c652e636f6d6864706f705f6a6b74"
        + "782b6b50724b5f716d7856576159564139777742463649756f3376567a7a37547848435477584279677253346b"
        + "6874746c5f73656373183c";

    // HelperResp::Token(ChildToken { jws: "aaa.bbb.ccc", exp: 1767225600 }).
    private const string ReferenceToken = "a165546f6b656ea2636a77736b6161612e6262622e636363636578701a6955b900";

    // HelperResp::Error { code: RateLimited, retry_after: Some(30) }.
    private const string ReferenceRateLimited30 =
        "a1654572726f72a264636f64656c726174655f6c696d697465646b72657472795f6166746572181e";

    [Fact]
    public void EncodesTheTokenRequestExactlyAsTheReferenceCrateDoes()
    {
        var frame = MiaHelperProtocol.EncodeTokenRequest("https://vault.example.com",
            "kPrK_qmxVWaYVA9wwBF6Iuo3vVzz7TxHCTwXBygrS4k", 60);

        var body = Convert.FromHexString(ReferenceRequest);

        Assert.Equal(body.Length, MiaHelperProtocol.ReadFrameLength(frame.AsSpan(0, 4)));
        Assert.Equal(ReferenceRequest, Convert.ToHexStringLower(frame.AsSpan(4)));
    }

    [Fact]
    public void DecodesTheReferenceTokenAnswer()
    {
        var answer = MiaHelperProtocol.DecodeResponse(Convert.FromHexString(ReferenceToken));

        var token = Assert.IsType<MiaHelperResponse.Token>(answer);
        Assert.Equal("aaa.bbb.ccc", token.Jws);
        Assert.Equal(1767225600, token.ExpiresAtUnix);
        Assert.DoesNotContain("aaa.bbb.ccc", token.ToString());
    }

    [Theory]
    [InlineData("a1654572726f72a264636f6465717065726d697373696f6e5f64656e6965646b72657472795f6166746572f6", "permission_denied")]
    [InlineData("a1654572726f72a264636f64656c6e6f5f686f73745f737669646b72657472795f6166746572f6", "no_host_svid")]
    [InlineData("a1654572726f72a264636f64656963726c5f7374616c656b72657472795f6166746572f6", "crl_stale")]
    [InlineData("a1654572726f72a264636f6465716d616c666f726d65645f726571756573746b72657472795f6166746572f6", "malformed_request")]
    [InlineData("a1654572726f72a264636f64656c726174655f6c696d697465646b72657472795f6166746572f6", "rate_limited")]
    [InlineData("a1654572726f72a264636f646568696e7465726e616c6b72657472795f6166746572f6", "internal")]
    public void DecodesEveryReferenceRefusal(string hex, string code)
    {
        var error = Assert.IsType<MiaHelperResponse.Error>(MiaHelperProtocol.DecodeResponse(Convert.FromHexString(hex)));

        Assert.Equal(code, error.Code);
        Assert.Null(error.RetryAfterSeconds);
    }

    [Fact]
    public void DecodesARetryHint()
    {
        var error = Assert.IsType<MiaHelperResponse.Error>(
            MiaHelperProtocol.DecodeResponse(Convert.FromHexString(ReferenceRateLimited30)));

        Assert.Equal(30u, error.RetryAfterSeconds);
    }

    [Fact]
    public void SkipsAFieldANewerAgentAdds()
    {
        // {"Token": {"jws": "a.b.c", "exp": 1, "note": "x"}}
        var body = Convert.FromHexString("a165546f6b656ea3636a777365612e622e63636578700164" + "6e6f7465" + "6178");

        var token = Assert.IsType<MiaHelperResponse.Token>(MiaHelperProtocol.DecodeResponse(body));
        Assert.Equal("a.b.c", token.Jws);
    }

    [Theory]
    [InlineData("ff00")]                                   // not CBOR
    [InlineData("182a")]                                   // a number, not a map
    [InlineData("a1644e6f7065a0")]                          // {"Nope": {}}: unknown variant
    [InlineData("a165546f6b656ea1636578701a6955b900")]      // a token with no jws
    [InlineData("a1654572726f72a16b72657472795f6166746572f6")] // a refusal with no code
    [InlineData("a165546f6b656ea2636a77736b6161612e6262622e636363636578701a6955b90000")] // trailing byte
    public void RefusesAnythingThatIsNotAHelperAnswer(string hex)
    {
        Assert.Throws<InvalidDataException>(() => MiaHelperProtocol.DecodeResponse(Convert.FromHexString(hex)));
    }

    [Fact]
    public void RefusesAFrameOverTheLimitBeforeReadingIt()
    {
        var prefix = new byte[] { 0x00, 0x01, 0x00, 0x01 }; // 65537 bytes

        Assert.Throws<InvalidDataException>(() => MiaHelperProtocol.ReadFrameLength(prefix));
        Assert.Equal(MiaHelperProtocol.MaxFrameLength,
            MiaHelperProtocol.ReadFrameLength(new byte[] { 0x00, 0x01, 0x00, 0x00 }));
    }

    [Fact]
    public void QuotesOnlyAShortPlainVersionOfAServerChosenCode()
    {
        Assert.Equal("weird_codeb", MiaHelperProtocol.Printable("weird_code\n<b>"));
        Assert.Equal("scriptalert1script", MiaHelperProtocol.Printable("<script>alert(1)</script>"));
        Assert.Equal("?", MiaHelperProtocol.Printable("\u0000\u0001"));
        Assert.Equal(40, MiaHelperProtocol.Printable(new string('a', 100)).Length);
    }
}
