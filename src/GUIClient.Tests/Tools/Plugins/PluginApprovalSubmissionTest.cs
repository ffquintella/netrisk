using System.Collections.Generic;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Tools.Plugins;
using JetBrains.Annotations;
using Model.Exceptions;
using Model.Plugins;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Tools.Plugins;

/// <summary>
/// T620: Approve asks the server for the decision's challenge, then the key, then sends both; and every way that ends early
/// sends no decision and says why. The server's enforcement is <c>PluginApprovalStepUpTest</c>'s.
/// </summary>
[TestSubject(typeof(PluginApprovalSubmission))]
public class PluginApprovalSubmissionTest
{
    private readonly IPluginsService _plugins = Substitute.For<IPluginsService>();
    private readonly PluginApprovalDecision _decision = new() { ManifestSha256 = "AB" };
    private readonly List<string> _asked = [];
    private PluginApprovalKeyAnswer _answer = new("assertion", null);

    private Task<PluginApprovalSubmissionResult> SendAsync() => new PluginApprovalSubmission(_plugins, options =>
    {
        _asked.Add(options);
        return Task.FromResult(_answer);
    }).SendAsync(7, _decision);

    private void ServerChallenges(bool required = true) => _plugins.BeginApprovalProofAsync(7, _decision).Returns(
        new PluginApprovalProofResponse
        {
            Challenge = required
                ? new PluginApprovalProofChallenge { Required = true, ProofId = "proof-1", OptionsJson = "options", ExpiresInSeconds = 300 }
                : new PluginApprovalProofChallenge()
        });

    private void ServerRefusesTheChallenge(string code, string message = "why") => _plugins.BeginApprovalProofAsync(7, _decision)
        .Returns(new PluginApprovalProofResponse { Error = new PluginApprovalError { Code = code, Message = message } });

    private void ServerDecides(string? refusal = null) => _plugins.DecideApprovalAsync(7, _decision).Returns(refusal is null
        ? new PluginApprovalResponse { Result = new PluginApprovalResult { InstallationId = 7 } }
        : new PluginApprovalResponse { Error = new PluginApprovalError { Code = refusal, Message = "why" } });

    private void NothingWasDecided() => _ = _plugins.DidNotReceiveWithAnyArgs().DecideApprovalAsync(default, default!);

    [Fact]
    public async Task TheKeysAnswerGoesWithTheDecisionItWasMadeFor()
    {
        ServerChallenges();
        ServerDecides();

        var result = await SendAsync();

        Assert.Equal(new PluginApprovalSubmissionResult(true), result);
        Assert.Equal(["options"], _asked);
        Assert.Equal(("proof-1", "assertion"), (_decision.Proof!.Id, _decision.Proof.Assertion));
        _ = _plugins.Received(1).DecideApprovalAsync(7, _decision);
    }

    [Fact]
    public async Task ADecisionThatNeedsNoKeyIsSentWithoutAskingForOne()
    {
        ServerChallenges(required: false);
        ServerDecides();

        Assert.True((await SendAsync()).Saved);
        Assert.Empty(_asked);
        Assert.Null(_decision.Proof);
    }

    /// <summary>Cancelled (no message) or failed (the ceremony's message): nothing is sent.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("SecurityKeyNoKeyMSG")]
    public async Task WithoutAnAnswerNothingIsSent(string? message)
    {
        ServerChallenges();
        _answer = new PluginApprovalKeyAnswer(null, message);

        Assert.Equal(new PluginApprovalSubmissionResult(false, MessageKey: message), await SendAsync());
        NothingWasDecided();
    }

    [Theory]
    [InlineData(PluginApprovalRefusedException.SecurityKeyRequired, null, "PluginApprovalKeyRequiredMSG")]
    [InlineData(PluginApprovalRefusedException.ManifestDigestMismatch, "why", null)]
    public async Task ARefusedChallengeAsksForNoKeyAndSaysWhy(string code, string? sentence, string? key)
    {
        ServerRefusesTheChallenge(code);

        Assert.Equal(new PluginApprovalSubmissionResult(false, sentence, key), await SendAsync());
        Assert.Empty(_asked);
        NothingWasDecided();
    }

    [Theory]
    [InlineData(PluginApprovalRefusedException.SecurityKeyProofRefused, null, "PluginApprovalKeyRefusedMSG")]
    [InlineData(PluginApprovalRefusedException.ChangedConcurrently, "why", null)]
    public async Task ARefusedDecisionSaysWhy(string code, string? sentence, string? key)
    {
        ServerChallenges();
        ServerDecides(refusal: code);

        Assert.Equal(new PluginApprovalSubmissionResult(false, sentence, key), await SendAsync());
    }

    [Fact]
    public async Task ARefusalWithNoSentenceStillSaysSomething()
    {
        ServerRefusesTheChallenge("500", message: "");

        Assert.Equal(new PluginApprovalSubmissionResult(false, MessageKey: "PluginApprovalFailedMSG"), await SendAsync());
    }
}
