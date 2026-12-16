using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using API.Controllers;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Model.Assessments;
using Model.Exceptions;
using NSubstitute;
using ServerServices.Interfaces;
using Xunit;

namespace API.Tests.APITests;

/// <summary>
/// M87 (T549, S73 D6): <c>GET /Assessments/{id}/structure/usage</c> — the counts the service reads, 404 for an assessment
/// outside the caller's scope, 500 for a failure, under the controller's assessment policy.
/// </summary>
[TestSubject(typeof(AssessmentsController))]
public class AssessmentsControllerStructureUsageTest : BaseControllerTest
{
    private const int AssessmentId = 1, OutOfScope = 2, Failing = 3;

    private readonly IAssessmentsService _service = Substitute.For<IAssessmentsService>();
    private readonly AssessmentsController _controller;

    public AssessmentsControllerStructureUsageTest()
    {
        _service.GetStructureUsageAsync(AssessmentId).Returns(new AssessmentStructureUsage
        {
            AssessmentId = AssessmentId,
            Runs = new AssessmentRunTotals { Total = 3, Open = 1, Submitted = 2 },
            Questions =
            [
                new AssessmentQuestionUsage
                {
                    QuestionId = 10, Answers = 4, Runs = 3, SubmittedRuns = 2, EvidenceFiles = 1, RiskLinks = 1,
                    Options = [new AssessmentOptionUsage { OptionId = 100, Chosen = 2, Runs = 2, SubmittedRuns = 1, PendingRisks = 1 }]
                }
            ]
        });
        _service.GetStructureUsageAsync(OutOfScope)
            .Returns<Task<AssessmentStructureUsage>>(_ => throw new DataNotFoundException("assessments", OutOfScope.ToString()));
        _service.GetStructureUsageAsync(Failing)
            .Returns<Task<AssessmentStructureUsage>>(_ => throw new InvalidOperationException("boom"));

        _controller = ResolveController<AssessmentsController>(s => s.AddSingleton(_service));
    }

    [Fact]
    public async Task TestTheUsageTheServiceReadsIsReturned()
    {
        var result = await _controller.GetStructureUsage(AssessmentId);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var usage = Assert.IsType<AssessmentStructureUsage>(ok.Value);
        Assert.Equal((3, 1, 2), (usage.Runs.Total, usage.Runs.Open, usage.Runs.Submitted));
        var question = Assert.Single(usage.Questions);
        Assert.Equal((10, 4, 1), (question.QuestionId, question.Answers, question.RiskLinks));
        Assert.Equal(1, Assert.Single(question.Options).PendingRisks);
    }

    [Fact]
    public async Task TestTheUsageOfAnAssessmentOutsideTheCallersScopeIsNotFound()
    {
        var result = await _controller.GetStructureUsage(OutOfScope);

        Assert.IsType<NotFoundObjectResult>(result.Result);
    }

    [Fact]
    public async Task TestAFailedUsageReadIsAServerError()
    {
        var result = await _controller.GetStructureUsage(Failing);

        var error = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(StatusCodes.Status500InternalServerError, error.StatusCode);
    }

    [Fact]
    public void TestTheUsageRouteIsAGetUnderTheAssessmentPolicy()
    {
        var action = typeof(AssessmentsController).GetMethod(nameof(AssessmentsController.GetStructureUsage))!;

        Assert.Equal("{assessmentId}/structure/usage", action.GetCustomAttribute<RouteAttribute>()?.Template);
        Assert.NotNull(action.GetCustomAttribute<HttpGetAttribute>());
        Assert.Null(action.GetCustomAttribute<AllowAnonymousAttribute>());
        Assert.Contains(typeof(AssessmentsController).GetCustomAttributes<AuthorizeAttribute>(),
            a => a.Policy == "RequireAssessmentAccess");
    }
}
