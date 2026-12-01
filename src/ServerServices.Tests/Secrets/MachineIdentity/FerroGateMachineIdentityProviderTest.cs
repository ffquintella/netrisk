using System;
using System.Buffers.Text;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Contracts.Secrets;
using JetBrains.Annotations;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using ServerServices.Secrets.MachineIdentity;
using Xunit;

namespace ServerServices.Tests.Secrets.MachineIdentity;

/// <summary>
/// The host's FerroGate agent client against a fake agent on a real Unix socket (S59 §8): what it
/// asks for, what it hands back, and the remedy it names for each way the agent can be missing,
/// unreachable or unwilling. Every failure is a <see cref="MachineIdentityException"/>, never a token.
/// </summary>
[TestSubject(typeof(FerroGateMachineIdentityProvider))]
public partial class FerroGateMachineIdentityProviderTest
{
    private const string Audience = "https://vault.fgv.example:8200";
    private const string HostSpiffeId = "spiffe://ferrogate.prod/host/0b5d0f1e";

    private static readonly DateTimeOffset Now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private readonly List<LogEvent> _logs = [];

    private readonly FixedTime _clock = new(Now);

    private FerroGateMachineIdentityProvider Provider(string socketPath, TimeSpan? timeout = null,
        string? executable = null) =>
        new(new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(new CollectingSink(_logs)).CreateLogger(),
            socketPath, _clock, timeout ?? TimeSpan.FromSeconds(5), executable);

    /// <summary>A child token whose payload names the host, as the agent mints it.</summary>
    private static string ChildToken(string iss = HostSpiffeId)
    {
        static string Part(string json) => Base64Url.EncodeToString(Encoding.UTF8.GetBytes(json));

        return Part("""{"typ":"ferrogate-child+jwt","alg":"MLDSA65+Ed25519"}""") + "."
               + Part($$$"""{"iss":"{{{iss}}}","aud":"{{{Audience}}}","cnf":{"jkt":"x"}}""") + "."
               + "c2lnbmF0dXJlLW5vdC1jaGVja2VkLWhlcmU";
    }

    private static JsonElement Claims(string jws)
    {
        using var doc = JsonDocument.Parse(Base64Url.DecodeFromChars(jws.Split('.')[1]));
        return doc.RootElement.Clone();
    }

    private static JsonElement Header(string jws)
    {
        using var doc = JsonDocument.Parse(Base64Url.DecodeFromChars(jws.Split('.')[0]));
        return doc.RootElement.Clone();
    }

    // --- the happy path ----------------------------------------------------------------------

    [Fact]
    public async Task MintsAOneMinuteTokenBoundToTheKeyOfTheProofItReturns()
    {
        await using var agent = FakeMiaAgent.Start();
        var token = ChildToken();
        agent.Answer = FakeMiaAgent.TokenAnswer(token, Now.AddSeconds(60).ToUnixTimeSeconds());

        var proof = await Provider(agent.SocketPath).ProveAsync(new MachineIdentityRequest { Audience = Audience });

        Assert.Equal(token, proof.Token);
        Assert.Equal(Now.AddSeconds(60), proof.ExpiresAt);
        Assert.Equal(HostSpiffeId, proof.MachineId);

        var request = FakeMiaAgent.Decode(Assert.Single(agent.Requests));
        Assert.Equal(Audience, request["audience"]);
        Assert.Equal(60u, request["ttl_secs"]);

        // The binding the relying party checks: the agent was given the thumbprint of the key that
        // signed the proof, and the proof names the vault's audience as its target.
        var jwkX = Header(proof.DpopProof).GetProperty("jwk").GetProperty("x").GetString()!;
        Assert.Equal(DpopKey.ThumbprintOf(jwkX), request["dpop_jkt"]);

        var claims = Claims(proof.DpopProof);
        Assert.Equal("POST", claims.GetProperty("htm").GetString());
        Assert.Equal(Audience, claims.GetProperty("htu").GetString());
        Assert.Equal(Now.ToUnixTimeSeconds(), claims.GetProperty("iat").GetInt64());
    }

    [Fact]
    public async Task AnExplicitTargetAndMethodAreWhatTheProofIsBoundTo()
    {
        await using var agent = FakeMiaAgent.Start();
        agent.Answer = FakeMiaAgent.TokenAnswer(ChildToken(), Now.AddSeconds(60).ToUnixTimeSeconds());

        var proof = await Provider(agent.SocketPath).ProveAsync(new MachineIdentityRequest
        {
            Audience = Audience, HttpMethod = "PUT", HttpTarget = "https://node1.example:8200/v1/x"
        });

        var claims = Claims(proof.DpopProof);
        Assert.Equal("PUT", claims.GetProperty("htm").GetString());
        Assert.Equal("https://node1.example:8200/v1/x", claims.GetProperty("htu").GetString());
        Assert.Equal(Audience, FakeMiaAgent.Decode(Assert.Single(agent.Requests))["audience"]);
    }

    [Fact]
    public async Task NothingIsCachedEveryProofIsANewTokenAndANewKey()
    {
        await using var agent = FakeMiaAgent.Start();
        var provider = Provider(agent.SocketPath);

        var first = await provider.ProveAsync(new MachineIdentityRequest { Audience = Audience });
        var second = await provider.ProveAsync(new MachineIdentityRequest { Audience = Audience });

        Assert.Equal(2, agent.Requests.Count);
        var thumbprints = agent.Requests.Select(r => FakeMiaAgent.Decode(r)["dpop_jkt"]).Distinct().Count();
        Assert.Equal(2, thumbprints);
        Assert.NotEqual(first.DpopProof, second.DpopProof);
    }

    [Fact]
    public async Task NeitherTheTokenNorTheProofReachesALogOrToString()
    {
        await using var agent = FakeMiaAgent.Start();
        var token = ChildToken();
        agent.Answer = FakeMiaAgent.TokenAnswer(token, Now.AddSeconds(60).ToUnixTimeSeconds());

        var proof = await Provider(agent.SocketPath).ProveAsync(new MachineIdentityRequest { Audience = Audience });

        Assert.NotEmpty(_logs);
        foreach (var rendered in _logs.Select(e => e.RenderMessage() + string.Join("", e.Properties.Values)))
        {
            Assert.DoesNotContain(token, rendered);
            Assert.DoesNotContain(proof.DpopProof, rendered);
        }

        Assert.DoesNotContain(token, proof.ToString());
        Assert.DoesNotContain(proof.DpopProof, proof.ToString());
    }

    [Fact]
    public async Task AnUnreadableIssuerLeavesTheMachineUnnamedRatherThanFailing()
    {
        await using var agent = FakeMiaAgent.Start();
        agent.Answer = FakeMiaAgent.TokenAnswer("not-a-jws", Now.AddSeconds(60).ToUnixTimeSeconds());

        var proof = await Provider(agent.SocketPath).ProveAsync(new MachineIdentityRequest { Audience = Audience });

        Assert.Null(proof.MachineId);
        Assert.Null(FerroGateMachineIdentityProvider.IssuerOf(ChildToken("spiffe://a b")));
        Assert.Equal(HostSpiffeId, FerroGateMachineIdentityProvider.IssuerOf(ChildToken()));
    }

    // --- the agent refuses -------------------------------------------------------------------

    [Theory]
    [InlineData("a1654572726f72a264636f6465717065726d697373696f6e5f64656e6965646b72657472795f6166746572f6",
        MachineIdentityFailure.NotAllowlisted, "mia app register --exe")]
    [InlineData("a1654572726f72a264636f64656c6e6f5f686f73745f737669646b72657472795f6166746572f6",
        MachineIdentityFailure.AgentRefused, "mia status")]
    [InlineData("a1654572726f72a264636f64656963726c5f7374616c656b72657472795f6166746572f6",
        MachineIdentityFailure.AgentRefused, "mia test")]
    [InlineData("a1654572726f72a264636f6465716d616c666f726d65645f726571756573746b72657472795f6166746572f6",
        MachineIdentityFailure.ProtocolError, "mia --version")]
    [InlineData("a1654572726f72a264636f64656c726174655f6c696d697465646b72657472795f6166746572181e",
        MachineIdentityFailure.AgentRefused, "Retry after 30 s")]
    [InlineData("a1654572726f72a264636f646568696e7465726e616c6b72657472795f6166746572f6",
        MachineIdentityFailure.AgentRefused, "mia.log")]
    public async Task EachRefusalOfTheAgentNamesItsRemedy(string answerHex, MachineIdentityFailure reason,
        string remedy)
    {
        await using var agent = FakeMiaAgent.Start();
        agent.Answer = Convert.FromHexString(answerHex);

        var ex = await Assert.ThrowsAsync<MachineIdentityException>(() =>
            Provider(agent.SocketPath).ProveAsync(new MachineIdentityRequest { Audience = Audience }));

        Assert.Equal(reason, ex.Reason);
        Assert.Contains(remedy, ex.Message);
    }

    /// <summary>
    /// The production failure: an empty allowlist denies every caller (fail closed), and the agent
    /// refuses to register a container process (the fake's default answer, file_not_eligible).
    /// </summary>
    [Fact]
    public async Task ANotAllowlistedProcessIsToldHowToRegisterAndDiagnose()
    {
        await using var agent = FakeMiaAgent.Start();
        agent.Answer = Convert.FromHexString(
            "a1654572726f72a264636f6465717065726d697373696f6e5f64656e6965646b72657472795f6166746572f6");

        var ex = await Assert.ThrowsAsync<MachineIdentityException>(() =>
            Provider(agent.SocketPath).ProveAsync(new MachineIdentityRequest { Audience = Audience }));

        Assert.IsAssignableFrom<SecretVaultException>(ex);
        Assert.Contains("allowlist", ex.Message);
        Assert.Contains("mia allowlist-diagnose --exe", ex.Message);
        Assert.Contains("any-path scope", ex.Message);
        Assert.Contains(Environment.ProcessPath!, ex.Message);
    }

    // --- the agent is missing, unreachable or broken -------------------------------------------

    [Fact]
    public async Task NoSocketAtAllNamesThePathAndTheContainerMount()
    {
        var path = FakeMiaAgent.NewSocketPath();

        var ex = await Assert.ThrowsAsync<MachineIdentityException>(() =>
            Provider(path).ProveAsync(new MachineIdentityRequest { Audience = Audience }));

        Assert.Equal(MachineIdentityFailure.AgentUnavailable, ex.Reason);
        Assert.Contains(path, ex.Message);
        Assert.Contains("MIA_MODE=host", ex.Message);
        Assert.Contains(FerroGateMachineIdentityProvider.HelperSocketVariable, ex.Message);
    }

    [Fact]
    public async Task ASocketNobodyListensOnSaysTheAgentStopped()
    {
        var path = FakeMiaAgent.NewSocketPath();

        // Bound and never listening, which is what a stopped agent leaves behind. Kept open for the
        // test: .NET unlinks the socket file when the socket that bound it is disposed.
        using var bound = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        bound.Bind(new UnixDomainSocketEndPoint(path));

        var ex = await Assert.ThrowsAsync<MachineIdentityException>(() =>
            Provider(path).ProveAsync(new MachineIdentityRequest { Audience = Audience }));

        Assert.Equal(MachineIdentityFailure.AgentUnavailable, ex.Reason);
        Assert.True(ex.Message.Contains("no agent is listening"), ex.Message);
    }

    /// <summary>The socket is 0660 and group-owned: a process outside the group gets EACCES.</summary>
    [Fact]
    public async Task ASocketThisProcessMayNotOpenNamesTheGroupRemedy()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() || Environment.UserName == "root",
            "root ignores file modes, so the kernel would not refuse the connect");

        await using var agent = FakeMiaAgent.Start();
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(agent.SocketPath, UnixFileMode.None);

        var ex = await Assert.ThrowsAsync<MachineIdentityException>(() =>
            Provider(agent.SocketPath).ProveAsync(new MachineIdentityRequest { Audience = Audience }));

        Assert.Equal(MachineIdentityFailure.AccessDenied, ex.Reason);
        Assert.Contains("usermod -aG ferrogate-clients", ex.Message);
        Assert.Contains("ls -ln", ex.Message);
        Assert.Empty(agent.Requests);
    }

    [Theory]
    [InlineData(SocketError.AccessDenied, MachineIdentityFailure.AccessDenied)]
    [InlineData(SocketError.ConnectionRefused, MachineIdentityFailure.AgentUnavailable)]
    [InlineData(SocketError.AddressNotAvailable, MachineIdentityFailure.AgentUnavailable)]
    [InlineData(SocketError.TimedOut, MachineIdentityFailure.AgentUnavailable)]
    public void EachConnectErrorMapsToItsReason(SocketError error, MachineIdentityFailure reason)
    {
        var ex = Provider("/run/ferrogate/mia.sock").ConnectFailure(new SocketException((int)error));

        Assert.Equal(reason, ex.Reason);
        Assert.Contains("/run/ferrogate/mia.sock", ex.Message);
    }

    [Fact]
    public async Task AnAgentThatHangsUpWithoutAnsweringIsAProtocolError()
    {
        await using var agent = FakeMiaAgent.Start();
        agent.Mode = FakeMiaAgent.Behaviour.CloseWithoutAnswer;

        var ex = await Assert.ThrowsAsync<MachineIdentityException>(() =>
            Provider(agent.SocketPath).ProveAsync(new MachineIdentityRequest { Audience = Audience }));

        Assert.Equal(MachineIdentityFailure.ProtocolError, ex.Reason);
        Assert.Contains("closed the connection without answering", ex.Message);
    }

    [Fact]
    public async Task AnAgentThatNeverAnswersTimesOut()
    {
        await using var agent = FakeMiaAgent.Start();
        agent.Mode = FakeMiaAgent.Behaviour.NeverAnswer;

        var ex = await Assert.ThrowsAsync<MachineIdentityException>(() =>
            Provider(agent.SocketPath, TimeSpan.FromMilliseconds(300))
                .ProveAsync(new MachineIdentityRequest { Audience = Audience }));

        Assert.Equal(MachineIdentityFailure.ProtocolError, ex.Reason);
        Assert.Contains("did not answer", ex.Message);
    }

    [Fact]
    public async Task TheCallersCancellationIsACancellationNotAFailure()
    {
        await using var agent = FakeMiaAgent.Start();
        agent.Mode = FakeMiaAgent.Behaviour.NeverAnswer;
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Provider(agent.SocketPath).ProveAsync(new MachineIdentityRequest { Audience = Audience }, cts.Token));
    }

    [Theory]
    [InlineData("ff")]               // not CBOR
    [InlineData("a1644e6f7065a0")]   // an answer kind that does not exist
    public async Task AnUnreadableAnswerIsAProtocolError(string answerHex)
    {
        await using var agent = FakeMiaAgent.Start();
        agent.Answer = Convert.FromHexString(answerHex);

        var ex = await Assert.ThrowsAsync<MachineIdentityException>(() =>
            Provider(agent.SocketPath).ProveAsync(new MachineIdentityRequest { Audience = Audience }));

        Assert.Equal(MachineIdentityFailure.ProtocolError, ex.Reason);
    }

    [Fact]
    public async Task AnOversizedAnswerIsRefusedBeforeItIsRead()
    {
        await using var agent = FakeMiaAgent.Start();
        agent.RawFrame = [0x7f, 0xff, 0xff, 0xff];

        var ex = await Assert.ThrowsAsync<MachineIdentityException>(() =>
            Provider(agent.SocketPath).ProveAsync(new MachineIdentityRequest { Audience = Audience }));

        Assert.Equal(MachineIdentityFailure.ProtocolError, ex.Reason);
        Assert.Contains("limit", ex.Message);
    }

    // --- the request is refused before anything is sent ---------------------------------------

    [Theory]
    [InlineData("", null, "POST")]
    [InlineData("   ", null, "POST")]
    [InlineData("https://vault\n.example", null, "POST")]
    [InlineData(Audience, "", "POST")]
    [InlineData(Audience, null, "post")]
    [InlineData(Audience, null, "")]
    public async Task AnUnusableRequestIsRefusedWithoutDialingTheAgent(string audience, string? target, string method)
    {
        await using var agent = FakeMiaAgent.Start();

        var ex = await Assert.ThrowsAsync<MachineIdentityException>(() =>
            Provider(agent.SocketPath).ProveAsync(new MachineIdentityRequest
            {
                Audience = audience, HttpTarget = target, HttpMethod = method
            }));

        Assert.Equal(MachineIdentityFailure.InvalidRequest, ex.Reason);
        Assert.Empty(agent.Requests);
    }

    [Fact]
    public async Task AnAudienceOverTheAgentsLimitIsRefused()
    {
        await using var agent = FakeMiaAgent.Start();

        var ex = await Assert.ThrowsAsync<MachineIdentityException>(() =>
            Provider(agent.SocketPath).ProveAsync(new MachineIdentityRequest
            {
                Audience = "https://" + new string('a', MiaHelperProtocol.MaxTokenFieldBytes)
            }));

        Assert.Equal(MachineIdentityFailure.InvalidRequest, ex.Reason);
    }

    // --- where the agent is ----------------------------------------------------------------------

    [Fact]
    public void TheEntrypointsVariableWinsAndTheWellKnownPathIsTheFallback()
    {
        Assert.Equal("/run/ferrogate-host/mia.sock", FerroGateMachineIdentityProvider.ResolveSocketPath(
            name => name == FerroGateMachineIdentityProvider.HelperSocketVariable ? " /run/ferrogate-host/mia.sock " : null));

        var fallback = FerroGateMachineIdentityProvider.ResolveSocketPath(_ => "  ");
        Assert.EndsWith("mia.sock", fallback);
        Assert.StartsWith("/", fallback);
    }

    private sealed class CollectingSink(List<LogEvent> events) : ILogEventSink
    {
        public void Emit(LogEvent logEvent) => events.Add(logEvent);
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
