using System;
using System.Net;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using ClientServices.Services;
using ClientServices.Tests.Mock;
using JetBrains.Annotations;
using Model.Assessments;
using RestSharp;
using Xunit;

namespace ClientServices.Tests.Services;

/// <summary>
/// M86 (T547, S72 D7, D10): the risk screen's read of the assessment runs citing a risk — the visible runs as the
/// server sent them, with the hidden count kept — and null when the server refuses or cannot be reached.
/// </summary>
[TestSubject(typeof(RisksRestService))]
public class RisksRestServiceAssessmentCitationsTest : BaseServiceTest
{
    private const string Route = "/Risks/500/assessment-runs";

    private readonly StubRestBackend _backend = new() { ThrowsOnErrorResponses = true };
    private readonly IRisksService _service;

    public RisksRestServiceAssessmentCitationsTest()
    {
        _service = ResolveWith<IRisksService>(_backend);
    }

    [Fact]
    public async Task TestTheRunsCitingARiskAreReadWithTheHiddenCount()
    {
        _backend.OnGet(Route, new AssessmentRunCitationList
        {
            Runs =
            [
                new AssessmentRunCitation
                {
                    RunId = 10, AssessmentId = 2, AssessmentName = "PENTEST - EXECUÇÃO EXTERNA",
                    RunDate = new DateTime(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc), EntityId = 7, EntityName = "Portal",
                    Status = (int)AssessmentStatus.Submitted, CitedByRun = true, CitingQuestionIds = [301, 302]
                }
            ],
            HiddenCount = 3
        });

        var citations = await _service.GetAssessmentRunsCitingRiskAsync(500);

        Assert.NotNull(citations);
        var run = Assert.Single(citations.Runs);
        Assert.Equal((10, 2, "PENTEST - EXECUÇÃO EXTERNA", true), (run.RunId, run.AssessmentId, run.AssessmentName, run.CitedByRun));
        Assert.Equal([301, 302], run.CitingQuestionIds);
        Assert.Equal(3, citations.HiddenCount);
    }

    [Fact]
    public async Task TestTheRunsCitingARiskAreNullWhenRefusedOrUnreachable()
    {
        _backend.OnStatus(Method.Get, Route, HttpStatusCode.NotFound);
        Assert.Null(await _service.GetAssessmentRunsCitingRiskAsync(500));

        _backend.OnStatus(Method.Get, Route, HttpStatusCode.Forbidden);
        Assert.Null(await _service.GetAssessmentRunsCitingRiskAsync(500));

        _backend.OnTransportFailure(Method.Get, Route);
        Assert.Null(await _service.GetAssessmentRunsCitingRiskAsync(500));
    }
}
