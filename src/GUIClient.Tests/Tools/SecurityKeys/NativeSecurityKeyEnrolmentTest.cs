using System.Collections.Generic;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Tools.SecurityKeys;
using JetBrains.Annotations;
using Model.Authentication.SecurityKeys;
using Model.Exceptions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;

namespace GUIClient.Tests.Tools.SecurityKeys;

/// <summary>
/// T446: registering a key with no browser. The flow runs the stages the server names, in order, posting each answer to
/// the native ticket; a key requester's own key proves who asks before the user swaps to the new key; the server's
/// refusal, a key failure and a relying party the client cannot vouch for each end it with their own outcome.
/// </summary>
[TestSubject(typeof(NativeSecurityKeyEnrolment))]
public class NativeSecurityKeyEnrolmentTest : System.IDisposable
{
    private const string Server = "https://netrisk.example";
    private readonly ISecurityKeysService _keys = Substitute.For<ISecurityKeysService>();
    private readonly FakeSecurityKeyAuthenticator _key = new();
    private readonly ScriptedPrompts _prompts = new();
    private readonly List<EnrolmentTicketAdvanceRequest> _sent = [];

    private void ServerSays(params SecurityKeyTicketStep[] steps)
    {
        var queue = new Queue<SecurityKeyTicketStep>(steps);
        _keys.AdvanceEnrolmentTicketAsync(Arg.Any<EnrolmentTicketAdvanceRequest>()).Returns(call =>
        {
            _sent.Add(call.Arg<EnrolmentTicketAdvanceRequest>());
            return queue.Count > 0 ? queue.Dequeue() : new SecurityKeyTicketStep { Stage = "failed" };
        });
    }

    private static SecurityKeyTicketStep Step(string stage, string? options = null, bool switched = false,
        string? failure = null) =>
        new() { Stage = stage, OptionsJson = options, Switched = switched, Failure = failure, AccountName = "Pat" };

    private Task<NativeCeremonyResult> RunAsync(string server = Server, bool insecure = false) =>
        new NativeSecurityKeyEnrolment(_keys, _key, server, insecure).RunAsync("ticket-1", "desk key", _prompts,
            CancellationToken.None);

    [Fact]
    public async Task APasswordUserRegistersThenConfirmsTheNewKey()
    {
        ServerSays(Step("register", WebAuthnMessagesTest.CreationOptions), Step("confirm", WebAuthnMessagesTest.ProofOptions),
            Step("done", switched: true));

        var result = await RunAsync();

        Assert.Equal(NativeCeremonyOutcome.Succeeded, result.Outcome);
        Assert.True(result.Switched);
        Assert.Equal([SecurityKeyCeremonyStage.Register, SecurityKeyCeremonyStage.Confirm], _prompts.Stages);
        Assert.Equal(0, _prompts.SwapsAsked);
        Assert.All(_sent, s => Assert.Equal(("ticket-1", "desk key"), (s.Ticket, s.Name)));
        Assert.Null(_sent[0].Response);

        using var attestation = JsonDocument.Parse(_sent[1].Response!);
        Assert.True(attestation.RootElement.GetProperty("response").TryGetProperty("attestationObject", out _));
        var registered = Assert.Single(_key.Registrations);
        Assert.Equal(("netrisk.example", "pat"), (registered.RpId, registered.UserName));
        Assert.Equal([-8, -7, -257], registered.Algorithms);

        using var confirmation = JsonDocument.Parse(_sent[2].Response!);
        Assert.True(confirmation.RootElement.GetProperty("response").TryGetProperty("signature", out _));
    }

    [Fact]
    public async Task AKeyRequesterProvesWithTheirKeyAndSwapsBeforeTheNewOneIsAsked()
    {
        ServerSays(Step("proof", WebAuthnMessagesTest.ProofOptions), Step("register", WebAuthnMessagesTest.CreationOptions),
            Step("confirm", WebAuthnMessagesTest.ProofOptions), Step("done"));

        var result = await RunAsync();

        Assert.Equal(NativeCeremonyOutcome.Succeeded, result.Outcome);
        Assert.Equal(1, _prompts.SwapsAsked);
        Assert.Equal([SecurityKeyCeremonyStage.Proof, SecurityKeyCeremonyStage.Register, SecurityKeyCeremonyStage.Confirm],
            _prompts.Stages);
        Assert.Equal([9, 9], Assert.Single(_key.Assertions[0].AllowCredentialIds));
    }

    [Fact]
    public async Task DecliningTheSwapCancelsBeforeTheNewKeyIsAsked()
    {
        _prompts.SwapAnswer = false;
        ServerSays(Step("proof", WebAuthnMessagesTest.ProofOptions), Step("register", WebAuthnMessagesTest.CreationOptions));

        Assert.Equal(NativeCeremonyOutcome.Cancelled, (await RunAsync()).Outcome);
        Assert.Empty(_key.Registrations);
    }

    [Theory]
    [InlineData("backupEligible", "SecurityKeyBackupEligibleMSG")]
    [InlineData("duplicate", "SecurityKeyAlreadyRegisteredMSG")]
    [InlineData("authenticatorNotAllowed", "SecurityKeyModelNotAllowedMSG")]
    [InlineData(null, "SecurityKeyRegistrationRefusedMSG")]
    public async Task TheServersRefusalEndsItWithItsCause(string? failure, string message)
    {
        ServerSays(Step("register", WebAuthnMessagesTest.CreationOptions), Step("failed", failure: failure));

        var result = await RunAsync();

        Assert.Equal((NativeCeremonyOutcome.Refused, failure), (result.Outcome, result.ServerFailure));
        Assert.Equal(message, SecurityKeyMessages.ForResult(result, enrolment: true));
    }

    /// <summary>[R] The relay, at registration: a credential for another site's relying party is never made.</summary>
    [Fact]
    public async Task CreationOptionsForAnotherRelyingPartyNeverReachTheKey()
    {
        ServerSays(Step("register", WebAuthnMessagesTest.CreationOptions));

        Assert.Equal(NativeCeremonyOutcome.WrongServer, (await RunAsync("https://netrisk.evil.test")).Outcome);
        Assert.Empty(_key.Registrations);
    }

    [Fact]
    public async Task AnInstallationThatAcceptsInvalidCertificatesNeverAdvancesTheTicket()
    {
        Assert.Equal(NativeCeremonyOutcome.InsecureConnection, (await RunAsync(insecure: true)).Outcome);
        await _keys.DidNotReceiveWithAnyArgs().AdvanceEnrolmentTicketAsync(default!);
    }

    [Fact]
    public async Task AKeyFailureAtRegistrationIsItsOwnOutcome()
    {
        _key.Fails = SecurityKeyFailure.AlreadyRegistered;
        ServerSays(Step("register", WebAuthnMessagesTest.CreationOptions));

        var result = await RunAsync();

        Assert.Equal((NativeCeremonyOutcome.KeyFailed, SecurityKeyFailure.AlreadyRegistered),
            (result.Outcome, result.KeyFailure));
        Assert.Single(_sent);
    }

    [Fact]
    public async Task ARegistrationWithoutUserVerificationIsNotPosted()
    {
        _key.UserVerified = false;
        ServerSays(Step("register", WebAuthnMessagesTest.CreationOptions));

        Assert.Equal(SecurityKeyFailure.NotUserVerified, (await RunAsync()).KeyFailure);
        Assert.Single(_sent);
    }

    [Fact]
    public async Task AnUnreachableServerFails()
    {
        _keys.AdvanceEnrolmentTicketAsync(Arg.Any<EnrolmentTicketAdvanceRequest>())
            .ThrowsAsync(new InvalidHttpRequestException("refused", "/WebAuthn/enrolment-tickets/advance", "POST")
            {
                StatusCode = HttpStatusCode.Unauthorized
            });

        Assert.Equal(NativeCeremonyOutcome.Failed, (await RunAsync()).Outcome);
    }

    [Fact]
    public async Task AServerThatNeverEndsTheTicketIsNotFollowedForever()
    {
        _keys.AdvanceEnrolmentTicketAsync(Arg.Any<EnrolmentTicketAdvanceRequest>())
            .Returns(Step("confirm", WebAuthnMessagesTest.ProofOptions));

        Assert.Equal(NativeCeremonyOutcome.Failed, (await RunAsync()).Outcome);
        Assert.True(_key.Assertions.Count <= 5);
    }

    public void Dispose() => _key.Dispose();
}
