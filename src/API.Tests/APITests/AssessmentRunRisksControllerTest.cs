using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using API.Controllers;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Model.Assessments;
using NSubstitute;
using ServerServices.Interfaces;
using Xunit;
using M = API.Tests.Mock.MockedAssessmentRiskLinksService;

namespace API.Tests.APITests;

/// <summary>
/// M86 (T545, S72 D7) — the risk-link endpoints of an assessment run and of its answers, and the risk's side: each
/// answers its happy path, each domain exception maps onto its status code (400 <c>riskId</c>, 404, 409
/// <c>risk_outside_scope</c>, 500), and each carries the policies S72 D7 and D9 name.
/// </summary>
[TestSubject(typeof(AssessmentRunRisksController))]
public class AssessmentRunRisksControllerTest : BaseControllerTest
{
    private readonly IAssessmentRiskLinksService _service = M.Create();
    private readonly AssessmentRunRisksController _controller;

    public AssessmentRunRisksControllerTest()
    {
        _controller = ResolveController<AssessmentRunRisksController>(s => s.AddSingleton(_service));
    }

    private static int StatusOf(IActionResult? result) => result switch
    {
        ObjectResult o => o.StatusCode ?? 200,
        StatusCodeResult s => s.StatusCode,
        _ => -1
    };

    private static string[] PoliciesOf(string action) =>
        typeof(AssessmentRunRisksController).GetMethod(action)!.GetCustomAttributes<AuthorizeAttribute>()
            .Select(a => a.Policy!).ToArray();

    // --- policies ---------------------------------------------------------------------------------------------------

    /// <summary>Security (S72 D7): every action sits under the class-level assessments policy, and none is anonymous.</summary>
    [Fact]
    public void TestEveryActionRequiresAssessmentAccess()
    {
        var type = typeof(AssessmentRunRisksController);

        Assert.Contains(type.GetCustomAttributes<AuthorizeAttribute>(), a => a.Policy == "RequireAssessmentAccess");
        Assert.Empty(type.GetCustomAttributes<AllowAnonymousAttribute>());
        Assert.All(type.GetMethods(), m => Assert.Empty(m.GetCustomAttributes<AllowAnonymousAttribute>()));
    }

    /// <summary>
    /// Security (S72 D9): a write over an existing risk also needs the risk register's read policy, and creating one the
    /// risk submission policy — the same gates <c>GET /Risks/{id}</c> and <c>POST /Risks</c> apply.
    /// </summary>
    [Fact]
    public void TestEveryRiskWriteAlsoRequiresTheRiskPolicy()
    {
        foreach (var write in new[] { "LinkRunRisk", "UnlinkRunRisk", "LinkAnswerRisk", "UnlinkAnswerRisk" })
            Assert.Equal(["RequireRiskmanagement"], PoliciesOf(write));
        Assert.Equal(["RequireSubmitRisk"], PoliciesOf(nameof(AssessmentRunRisksController.CreateRiskFromAnswer)));

        foreach (var read in new[] { "GetRunRiskLinks", "GetRunRisks", "GetAnswerRisks" })
            Assert.Empty(PoliciesOf(read));
    }

    /// <summary>Security (S72 D7): the risk's side is under the risk controller's own risk-read policy.</summary>
    [Fact]
    public void TestTheRiskSideRequiresTheRiskPolicy()
    {
        var action = typeof(RisksController).GetMethod(nameof(RisksController.GetAssessmentRunsCitingRisk))!;

        Assert.Contains(action.GetCustomAttributes<AuthorizeAttribute>(), a => a.Policy == "RequireRiskmanagement");
        Assert.Empty(action.GetCustomAttributes<AllowAnonymousAttribute>());
    }

    // --- reads ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestGetRunRiskLinksReturnsTheRunAndItsAnswers()
    {
        var result = await _controller.GetRunRiskLinks(M.Open);

        var links = Assert.IsType<AssessmentRunRiskLinks>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(M.Open, links.RunId);
        Assert.Equal(1, links.Run.HiddenCount);
        Assert.Equal(100, Assert.Single(links.Answers).AnswerId);
    }

    [Fact]
    public async Task TestGetRunRisksAndGetAnswerRisksReturnTheList()
    {
        var run = await _controller.GetRunRisks(M.Open);
        var answer = await _controller.GetAnswerRisks(M.Open, 100);

        Assert.Equal(500, Assert.Single(Assert.IsType<AssessmentRiskLinkList>(
            Assert.IsType<OkObjectResult>(run.Result).Value).Risks).RiskId);
        Assert.Equal(1, Assert.IsType<AssessmentRiskLinkList>(Assert.IsType<OkObjectResult>(answer.Result).Value).HiddenCount);
        await _service.Received(1).GetAnswerRisksAsync(M.Open, 100);
    }

    // --- writes -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestLinkRunRiskReturnsTheLink()
    {
        var result = await _controller.LinkRunRisk(M.Open, 501);

        Assert.Equal(501, Assert.IsType<AssessmentLinkedRisk>(Assert.IsType<OkObjectResult>(result.Result).Value).RiskId);
        await _service.Received(1).LinkRunRiskAsync(M.Open, 501, Arg.Any<User>());
    }

    [Fact]
    public async Task TestLinkAnswerRiskReturnsTheLink()
    {
        var result = await _controller.LinkAnswerRisk(M.Open, 100, 502);

        Assert.Equal(502, Assert.IsType<AssessmentLinkedRisk>(Assert.IsType<OkObjectResult>(result.Result).Value).RiskId);
        await _service.Received(1).LinkAnswerRiskAsync(M.Open, 100, 502, Arg.Any<User>());
    }

    [Fact]
    public async Task TestUnlinkRunRiskAndUnlinkAnswerRiskAnswerOk()
    {
        Assert.IsType<OkResult>(await _controller.UnlinkRunRisk(M.Open, 500));
        Assert.IsType<OkResult>(await _controller.UnlinkAnswerRisk(M.Open, 100, 500));

        await _service.Received(1).UnlinkRunRiskAsync(M.Open, 500);
        await _service.Received(1).UnlinkAnswerRiskAsync(M.Open, 100, 500);
    }

    [Fact]
    public async Task TestCreateRiskFromAnswerIsCreated()
    {
        var request = new AssessmentRiskFromAnswerRequest { CategoryId = 1, SourceId = 1 };

        var result = await _controller.CreateRiskFromAnswer(M.Open, 100, request);

        var created = Assert.IsType<CreatedResult>(result.Result);
        Assert.Equal("Risks/700", created.Location);
        Assert.Equal(700, Assert.IsType<AssessmentLinkedRisk>(created.Value).RiskId);
        await _service.Received(1).CreateRiskFromAnswerAsync(M.Open, 100, request, Arg.Any<User>());
    }

    [Fact]
    public async Task TestCreateRiskFromAnswerWithoutABodyIsABadRequest()
    {
        var result = await _controller.CreateRiskFromAnswer(M.Open, 100, null);

        Assert.Equal(StatusCodes.Status400BadRequest, StatusOf(result.Result));
        await _service.DidNotReceiveWithAnyArgs().CreateRiskFromAnswerAsync(0, 0, null!, null!);
    }

    // --- error mapping ----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(M.Invalid, StatusCodes.Status400BadRequest)]
    [InlineData(M.Missing, StatusCodes.Status404NotFound)]
    [InlineData(M.OutsideScope, StatusCodes.Status409Conflict)]
    [InlineData(M.Broken, StatusCodes.Status500InternalServerError)]
    public async Task TestEveryActionMapsFailures(int runId, int status)
    {
        var request = new AssessmentRiskFromAnswerRequest { CategoryId = 1, SourceId = 1 };

        Assert.Equal(status, StatusOf((await _controller.GetRunRiskLinks(runId)).Result));
        Assert.Equal(status, StatusOf((await _controller.GetRunRisks(runId)).Result));
        Assert.Equal(status, StatusOf((await _controller.LinkRunRisk(runId, 500)).Result));
        Assert.Equal(status, StatusOf(await _controller.UnlinkRunRisk(runId, 500)));
        Assert.Equal(status, StatusOf((await _controller.GetAnswerRisks(runId, 100)).Result));
        Assert.Equal(status, StatusOf((await _controller.LinkAnswerRisk(runId, 100, 500)).Result));
        Assert.Equal(status, StatusOf(await _controller.UnlinkAnswerRisk(runId, 100, 500)));
        Assert.Equal(status, StatusOf((await _controller.CreateRiskFromAnswer(runId, 100, request)).Result));
    }

    /// <summary>S72 D2, D7: a refused risk is a 400 <c>invalid_parameter</c> naming <c>riskId</c>.</summary>
    [Fact]
    public async Task TestARefusedRiskIsABadRequestNamingRiskId()
    {
        var result = await _controller.LinkRunRisk(M.Invalid, 600);

        var bad = Assert.IsType<BadRequestObjectResult>(result.Result);
        var json = JsonSerializer.Serialize(bad.Value);
        Assert.Contains("\"error\":\"invalid_parameter\"", json);
        Assert.Contains("\"ParameterName\":\"riskId\"", json);
    }

    /// <summary>Security (S72 D6): a write over a risk outside the caller's scope is a 409 naming the rule.</summary>
    [Fact]
    public async Task TestAWriteOverARiskOutsideTheCallersScopeIsAConflict()
    {
        var run = await _controller.UnlinkRunRisk(M.OutsideScope, 600);
        var answer = await _controller.UnlinkAnswerRisk(M.OutsideScope, 100, 600);

        foreach (var result in new[] { run, answer })
        {
            var conflict = Assert.IsType<ConflictObjectResult>(result);
            Assert.Contains($"\"error\":\"{AssessmentRiskLinkRules.RiskOutsideScopeRule}\"",
                JsonSerializer.Serialize(conflict.Value));
        }
    }

    /// <summary>
    /// S72 D11: a risk created and then not linked is a 409 <c>risk_created_not_linked</c> carrying the new risk's id —
    /// never the 404 the cause would map to, which invites a retry that creates the risk twice — and is not logged as an
    /// unknown error.
    /// </summary>
    [Fact]
    public async Task TestACreatedRiskThatCouldNotBeLinkedIsAConflictCarryingItsId()
    {
        var request = new AssessmentRiskFromAnswerRequest { CategoryId = 1, SourceId = 1 };

        var result = await _controller.CreateRiskFromAnswer(M.CreatedNotLinked, 100, request);

        var conflict = Assert.IsType<ConflictObjectResult>(result.Result);
        var json = JsonSerializer.Serialize(conflict.Value);
        Assert.Contains($"\"error\":\"{AssessmentRiskLinkRules.RiskCreatedNotLinkedRule}\"", json);
        Assert.Contains($"\"riskId\":{M.OrphanRisk}", json);
        Assert.DoesNotContain("98", json);
    }

    // --- the risk's side --------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(M.Open, StatusCodes.Status200OK)]
    [InlineData(M.Missing, StatusCodes.Status404NotFound)]
    [InlineData(M.Broken, StatusCodes.Status500InternalServerError)]
    public async Task TestGetAssessmentRunsCitingRisk(int riskId, int status)
    {
        var risks = _serviceProvider.GetRequiredService<RisksController>();

        var result = await risks.GetAssessmentRunsCitingRisk(riskId, _service);

        Assert.Equal(status, StatusOf(result.Result));
        if (status == StatusCodes.Status200OK)
        {
            var list = Assert.IsType<AssessmentRunCitationList>(((OkObjectResult)result.Result!).Value);
            Assert.Equal(2, list.HiddenCount);
            Assert.True(Assert.Single(list.Runs).CitedByRun);
        }
    }
}
