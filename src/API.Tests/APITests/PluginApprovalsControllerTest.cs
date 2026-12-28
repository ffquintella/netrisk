using System.Collections.Generic;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Threading.Tasks;
using API.Controllers;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Model.Exceptions;
using Model.Plugins;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using ServerServices.Interfaces;
using ServerServices.Plugins.Approval;
using Xunit;

namespace API.Tests.APITests;

/// <summary>
/// T607 (S79 D2.4–D2.8, D2.12): the approval endpoints delegate to the approval service in the signed-in administrator's
/// name, hand the file side of every outcome to the plugins service, and map each refusal to 403, 404, 409 or 422.
/// </summary>
[TestSubject(typeof(PluginApprovalsController))]
public class PluginApprovalsControllerTest : BaseControllerTest
{
    private const int Id = 7;

    private readonly IPluginApprovalService _approvals = API.Tests.Mock.MockedPluginApprovalService.Create();
    private readonly IPluginsService _plugins = Substitute.For<IPluginsService>();
    private readonly PluginApprovalsController _controller;

    public PluginApprovalsControllerTest()
    {
        _controller = ResolveController<PluginApprovalsController>(s =>
        {
            s.AddSingleton(_approvals);
            s.AddSingleton(_plugins);
        });
    }

    private static PluginApprovalOutcome Outcome(PluginInstallationState state, params string[] remove) => new(
        new PluginApprovalResult { InstallationId = Id, PluginKey = "example.board", State = state, Message = "done" },
        "ExampleBoardPlugin", remove, DisablePlugin: state == PluginInstallationState.Revoked);

    private static PluginApprovalDecision Decision(bool enableNow = false) => new()
    {
        ManifestSha256 = "AB", EnableNow = enableNow,
        Decisions = [new PluginCapabilityDecisionInput { Capability = "ui.navigation", Grant = true }]
    };

    private static PluginApprovalError ErrorOf(IActionResult? result, int status)
    {
        var objectResult = Assert.IsAssignableFrom<ObjectResult>(result);
        Assert.Equal(status, objectResult.StatusCode);
        return Assert.IsType<PluginApprovalError>(objectResult.Value);
    }

    [Fact]
    public async Task PendingListsWhatWaits()
    {
        _approvals.GetPendingAsync().Returns(Task.FromResult<IReadOnlyList<PluginApprovalRequestView>>(
            [new PluginApprovalRequestView { InstallationId = Id, PluginName = "ExampleBoardPlugin" }]));

        var result = await _controller.Pending();

        var list = Assert.IsType<List<PluginApprovalRequestView>>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(Id, Assert.Single(list).InstallationId);
    }

    [Fact]
    public async Task GetReturnsTheRequestOr404()
    {
        _approvals.GetRequestAsync(Id).Returns(new PluginApprovalRequestView { InstallationId = Id });
        _approvals.GetRequestAsync(99).ThrowsAsync(new PluginApprovalRefusedException(PluginApprovalRefusedException.NotFound, "none"));

        Assert.IsType<OkObjectResult>((await _controller.Get(Id)).Result);
        Assert.Equal(PluginApprovalRefusedException.NotFound, ErrorOf((await _controller.Get(99)).Result, 404).Code);
    }

    [Fact]
    public async Task ADecisionIsTheAdministratorsAndItsOutcomeIsApplied()
    {
        var outcome = Outcome(PluginInstallationState.Approved, "ExampleBoardPlugin_old");
        var decision = Decision();
        _approvals.DecideAsync(Id, decision, Arg.Any<PluginApprovalActor>()).Returns(outcome);

        var result = await _controller.Decide(Id, decision);

        var value = Assert.IsType<PluginApprovalResult>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(PluginInstallationState.Approved, value.State);
        _ = _approvals.Received(1).DecideAsync(Id, decision, Arg.Is<PluginApprovalActor>(a => a.UserId == 1));
        _ = _plugins.Received(1).ApplyApprovalOutcomeAsync(outcome);
        _ = _plugins.DidNotReceiveWithAnyArgs().SetPluginEnabledStatusAsync(default!, default);
    }

    /// <summary>
    /// T620: both calls name the same administrator, bearer session and address, which is what a proof is bound to; a
    /// request with no bearer token has no session to name.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheChallengeAndTheDecisionCarryTheSameAdministratorAndSession(bool bearer)
    {
        var http = API.Tests.Mock.MockedHttpContextAccessor.Create().HttpContext!;
        http.Connection.RemoteIpAddress = System.Net.IPAddress.Parse("10.1.2.3");
        if (bearer)
            http.Request.Headers.Authorization = "Bearer " + new JwtSecurityTokenHandler().WriteToken(
                new JwtSecurityToken(claims: [new Claim(JwtRegisteredClaimNames.Jti, "session-1")]));
        var controller = ResolveController<PluginApprovalsController>(s =>
        {
            s.AddSingleton(_approvals);
            s.AddSingleton(_plugins);
            s.AddSingleton<IHttpContextAccessor>(new HttpContextAccessor { HttpContext = http });
        });
        var decision = Decision();
        var challenge = new PluginApprovalProofChallenge { Required = true, ProofId = "proof-1", OptionsJson = "{}" };
        var actors = new List<PluginApprovalActor>();
        _approvals.BeginDecisionProofAsync(Id, decision, Arg.Do<PluginApprovalActor>(actors.Add)).Returns(challenge);
        _approvals.DecideAsync(Id, decision, Arg.Do<PluginApprovalActor>(actors.Add)).Returns(Outcome(PluginInstallationState.Approved));

        var asked = await controller.DecisionProof(Id, decision);
        await controller.Decide(Id, decision);

        Assert.Same(challenge, Assert.IsType<OkObjectResult>(asked.Result).Value);
        Assert.Equal(2, actors.Count);
        Assert.Equal(actors[0], actors[1]);
        Assert.Equal((1, bearer ? "session-1" : null, "10.1.2.3"), (actors[0].UserId!.Value, actors[0].SessionJti, actors[0].ClientAddress));
    }

    [Fact]
    public async Task AChallengeRefusedForWantOfAKeyIs403()
    {
        _approvals.BeginDecisionProofAsync(Id, Arg.Any<PluginApprovalDecision>(), Arg.Any<PluginApprovalActor>())
            .ThrowsAsync(new PluginApprovalRefusedException(PluginApprovalRefusedException.SecurityKeyRequired, "register a key"));

        var error = ErrorOf((await _controller.DecisionProof(Id, Decision())).Result, 403);

        Assert.Equal(PluginApprovalRefusedException.SecurityKeyRequired, error.Code);
    }

    [Fact]
    public async Task EnableNowSwitchesOnAnApprovedPluginAndRecordsIt()
    {
        var decision = Decision(enableNow: true);
        _approvals.DecideAsync(Id, decision, Arg.Any<PluginApprovalActor>()).Returns(Outcome(PluginInstallationState.PartiallyApproved));

        await _controller.Decide(Id, decision);

        _ = _plugins.Received(1).SetPluginEnabledStatusAsync("ExampleBoardPlugin", true);
        _ = _approvals.Received(1).RecordSwitchAsync("ExampleBoardPlugin", true, Arg.Is<PluginApprovalActor>(a => a.UserId == 1));
    }

    [Fact]
    public async Task EnableNowDoesNothingForARejectedPackage()
    {
        var decision = Decision(enableNow: true);
        _approvals.DecideAsync(Id, decision, Arg.Any<PluginApprovalActor>()).Returns(Outcome(PluginInstallationState.Rejected));

        await _controller.Decide(Id, decision);

        _ = _plugins.DidNotReceiveWithAnyArgs().SetPluginEnabledStatusAsync(default!, default);
        _ = _approvals.DidNotReceiveWithAnyArgs().RecordSwitchAsync(default!, default, default!);
    }

    [Theory]
    [InlineData(PluginApprovalRefusedException.ManifestDigestMismatch, 409)]
    [InlineData(PluginApprovalRefusedException.NotPending, 409)]
    [InlineData(PluginApprovalRefusedException.AnotherVersionActive, 409)]
    [InlineData(PluginApprovalRefusedException.ChangedConcurrently, 409)]
    [InlineData(PluginApprovalRefusedException.Widens, 422)]
    [InlineData(PluginApprovalRefusedException.UnsignedAcknowledgementRequired, 422)]
    [InlineData(PluginApprovalRefusedException.NotFound, 404)]
    [InlineData(PluginApprovalRefusedException.SecurityKeyRequired, 403)]
    [InlineData(PluginApprovalRefusedException.SecurityKeyProofRequired, 403)]
    [InlineData(PluginApprovalRefusedException.SecurityKeyProofRefused, 403)]
    public async Task ARefusedDecisionMapsToItsStatusAndAppliesNothing(string code, int status)
    {
        var decision = Decision();
        _approvals.DecideAsync(Id, decision, Arg.Any<PluginApprovalActor>())
            .ThrowsAsync(new PluginApprovalRefusedException(code, "refused for a reason"));

        var result = await _controller.Decide(Id, decision);

        var error = ErrorOf(result.Result, status);
        Assert.Equal(code, error.Code);
        Assert.Equal("refused for a reason", error.Message);
        _ = _plugins.DidNotReceiveWithAnyArgs().ApplyApprovalOutcomeAsync(default!);
    }

    [Fact]
    public async Task RejectAppliesTheRemovalOfTheRejectedDirectory()
    {
        var outcome = Outcome(PluginInstallationState.Rejected, "ExampleBoardPlugin_new");
        _approvals.RejectAsync(Id, Arg.Any<PluginApprovalActor>()).Returns(outcome);

        var result = await _controller.Reject(Id);

        Assert.IsType<OkObjectResult>(result.Result);
        _ = _plugins.Received(1).ApplyApprovalOutcomeAsync(outcome);
    }

    [Fact]
    public async Task RevokeNamesTheCapabilityAndAppliesTheOutcome()
    {
        var outcome = Outcome(PluginInstallationState.Revoked);
        _approvals.RevokeAsync(Id, PluginRevokeRequest.All, Arg.Any<PluginApprovalActor>()).Returns(outcome);

        var result = await _controller.Revoke(Id, new PluginRevokeRequest { Capability = PluginRevokeRequest.All });

        Assert.IsType<OkObjectResult>(result.Result);
        _ = _approvals.Received(1).RevokeAsync(Id, PluginRevokeRequest.All, Arg.Is<PluginApprovalActor>(a => a.UserId == 1));
        _ = _plugins.Received(1).ApplyApprovalOutcomeAsync(outcome);
    }

    [Fact]
    public async Task RevokingAnUngrantedCapabilityIs422()
    {
        _approvals.RevokeAsync(Id, "net.outbound", Arg.Any<PluginApprovalActor>())
            .ThrowsAsync(new PluginApprovalRefusedException(PluginApprovalRefusedException.NotGranted, "not granted"));

        var result = await _controller.Revoke(Id, new PluginRevokeRequest { Capability = "net.outbound" });

        Assert.Equal(PluginApprovalRefusedException.NotGranted, ErrorOf(result.Result, 422).Code);
    }

    [Fact]
    public async Task VerifyReHashesThroughThePluginsService()
    {
        _plugins.VerifyInstallationAsync(Id, Arg.Any<PluginApprovalActor>()).Returns(Outcome(PluginInstallationState.Approved));
        _plugins.VerifyInstallationAsync(8, Arg.Any<PluginApprovalActor>())
            .ThrowsAsync(new PluginApprovalRefusedException(PluginApprovalRefusedException.BindingMismatch, "still differs"));

        Assert.IsType<OkObjectResult>((await _controller.Verify(Id)).Result);
        Assert.Equal(PluginApprovalRefusedException.BindingMismatch, ErrorOf((await _controller.Verify(8)).Result, 409).Code);
    }

    [Fact]
    public async Task HistoryIsPagedAndRefusesABadPage()
    {
        _approvals.GetHistoryAsync("example.board", 2, 25).Returns(new PluginGrantEventPage { Page = 2, PageSize = 25 });

        Assert.IsType<OkObjectResult>((await _controller.History("example.board", 2, 25)).Result);
        ErrorOf((await _controller.History("example.board", 0, 25)).Result, 422);
        ErrorOf((await _controller.History("example.board", 1, 201)).Result, 422);
        _ = _approvals.Received(1).GetHistoryAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>());
    }

    [Fact]
    public async Task TheAccessLogIsPagedAndRefusesABadPage()
    {
        var log = new PluginDataAccessPage { Page = 2, PageSize = 25, Total = 26, Items = [new PluginDataAccessEventView { Id = 4 }] };
        _approvals.GetAccessLogAsync("example.board", 2, 25).Returns(log);

        Assert.Same(log, Assert.IsType<OkObjectResult>((await _controller.AccessLog("example.board", 2, 25)).Result).Value);
        ErrorOf((await _controller.AccessLog("example.board", 0, 25)).Result, 422);
        ErrorOf((await _controller.AccessLog("example.board", 1, 0)).Result, 422);
        ErrorOf((await _controller.AccessLog("example.board", 1, 201)).Result, 422);
        _ = _approvals.Received(1).GetAccessLogAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>());
    }
}
