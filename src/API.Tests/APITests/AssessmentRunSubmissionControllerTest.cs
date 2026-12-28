using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using API.Controllers;
using API.Security;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Model.Assessments;
using NSubstitute;
using ServerServices.Interfaces;
using ServerServices.Security;
using Xunit;
using M = API.Tests.Mock.MockedAssessmentRunSubmissionService;

namespace API.Tests.APITests;

/// <summary>
/// M88 (T567, S74 Defect #3): <c>POST /Assessments/runs/{runId}/submit</c> — under the assessments policy, telling the
/// service whether the caller may create findings, and each refusal onto its status code with nothing internal in it.
/// </summary>
[TestSubject(typeof(AssessmentRunSubmissionController))]
public class AssessmentRunSubmissionControllerTest : BaseControllerTest
{
    private readonly IAssessmentRunSubmissionService _service = M.Create();

    private AssessmentRunSubmissionController Controller(params Claim[] claims)
    {
        var accessor = Substitute.For<IHttpContextAccessor>();
        accessor.HttpContext.Returns(new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(claims.Prepend(new Claim(ClaimTypes.Name, "testUser")), "Basic"))
        });
        return ResolveController<AssessmentRunSubmissionController>(s => s.AddSingleton(_service).AddSingleton(accessor));
    }

    private static Claim Permission(string key) => new("Permission", key);

    private static JsonElement BodyOf(IActionResult? result) =>
        JsonSerializer.SerializeToElement(Assert.IsAssignableFrom<ObjectResult>(result).Value);

    private Task ReceivedWith(bool mayCreateFindings) => _service.Received(1).SubmitAsync(M.Open, Arg.Any<User>(), mayCreateFindings,
        Arg.Any<IReadOnlyCollection<int>?>());

    // --- who may call it --------------------------------------------------------------------------------------------

    /// <summary>Security (T567): the endpoint sits under the policy of the other run endpoints, and is never anonymous.</summary>
    [Fact]
    public void TestTheEndpointRequiresAssessmentAccess()
    {
        var type = typeof(AssessmentRunSubmissionController);

        Assert.Equal(["RequireAssessmentAccess"], type.GetCustomAttributes<AuthorizeAttribute>().Select(a => a.Policy!));
        Assert.Empty(type.GetCustomAttributes<AllowAnonymousAttribute>());
        Assert.Empty(type.GetMethod(nameof(AssessmentRunSubmissionController.Submit))!.GetCustomAttributes<AllowAnonymousAttribute>());
    }

    /// <summary>
    /// Security (T567): what a submission asks to create a finding is what <c>POST /Vulnerabilities</c> asks — read from that
    /// endpoint's own attributes, so a change there fails here.
    /// </summary>
    [Fact]
    public void TestCreatingFindingsAsksWhatTheVulnerabilityEndpointAsks()
    {
        var create = typeof(VulnerabilitiesController).GetMethods().Single(m => m.Name == nameof(VulnerabilitiesController.Create));
        var asked = typeof(VulnerabilitiesController).GetCustomAttributes<PermissionAuthorizeAttribute>()
            .Concat(create.GetCustomAttributes<PermissionAuthorizeAttribute>()).Select(a => a.Permission).Order();

        Assert.Equal(asked, new[] { AssessmentSubmissionAccess.CreateVulnerabilities, AssessmentSubmissionAccess.Vulnerabilities }.Order());
    }

    [Fact]
    public async Task TestACallerWithBothFindingPermissionsMayCreateFindings()
    {
        await Controller(Permission("assessments"), Permission("vulnerabilities"), Permission("vulnerabilities_create")).Submit(M.Open);

        await ReceivedWith(true);
    }

    [Fact]
    public async Task TestAnAdministratorMayCreateFindings()
    {
        await Controller(new Claim(ClaimTypes.Role, "Admin")).Submit(M.Open);

        await ReceivedWith(true);
    }

    /// <summary>Security (T567): the assessments permission alone, or half of the pair, creates no finding.</summary>
    [Theory]
    [InlineData("assessments")]
    [InlineData("vulnerabilities")]
    [InlineData("vulnerabilities_create")]
    public async Task TestACallerWithoutBothFindingPermissionsMayNot(string held)
    {
        await Controller(Permission("assessments"), Permission(held)).Submit(M.Open);

        await ReceivedWith(false);
        Assert.False(AssessmentSubmissionAccess.MayCreateFindings(null));
    }

    // --- answers ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestASubmissionReturnsWhatItCreated()
    {
        var result = await Controller().Submit(M.Open, new AssessmentRunSubmissionRequest { ExpectedOptionIds = [5, 6] });

        var done = Assert.IsType<AssessmentRunSubmission>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(M.Open, done.RunId);
        Assert.Equal([71, 72], done.FindingIds);
        await _service.Received(1).SubmitAsync(M.Open, Arg.Any<User>(), Arg.Any<bool>(),
            Arg.Is<IReadOnlyCollection<int>?>(ids => ids != null && ids.SequenceEqual(new[] { 5, 6 })));
    }

    [Fact]
    public async Task TestARequestWithoutABodyExpectsNothing()
    {
        await Controller().Submit(M.Open);

        await _service.Received(1).SubmitAsync(M.Open, Arg.Any<User>(), Arg.Any<bool>(), null);
    }

    [Fact]
    public async Task TestEachRefusalKeepsItsRule()
    {
        foreach (var (runId, rule) in M.RuleRuns)
            Assert.Equal(rule, BodyOf(Assert.IsType<ConflictObjectResult>((await Controller().Submit(runId)).Result)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task TestAnUnknownRunIsNotFound()
    {
        Assert.IsType<NotFoundResult>((await Controller().Submit(M.Missing)).Result);
    }

    [Fact]
    public async Task TestAMissingPermissionIsForbiddenAndNamed()
    {
        var result = Assert.IsType<ObjectResult>((await Controller().Submit(M.NoPermission)).Result);

        Assert.Equal(StatusCodes.Status403Forbidden, result.StatusCode);
        Assert.Equal("vulnerabilities_create", BodyOf(result).GetProperty("Permission").GetString());
    }

    [Fact]
    public async Task TestAnUnexpectedFailureAnswersNoDetail()
    {
        var result = Assert.IsType<StatusCodeResult>((await Controller().Submit(M.Broken)).Result);

        Assert.Equal(StatusCodes.Status500InternalServerError, result.StatusCode);
    }

    [Fact]
    public async Task TestTooManyExpectedOptionsAreRefusedBeforeAnythingIsRead()
    {
        var request = new AssessmentRunSubmissionRequest
        {
            ExpectedOptionIds = Enumerable.Range(1, AssessmentRunSubmissionRequest.MaxExpectedOptions + 1).ToList()
        };

        Assert.IsType<BadRequestObjectResult>((await Controller().Submit(M.Open, request)).Result);
        await _service.DidNotReceiveWithAnyArgs().SubmitAsync(default, default!, default);
    }
}
