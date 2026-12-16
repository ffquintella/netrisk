using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Tools.SecurityKeys;
using JetBrains.Annotations;
using Model.Authentication.SecurityKeys;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Tools.SecurityKeys;

/// <summary>
/// T446: the desktop's native key sign-in, against a substituted REST service and a software authenticator. What it
/// proves: the verifier that finishes is the one whose challenge started; the key signs clientDataJSON naming this
/// client's own origin; a relying party, an origin or a connection the client cannot vouch for stops it before the key is
/// asked; and each key failure comes back as its own outcome.
/// </summary>
[TestSubject(typeof(NativeSecurityKeySignIn))]
public class NativeSecurityKeySignInTest : IDisposable
{
    private const string Server = "https://netrisk.example:5443/";
    private readonly IAuthenticationService _auth = Substitute.For<IAuthenticationService>();
    private readonly FakeSecurityKeyAuthenticator _key = new();
    private readonly ScriptedPrompts _prompts = new();
    private string? _challenge;

    public NativeSecurityKeySignInTest()
    {
        StartAnswers(WebAuthnMessagesTest.SignInOptions);
        _auth.CompleteNativeSecurityKeySignInAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<CancellationToken>()).Returns(0);
    }

    private void StartAnswers(string optionsJson) =>
        _auth.StartNativeSecurityKeySignInAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                _challenge = call.ArgAt<string>(0);
                return new NativeKeySignInStartResponse { RequestId = "r1", OptionsJson = optionsJson, ExpiresInSeconds = 300 };
            });

    private Task<NativeCeremonyResult> RunAsync(string server = Server, bool insecure = false, string? ticket = null) =>
        new NativeSecurityKeySignIn(_auth, _key, server, insecure).RunAsync(_prompts, ticket, CancellationToken.None);

    private string SentAssertion() =>
        _auth.ReceivedCalls().Single(c => c.GetMethodInfo().Name == nameof(IAuthenticationService
            .CompleteNativeSecurityKeySignInAsync)).GetArguments()[1]!.ToString()!;

    [Fact]
    public async Task TheKeySignsThisClientsOriginAndTheVerifierOfTheStartingChallengeFinishes()
    {
        var result = await RunAsync();

        Assert.Equal(NativeCeremonyOutcome.Succeeded, result.Outcome);
        var call = _auth.ReceivedCalls().Single(c =>
            c.GetMethodInfo().Name == nameof(IAuthenticationService.CompleteNativeSecurityKeySignInAsync));
        var verifier = (string)call.GetArguments()[2]!;
        Assert.Equal(_challenge, KeySignInPkce.ChallengeFor(verifier));
        Assert.Equal("r1", call.GetArguments()[0]);

        using var assertion = JsonDocument.Parse(SentAssertion());
        var clientData = JsonDocument.Parse(WebAuthnEncoding.FromBase64Url(assertion.RootElement.GetProperty("response")
            .GetProperty("clientDataJSON").GetString()!)).RootElement;
        Assert.Equal("webauthn.get", clientData.GetProperty("type").GetString());
        Assert.Equal("6UkVEzK5Iq4eoXGRqHv3hg", clientData.GetProperty("challenge").GetString());
        Assert.Equal("https://netrisk.example:5443", clientData.GetProperty("origin").GetString());

        var asked = Assert.Single(_key.Assertions);
        Assert.Equal("netrisk.example", asked.RpId);
        Assert.Empty(asked.AllowCredentialIds);
        Assert.Equal([SecurityKeyCeremonyStage.SignIn], _prompts.Stages);
    }

    [Fact]
    public async Task ASecondFactorTicketIsSentWithTheStart()
    {
        await RunAsync(ticket: "the-ticket");

        await _auth.Received(1).StartNativeSecurityKeySignInAsync(Arg.Any<string>(), "the-ticket",
            Arg.Any<CancellationToken>());
    }

    /// <summary>[R] With TLS validation off, whoever answers could relay the real challenge: nothing is started.</summary>
    [Fact]
    public async Task AnInstallationThatAcceptsInvalidCertificatesNeverStarts()
    {
        Assert.Equal(NativeCeremonyOutcome.InsecureConnection, (await RunAsync(insecure: true)).Outcome);

        await _auth.DidNotReceiveWithAnyArgs().StartNativeSecurityKeySignInAsync(default!, default, default);
        Assert.Empty(_key.Assertions);
    }

    [Fact]
    public async Task APlainHttpServerHasNoOriginAndNeverStarts()
    {
        Assert.Equal(NativeCeremonyOutcome.WrongServer, (await RunAsync("http://netrisk.example")).Outcome);
        await _auth.DidNotReceiveWithAnyArgs().StartNativeSecurityKeySignInAsync(default!, default, default);
    }

    /// <summary>[R] The relay: a server this client was pointed at relays the real server's options. The key is never asked.</summary>
    [Fact]
    public async Task AServerThatNamesAnotherSitesRelyingPartyNeverReachesTheKey()
    {
        Assert.Equal(NativeCeremonyOutcome.WrongServer, (await RunAsync("https://netrisk-example.evil.test")).Outcome);

        Assert.Empty(_key.Assertions);
        await _auth.DidNotReceiveWithAnyArgs().CompleteNativeSecurityKeySignInAsync(default!, default!, default!, default);
    }

    [Fact]
    public async Task OptionsWithoutARelyingPartyUseTheServersHost()
    {
        StartAnswers("{\"challenge\":\"AQID\",\"allowCredentials\":[]}");

        Assert.Equal(NativeCeremonyOutcome.Succeeded, (await RunAsync()).Outcome);
        Assert.Equal("netrisk.example", Assert.Single(_key.Assertions).RpId);
    }

    [Fact]
    public async Task ARefusedOrUnreachableStartIsStartFailed()
    {
        _auth.StartNativeSecurityKeySignInAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns((NativeKeySignInStartResponse?)null);

        Assert.Equal(NativeCeremonyOutcome.StartFailed, (await RunAsync()).Outcome);
        Assert.Empty(_key.Assertions);
    }

    [Fact]
    public async Task UnreadableOptionsFail()
    {
        StartAnswers("<html/>");

        Assert.Equal(NativeCeremonyOutcome.Failed, (await RunAsync()).Outcome);
        Assert.Empty(_key.Assertions);
    }

    [Theory]
    [InlineData(SecurityKeyFailure.NoKey)]
    [InlineData(SecurityKeyFailure.MoreThanOneKey)]
    [InlineData(SecurityKeyFailure.ElevationRequired)]
    [InlineData(SecurityKeyFailure.PinBlocked)]
    [InlineData(SecurityKeyFailure.PinAuthBlocked)]
    [InlineData(SecurityKeyFailure.PinInvalid)]
    [InlineData(SecurityKeyFailure.Timeout)]
    [InlineData(SecurityKeyFailure.NoCredentials)]
    public async Task AKeyFailureIsItsOwnOutcomeAndNothingIsPosted(SecurityKeyFailure failure)
    {
        _key.Fails = failure;

        var result = await RunAsync();

        Assert.Equal((NativeCeremonyOutcome.KeyFailed, failure), (result.Outcome, result.KeyFailure));
        await _auth.DidNotReceiveWithAnyArgs().CompleteNativeSecurityKeySignInAsync(default!, default!, default!, default);
    }

    [Fact]
    public async Task ACancelledCeremonyIsCancelledNotAFailure()
    {
        _key.Fails = SecurityKeyFailure.Cancelled;
        Assert.Equal(NativeCeremonyOutcome.Cancelled, (await RunAsync()).Outcome);

        _key.Fails = null;
        _key.Interaction = (_, _) => throw new OperationCanceledException();
        Assert.Equal(NativeCeremonyOutcome.Cancelled, (await RunAsync()).Outcome);
    }

    /// <summary>[R] S60 D2 on the client side: an assertion without user verification is not even posted.</summary>
    [Fact]
    public async Task AnAssertionWithoutUserVerificationIsNotPosted()
    {
        _key.UserVerified = false;

        var result = await RunAsync();

        Assert.Equal(SecurityKeyFailure.NotUserVerified, result.KeyFailure);
        await _auth.DidNotReceiveWithAnyArgs().CompleteNativeSecurityKeySignInAsync(default!, default!, default!, default);
    }

    [Fact]
    public async Task AnAssertionForAnotherRelyingPartyIsNotPosted()
    {
        _key.RelyingPartyOverride = "evil.example";

        Assert.Equal(SecurityKeyFailure.DeviceError, (await RunAsync()).KeyFailure);
        await _auth.DidNotReceiveWithAnyArgs().CompleteNativeSecurityKeySignInAsync(default!, default!, default!, default);
    }

    [Theory]
    [InlineData(1, NativeCeremonyOutcome.Refused)]
    [InlineData(-1, NativeCeremonyOutcome.Failed)]
    public async Task TheServersAnswerIsTheOutcome(int answer, NativeCeremonyOutcome outcome)
    {
        _auth.CompleteNativeSecurityKeySignInAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<CancellationToken>()).Returns(answer);

        Assert.Equal(outcome, (await RunAsync()).Outcome);
    }

    public void Dispose() => _key.Dispose();
}
