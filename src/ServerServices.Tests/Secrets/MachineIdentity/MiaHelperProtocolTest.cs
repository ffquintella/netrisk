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

    // --- protocol v2: RegisterSelf (F19) -----------------------------------------------------------

    // HelperFrame::new(HelperOp::RegisterSelf { client_request_id: [1..=16], reason: Some("NetRisk") }).
    private const string ReferenceRegisterSelf =
        "a2617602626f70a3646b696e646c526567697374657253656c6671636c69656e745f726571756573745f6964900102"
        + "030405060708090a0b0c0d0e0f1066726561736f6e674e65745269736b";

    private const string Rid = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa";
    private const string Lid = "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb";
    private const string Aid = "cccccccc-cccc-cccc-cccc-cccccccccccc";

    [Fact]
    public void EncodesRegisterSelfExactlyAsTheReferenceCrateDoes()
    {
        var id = new byte[16];
        for (var i = 0; i < id.Length; i++) id[i] = (byte)(i + 1);

        var frame = MiaHelperProtocol.EncodeRegisterSelf(id, "NetRisk");

        Assert.Equal(ReferenceRegisterSelf, Convert.ToHexStringLower(frame.AsSpan(4)));
        Assert.Equal(frame.Length - 4, MiaHelperProtocol.ReadFrameLength(frame.AsSpan(0, 4)));
    }

    [Fact]
    public void RefusesARegistrationTheAgentWouldReject()
    {
        Assert.Throws<ArgumentException>(() => MiaHelperProtocol.EncodeRegisterSelf(new byte[15], null));
        Assert.Throws<ArgumentException>(() =>
            MiaHelperProtocol.EncodeRegisterSelf(new byte[16], new string('x', MiaHelperProtocol.MaxReasonChars + 1)));
    }

    // RegistrationResp::Submitted for each LocalState, as the reference crate encodes it.
    [Theory]
    [InlineData("a1695375626d6974746564a66a726571756573745f6964f6686c6f63616c5f69649018bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb65737461746566717565756564687265766973696f6ef66b617070726f76616c5f6964f66b72657472795f6166746572f6", "queued", null, null, null)]
    [InlineData("a1695375626d6974746564a66a726571756573745f69649018aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa686c6f63616c5f69649018bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb6573746174656770656e64696e67687265766973696f6ef66b617070726f76616c5f6964f66b72657472795f6166746572f6", "pending", Rid, null, null)]
    [InlineData("a1695375626d6974746564a66a726571756573745f69649018aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa686c6f63616c5f69649018bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb65737461746568617070726f766564687265766973696f6ef66b617070726f76616c5f69649018cc18cc18cc18cc18cc18cc18cc18cc18cc18cc18cc18cc18cc18cc18cc18cc6b72657472795f616674657205", "approved", Rid, Aid, 5u)]
    [InlineData("a1695375626d6974746564a66a726571756573745f69649018aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa686c6f63616c5f69649018bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb6573746174656664656e696564687265766973696f6ef66b617070726f76616c5f6964f66b72657472795f61667465721a00015180", "denied", Rid, null, 86400u)]
    public void DecodesEveryReferenceSubmission(string hex, string state, string? requestId, string? approvalId,
        uint? retryAfter)
    {
        var s = Assert.IsType<MiaRegistrationResponse.Submitted>(
            MiaHelperProtocol.DecodeRegistration(Convert.FromHexString(hex)));

        Assert.Equal(state, s.State);
        Assert.Equal(Lid, s.LocalId);
        Assert.Equal(requestId, s.RequestId);
        Assert.Equal(approvalId, s.ApprovalId);
        Assert.Equal(retryAfter, s.RetryAfterSeconds);
    }

    [Fact]
    public void DecodesTheReferenceAlreadyApprovedAndRefusal()
    {
        var approved = Assert.IsType<MiaRegistrationResponse.AlreadyApproved>(MiaHelperProtocol.DecodeRegistration(
            Convert.FromHexString("a16f416c7265616479417070726f766564a16b617070726f76616c5f69649018cc18cc18cc18cc18cc18cc18cc18cc18cc18cc18cc18cc18cc18cc18cc18cc")));
        Assert.Equal(Aid, approved.ApprovalId);

        var refused = Assert.IsType<MiaRegistrationResponse.Error>(MiaHelperProtocol.DecodeRegistration(
            Convert.FromHexString("a1654572726f72a264636f64656c726174655f6c696d697465646b72657472795f6166746572183c")));
        Assert.Equal("rate_limited", refused.Code);
        Assert.Equal(60u, refused.RetryAfterSeconds);
    }

    [Theory]
    [InlineData("a166537461747573" + "80")]                      // {"Status": []}: not an answer to RegisterSelf
    [InlineData("a16f416c7265616479417070726f766564a0")]       // an approval with no id
    [InlineData("a1695375626d6974746564a16573746174656770656e64696e67")] // a submission with no local id
    public void RefusesARegistrationAnswerThatIsNotOne(string hex)
    {
        Assert.Throws<InvalidDataException>(() => MiaHelperProtocol.DecodeRegistration(Convert.FromHexString(hex)));
    }

    [Fact]
    public void FormatsAnIdAsCmisDoes()
    {
        var id = Convert.FromHexString("0123456789abcdef0123456789abcdef");

        Assert.Equal("01234567-89ab-cdef-0123-456789abcdef", MiaHelperProtocol.FormatId(id));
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
