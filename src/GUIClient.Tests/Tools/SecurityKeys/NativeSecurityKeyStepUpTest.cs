using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using GUIClient.Tools.SecurityKeys;
using JetBrains.Annotations;
using Model.Authentication.SecurityKeys;
using Xunit;

namespace GUIClient.Tests.Tools.SecurityKeys;

/// <summary>
/// T620: the desktop answers a step-up challenge under the rules of its native sign-in (T446): this client's origin, one of
/// the account's own keys, and no key asked over a connection or for a relying party the client cannot vouch for.
/// </summary>
[TestSubject(typeof(NativeSecurityKeyStepUp))]
public class NativeSecurityKeyStepUpTest : IDisposable
{
    private const string Server = "https://netrisk.example:5443/";
    private readonly FakeSecurityKeyAuthenticator _key = new();
    private readonly ScriptedPrompts _prompts = new();

    private Task<(string? Json, NativeCeremonyResult Result)> RunAsync(string? options = WebAuthnMessagesTest.ProofOptions,
        string? server = Server, bool insecure = false) =>
        NativeSecurityKeyStepUp.AnswerAsync(_key, options, server, insecure, _prompts, CancellationToken.None);

    [Fact]
    public async Task TheAccountsKeySignsTheServersChallengeForThisClientsOrigin()
    {
        var (json, result) = await RunAsync();

        Assert.Equal(NativeCeremonyOutcome.Succeeded, result.Outcome);
        using var assertion = JsonDocument.Parse(json!);
        var clientData = JsonDocument.Parse(WebAuthnEncoding.FromBase64Url(assertion.RootElement.GetProperty("response")
            .GetProperty("clientDataJSON").GetString()!)).RootElement;
        Assert.Equal("webauthn.get", clientData.GetProperty("type").GetString());
        Assert.Equal("1I8OUw3TntwG1p-dIl_uRQ", clientData.GetProperty("challenge").GetString());
        Assert.Equal("https://netrisk.example:5443", clientData.GetProperty("origin").GetString());

        var asked = Assert.Single(_key.Assertions);
        Assert.Equal("netrisk.example", asked.RpId);
        Assert.Equal([9, 9], Assert.Single(asked.AllowCredentialIds));
        Assert.Equal([SecurityKeyCeremonyStage.Proof], _prompts.Stages);
    }

    /// <summary>[R] As at sign-in: these stop before the key is asked for anything.</summary>
    [Theory]
    [InlineData(Server, true, NativeCeremonyOutcome.InsecureConnection)]
    [InlineData("https://netrisk.evil.test", false, NativeCeremonyOutcome.WrongServer)]
    [InlineData("not an address", false, NativeCeremonyOutcome.WrongServer)]
    [InlineData(null, false, NativeCeremonyOutcome.WrongServer)]
    public async Task AServerThisClientCannotVouchForNeverReachesTheKey(string? server, bool insecure, NativeCeremonyOutcome outcome)
    {
        var (json, result) = await RunAsync(server: server, insecure: insecure);

        Assert.Null(json);
        Assert.Equal(outcome, result.Outcome);
        Assert.Empty(_key.Assertions);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("not json")]
    public async Task OptionsThatDoNotReadFail(string? options)
    {
        var (json, result) = await RunAsync(options);

        Assert.Null(json);
        Assert.Equal(NativeCeremonyOutcome.Failed, result.Outcome);
        Assert.Empty(_key.Assertions);
    }

    [Fact]
    public async Task AKeyFailureAndACancelAreTheirOwnOutcomes()
    {
        _key.Fails = SecurityKeyFailure.ElevationRequired;
        var failed = await RunAsync();
        _key.Fails = SecurityKeyFailure.Cancelled;
        var cancelled = await RunAsync();

        Assert.Equal((null, NativeCeremonyOutcome.KeyFailed, (SecurityKeyFailure?)SecurityKeyFailure.ElevationRequired),
            (failed.Json, failed.Result.Outcome, failed.Result.KeyFailure));
        Assert.Equal((null, NativeCeremonyOutcome.Cancelled), (cancelled.Json, cancelled.Result.Outcome));
    }

    [Fact]
    public async Task AnAnswerWithoutUserVerificationIsNotSent()
    {
        _key.UserVerified = false;

        var (json, result) = await RunAsync();

        Assert.Null(json);
        Assert.Equal(SecurityKeyFailure.NotUserVerified, result.KeyFailure);
    }

    /// <summary>What the dialog then says: the cause where there is one, never a sentence about signing in, nothing on cancel.</summary>
    [Theory]
    [InlineData(NativeCeremonyOutcome.Succeeded, null)]
    [InlineData(NativeCeremonyOutcome.Cancelled, null)]
    [InlineData(NativeCeremonyOutcome.KeyFailed, "SecurityKeyNoKeyMSG")]
    [InlineData(NativeCeremonyOutcome.WrongServer, "SecurityKeyWrongServerMSG")]
    [InlineData(NativeCeremonyOutcome.InsecureConnection, "SecurityKeyInsecureConnectionMSG")]
    [InlineData(NativeCeremonyOutcome.Failed, "SecurityKeyStepUpFailedMSG")]
    public void EachOutcomeHasItsSentence(NativeCeremonyOutcome outcome, string? key) =>
        Assert.Equal(key, SecurityKeyMessages.ForStepUp(new NativeCeremonyResult(outcome,
            outcome == NativeCeremonyOutcome.KeyFailed ? SecurityKeyFailure.NoKey : null)));

    public void Dispose() => _key.Dispose();
}
