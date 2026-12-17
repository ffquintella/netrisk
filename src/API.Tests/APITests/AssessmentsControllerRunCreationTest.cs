using System;
using System.Collections.Generic;
using API.Controllers;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Model.DTO;
using Model.Exceptions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using ServerServices.Interfaces;
using Xunit;

namespace API.Tests.APITests;

/// <summary>
/// M88 (T561, S74 Defects #2): <c>POST /Assessments/{id}/runs</c> is bound to its route — the run is created on the
/// route's assessment with the caller as analyst, whatever the body says — and an unknown entity or a host outside the
/// caller's scope is a 400 naming the argument, not a 500. Each test fails on the code before T561.
/// </summary>
[TestSubject(typeof(AssessmentsController))]
public class AssessmentsControllerRunCreationTest : BaseControllerTest
{
    private const int RouteAssessment = 1, BodyAssessment = 2;

    /// <summary>The signed-in user of the API test rig (MockedUsersService: "testUser", value 1).</summary>
    private const int Caller = 1;

    private readonly IAssessmentsService _service = Substitute.For<IAssessmentsService>();
    private readonly AssessmentsController _controller;

    public AssessmentsControllerRunCreationTest()
    {
        _service.GetRuns(RouteAssessment).Returns(new List<AssessmentRun>());
        _service.GetRuns(BodyAssessment).Returns(new List<AssessmentRun>());
        _service.CreateRun(Arg.Any<AssessmentRunDto>()).Returns(ci =>
        {
            var sent = ci.Arg<AssessmentRunDto>();
            return new AssessmentRun
            {
                Id = 30, AssessmentId = sent.AssessmentId, AnalystId = sent.AnalystId, EntityId = sent.EntityId,
                HostId = sent.HostId, Comments = sent.Comments, Status = 0
            };
        });
        _controller = ResolveController<AssessmentsController>(s => s.AddSingleton(_service));
    }

    private static AssessmentRunDto Body(int? hostId = null) => new()
    {
        AssessmentId = BodyAssessment, EntityId = 5, HostId = hostId, AnalystId = 77, Comments = "From the report"
    };

    [Fact]
    public void TestARunIsCreatedOnTheRoutesAssessmentNotTheBodys()
    {
        var result = _controller.CreateAssessmentRun(RouteAssessment, Body());

        var created = Assert.IsType<CreatedResult>(result.Result);
        var run = Assert.IsType<AssessmentRun>(created.Value);
        Assert.Equal(RouteAssessment, run.AssessmentId);
        _service.Received(1).CreateRun(Arg.Is<AssessmentRunDto>(r => r.AssessmentId == RouteAssessment && r.EntityId == 5));
        _service.DidNotReceive().CreateRun(Arg.Is<AssessmentRunDto>(r => r.AssessmentId == BodyAssessment));
        Assert.Equal($"/Assessments/{RouteAssessment}/runs/30", created.Location);
    }

    [Fact]
    public void TestTheCallerIsTheAnalystOfARunItCreates()
    {
        var result = _controller.CreateAssessmentRun(RouteAssessment, Body());

        var run = Assert.IsType<AssessmentRun>(Assert.IsType<CreatedResult>(result.Result).Value);
        Assert.Equal(Caller, run.AnalystId);
        _service.DidNotReceive().CreateRun(Arg.Is<AssessmentRunDto>(r => r.AnalystId == 77));
    }

    [Theory]
    [InlineData("entity", "entityId")]
    [InlineData("host", "hostId")]
    public void TestAnUnknownEntityOrAHostOutsideTheScopeIsABadRequestNotA500(string missing, string parameter)
    {
        // AssessmentsService.CreateRun: an entity it cannot find, or a host the caller's scope filter hides.
        _service.CreateRun(Arg.Any<AssessmentRunDto>()).Throws(new DataNotFoundException(missing, "9"));

        var result = _controller.CreateAssessmentRun(RouteAssessment, Body(hostId: 9));

        var bad = Assert.IsType<BadRequestObjectResult>(result.Result);
        var body = System.Text.Json.JsonSerializer.Serialize(bad.Value);
        Assert.Contains("\"error\":\"invalid_parameter\"", body);
        Assert.Contains($"\"ParameterName\":\"{parameter}\"", body);
    }

    [Fact]
    public void TestAnAssessmentOutsideTheScopeIsNotFoundAndNothingIsCreated()
    {
        // AssessmentsService.GetRuns throws for an assessment the caller cannot see (it is filtered out).
        _service.GetRuns(3).Throws(new DataNotFoundException("assessment", "3"));

        var result = _controller.CreateAssessmentRun(3, Body());

        Assert.IsType<NotFoundObjectResult>(result.Result);
        _service.DidNotReceive().CreateRun(Arg.Any<AssessmentRunDto>());
    }

    [Fact]
    public void TestAnyOtherFailureIsStillAServerError()
    {
        _service.CreateRun(Arg.Any<AssessmentRunDto>()).Throws(new InvalidOperationException("boom"));

        var result = _controller.CreateAssessmentRun(RouteAssessment, Body());

        var error = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(StatusCodes.Status500InternalServerError, error.StatusCode);
    }
}
