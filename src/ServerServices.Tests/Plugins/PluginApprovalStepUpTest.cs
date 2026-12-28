using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.EntityFrameworkCore;
using Model.Exceptions;
using Model.Plugins;
using NSubstitute;
using Serilog;
using ServerServices.Auth;
using ServerServices.Plugins.Approval;
using ServerServices.Plugins.Manifest;
using ServerServices.Security;
using ServerServices.Tests.SecurityKeys;
using Xunit;

namespace ServerServices.Tests.Plugins;

/// <summary>
/// T620 (S79 D2.4, Q3; NR-2026-047): approving a plugin, or an upgrade that asks for more, needs a fresh assertion from the
/// deciding administrator's own security key, made for that decision and usable once. The real approval, step-up and
/// WebAuthn services run over one store, with a <see cref="SoftwareAuthenticator"/> as the key: a physical key is not
/// observed here.
/// </summary>
[TestSubject(typeof(SecurityKeyStepUpService))]
public class PluginApprovalStepUpTest : SecurityKeyTestBase
{
    private const string Nav = """{ "id": "ui.navigation", "required": true, "parameters": { "items": ["board"] } }""";
    private const string Win = """{ "id": "ui.windows", "required": true, "parameters": { "windows": ["board"] } }""";
    private const string Risks = """{ "id": "data.risks.read", "required": false, "parameters": { "fieldSet": "detail", "maxRows": 200 } }""";
    private const string Hosts = """{ "id": "data.hosts.read", "required": false, "parameters": { "fieldSet": "summary", "maxRows": 50 } }""";

    private const string AdaSession = "ada-session";

    private static readonly PluginApprovalActor AdaActor = new(Ada, "ada", AdaSession, Address);
    private static readonly PluginApprovalActor KimActor = new(Kim, "kim", "kim-session", Address);

    private readonly ILogger _log = new LoggerConfiguration().CreateLogger();
    private readonly SecurityKeyStepUpStore _store = new();
    private readonly PluginApprovalService _approvals;

    public PluginApprovalStepUpTest() => _approvals = Service(StepUp());

    private SecurityKeyStepUpService StepUp(ISecurityKeyEventWriter? events = null) =>
        new(_store, WebAuthn(), events ?? Events, Clock, _log);

    private PluginApprovalService Service(ISecurityKeyStepUpService? stepUp) => new(_log, Dal, stepUp);

    private static PluginPackageCandidate Candidate(string version = "1.0.0", string id = "example.board",
        params string[] capabilities)
    {
        var json = $$"""
            { "schema": 1, "id": "{{id}}", "name": "ExampleBoardPlugin", "version": "{{version}}",
              "publisher": "Supplier A", "provides": ["uiExtension"],
              "capabilities": [ {{string.Join(", ", capabilities.Length == 0 ? [Nav, Win, Risks] : capabilities)}} ],
              "ui": {
                "navigation": [ { "id": "board", "label": { "text": "Board" }, "icon": "ViewDashboard", "window": "board" } ],
                "windows": [
                  { "id": "board", "title": { "text": "Board" }, "size": "standard", "presentation": "auxiliary",
                    "components": [ { "id": "intro", "kind": "text", "text": { "text": "Board." } } ] } ] } }
            """;
        var read = PluginManifestReader.Parse(Encoding.UTF8.GetBytes(json));
        Assert.True(read.Status == PluginManifestStatus.Valid, read.Error);
        return new PluginPackageCandidate(read.Manifest!, read.ManifestJson!, read.ManifestSha256!,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))), true, "AB12", "ExampleBoardPlugin_" + version);
    }

    private async Task<PluginApprovalRequestView> PendingAsync(PluginPackageCandidate? candidate = null) =>
        (await _approvals.RegisterAsync(candidate ?? Candidate(), AdaActor)).Request;

    /// <summary>Grants every open question as requested, except those in <paramref name="deny"/>.</summary>
    private static PluginApprovalDecision Decision(PluginApprovalRequestView request, params string[] deny) => new()
    {
        ManifestSha256 = request.ManifestSha256,
        Decisions = request.Capabilities.Where(c => c.NeedsDecision)
            .Select(c => new PluginCapabilityDecisionInput { Capability = c.Capability, Grant = !deny.Contains(c.Capability) })
            .ToList()
    };

    /// <summary>Asks for the challenge of <paramref name="decision"/> and answers it with <paramref name="key"/>.</summary>
    private async Task<PluginApprovalProof> ProveAsync(PluginApprovalRequestView request, PluginApprovalDecision decision,
        SoftwareAuthenticator key, PluginApprovalActor? actor = null)
    {
        actor ??= AdaActor;
        var challenge = await _approvals.BeginDecisionProofAsync(request.InstallationId, decision, actor);
        Assert.True(challenge.Required);
        return new PluginApprovalProof
        {
            Id = challenge.ProofId!, Assertion = key.Assert(challenge.OptionsJson!, actor.UserId!.Value)
        };
    }

    private async Task RefusedAsync(string code, Func<Task> call)
    {
        var refused = await Assert.ThrowsAsync<PluginApprovalRefusedException>(call);
        Assert.Equal(code, refused.Code);
        Assert.True(refused.IsStepUp);
        Assert.False(refused.IsConflict);
    }

    private PluginInstallation Installation(int id)
    {
        using var db = OpenContext();
        return db.PluginInstallations.Include(i => i.Grants).AsNoTracking().Single(i => i.Id == id);
    }

    /// <summary>Nothing of a refused decision is left: state, grants, decider and history are as the upload left them.</summary>
    private async Task StillPendingAsync(PluginApprovalRequestView request)
    {
        var installation = Installation(request.InstallationId);
        Assert.Equal(PluginInstallationState.PendingApproval, installation.State);
        Assert.Null(installation.DecidedById);
        Assert.All(installation.Grants, g => Assert.NotEqual(PluginCapabilityDecision.Granted, g.Decision));

        using var db = OpenContext();
        Assert.DoesNotContain(db.PluginGrantEvents.AsNoTracking().Where(e => e.PluginInstallationId == request.InstallationId),
            e => e.Event is PluginGrantEventKind.Granted or PluginGrantEventKind.CarriedOver);
        Assert.NotEqual(request.InstallationId, (await _approvals.GetActiveBindingAsync(request.PluginKey))?.InstallationId);
    }

    /// <summary>[R] NR-2026-047: a signed-in administrator session alone used to approve a plugin. It does not any more.</summary>
    [Fact]
    public async Task ASessionWithoutAProofCannotApprove()
    {
        await EnrolAsync(Ada);
        var request = await PendingAsync();

        await RefusedAsync(PluginApprovalRefusedException.SecurityKeyProofRequired,
            () => _approvals.DecideAsync(request.InstallationId, Decision(request), AdaActor));

        await StillPendingAsync(request);
    }

    [Fact]
    public async Task AFreshAssertionOfTheirOwnKeyApprovesAndIsRecorded()
    {
        var (key, rowId) = await EnrolAsync(Ada);
        var request = await PendingAsync();
        var decision = Decision(request, deny: "data.risks.read");
        ClearEvents();

        decision.Proof = await ProveAsync(request, decision, key);
        var outcome = await _approvals.DecideAsync(request.InstallationId, decision, AdaActor);

        Assert.Equal(PluginInstallationState.PartiallyApproved, outcome.Result.State);
        Assert.Equal(Ada, Installation(request.InstallationId).DecidedById);
        var row = Assert.Single(EventsOf());
        Assert.Equal((SecurityKeyEventType.StepUpAccepted, (int?)Ada, (int?)Ada, "ada", (int?)rowId, Address),
            (row.EventType, row.UserId, row.ActorUserId, row.Actor, row.CredentialId, row.ClientAddress));
        Assert.Equal($"plugin installation {request.InstallationId}", row.Detail);
    }

    /// <summary>
    /// Q3, read strictly: "refused otherwise" covers an administrator with no key. Asking for the challenge says so before
    /// anything is decided; a pending, unconfirmed key is no key.
    /// </summary>
    [Fact]
    public async Task AnAdministratorWithNoConfirmedKeyCannotApprove()
    {
        var pendingKey = await WebAuthn().BeginRegistrationAsync(Ada, new SecurityKeyActor(Ada, "ada"), "unconfirmed");
        Assert.True((await WebAuthn().CompleteRegistrationAsync(pendingKey.CeremonyId,
            new SoftwareAuthenticator().Register(pendingKey.OptionsJson))).Success);
        var request = await PendingAsync();
        var decision = Decision(request);

        await RefusedAsync(PluginApprovalRefusedException.SecurityKeyRequired,
            () => _approvals.BeginDecisionProofAsync(request.InstallationId, decision, AdaActor));
        await RefusedAsync(PluginApprovalRefusedException.SecurityKeyRequired,
            () => _approvals.DecideAsync(request.InstallationId, decision, AdaActor));

        await StillPendingAsync(request);
    }

    [Fact]
    public async Task AStaleProofIsRefused()
    {
        var (key, _) = await EnrolAsync(Ada);
        var request = await PendingAsync();
        var decision = Decision(request);
        decision.Proof = await ProveAsync(request, decision, key);

        Clock.Advance(SecurityKeyStepUpService.Lifetime);

        await RefusedAsync(PluginApprovalRefusedException.SecurityKeyProofRefused,
            () => _approvals.DecideAsync(request.InstallationId, decision, AdaActor));
        await StillPendingAsync(request);
        Assert.Equal($"plugin installation {request.InstallationId}: expired", EventsOf().Last().Detail);
        Assert.Equal(TimeSpan.FromMinutes(5), SecurityKeyStepUpService.Lifetime);
    }

    /// <summary>
    /// The same request a second time, when it would be valid again: the plugin was revoked and uploaded once more, so only
    /// the proof being spent stands between a captured request and a new approval.
    /// </summary>
    [Fact]
    public async Task AReplayedProofIsRefused()
    {
        var (key, _) = await EnrolAsync(Ada);
        var request = await PendingAsync();
        var decision = Decision(request);
        decision.Proof = await ProveAsync(request, decision, key);
        await _approvals.DecideAsync(request.InstallationId, decision, AdaActor);
        await _approvals.RevokeAsync(request.InstallationId, PluginRevokeRequest.All, AdaActor);
        var again = await PendingAsync();
        Assert.Equal((request.InstallationId, PluginInstallationState.PendingApproval), (again.InstallationId, again.State));

        await RefusedAsync(PluginApprovalRefusedException.SecurityKeyProofRefused,
            () => _approvals.DecideAsync(request.InstallationId, decision, AdaActor));

        Assert.Equal(PluginInstallationState.PendingApproval, Installation(request.InstallationId).State);
        Assert.EndsWith("unknown or already used", EventsOf().Last().Detail);
    }

    /// <summary>Presented twice at the same moment, a proof is accepted once.</summary>
    [Fact]
    public async Task TwoPresentationsAtOnceAreAcceptedOnce()
    {
        var (key, _) = await EnrolAsync(Ada);
        var party = new StepUpParty(Ada, "ada", AdaSession, Address);
        var action = new StepUpAction("plugin installation 1", "fingerprint");
        var challenge = (await StepUp().BeginAsync(party, action))!;
        var assertion = key.Assert(challenge.OptionsJson, Ada);

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
            StepUp().RedeemAsync(party, action, challenge.ProofId, assertion))));

        Assert.Single(outcomes, StepUpOutcome.Accepted);
        Assert.Equal(7, outcomes.Count(o => o == StepUpOutcome.Refused));
    }

    /// <summary>Another administrator's proof decides nothing for this one, whichever key answered it, and is spent.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnotherAdministratorsProofIsRefused(bool answeredByItsOwner)
    {
        var (adaKey, _) = await EnrolAsync(Ada);
        var (kimKey, _) = await EnrolAsync(Kim);
        var request = await PendingAsync();
        var decision = Decision(request);
        var challenge = await _approvals.BeginDecisionProofAsync(request.InstallationId, decision, AdaActor);
        decision.Proof = new PluginApprovalProof
        {
            Id = challenge.ProofId!,
            Assertion = answeredByItsOwner ? adaKey.Assert(challenge.OptionsJson!, Ada) : kimKey.Assert(challenge.OptionsJson!, Kim)
        };

        await RefusedAsync(PluginApprovalRefusedException.SecurityKeyProofRefused,
            () => _approvals.DecideAsync(request.InstallationId, decision, KimActor));
        await RefusedAsync(PluginApprovalRefusedException.SecurityKeyProofRefused,
            () => _approvals.DecideAsync(request.InstallationId, decision, AdaActor));

        await StillPendingAsync(request);
        Assert.Contains(EventsOf(Kim), e => e.EventType == SecurityKeyEventType.StepUpRefused
                                            && e.Detail!.EndsWith("issued to another account"));
    }

    /// <summary>Another administrator's key does not answer this one's challenge.</summary>
    [Fact]
    public async Task AnotherAdministratorsKeyIsRefused()
    {
        await EnrolAsync(Ada);
        var (kimKey, _) = await EnrolAsync(Kim);
        var request = await PendingAsync();
        var decision = Decision(request);
        var challenge = await _approvals.BeginDecisionProofAsync(request.InstallationId, decision, AdaActor);
        decision.Proof = new PluginApprovalProof { Id = challenge.ProofId!, Assertion = kimKey.Assert(challenge.OptionsJson!, Kim) };

        await RefusedAsync(PluginApprovalRefusedException.SecurityKeyProofRefused,
            () => _approvals.DecideAsync(request.InstallationId, decision, AdaActor));
        await StillPendingAsync(request);
    }

    /// <summary>A proof stays in the session that asked for it, and one from a session with an id is no proof without one.</summary>
    [Theory]
    [InlineData("another-session")]
    [InlineData(null)]
    public async Task AProofFromAnotherSessionIsRefused(string? session)
    {
        var (key, _) = await EnrolAsync(Ada);
        var request = await PendingAsync();
        var decision = Decision(request);
        decision.Proof = await ProveAsync(request, decision, key);

        await RefusedAsync(PluginApprovalRefusedException.SecurityKeyProofRefused,
            () => _approvals.DecideAsync(request.InstallationId, decision, AdaActor with { SessionJti = session }));
        await StillPendingAsync(request);
    }

    public static TheoryData<string, Action<PluginApprovalDecision>> OtherDecisions => new()
    {
        { "grants a capability that was denied", d => d.Decisions.Single(i => i.Capability == "data.risks.read").Grant = true },
        { "grants more rows", d => d.Decisions.Single(i => i.Capability == "data.hosts.read").Parameters!.MaxRows = 50 },
        { "drops the entity restriction", d => d.Decisions.Single(i => i.Capability == "data.hosts.read").Parameters!.EntityIds = null },
        { "switches the plugin on", d => d.EnableNow = true },
        { "acknowledges an unsigned package", d => d.AcknowledgeUnsigned = true },
        { "acknowledges the high-risk pair", d => d.AcknowledgeHighRisk = true }
    };

    /// <summary>The key answered for one decision; the request that arrives says another. Every field that matters is bound.</summary>
    [Theory]
    [MemberData(nameof(OtherDecisions), DisableDiscoveryEnumeration = true)]
    public async Task AProofForAnotherDecisionIsRefused(string change, Action<PluginApprovalDecision> alter)
    {
        var (key, _) = await EnrolAsync(Ada);
        var request = await PendingAsync(Candidate(capabilities: [Nav, Win, Risks, Hosts]));
        var decision = Decision(request, deny: "data.risks.read");
        decision.Decisions.Single(d => d.Capability == "data.hosts.read").Parameters =
            new PluginCapabilityParameters { FieldSet = "summary", MaxRows = 10, EntityIds = [7] };
        decision.Proof = await ProveAsync(request, decision, key);

        alter(decision);

        await RefusedAsync(PluginApprovalRefusedException.SecurityKeyProofRefused,
            () => _approvals.DecideAsync(request.InstallationId, decision, AdaActor));
        await StillPendingAsync(request);
        Assert.True(EventsOf().Last().Detail!.EndsWith("issued for another decision"), change);
    }

    /// <summary>A proof made for one plugin's approval does not approve another plugin.</summary>
    [Fact]
    public async Task AProofForAnotherInstallationIsRefused()
    {
        var (key, _) = await EnrolAsync(Ada);
        var shown = await PendingAsync();
        var other = await PendingAsync(Candidate(id: "example.other"));
        var proof = await ProveAsync(shown, Decision(shown), key);
        var decision = Decision(other);
        decision.Proof = proof;

        await RefusedAsync(PluginApprovalRefusedException.SecurityKeyProofRefused,
            () => _approvals.DecideAsync(other.InstallationId, decision, AdaActor));
        await StillPendingAsync(other);
    }

    /// <summary>The order the desktop sends the decisions in is not part of what is decided.</summary>
    [Fact]
    public async Task TheSameDecisionInAnotherOrderIsTheSameDecision()
    {
        var (key, _) = await EnrolAsync(Ada);
        var request = await PendingAsync();
        var decision = Decision(request);
        decision.Proof = await ProveAsync(request, decision, key);
        decision.Decisions.Reverse();

        Assert.Equal(PluginInstallationState.Approved,
            (await _approvals.DecideAsync(request.InstallationId, decision, AdaActor)).Result.State);
    }

    public enum BadAnswer { NotJson, Empty, UnknownKey, NoUserVerification, RevokedMeanwhile }

    /// <summary>What the S60 ceremony refuses, this refuses, and with one code: the answer does not say which it was.</summary>
    [Theory]
    [InlineData(BadAnswer.NotJson)]
    [InlineData(BadAnswer.Empty)]
    [InlineData(BadAnswer.UnknownKey)]
    [InlineData(BadAnswer.NoUserVerification)]
    [InlineData(BadAnswer.RevokedMeanwhile)]
    public async Task AnAnswerTheCeremonyRefusesIsRefused(BadAnswer bad)
    {
        var (key, rowId) = await EnrolAsync(Ada);
        var request = await PendingAsync();
        var decision = Decision(request);
        var challenge = await _approvals.BeginDecisionProofAsync(request.InstallationId, decision, AdaActor);
        var options = challenge.OptionsJson!;
        decision.Proof = new PluginApprovalProof
        {
            Id = challenge.ProofId!,
            Assertion = bad switch
            {
                BadAnswer.NotJson => "not json",
                BadAnswer.Empty => string.Empty,
                BadAnswer.UnknownKey => new SoftwareAuthenticator().Assert(options, Ada),
                BadAnswer.NoUserVerification => key.Assert(options, Ada, userVerified: false),
                _ => key.Assert(options, Ada)
            }
        };
        if (bad == BadAnswer.RevokedMeanwhile)
        {
            await using var db = OpenContext();
            db.WebAuthnCredentials.Single(c => c.Id == rowId).RevokedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await RefusedAsync(PluginApprovalRefusedException.SecurityKeyProofRefused,
            () => _approvals.DecideAsync(request.InstallationId, decision, AdaActor));
        await StillPendingAsync(request);
        Assert.Equal(SecurityKeyEventType.StepUpRefused, EventsOf().Last().EventType);
    }

    /// <summary>
    /// Everything that only narrows works for an administrator with no key at all, so a missing key never keeps a plugin
    /// running: rejecting, denying a required capability, revoking one capability and revoking the plugin.
    /// </summary>
    [Fact]
    public async Task NarrowingAndRevokingNeedNoKey()
    {
        var (adaKey, _) = await EnrolAsync(Ada);

        var rejected = await PendingAsync();
        Assert.Equal(PluginInstallationState.Rejected,
            (await _approvals.RejectAsync(rejected.InstallationId, KimActor)).Result.State);

        var denied = await PendingAsync(Candidate("1.1.0"));
        var denial = Decision(denied, deny: "ui.windows");
        Assert.False((await _approvals.BeginDecisionProofAsync(denied.InstallationId, denial, KimActor)).Required);
        Assert.Equal(PluginInstallationState.Rejected,
            (await _approvals.DecideAsync(denied.InstallationId, denial, KimActor)).Result.State);

        var active = await PendingAsync(Candidate("1.2.0"));
        var approval = Decision(active);
        approval.Proof = await ProveAsync(active, approval, adaKey);
        await _approvals.DecideAsync(active.InstallationId, approval, AdaActor);
        ClearEvents();

        Assert.Equal(PluginInstallationState.PartiallyApproved,
            (await _approvals.RevokeAsync(active.InstallationId, "data.risks.read", KimActor)).Result.State);
        Assert.Equal(PluginInstallationState.Revoked,
            (await _approvals.RevokeAsync(active.InstallationId, PluginRevokeRequest.All, KimActor)).Result.State);
        Assert.Empty(EventsOf());
    }

    /// <summary>An upgrade that asks for more is a widening: refused without a proof, and the old version keeps its grants.</summary>
    [Fact]
    public async Task WideningThroughAnUpgradeNeedsAProof()
    {
        var (key, _) = await EnrolAsync(Ada);
        var first = await PendingAsync();
        var approval = Decision(first);
        approval.Proof = await ProveAsync(first, approval, key);
        await _approvals.DecideAsync(first.InstallationId, approval, AdaActor);

        var upgrade = await PendingAsync(Candidate("1.1.0", capabilities: [Nav, Win, Risks, Hosts]));
        var wider = Decision(upgrade);
        Assert.Equal("data.hosts.read", Assert.Single(wider.Decisions).Capability);

        await RefusedAsync(PluginApprovalRefusedException.SecurityKeyProofRequired,
            () => _approvals.DecideAsync(upgrade.InstallationId, wider, AdaActor));
        Assert.Equal(first.InstallationId, (await _approvals.GetActiveBindingAsync("example.board"))!.InstallationId);
        Assert.DoesNotContain("data.hosts.read", (await _approvals.GetGrantsInForceAsync(first.InstallationId))!.Keys);

        wider.Proof = await ProveAsync(upgrade, wider, key);
        await _approvals.DecideAsync(upgrade.InstallationId, wider, AdaActor);
        Assert.Contains("data.hosts.read", (await _approvals.GetGrantsInForceAsync(upgrade.InstallationId))!.Keys);
    }

    /// <summary>
    /// A package that asks for nothing still puts its code into the API process, so approving it takes the key too — and is
    /// recorded, with no capability named. Signed by a trusted publisher, it used to fail for want of any event to write.
    /// </summary>
    [Fact]
    public async Task APackageThatAsksForNoCapabilityNeedsAProof()
    {
        var (key, _) = await EnrolAsync(Ada);
        var read = PluginManifestReader.Parse(Encoding.UTF8.GetBytes("""
            { "schema": 1, "id": "example.bare", "name": "ExampleBarePlugin", "version": "1.0.0", "publisher": "Supplier A",
              "provides": ["uiExtension"], "capabilities": [] }
            """));
        Assert.True(read.Status == PluginManifestStatus.Valid, read.Error);
        var request = await PendingAsync(new PluginPackageCandidate(read.Manifest!, read.ManifestJson!, read.ManifestSha256!,
            new string('B', 64), true, "AB12", "ExampleBarePlugin_1.0.0"));
        var decision = Decision(request);

        await RefusedAsync(PluginApprovalRefusedException.SecurityKeyProofRequired,
            () => _approvals.DecideAsync(request.InstallationId, decision, AdaActor));
        await StillPendingAsync(request);

        decision.Proof = await ProveAsync(request, decision, key);
        Assert.Equal(PluginInstallationState.Approved,
            (await _approvals.DecideAsync(request.InstallationId, decision, AdaActor)).Result.State);
        var approval = (await _approvals.GetHistoryAsync("example.bare", 1, 10)).Items[0];
        Assert.Equal((PluginGrantEventKind.Granted, null, "ada"), (approval.Event, approval.Capability, approval.Actor));
    }

    /// <summary>A challenge is only issued for a decision the server would accept, so no key is touched for nothing.</summary>
    [Fact]
    public async Task ADecisionThatWouldBeRefusedGetsNoChallenge()
    {
        await EnrolAsync(Ada);
        var request = await PendingAsync();
        var decision = Decision(request);
        decision.ManifestSha256 = new string('0', 64);

        var refused = await Assert.ThrowsAsync<PluginApprovalRefusedException>(
            () => _approvals.BeginDecisionProofAsync(request.InstallationId, decision, AdaActor));

        Assert.Equal(PluginApprovalRefusedException.ManifestDigestMismatch, refused.Code);
        Assert.Empty(_store.Proofs);
    }

    /// <summary>An administrator has one live proof: asking again replaces the earlier one, so the store stays small.</summary>
    [Fact]
    public async Task ANewChallengeReplacesTheEarlierOne()
    {
        var (key, _) = await EnrolAsync(Ada);
        var request = await PendingAsync();
        var decision = Decision(request);
        var earlier = await ProveAsync(request, decision, key);
        var later = await ProveAsync(request, decision, key);
        Assert.Single(_store.Proofs);

        decision.Proof = earlier;
        await RefusedAsync(PluginApprovalRefusedException.SecurityKeyProofRefused,
            () => _approvals.DecideAsync(request.InstallationId, decision, AdaActor));

        decision.Proof = later;
        Assert.Equal(PluginInstallationState.Approved,
            (await _approvals.DecideAsync(request.InstallationId, decision, AdaActor)).Result.State);
    }

    /// <summary>The job host and the console build the approval service without the step: they approve nothing.</summary>
    [Fact]
    public async Task AHostThatCannotAskForAKeyApprovesNothing()
    {
        var (key, _) = await EnrolAsync(Ada);
        var request = await PendingAsync();
        var decision = Decision(request);
        decision.Proof = await ProveAsync(request, decision, key);

        await RefusedAsync(PluginApprovalRefusedException.SecurityKeyProofRequired,
            () => Service(null).DecideAsync(request.InstallationId, decision, AdaActor));
        await StillPendingAsync(request);
    }

    /// <summary>Nothing without a person approves, not even through the host that can ask for a key.</summary>
    [Fact]
    public async Task TheSystemActorApprovesNothing()
    {
        var request = await PendingAsync();

        await RefusedAsync(PluginApprovalRefusedException.SecurityKeyProofRequired,
            () => _approvals.DecideAsync(request.InstallationId, Decision(request), PluginApprovalActor.System));
        await StillPendingAsync(request);
    }

    /// <summary>An accepted proof that cannot be recorded authorises nothing.</summary>
    [Fact]
    public async Task AProofThatCannotBeRecordedApprovesNothing()
    {
        var (key, _) = await EnrolAsync(Ada);
        var request = await PendingAsync();
        var decision = Decision(request);
        decision.Proof = await ProveAsync(request, decision, key);
        var events = Substitute.For<ISecurityKeyEventWriter>();
        events.WriteAsync(default, default, default, default, default, default, Arg.Any<CancellationToken>())
            .ReturnsForAnyArgs(Task.FromException<SecurityKeyEvent>(new InvalidOperationException("no event row")));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Service(StepUp(events)).DecideAsync(request.InstallationId, decision, AdaActor));
        await StillPendingAsync(request);
    }
}
