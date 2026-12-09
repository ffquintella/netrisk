using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using API.Controllers;
using API.Security;
using API.Tools;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Model.Agents;
using Model.Exceptions;
using Model.Governance;
using Model.Risks;
using NSubstitute;
using ServerServices.Interfaces;
using Xunit;

namespace API.Tests.APITests;

/// <summary>
/// T496 (S66): <c>POST /Risks/{id}/Closure</c> with the governance override. The opt-in is refused, before anything is
/// written, to an administrator without the direct grant, to a request through the agent or an API token, and without a
/// justification; an admitted one goes through the ordinary close with the override attached; a refusal after the
/// closure row was written removes the row. The caller is the mocked <c>testUser</c> (<c>Value = 1</c>, an administrator).
/// </summary>
[TestSubject(typeof(RisksController))]
public class RisksControllerGovernanceOverrideTest : BaseControllerTest
{
    private const int Closing = 5;
    private const string Justification = "  The board accepted the residual exposure (minute 42).  ";
    private const string Registration = "AbCdEfGhIjKlMnOpQrStUv"; // 22 base64url characters: an issued agent id

    private static IRisksService Risks(bool holder)
    {
        var risks = Substitute.For<IRisksService>();
        risks.GetRisk(Closing).Returns(new Risk
        {
            Id = Closing, Subject = "Risk 5", Status = RiskHelper.GetRiskStatusName(RiskStatus.MitigationPlanned),
            ReferenceId = "REF-5", Assessment = "a", Notes = "n", RiskCatalogMapping = "", ThreatCatalogMapping = ""
        });
        // No closure before this request; one once the controller has written it.
        var written = false;
        risks.CreateRiskClosure(Arg.Any<Closure>()).Returns(call =>
        {
            written = true;
            return call.Arg<Closure>();
        });
        risks.ClosureExists(Closing).Returns(_ => written);
        risks.HoldsRiskAdministratorAsync(1).Returns(holder);
        return risks;
    }

    private static IHttpContextAccessor Http(bool agent = false, bool apiToken = false, string? agentHeader = null,
        bool scimToken = false)
    {
        var claims = new List<Claim> { new(ClaimTypes.Name, "testUser"), new(ClaimTypes.Role, "Admin") };
        if (apiToken) claims.Add(new Claim(ApiTokenAuthenticationHandler.TokenIdClaimType, "5"));
        if (scimToken) claims.Add(new Claim(ScimAuthenticationHandler.TokenIdClaimType, "3"));
        var context = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer")) };
        if (agent) context.Request.Headers[AgentContextHeader.Name] = agentHeader ?? Registration;
        var accessor = Substitute.For<IHttpContextAccessor>();
        accessor.HttpContext.Returns(context);
        return accessor;
    }

    private static RisksController Controller(IRisksService risks, IHttpContextAccessor? http = null) =>
        ResolveController<RisksController>(s =>
        {
            s.AddSingleton(risks);
            s.AddSingleton(http ?? Http());
        });

    private static Closure Body(bool optIn = true, string? justification = Justification) => new()
    {
        RiskId = Closing, CloseReason = 1, Note = "closing", BypassGovernance = optIn, BypassJustification = justification
    };

    private static (int Status, string Error) Refusal(ActionResult<Closure> result)
    {
        var refused = Assert.IsAssignableFrom<ObjectResult>(result.Result);
        var error = JsonDocument.Parse(JsonSerializer.Serialize(refused.Value)).RootElement.GetProperty("error").GetString()!;
        return (refused.StatusCode ?? 0, error);
    }

    private static async Task AssertNothingWrittenAsync(IRisksService risks)
    {
        risks.DidNotReceiveWithAnyArgs().CreateRiskClosure(default!);
        risks.DidNotReceiveWithAnyArgs().DeleteRiskClosure(default);
        await risks.DidNotReceive().SaveRiskAsync(Arg.Any<Risk>());
        await risks.DidNotReceive().SaveRiskAsync(Arg.Any<Risk>(), Arg.Any<GovernanceOverride?>());
    }

    /// <summary>Rule 3: the Admin role does not imply the permission — an administrator without the direct grant is refused.</summary>
    [Fact]
    public async Task TestAnAdministratorWithoutTheDirectGrantIsRefusedBeforeAnythingIsWritten()
    {
        var risks = Risks(holder: false);

        var refusal = Refusal(await Controller(risks).CloseRisk(Closing, Body()));

        Assert.Equal((StatusCodes.Status403Forbidden, GovernanceOverrideGuard.NotPermitted), refusal);
        await risks.Received(1).HoldsRiskAdministratorAsync(1);
        await AssertNothingWrittenAsync(risks);
    }

    /// <summary>Rule 2: a request carrying the agent-context header is refused the override, even for a holder.</summary>
    [Fact]
    public async Task TestAnOverrideThroughTheAgentIsRefused()
    {
        var risks = Risks(holder: true);

        var refusal = Refusal(await Controller(risks, Http(agent: true)).CloseRisk(Closing, Body()));

        Assert.Equal((StatusCodes.Status403Forbidden, GovernanceOverrideGuard.ThroughAgent), refusal);
        await risks.DidNotReceiveWithAnyArgs().HoldsRiskAdministratorAsync(default);
        await AssertNothingWrittenAsync(risks);
    }

    /// <summary>
    /// Finding 3: presence is enough. A malformed or empty value — which attribution ignores — still refuses the override,
    /// so a client that mangles the id does not turn an agent request into the user's own.
    /// </summary>
    [Theory]
    [InlineData("x")]
    [InlineData("")]
    [InlineData("AbCdEfGhIjKlMnOpQrStUv-too-long")]
    public async Task TestAMalformedAgentHeaderStillRefusesTheOverride(string value)
    {
        var risks = Risks(holder: true);

        var refusal = Refusal(await Controller(risks, Http(agent: true, agentHeader: value)).CloseRisk(Closing, Body()));

        Assert.Equal((StatusCodes.Status403Forbidden, GovernanceOverrideGuard.ThroughAgent), refusal);
        await AssertNothingWrittenAsync(risks);
    }

    /// <summary>Finding 5: a SCIM provisioning token is refused the override by the guard as well as by the close policy.</summary>
    [Fact]
    public async Task TestAnOverrideWithAScimTokenIsRefused()
    {
        var risks = Risks(holder: true);

        var refusal = Refusal(await Controller(risks, Http(scimToken: true)).CloseRisk(Closing, Body()));

        Assert.Equal((StatusCodes.Status403Forbidden, GovernanceOverrideGuard.ThroughScimToken), refusal);
        await AssertNothingWrittenAsync(risks);
    }

    /// <summary>The header only takes the override away: the same request through the agent without the opt-in closes as before.</summary>
    [Fact]
    public async Task TestTheAgentHeaderChangesNothingElseAboutAClose()
    {
        var risks = Risks(holder: true);

        var result = await Controller(risks, Http(agent: true)).CloseRisk(Closing, Body(optIn: false, justification: null));

        Assert.IsType<OkObjectResult>(result.Result);
        await risks.Received(1).SaveRiskAsync(Arg.Is<Risk>(r => r.Status == "Closed"));
    }

    [Fact]
    public async Task TestAnOverrideWithAnApiTokenIsRefused()
    {
        var risks = Risks(holder: true);

        var refusal = Refusal(await Controller(risks, Http(apiToken: true)).CloseRisk(Closing, Body()));

        Assert.Equal((StatusCodes.Status403Forbidden, GovernanceOverrideGuard.ThroughApiToken), refusal);
        await AssertNothingWrittenAsync(risks);
    }

    /// <summary>Rule 1: the opt-in needs a written justification; empty, blank or short text is refused.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("          ")]
    [InlineData("  too short ")]
    [InlineData("Board minute 42\n[16:09:44 WRN] BREAK-GLASS: forged line")]
    [InlineData("Board minute 42 \u202E24 etunim")]
    public async Task TestAnOverrideWithoutAValidJustificationIsRefused(string? justification)
    {
        var risks = Risks(holder: true);

        var refusal = Refusal(await Controller(risks).CloseRisk(Closing, Body(justification: justification)));

        Assert.Equal((StatusCodes.Status422UnprocessableEntity, GovernanceOverrideGuard.JustificationRequired), refusal);
        await AssertNothingWrittenAsync(risks);
    }

    /// <summary>
    /// Rule 6: an admitted override is the ordinary close — same closure row, stamped by the server — with the override
    /// attached to the save. The opt-in and the justification never reach the closure row or the reply.
    /// </summary>
    [Fact]
    public async Task TestAnAdmittedOverrideGoesThroughTheOrdinaryClosePath()
    {
        var risks = Risks(holder: true);

        var result = await Controller(risks).CloseRisk(Closing, Body());

        var stored = Assert.IsType<Closure>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.False(stored.BypassGovernance);
        Assert.Null(stored.BypassJustification);
        Assert.DoesNotContain("bypass", JsonSerializer.Serialize(stored), StringComparison.OrdinalIgnoreCase);
        risks.Received(1).CreateRiskClosure(Arg.Is<Closure>(c => c.UserId == 1 && !c.BypassGovernance && c.BypassJustification == null));
        await risks.Received(1).SaveRiskAsync(Arg.Is<Risk>(r => r.Status == "Closed"),
            Arg.Is<GovernanceOverride?>(o => o != null && o.ActingUserId == 1 && o.Justification == Justification.Trim()));
        await risks.DidNotReceive().SaveRiskAsync(Arg.Any<Risk>());
    }

    /// <summary>Without the opt-in a justification is ignored and the permission is not even read.</summary>
    [Fact]
    public async Task TestWithoutTheOptInTheOrdinaryCloseIsUnchanged()
    {
        var risks = Risks(holder: true);

        Assert.IsType<OkObjectResult>((await Controller(risks).CloseRisk(Closing, Body(optIn: false))).Result);

        await risks.DidNotReceiveWithAnyArgs().HoldsRiskAdministratorAsync(default);
        await risks.Received(1).SaveRiskAsync(Arg.Any<Risk>());
        await risks.DidNotReceive().SaveRiskAsync(Arg.Any<Risk>(), Arg.Any<GovernanceOverride?>());
    }

    public static TheoryData<Exception, int, string> LateRefusals() => new()
    {
        { new PermissionInvalidException("risk_administrator", 1, "close"), StatusCodes.Status403Forbidden, GovernanceOverrideGuard.NotPermitted },
        { new InvalidOperationException("audit_logs is unavailable"), StatusCodes.Status500InternalServerError, GovernanceOverrideGuard.NotRecorded }
    };

    /// <summary>
    /// Rules 5 and 6: when the service refuses the override after the closure row was written — the grant revoked in
    /// between, or the record that could not be written — the row is removed and the close is refused.
    /// </summary>
    [Theory]
    [MemberData(nameof(LateRefusals))]
    public async Task TestARefusalAfterTheClosureRowWasWrittenRemovesIt(Exception thrown, int status, string error)
    {
        var risks = Risks(holder: true);
        risks.SaveRiskAsync(Arg.Any<Risk>(), Arg.Any<GovernanceOverride?>()).Returns(Task.FromException(thrown));

        var refusal = Refusal(await Controller(risks).CloseRisk(Closing, Body()));

        Assert.Equal((status, error), refusal);
        risks.Received(1).DeleteRiskClosure(Closing);
    }

    /// <summary>Rule 6: an ordinary close refused by Gate A still removes the closure row it wrote.</summary>
    [Fact]
    public async Task TestAnOrdinaryRefusalStillRemovesTheClosureRow()
    {
        var risks = Risks(holder: true);
        risks.SaveRiskAsync(Arg.Any<Risk>())
            .Returns(Task.FromException(new RuleBrokenException("Gate A holds.", "gate_a_non_discretionary")));

        var refusal = Refusal(await Controller(risks).CloseRisk(Closing, Body(optIn: false)));

        Assert.Equal((StatusCodes.Status422UnprocessableEntity, "gate_a_non_discretionary"), refusal);
        risks.Received(1).DeleteRiskClosure(Closing);
    }
}
