using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Contracts.Secrets;
using ServerServices.Secrets.MachineIdentity;
using Xunit;

namespace ServerServices.Tests.Secrets.MachineIdentity;

/// <summary>
/// S59 §4.5: when the agent denies this process because its executable is not on the allowlist,
/// NetRisk asks the agent to have it approved (v2 <c>RegisterSelf</c>), once per binary, and the
/// refusal says where that request stands. The answers are the reference crate's bytes.
/// </summary>
public partial class FerroGateMachineIdentityProviderTest
{
    private const string PermissionDenied =
        "a1654572726f72a264636f6465717065726d697373696f6e5f64656e6965646b72657472795f6166746572f6";

    private const string RequestId = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa";
    private const string LocalId = "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb";
    private const string ApprovalId = "cccccccc-cccc-cccc-cccc-cccccccccccc";

    private const string SubmittedQueued =
        "a1695375626d6974746564a66a726571756573745f6964f6686c6f63616c5f69649018bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb65737461746566717565756564687265766973696f6ef66b617070726f76616c5f6964f66b72657472795f6166746572f6";
    private const string SubmittedPending =
        "a1695375626d6974746564a66a726571756573745f69649018aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa686c6f63616c5f69649018bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb6573746174656770656e64696e67687265766973696f6ef66b617070726f76616c5f6964f66b72657472795f6166746572f6";
    private const string SubmittedApproved =
        "a1695375626d6974746564a66a726571756573745f69649018aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa686c6f63616c5f69649018bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb65737461746568617070726f766564687265766973696f6ef66b617070726f76616c5f69649018cc18cc18cc18cc18cc18cc18cc18cc18cc18cc18cc18cc18cc18cc18cc18cc6b72657472795f616674657205";
    private const string SubmittedDenied =
        "a1695375626d6974746564a66a726571756573745f69649018aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa686c6f63616c5f69649018bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb6573746174656664656e696564687265766973696f6ef66b617070726f76616c5f6964f66b72657472795f61667465721a00015180";
    private const string SubmittedExpired =
        "a1695375626d6974746564a66a726571756573745f69649018aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa18aa686c6f63616c5f69649018bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb18bb6573746174656765787069726564687265766973696f6ef66b617070726f76616c5f6964f66b72657472795f6166746572f6";
    private const string AlreadyApproved =
        "a16f416c7265616479417070726f766564a16b617070726f76616c5f69649018cc18cc18cc18cc18cc18cc18cc18cc18cc18cc18cc18cc18cc18cc18cc18cc";
    private const string RegistrationDisabled =
        "a1654572726f72a264636f646575726567697374726174696f6e5f64697361626c65646b72657472795f6166746572f6";
    private const string RateLimited60 =
        "a1654572726f72a264636f64656c726174655f6c696d697465646b72657472795f6166746572183c";

    private async Task<MachineIdentityException> DeniedAsync(FerroGateMachineIdentityProvider provider) =>
        await Assert.ThrowsAsync<MachineIdentityException>(() =>
            provider.ProveAsync(new MachineIdentityRequest { Audience = Audience }));

    private static FakeMiaAgent DenyingAgent(string registrationAnswer)
    {
        var agent = FakeMiaAgent.Start();
        agent.Answer = Convert.FromHexString(PermissionDenied);
        agent.RegistrationAnswer = Convert.FromHexString(registrationAnswer);
        return agent;
    }

    /// <summary>
    /// The regression test for the new requirement: a denied process asks to be approved and is told
    /// the request is pending. Fails on 2.54.0, which sent no registration at all.
    /// </summary>
    [Fact]
    public async Task ADeniedProcessAsksTheAgentToRegisterItAndReportsThePendingRequest()
    {
        await using var agent = DenyingAgent(SubmittedPending);
        var provider = Provider(agent.SocketPath);

        var ex = await DeniedAsync(provider);

        Assert.Equal(MachineIdentityFailure.NotAllowlisted, ex.Reason);
        Assert.Contains("pending approval in CMIS", ex.Message);
        Assert.Contains(RequestId, ex.Message);
        Assert.Contains($"sudo mia app status {RequestId}", ex.Message);

        // Exactly one ask, and only RegisterSelf: no file, no other user, nothing NetRisk could
        // approve with — the agent's protocol has no approving operation at all.
        var (kind, id, reason, keys) = FakeMiaAgent.DecodeRegistration(Assert.Single(agent.Registrations));
        Assert.Equal("RegisterSelf", kind);
        Assert.Equal(provider.RegistrationRequestId, id);
        Assert.Equal(FerroGateMachineIdentityProvider.RegistrationReason, reason);
        Assert.Equal(["v", "op", "op.kind", "op.client_request_id", "op.reason"], keys);
    }

    /// <summary>The same binary asks under the same id, so the agent answers with the request it holds.</summary>
    [Fact]
    public async Task EveryAttemptForOneBinaryCarriesTheSameRequestIdAndReportsTheCurrentState()
    {
        await using var agent = DenyingAgent(SubmittedPending);
        var provider = Provider(agent.SocketPath);

        await DeniedAsync(provider);
        agent.RegistrationAnswer = Convert.FromHexString(SubmittedApproved);
        var later = await DeniedAsync(provider);

        Assert.Equal(2, agent.Registrations.Count);
        var ids = agent.Registrations.Select(r => Convert.ToHexString(FakeMiaAgent.DecodeRegistration(r).RequestId));
        Assert.Single(ids.Distinct());

        // Approved but not yet in the agent's allowlist: said distinctly, with the shortcut.
        Assert.Contains("is approved in CMIS", later.Message);
        Assert.Contains(ApprovalId, later.Message);
        Assert.Contains("has not applied it yet", later.Message);
        Assert.Contains("every 300 s", later.Message);
        Assert.Contains("sudo mia resync-allowlist --reload", later.Message);
        Assert.Contains("Retry after 5 s", later.Message);
    }

    [Fact]
    public void TheRequestIdFollowsTheBinaryNotTheProcess()
    {
        var a = Path.GetTempFileName();
        var b = Path.GetTempFileName();
        try
        {
            File.WriteAllText(a, "build 1");
            File.WriteAllText(b, "build 2");

            Assert.Equal(Provider("/x", executable: a).RegistrationRequestId,
                Provider("/x", executable: a).RegistrationRequestId);
            Assert.NotEqual(Provider("/x", executable: a).RegistrationRequestId,
                Provider("/x", executable: b).RegistrationRequestId);
            Assert.Equal(16, Provider("/x", executable: a).RegistrationRequestId.Length);
        }
        finally
        {
            File.Delete(a);
            File.Delete(b);
        }
    }

    [Theory]
    [InlineData(SubmittedQueued, LocalId, "queued on the host")]
    [InlineData(AlreadyApproved, ApprovalId, "already approved in CMIS")]
    [InlineData(SubmittedDenied, RequestId, "denied its registration")]
    [InlineData(SubmittedExpired, RequestId, "expired in CMIS")]
    public async Task EachStateOfTheRequestIsReportedAsItIs(string answer, string id, string state)
    {
        await using var agent = DenyingAgent(answer);

        var ex = await DeniedAsync(Provider(agent.SocketPath));

        Assert.Equal(MachineIdentityFailure.NotAllowlisted, ex.Reason);
        Assert.Contains(id, ex.Message);
        Assert.Contains(state, ex.Message);
    }

    [Fact]
    public async Task ADeniedRequestIsNotAskedAgainUnderANewId()
    {
        await using var agent = DenyingAgent(SubmittedDenied);
        var provider = Provider(agent.SocketPath);

        var ex = await DeniedAsync(provider);
        await DeniedAsync(provider);

        Assert.Contains("NetRisk does not ask again", ex.Message);
        Assert.Contains("Retry after 86400 s", ex.Message);
        Assert.Single(agent.Registrations.Select(r => Convert.ToHexString(FakeMiaAgent.DecodeRegistration(r).RequestId)).Distinct());
    }

    /// <summary>
    /// Production: NetRisk runs in a container, outside the agent's mount namespace, and FerroGate
    /// refuses to register such a caller. Said plainly, with the administrator's command, and not asked
    /// again for an hour — each refused ask costs the agent's per-user registration budget.
    /// </summary>
    [Fact]
    public async Task AContainerTheAgentCannotRegisterGetsTheAdministratorsCommandAndNoRepeatedAsk()
    {
        await using var agent = FakeMiaAgent.Start(); // file_not_eligible by default
        agent.Answer = Convert.FromHexString(PermissionDenied);
        var provider = Provider(agent.SocketPath);

        var ex = await DeniedAsync(provider);
        var again = await DeniedAsync(provider);

        Assert.Contains("file_not_eligible", ex.Message);
        Assert.Contains("container", ex.Message);
        Assert.Contains("sudo mia app register --exe /proc/<host pid>/root", ex.Message);
        Assert.Contains("--for-user", ex.Message);
        Assert.Contains("allowlist.propose", ex.Message);
        Assert.Equal(ex.Message, again.Message);
        Assert.Equal(2, agent.Requests.Count);
        Assert.Single(agent.Registrations);

        _clock.Now += FerroGateMachineIdentityProvider.RefusalQuietPeriod + TimeSpan.FromSeconds(1);
        await DeniedAsync(provider);
        Assert.Equal(2, agent.Registrations.Count);
    }

    [Fact]
    public async Task ARateLimitedRegistrationWaitsForTheAgentsRetryHint()
    {
        await using var agent = DenyingAgent(RateLimited60);
        var provider = Provider(agent.SocketPath);

        var ex = await DeniedAsync(provider);
        Assert.Contains("rate limiting registrations", ex.Message);
        Assert.Contains("60 s", ex.Message);

        _clock.Now += TimeSpan.FromSeconds(30);
        await DeniedAsync(provider);
        Assert.Single(agent.Registrations);

        _clock.Now += TimeSpan.FromSeconds(31);
        await DeniedAsync(provider);
        Assert.Equal(2, agent.Registrations.Count);
    }

    [Fact]
    public async Task RegistrationSwitchedOffOnTheAgentNamesTheSettingAndTheAdministratorsCommand()
    {
        await using var agent = DenyingAgent(RegistrationDisabled);

        var ex = await DeniedAsync(Provider(agent.SocketPath));

        Assert.Contains("[registration] enable = false", ex.Message);
        Assert.Contains("sudo mia app register --exe", ex.Message);
    }

    [Fact]
    public async Task AnAgentOlderThanProtocolV2IsNamedAsSuch()
    {
        await using var agent = DenyingAgent(SubmittedPending);
        agent.RegistrationMode = FakeMiaAgent.Behaviour.CloseWithoutAnswer;

        var ex = await DeniedAsync(Provider(agent.SocketPath));

        Assert.Equal(MachineIdentityFailure.NotAllowlisted, ex.Reason);
        Assert.Contains("older than helper protocol v2", ex.Message);
        Assert.Contains("sudo mia app register --exe", ex.Message);
    }

    /// <summary>No blocking: a registration that never answers still ends within the one deadline.</summary>
    [Fact]
    public async Task AHangingRegistrationStaysInsideTheSameDeadline()
    {
        await using var agent = DenyingAgent(SubmittedPending);
        agent.RegistrationMode = FakeMiaAgent.Behaviour.NeverAnswer;
        var watch = Stopwatch.StartNew();

        var ex = await DeniedAsync(Provider(agent.SocketPath, TimeSpan.FromMilliseconds(500)));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"took {watch.Elapsed}");
        Assert.Equal(MachineIdentityFailure.NotAllowlisted, ex.Reason);
        Assert.Contains("did not answer the registration request", ex.Message);
    }

    [Theory]
    [InlineData("a1654572726f72a264636f64656c6e6f5f686f73745f737669646b72657472795f6166746572f6")] // no_host_svid
    [InlineData("a1654572726f72a264636f64656963726c5f7374616c656b72657472795f6166746572f6")]       // crl_stale
    public async Task OnlyAnAllowlistRefusalAsksForRegistration(string refusal)
    {
        await using var agent = FakeMiaAgent.Start();
        agent.Answer = Convert.FromHexString(refusal);

        await DeniedAsync(Provider(agent.SocketPath));

        Assert.Empty(agent.Registrations);
    }

    // --- what the registration guide reads back (T418) --------------------------------------------

    [Theory]
    [InlineData(SubmittedPending, "pending", RequestId)]
    [InlineData(SubmittedApproved, "approved_not_applied", RequestId)]
    [InlineData(AlreadyApproved, "approved_not_applied", ApprovalId)]
    [InlineData(SubmittedDenied, "denied", RequestId)]
    [InlineData(SubmittedQueued, "queued", LocalId)]
    public async Task TheProviderRemembersTheLastRegistrationState(string answer, string state, string id)
    {
        await using var agent = DenyingAgent(answer);
        var provider = Provider(agent.SocketPath);

        await DeniedAsync(provider);

        var last = ((IFerroGateRegistrationState)provider).LastRegistration;
        Assert.Equal(state, last?.State);
        Assert.Equal(id, last?.RequestId);
        Assert.Equal(Now, last?.At);
    }

    [Fact]
    public async Task AContainerRefusalIsRememberedAsNotEligible()
    {
        await using var agent = FakeMiaAgent.Start();
        agent.Answer = Convert.FromHexString(PermissionDenied);
        var provider = Provider(agent.SocketPath);

        await DeniedAsync(provider);

        Assert.Equal("not_eligible", ((IFerroGateRegistrationState)provider).LastRegistration?.State);
    }

    [Fact]
    public async Task AMintedTokenRecordsAdmissionAndTheHostsMachineId()
    {
        await using var agent = FakeMiaAgent.Start();
        agent.Answer = FakeMiaAgent.TokenAnswer(ChildToken(), Now.AddSeconds(60).ToUnixTimeSeconds());
        var provider = Provider(agent.SocketPath);

        Assert.Null(((IFerroGateRegistrationState)provider).LastRegistration);

        await provider.ProveAsync(new MachineIdentityRequest { Audience = Audience });

        var state = (IFerroGateRegistrationState)provider;
        Assert.Equal("admitted", state.LastRegistration?.State);
        Assert.Equal(HostSpiffeId, state.LastMachineId);
    }

    [Fact]
    public async Task AMintedTokenAsksForNothingElse()
    {
        await using var agent = FakeMiaAgent.Start();

        await Provider(agent.SocketPath).ProveAsync(new MachineIdentityRequest { Audience = Audience });

        Assert.Single(agent.Requests);
        Assert.Empty(agent.Registrations);
    }
}
