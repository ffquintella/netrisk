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
/// M86 (S72 D8): the read the agent tools use for the risk links of a run — the run's and each answer's, with the
/// server's hidden counts kept — and null when the server refuses or cannot be reached.
/// </summary>
[TestSubject(typeof(AssessmentsRestService))]
public class AssessmentsRestServiceRiskLinksTest : BaseServiceTest
{
    private const string Route = "/Assessments/runs/10/risk-links";

    private readonly StubRestBackend _backend = new();
    private readonly IAssessmentsService _service;

    public AssessmentsRestServiceRiskLinksTest()
    {
        _service = ResolveWith<IAssessmentsService>(_backend);
    }

    [Fact]
    public async Task TestTheRiskLinksOfARunAreReadWithTheirHiddenCounts()
    {
        _backend.OnGet(Route, new AssessmentRunRiskLinks
        {
            RunId = 10,
            Run = new AssessmentRiskLinkList { Risks = [new AssessmentLinkedRisk { RiskId = 500, Subject = "VPN" }], HiddenCount = 1 },
            Answers = [new AssessmentAnswerRiskLinks { AnswerId = 100, QuestionId = 301, HiddenCount = 2 }]
        });

        var links = await _service.GetRunRiskLinksAsync(10);

        Assert.NotNull(links);
        Assert.Equal(500, Assert.Single(links.Run.Risks).RiskId);
        Assert.Equal(1, links.Run.HiddenCount);
        var answer = Assert.Single(links.Answers);
        Assert.Equal((100, 301, 2), (answer.AnswerId, answer.QuestionId, answer.HiddenCount));
    }

    [Fact]
    public async Task TestTheRiskLinksAreNullWhenTheServerRefusesOrCannotBeReached()
    {
        _backend.OnStatus(Method.Get, Route, HttpStatusCode.NotFound);
        Assert.Null(await _service.GetRunRiskLinksAsync(10));

        _backend.OnTransportFailure(Method.Get, Route);
        Assert.Null(await _service.GetRunRiskLinksAsync(10));
    }
}
