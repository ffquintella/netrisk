using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DAL.Context;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Model.Exceptions;
using Model.Plugins;
using Serilog;
using ServerServices.Plugins.Approval;
using ServerServices.Plugins.Manifest;
using ServerServices.Services;
using ServerServices.Tests.Mock;
using Xunit;

namespace ServerServices.Tests.Plugins;

/// <summary>
/// T605 (S79 D2.1–D2.6): every guard of install-time approval and the transaction rule, against the real service on an
/// in-memory database. The load gate that consumes these decisions is <c>PluginInstallationLifecycleTest</c>'s, and the
/// security key an approval asks for is <c>PluginApprovalStepUpTest</c>'s (T620): here the key always answers.
/// </summary>
[TestSubject(typeof(PluginApprovalService))]
public class PluginApprovalServiceTest
{
    private const string Nav = """{ "id": "ui.navigation", "required": true, "parameters": { "items": ["board"] } }""";
    private const string Win = """{ "id": "ui.windows", "required": true, "parameters": { "windows": ["board", "detail"] } }""";
    private const string Risks = """{ "id": "data.risks.read", "required": false, "parameters": { "fieldSet": "detail", "maxRows": 200 } }""";
    private const string Out = """{ "id": "net.outbound", "required": false, "parameters": { "hosts": ["api.example.com"] } }""";

    private static readonly PluginApprovalActor Admin = new(5, "admin5");

    private readonly InMemoryDalService _dal = new(Guid.NewGuid().ToString());
    private readonly PluginApprovalService _service;

    public PluginApprovalServiceTest()
    {
        _service = new PluginApprovalService(new LoggerConfiguration().CreateLogger(), _dal, new AcceptingStepUp());
    }

    private static string Json(string version, params string[] capabilities) => $$"""
        { "schema": 1, "id": "example.board", "name": "ExampleBoardPlugin", "version": "{{version}}",
          "publisher": "Supplier A", "provides": ["uiExtension"],
          "capabilities": [ {{string.Join(", ", capabilities)}} ],
          "ui": {
            "navigation": [ { "id": "board", "label": { "text": "Board" }, "icon": "ViewDashboard", "window": "board" } ],
            "windows": [
              { "id": "board", "title": { "text": "Board" }, "size": "standard", "presentation": "auxiliary",
                "sources": [ { "id": "totals", "reads": ["risks"] } ],
                "components": [ { "id": "kpis", "kind": "metrics", "source": "totals" } ] },
              { "id": "detail", "title": { "text": "Detail" }, "size": "standard", "presentation": "auxiliary",
                "components": [ { "id": "intro", "kind": "text", "text": { "text": "Detail." } } ] } ] } }
        """;

    private static PluginPackageCandidate Candidate(string version, bool trusted = true, string? thumbprint = "AB12",
        params string[] capabilities)
    {
        var json = Json(version, capabilities.Length == 0 ? [Nav, Win, Risks, Out] : capabilities);
        var read = PluginManifestReader.Parse(Encoding.UTF8.GetBytes(json));
        Assert.True(read.Status == PluginManifestStatus.Valid, read.Error);
        var package = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(json + trusted + thumbprint)));
        return new PluginPackageCandidate(read.Manifest!, read.ManifestJson!, read.ManifestSha256!, package, trusted,
            trusted ? thumbprint : null, "ExampleBoardPlugin_" + version);
    }

    private static PluginCapabilityDecisionInput Grant(string capability, PluginCapabilityParameters? parameters = null) =>
        new() { Capability = capability, Grant = true, Parameters = parameters };

    private static PluginCapabilityDecisionInput Deny(string capability) => new() { Capability = capability, Grant = false };

    private static PluginApprovalDecision Decision(PluginApprovalRequestView request, params PluginCapabilityDecisionInput[] decisions) =>
        new() { ManifestSha256 = request.ManifestSha256, Decisions = decisions.ToList() };

    private static PluginApprovalDecision All(PluginApprovalRequestView request, bool highRisk = true) => new()
    {
        ManifestSha256 = request.ManifestSha256, AcknowledgeHighRisk = highRisk,
        Decisions = [Grant("ui.navigation"), Grant("ui.windows"), Grant("data.risks.read"), Grant("net.outbound")]
    };

    /// <summary>Registers and grants everything the package asks for, exactly as asked.</summary>
    private async Task<PluginApprovalRequestView> ApprovedAsync(PluginPackageCandidate candidate)
    {
        var request = (await _service.RegisterAsync(candidate, Admin)).Request;
        var decision = Decision(request, request.Capabilities.Select(c => Grant(c.Capability)).ToArray());
        decision.AcknowledgeHighRisk = true;
        await _service.DecideAsync(request.InstallationId, decision, Admin);
        return request;
    }

    private async Task<T> RefusedAsync<T>(Func<Task<T>> call, string code)
    {
        var refused = await Assert.ThrowsAsync<PluginApprovalRefusedException>(call);
        Assert.Equal(code, refused.Code);
        return default!;
    }

    private PluginInstallation Installation(int id)
    {
        using var db = _dal.GetContext();
        return db.PluginInstallations.Include(i => i.Grants).AsNoTracking().Single(i => i.Id == id);
    }

    private PluginGrantEvent[] Events(int installationId)
    {
        using var db = _dal.GetContext();
        return db.PluginGrantEvents.AsNoTracking().Where(e => e.PluginInstallationId == installationId).OrderBy(e => e.Id).ToArray();
    }

    [Fact]
    public async Task ARegisteredPackageIsPendingWithOnePendingGrantPerCapability()
    {
        var registration = await _service.RegisterAsync(Candidate("1.0.0"), Admin);

        Assert.False(registration.IsActive);
        var request = registration.Request;
        Assert.Equal(PluginInstallationState.PendingApproval, request.State);
        Assert.Equal(["ui.navigation", "ui.windows", "data.risks.read", "net.outbound"], request.Capabilities.Select(c => c.Capability));
        Assert.All(request.Capabilities, c => Assert.True(c.NeedsDecision && c.Delta == PluginCapabilityDelta.FirstReview));
        Assert.True(request.CanBeApproved);
        Assert.Equal("Supplier A", request.DeclaredPublisher);
        Assert.Equal(["risks"], request.Windows.Single(w => w.WindowId == "board").Reads);

        var installation = Installation(request.InstallationId);
        Assert.All(installation.Grants, g => Assert.Equal(PluginCapabilityDecision.Pending, g.Decision));
        Assert.True(installation.CallerSalt.Length >= 43);
        Assert.Equal(PluginGrantEventKind.Registered, Assert.Single(Events(request.InstallationId)).Event);
        Assert.Null(await _service.GetActiveBindingAsync("example.board"));
    }

    [Fact]
    public async Task RegisteringTheSamePackageTwiceIsIdempotent()
    {
        var first = await _service.RegisterAsync(Candidate("1.0.0"), Admin);
        var second = await _service.RegisterAsync(Candidate("1.0.0"), PluginApprovalActor.System);

        Assert.Equal(first.Request.InstallationId, second.Request.InstallationId);
        Assert.Single(Events(first.Request.InstallationId));
    }

    /// <summary>The load pass finding a revoked package on disk again must not turn the revocation into a new request.</summary>
    [Fact]
    public async Task TheLoadPassFindingARevokedPackageAgainChangesNothing()
    {
        var candidate = Candidate("1.0.0");
        var request = await ApprovedAsync(candidate);
        await _service.RevokeAsync(request.InstallationId, PluginRevokeRequest.All, Admin);
        var events = Events(request.InstallationId).Length;

        var again = await _service.RegisterAsync(candidate with { InstallDirectory = "Elsewhere" }, PluginApprovalActor.System);

        Assert.False(again.IsActive);
        var installation = Installation(request.InstallationId);
        Assert.Equal(PluginInstallationState.Revoked, installation.State);
        Assert.Equal("ExampleBoardPlugin_1.0.0", installation.InstallDirectory);
        Assert.Equal(events, Events(request.InstallationId).Length);
    }

    [Fact]
    public async Task AnAdministratorUploadingARevokedPackageAgainAsksForANewReview()
    {
        var candidate = Candidate("1.0.0");
        var request = await ApprovedAsync(candidate);
        await _service.RevokeAsync(request.InstallationId, PluginRevokeRequest.All, Admin);

        var again = await _service.RegisterAsync(candidate with { InstallDirectory = "ExampleBoardPlugin_again" }, Admin);

        Assert.Equal(request.InstallationId, again.Request.InstallationId);
        var installation = Installation(request.InstallationId);
        Assert.Equal(PluginInstallationState.PendingApproval, installation.State);
        Assert.Equal("ExampleBoardPlugin_again", installation.InstallDirectory);
        Assert.All(installation.Grants, g => Assert.Equal(PluginCapabilityDecision.Pending, g.Decision));
        Assert.Equal(PluginGrantEventKind.Registered, Events(request.InstallationId).Last().Event);
    }

    [Fact]
    public async Task GrantingEverythingAsRequestedApprovesAndBindsThePackage()
    {
        var candidate = Candidate("1.0.0");
        var request = (await _service.RegisterAsync(candidate, Admin)).Request;

        var outcome = await _service.DecideAsync(request.InstallationId, All(request), Admin);

        Assert.Equal(PluginInstallationState.Approved, outcome.Result.State);
        Assert.Empty(outcome.DirectoriesToRemove);
        var binding = await _service.GetActiveBindingAsync("example.board");
        Assert.Equal(candidate.PackageSha256, binding!.PackageSha256);
        Assert.Equal("AB12", binding.SignatureThumbprint);
        var events = Events(request.InstallationId).Select(e => e.Event).ToList();
        Assert.Equal(4, events.Count(e => e == PluginGrantEventKind.Granted));
        Assert.Contains(PluginGrantEventKind.HighRiskAcknowledged, events);
        Assert.All(Events(request.InstallationId).Skip(1), e => Assert.Equal(5, e.ActorId));
    }

    [Fact]
    public async Task ANarrowedOrDeniedOptionalCapabilityIsPartiallyApproved()
    {
        var request = (await _service.RegisterAsync(Candidate("1.0.0"), Admin)).Request;

        var outcome = await _service.DecideAsync(request.InstallationId, Decision(request, Grant("ui.navigation"),
            Grant("ui.windows", new PluginCapabilityParameters { Windows = ["board"] }),
            Grant("data.risks.read", new PluginCapabilityParameters { FieldSet = "summary", MaxRows = 50, EntityIds = [7] }),
            Deny("net.outbound")), Admin);

        Assert.Equal(PluginInstallationState.PartiallyApproved, outcome.Result.State);
        var grants = Installation(request.InstallationId).Grants.ToDictionary(g => g.Capability);
        Assert.Equal("""{"windows":["board"]}""", grants["ui.windows"].GrantedParameters);
        Assert.Equal("""{"entityIds":[7],"fieldSet":"summary","maxRows":50}""", grants["data.risks.read"].GrantedParameters);
        Assert.Equal(PluginCapabilityDecision.Denied, grants["net.outbound"].Decision);
    }

    [Theory]
    [InlineData("ui.windows", """{ "windows": ["board", "other"] }""")]
    [InlineData("data.risks.read", """{ "maxRows": 201 }""")]
    [InlineData("data.risks.read", """{ "entityIds": [] }""")]
    [InlineData("net.outbound", """{ "hosts": ["api.example.com", "other.example.com"] }""")]
    [InlineData("ui.navigation", """{ "items": ["board"], "windows": ["board"] }""")]
    public async Task AGrantCannotWidenWhatWasRequested(string capability, string parameters)
    {
        var request = (await _service.RegisterAsync(Candidate("1.0.0"), Admin)).Request;
        var decision = All(request);
        decision.Decisions.Single(d => d.Capability == capability).Parameters = PluginCapabilityRules.FromCanonical(parameters);

        await RefusedAsync(() => _service.DecideAsync(request.InstallationId, decision, Admin), PluginApprovalRefusedException.Widens);

        Assert.Equal(PluginInstallationState.PendingApproval, Installation(request.InstallationId).State);
        Assert.Single(Events(request.InstallationId));
    }

    [Fact]
    public async Task AWidenedFieldSetIsRefused()
    {
        var request = (await _service.RegisterAsync(Candidate("1.0.0", capabilities: [Nav, Win,
            """{ "id": "data.risks.read", "required": false, "parameters": { "fieldSet": "summary" } }"""]), Admin)).Request;

        await RefusedAsync(() => _service.DecideAsync(request.InstallationId, Decision(request, Grant("ui.navigation"),
                Grant("ui.windows"), Grant("data.risks.read", new PluginCapabilityParameters { FieldSet = "detail" })), Admin),
            PluginApprovalRefusedException.Widens);
    }

    [Fact]
    public async Task ADeniedRequiredCapabilityRejectsThePackage()
    {
        var request = (await _service.RegisterAsync(Candidate("1.0.0"), Admin)).Request;

        var outcome = await _service.DecideAsync(request.InstallationId, Decision(request, Grant("ui.navigation"),
            Deny("ui.windows"), Deny("data.risks.read"), Deny("net.outbound")), Admin);

        Assert.Equal(PluginInstallationState.Rejected, outcome.Result.State);
        Assert.Equal(["ExampleBoardPlugin_1.0.0"], outcome.DirectoriesToRemove);
        Assert.Contains(Events(request.InstallationId), e => e.Event == PluginGrantEventKind.Rejected);
        Assert.Null(await _service.GetActiveBindingAsync("example.board"));
    }

    [Fact]
    public async Task AnApprovalNamingAnotherManifestDigestIsRefused()
    {
        var request = (await _service.RegisterAsync(Candidate("1.0.0"), Admin)).Request;
        var decision = All(request);
        decision.ManifestSha256 = new string('0', 64);

        await RefusedAsync(() => _service.DecideAsync(request.InstallationId, decision, Admin),
            PluginApprovalRefusedException.ManifestDigestMismatch);
        Assert.Equal(PluginInstallationState.PendingApproval, Installation(request.InstallationId).State);
    }

    [Fact]
    public async Task ADecisionOnAnInstallationThatIsNotPendingIsRefused()
    {
        var request = await ApprovedAsync(Candidate("1.0.0"));

        await RefusedAsync(() => _service.DecideAsync(request.InstallationId, All(request), Admin),
            PluginApprovalRefusedException.NotPending);
        await RefusedAsync(() => _service.RejectAsync(request.InstallationId, Admin), PluginApprovalRefusedException.NotPending);
        await RefusedAsync(() => _service.DecideAsync(9999, All(request), Admin), PluginApprovalRefusedException.NotFound);
    }

    [Fact]
    public async Task ADecisionListThatOmitsAddsOrRepeatsACapabilityIsRefused()
    {
        var request = (await _service.RegisterAsync(Candidate("1.0.0"), Admin)).Request;

        var omits = All(request);
        omits.Decisions.RemoveAll(d => d.Capability == "net.outbound");
        await RefusedAsync(() => _service.DecideAsync(request.InstallationId, omits, Admin), PluginApprovalRefusedException.MissingDecision);

        var adds = All(request);
        adds.Decisions.Add(Grant("data.hosts.read"));
        await RefusedAsync(() => _service.DecideAsync(request.InstallationId, adds, Admin), PluginApprovalRefusedException.UnrequestedCapability);

        var repeats = All(request);
        repeats.Decisions.Add(Deny("net.outbound"));
        await RefusedAsync(() => _service.DecideAsync(request.InstallationId, repeats, Admin), PluginApprovalRefusedException.DuplicateDecision);

        Assert.Single(Events(request.InstallationId));
    }

    [Fact]
    public async Task AnUnsignedPackageNeedsTheAcknowledgement()
    {
        var request = (await _service.RegisterAsync(Candidate("1.0.0", trusted: false), Admin)).Request;
        Assert.True(request.RequiresUnsignedAcknowledgement);

        await RefusedAsync(() => _service.DecideAsync(request.InstallationId, All(request), Admin),
            PluginApprovalRefusedException.UnsignedAcknowledgementRequired);

        var acknowledged = All(request);
        acknowledged.AcknowledgeUnsigned = true;
        await _service.DecideAsync(request.InstallationId, acknowledged, Admin);

        Assert.True(Installation(request.InstallationId).UnsignedAcknowledged);
        Assert.Contains(Events(request.InstallationId), e => e.Event == PluginGrantEventKind.UnsignedAcknowledged);
    }

    [Fact]
    public async Task DataReadWithOutboundNeedsTheHighRiskAcknowledgement()
    {
        var request = (await _service.RegisterAsync(Candidate("1.0.0"), Admin)).Request;

        await RefusedAsync(() => _service.DecideAsync(request.InstallationId, All(request, highRisk: false), Admin),
            PluginApprovalRefusedException.HighRiskAcknowledgementRequired);

        var outcome = await _service.DecideAsync(request.InstallationId, Decision(request, Grant("ui.navigation"),
            Grant("ui.windows"), Grant("data.risks.read"), Deny("net.outbound")), Admin);

        Assert.Equal(PluginInstallationState.PartiallyApproved, outcome.Result.State);
        Assert.DoesNotContain(Events(request.InstallationId), e => e.Event == PluginGrantEventKind.HighRiskAcknowledged);
    }

    [Fact]
    public async Task AnUnknownCapabilityIsDeniedAndAnUnknownRequiredOneBlocksApproval()
    {
        var optional = (await _service.RegisterAsync(Candidate("1.0.0", capabilities: [Nav, Win,
            """{ "id": "data.assets.read", "required": false }"""]), Admin)).Request;
        Assert.False(optional.Capabilities.Single(c => c.Capability == "data.assets.read").Known);
        await RefusedAsync(() => _service.DecideAsync(optional.InstallationId,
                Decision(optional, Grant("ui.navigation"), Grant("ui.windows"), Grant("data.assets.read")), Admin),
            PluginApprovalRefusedException.UnsupportedCapability);

        var outcome = await _service.DecideAsync(optional.InstallationId,
            Decision(optional, Grant("ui.navigation"), Grant("ui.windows")), Admin);
        Assert.Equal(PluginInstallationState.PartiallyApproved, outcome.Result.State);
        Assert.Equal(PluginCapabilityDecision.Denied,
            Installation(optional.InstallationId).Grants.Single(g => g.Capability == "data.assets.read").Decision);

        var required = (await _service.RegisterAsync(Candidate("1.0.1", capabilities: [Nav, Win,
            """{ "id": "data.assets.read", "required": true }"""]), Admin)).Request;
        Assert.False(required.CanBeApproved);
        await RefusedAsync(() => _service.DecideAsync(required.InstallationId,
            Decision(required, Grant("ui.navigation"), Grant("ui.windows")), Admin), PluginApprovalRefusedException.CannotBeApproved);
    }

    [Fact]
    public async Task AnUpgradeWithNoDeltaIsCarriedOverAndSupersedesTheOldVersion()
    {
        var old = await ApprovedAsync(Candidate("1.0.0"));
        var salt = Installation(old.InstallationId).CallerSalt;

        var registration = await _service.RegisterAsync(Candidate("1.1.0", capabilities: [Nav, Win,
            """{ "id": "data.risks.read", "required": false, "parameters": { "fieldSet": "summary", "maxRows": 100 } }""", Out]), Admin);

        Assert.True(registration.IsActive);
        var upgraded = Installation(registration.Request.InstallationId);
        Assert.Equal(PluginInstallationState.Approved, upgraded.State);
        Assert.Equal(salt, upgraded.CallerSalt);
        Assert.Equal("""{"fieldSet":"summary","maxRows":100}""", upgraded.Grants.Single(g => g.Capability == "data.risks.read").GrantedParameters);
        Assert.All(upgraded.Grants, g => Assert.NotNull(g.CarriedOverFromId));
        Assert.Equal(4, Events(upgraded.Id).Count(e => e.Event == PluginGrantEventKind.CarriedOver));
        Assert.Equal(PluginInstallationState.Superseded, Installation(old.InstallationId).State);
        Assert.Equal(upgraded.Id, (await _service.GetActiveBindingAsync("example.board"))!.InstallationId);
    }

    [Fact]
    public async Task AnUpgradeWithADeltaKeepsTheApprovedVersionActive()
    {
        var old = await ApprovedAsync(Candidate("1.0.0", capabilities: [Nav, Win]));

        var registration = await _service.RegisterAsync(Candidate("1.1.0", capabilities: [Nav, Win, Risks]), Admin);

        Assert.False(registration.IsActive);
        var request = registration.Request;
        Assert.Equal("1.0.0", request.UpgradeFromVersion);
        Assert.Equal(PluginCapabilityDelta.New, request.Capabilities.Single(c => c.Capability == "data.risks.read").Delta);
        Assert.All(request.Capabilities.Where(c => c.Capability.StartsWith("ui.")),
            c => Assert.True(c.Delta == PluginCapabilityDelta.Unchanged && !c.NeedsDecision));
        Assert.Equal(old.InstallationId, (await _service.GetActiveBindingAsync("example.board"))!.InstallationId);

        var outcome = await _service.DecideAsync(request.InstallationId, Decision(request, Grant("data.risks.read")), Admin);

        Assert.Equal(PluginInstallationState.Approved, outcome.Result.State);
        Assert.Equal(["ExampleBoardPlugin_1.0.0"], outcome.DirectoriesToRemove);
        Assert.Equal(PluginInstallationState.Superseded, Installation(old.InstallationId).State);
        Assert.Equal(2, Events(request.InstallationId).Count(e => e.Event == PluginGrantEventKind.CarriedOver));
    }

    [Fact]
    public async Task AWidenedParameterIsADelta()
    {
        await ApprovedAsync(Candidate("1.0.0", capabilities: [Nav, Win,
            """{ "id": "data.risks.read", "required": false, "parameters": { "maxRows": 50 } }"""]));

        var registration = await _service.RegisterAsync(Candidate("1.1.0", capabilities: [Nav, Win,
            """{ "id": "data.risks.read", "required": false, "parameters": { "maxRows": 60 } }"""]), Admin);

        Assert.False(registration.IsActive);
        Assert.Equal(PluginCapabilityDelta.Widened,
            registration.Request.Capabilities.Single(c => c.Capability == "data.risks.read").Delta);
    }

    [Fact]
    public async Task ADowngradeIsNotCarriedOver()
    {
        await ApprovedAsync(Candidate("1.1.0"));

        var registration = await _service.RegisterAsync(Candidate("1.0.0"), Admin);

        Assert.False(registration.IsActive);
        Assert.True(registration.Request.IsDowngrade);
        Assert.All(registration.Request.Capabilities, c => Assert.True(c.NeedsDecision));
    }

    private static PluginBindingObservation Observed(PluginPackageCandidate candidate) =>
        new(candidate.ManifestSha256, candidate.PackageSha256, candidate.SignatureThumbprint);

    private PluginInstallationState[] ActiveStatesOf(string pluginKey)
    {
        using var db = _dal.GetContext();
        return db.PluginInstallations.AsNoTracking().Where(i => i.PluginKey == pluginKey)
            .Select(i => i.State).ToArray()
            .Where(s => s is PluginInstallationState.Approved or PluginInstallationState.PartiallyApproved).ToArray();
    }

    /// <summary>One active installation per key (D2.1): a broken older version cannot come back beside the newer one.</summary>
    [Fact]
    public async Task VerifyingAgainABrokenVersionWhileAnotherIsActiveIsRefused()
    {
        var old = Candidate("1.0.0");
        var first = await ApprovedAsync(old);
        await _service.MarkBindingBrokenAsync(first.InstallationId, "package_sha256");
        await ApprovedAsync(Candidate("1.1.0"));

        await RefusedAsync(() => _service.RestoreBindingAsync(first.InstallationId, Observed(old), Admin),
            PluginApprovalRefusedException.AnotherVersionActive);

        Assert.Equal(PluginInstallationState.BindingBroken, Installation(first.InstallationId).State);
        Assert.Single(ActiveStatesOf("example.board"));
    }

    /// <summary>Re-uploading a broken version while another is active asks for a review instead of restoring it.</summary>
    [Fact]
    public async Task ReUploadingABrokenVersionWhileAnotherIsActiveAsksForAReview()
    {
        var old = Candidate("1.0.0");
        var first = await ApprovedAsync(old);
        await _service.MarkBindingBrokenAsync(first.InstallationId, "package_sha256");
        await ApprovedAsync(Candidate("1.1.0"));

        var registration = await _service.RegisterAsync(old, Admin);

        Assert.False(registration.IsActive);
        Assert.Equal(PluginInstallationState.PendingApproval, Installation(first.InstallationId).State);
        Assert.Single(ActiveStatesOf("example.board"));
    }

    /// <summary>
    /// Two versions that cannot be ordered are a full review, never a carry-over: an ordinal guess put "1.9.0" after
    /// "1.10.0-hotfix" and activated it unasked. The reader now refuses such a version, so the old row is seeded.
    /// </summary>
    [Fact]
    public async Task AnUpgradeWhoseVersionCannotBeOrderedIsNotCarriedOver()
    {
        var active = await ApprovedAsync(Candidate("1.0.0"));
        await using (var db = _dal.GetContext())
        {
            (await db.PluginInstallations.SingleAsync(i => i.Id == active.InstallationId)).PluginVersion = "1.10.0-hotfix";
            await db.SaveChangesAsync();
        }

        var registration = await _service.RegisterAsync(Candidate("1.9.0"), Admin);

        Assert.False(registration.IsActive);
        Assert.Equal(PluginInstallationState.PendingApproval, registration.Request.State);
        Assert.True(registration.Request.IsDowngrade);
        Assert.Equal(PluginInstallationState.Approved, Installation(active.InstallationId).State);
    }

    /// <summary>The unsigned acknowledgement is per package and only an administrator gives it.</summary>
    [Fact]
    public async Task AnUpgradeThatIsNotSignedByATrustedPublisherIsNotCarriedOver()
    {
        await ApprovedAsync(Candidate("1.0.0"));

        Assert.False((await _service.RegisterAsync(Candidate("1.1.0", trusted: false), Admin)).IsActive);
        Assert.False((await _service.RegisterAsync(Candidate("1.2.0", thumbprint: "CD34"), Admin)).IsActive);
    }

    [Fact]
    public async Task RevokingAnOptionalCapabilityKeepsThePluginActive()
    {
        var request = await ApprovedAsync(Candidate("1.0.0"));

        var outcome = await _service.RevokeAsync(request.InstallationId, "net.outbound", Admin);

        Assert.Equal(PluginInstallationState.PartiallyApproved, outcome.Result.State);
        Assert.False(outcome.DisablePlugin);
        Assert.Equal(PluginCapabilityDecision.Revoked,
            Installation(request.InstallationId).Grants.Single(g => g.Capability == "net.outbound").Decision);
        await RefusedAsync(() => _service.RevokeAsync(request.InstallationId, "net.outbound", Admin),
            PluginApprovalRefusedException.NotGranted);
    }

    [Theory]
    [InlineData("ui.windows")]
    [InlineData(PluginRevokeRequest.All)]
    public async Task RevokingARequiredCapabilityOrAllRevokesThePlugin(string capability)
    {
        var request = await ApprovedAsync(Candidate("1.0.0"));

        var outcome = await _service.RevokeAsync(request.InstallationId, capability, Admin);

        Assert.Equal(PluginInstallationState.Revoked, outcome.Result.State);
        Assert.True(outcome.DisablePlugin);
        Assert.Null(await _service.GetActiveBindingAsync("example.board"));
        Assert.Contains(Events(request.InstallationId), e => e.Event == PluginGrantEventKind.Revoked);
        await RefusedAsync(() => _service.RevokeAsync(request.InstallationId, "ui.navigation", Admin),
            PluginApprovalRefusedException.NotActive);
    }

    [Fact]
    public async Task RejectingAnUpgradeRemovesItsDirectoryAndLeavesTheApprovedVersion()
    {
        var old = await ApprovedAsync(Candidate("1.0.0", capabilities: [Nav, Win]));
        var pending = (await _service.RegisterAsync(Candidate("1.1.0", capabilities: [Nav, Win, Risks]), Admin)).Request;

        var outcome = await _service.RejectAsync(pending.InstallationId, Admin);

        Assert.Equal(PluginInstallationState.Rejected, outcome.Result.State);
        Assert.Equal(["ExampleBoardPlugin_1.1.0"], outcome.DirectoriesToRemove);
        Assert.False(outcome.DisablePlugin);
        Assert.Equal(old.InstallationId, (await _service.GetActiveBindingAsync("example.board"))!.InstallationId);
    }

    [Fact]
    public async Task ABrokenBindingIsRestoredOnlyWhenTheFilesMatchAgain()
    {
        var candidate = Candidate("1.0.0");
        var request = await ApprovedAsync(candidate);

        await _service.MarkBindingBrokenAsync(request.InstallationId, "package_sha256");
        Assert.Equal(PluginInstallationState.BindingBroken, Installation(request.InstallationId).State);
        Assert.Null(await _service.GetActiveBindingAsync("example.board"));

        await RefusedAsync(() => _service.RestoreBindingAsync(request.InstallationId,
            new PluginBindingObservation(candidate.ManifestSha256, new string('F', 64), "AB12"), Admin),
            PluginApprovalRefusedException.BindingMismatch);
        await RefusedAsync(() => _service.RestoreBindingAsync(request.InstallationId,
            new PluginBindingObservation(candidate.ManifestSha256, candidate.PackageSha256, null), Admin),
            PluginApprovalRefusedException.BindingMismatch);

        var outcome = await _service.RestoreBindingAsync(request.InstallationId,
            new PluginBindingObservation(candidate.ManifestSha256, candidate.PackageSha256, "AB12"), Admin);

        Assert.Equal(PluginInstallationState.Approved, outcome.Result.State);
        Assert.Contains(Events(request.InstallationId), e => e.Event == PluginGrantEventKind.BindingRestored);
        await RefusedAsync(() => _service.RestoreBindingAsync(request.InstallationId,
            new PluginBindingObservation(candidate.ManifestSha256, candidate.PackageSha256, "AB12"), Admin),
            PluginApprovalRefusedException.NotBroken);
    }

    [Fact]
    public async Task OnlyAnActiveManifestPluginMayBeSwitchedOn()
    {
        Assert.Null(await _service.GetEnableRefusalAsync("LegacyPlugin"));

        var request = (await _service.RegisterAsync(Candidate("1.0.0"), Admin)).Request;
        Assert.NotNull(await _service.GetEnableRefusalAsync("ExampleBoardPlugin"));

        await _service.DecideAsync(request.InstallationId, All(request), Admin);
        Assert.Null(await _service.GetEnableRefusalAsync("ExampleBoardPlugin"));

        await _service.RecordSwitchAsync("ExampleBoardPlugin", true, Admin);
        await _service.RecordSwitchAsync("LegacyPlugin", true, Admin);
        Assert.Equal(PluginGrantEventKind.Enabled, Events(request.InstallationId).Last().Event);
    }

    [Fact]
    public async Task UninstallingMarksEveryLiveInstallation()
    {
        var old = await ApprovedAsync(Candidate("1.0.0", capabilities: [Nav, Win]));
        var pending = (await _service.RegisterAsync(Candidate("1.1.0", capabilities: [Nav, Win, Risks]), Admin)).Request;

        await _service.MarkUninstalledAsync("ExampleBoardPlugin", Admin);

        Assert.Equal(PluginInstallationState.Uninstalled, Installation(old.InstallationId).State);
        Assert.Equal(PluginInstallationState.Uninstalled, Installation(pending.InstallationId).State);
        Assert.Empty(await _service.GetPendingAsync());
    }

    [Fact]
    public async Task HistoryIsPagedNewestFirst()
    {
        var request = await ApprovedAsync(Candidate("1.0.0"));

        var page = await _service.GetHistoryAsync("example.board", 1, 2);

        Assert.Equal(Events(request.InstallationId).Length, page.Total);
        Assert.Equal(2, page.Items.Count);
        Assert.True(page.Items[0].Id > page.Items[1].Id);
        Assert.Equal("1.0.0", page.Items[0].PluginVersion);
        Assert.Empty((await _service.GetHistoryAsync("example.other", 1, 20)).Items);
    }

    /// <summary>D2.4 step 5: a decision whose event row fails to save leaves nothing behind — state, grants or events.</summary>
    [Fact]
    public async Task ADecisionWhoseEventCannotBeWrittenIsNotCommitted()
    {
        var refuse = new RefuseGrantEvents();
        var dal = new FailingEventsDal(refuse);
        var service = new PluginApprovalService(new LoggerConfiguration().CreateLogger(), dal, new AcceptingStepUp());
        var request = (await service.RegisterAsync(Candidate("1.0.0"), Admin)).Request;

        refuse.Armed = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DecideAsync(request.InstallationId, All(request), Admin));
        refuse.Armed = false;

        await using var db = dal.GetContext();
        var installation = await db.PluginInstallations.Include(i => i.Grants).SingleAsync();
        Assert.Equal(PluginInstallationState.PendingApproval, installation.State);
        Assert.All(installation.Grants, g => Assert.Equal(PluginCapabilityDecision.Pending, g.Decision));
        Assert.Equal(1, await db.PluginGrantEvents.CountAsync());
    }

    /// <summary>
    /// Two administrators acting on one pending installation at once: the second save finds the state changed under it
    /// and is refused, so the first decision stands. That the refused save leaves none of its event rows behind is a
    /// property of the relational transaction the in-memory store does not have: <c>DAL.IntegrationTests</c>'
    /// <c>PluginApprovalConcurrencyMariaDbTests</c> observes it on MariaDB.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADecisionRacingAnotherAdministratorIsRefused(bool approve)
    {
        var other = new AnotherAdministrator();
        var dal = new InterceptedDal(other);
        other.Open = () => dal.GetContext();
        var service = new PluginApprovalService(new LoggerConfiguration().CreateLogger(), dal, new AcceptingStepUp());
        var request = (await service.RegisterAsync(Candidate("1.0.0"), Admin)).Request;

        other.Armed = true;
        var refused = await Assert.ThrowsAsync<PluginApprovalRefusedException>(() => approve
            ? service.DecideAsync(request.InstallationId, All(request), Admin)
            : service.RejectAsync(request.InstallationId, Admin));

        Assert.Equal(PluginApprovalRefusedException.ChangedConcurrently, refused.Code);
        Assert.True(refused.IsConflict);
        await using var db = dal.GetContext();
        var installation = await db.PluginInstallations.Include(i => i.Grants).SingleAsync();
        Assert.Equal(PluginInstallationState.Rejected, installation.State);
        Assert.Null(installation.DecidedById);
        Assert.All(installation.Grants, g => Assert.Equal(PluginCapabilityDecision.Pending, g.Decision));
    }

    /// <summary>Its own database, through an interceptor that lets a second administrator act first.</summary>
    private sealed class InterceptedDal(SaveChangesInterceptor interceptor) : IDalService
    {
        private readonly DbContextOptions<NRDbContext> _options = new DbContextOptionsBuilder<NRDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).AddInterceptors(interceptor).Options;

        public AuditableContext GetContext(bool withIdentity = true, bool bypassEntityScope = false) =>
            new(_options) { EntityScope = EntityScope.Unrestricted };

        public EntityScope GetCurrentEntityScope() => EntityScope.Unrestricted;
    }

    /// <summary>Armed, rejects the installation from another context just before the service's own save runs.</summary>
    private sealed class AnotherAdministrator : SaveChangesInterceptor
    {
        public bool Armed { get; set; }

        public Func<AuditableContext>? Open { get; set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Armed && eventData.Context!.ChangeTracker.Entries<PluginInstallation>().Any(e => e.State == EntityState.Modified))
            {
                Armed = false;
                await using var other = Open!();
                var row = await other.PluginInstallations.SingleAsync(cancellationToken);
                row.State = PluginInstallationState.Rejected;
                other.PluginGrantEvents.Add(new PluginGrantEvent
                {
                    PluginInstallationId = row.Id, PluginKey = row.PluginKey, Event = PluginGrantEventKind.Rejected,
                    ActorId = 7, Actor = "admin7", CreatedAt = DateTime.UtcNow
                });
                await other.SaveChangesAsync(cancellationToken);
            }

            return await base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    /// <summary>Its own database: an interceptor gives the context a different internal provider, so a different store.</summary>
    private sealed class FailingEventsDal(RefuseGrantEvents refuse) : IDalService
    {
        private readonly DbContextOptions<NRDbContext> _options = new DbContextOptionsBuilder<NRDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).AddInterceptors(refuse).Options;

        public AuditableContext GetContext(bool withIdentity = true, bool bypassEntityScope = false) =>
            new(_options) { EntityScope = EntityScope.Unrestricted };

        public EntityScope GetCurrentEntityScope() => EntityScope.Unrestricted;
    }

    private sealed class RefuseGrantEvents : SaveChangesInterceptor
    {
        public bool Armed { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Armed && eventData.Context!.ChangeTracker.Entries<PluginGrantEvent>().Any(e => e.State == EntityState.Added))
                throw new InvalidOperationException("The plugin_grant_events row could not be written.");
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}
