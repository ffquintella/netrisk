using System.Linq;
using System.Net;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using ClientServices.Services;
using ClientServices.Tests.Mock;
using JetBrains.Annotations;
using Model.Exceptions;
using RestSharp;
using Xunit;

namespace ClientServices.Tests.Services;

/// <summary>
/// T627 (S80): the awaited risk deletion the agent's <c>delete_risk</c> calls, over the production-shaped client. The risk
/// is deleted first and its score after it, each sent once; a refusal of the risk is the exception of its status and
/// deletes no score; a score that cannot go after the risk did is logged, never reported as a failed deletion.
/// </summary>
[TestSubject(typeof(RisksRestService))]
public class RiskDeleteRestServiceTest : BaseServiceTest
{
    private const string Risk = "/Risks/12";
    private const string Score = "/Risks/12/Scoring";

    private readonly StubRestBackend _backend = new() { ThrowsOnErrorResponses = true };
    private readonly IRisksService _risks;

    public RiskDeleteRestServiceTest()
    {
        _risks = ResolveWith<IRisksService>(_backend);
    }

    [Fact]
    public async Task TestDeletingARiskDeletesTheRiskThenItsScoreEachOnce()
    {
        _backend.OnStatus(Method.Delete, Risk, HttpStatusCode.OK);
        _backend.OnStatus(Method.Delete, Score, HttpStatusCode.OK);

        await _risks.DeleteRiskAsync(12);

        Assert.Equal(new[] { "DELETE " + Risk, "DELETE " + Score },
            _backend.Requests.Select(r => r.Method.ToUpperInvariant() + " " + r.Path));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task TestAScoreThatCannotGoAfterTheRiskDidLeavesTheDeletionStanding(HttpStatusCode status)
    {
        _backend.OnStatus(Method.Delete, Risk, HttpStatusCode.OK);
        _backend.OnStatus(Method.Delete, Score, status);

        await _risks.DeleteRiskAsync(12);

        Assert.Equal(2, _backend.Requests.Count);
    }

    [Fact]
    public async Task TestAScoreDeletionThatNeverReachesTheServerLeavesTheDeletionStanding()
    {
        _backend.OnStatus(Method.Delete, Risk, HttpStatusCode.OK);
        _backend.OnTransportFailure(Method.Delete, Score);

        await _risks.DeleteRiskAsync(12);

        Assert.True(_backend.Sent(Method.Delete, Score));
    }

    [Fact]
    public async Task TestARefusedRiskDeletionIsTheExceptionOfItsStatusAndDeletesNoScore()
    {
        _backend.OnStatus(Method.Delete, Risk, HttpStatusCode.NotFound);
        await Assert.ThrowsAsync<DataNotFoundException>(() => _risks.DeleteRiskAsync(12));

        // RisksController.Delete: a Gate A condition answers 422 with the rule's name (Stage 9.5).
        _backend.On(Method.Delete, Risk, new { error = "gate_a", message = "server text" }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("gate_a", (await Assert.ThrowsAsync<RuleBrokenException>(() => _risks.DeleteRiskAsync(12))).RuleName);

        _backend.OnStatus(Method.Delete, Risk, HttpStatusCode.Forbidden);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await Assert.ThrowsAsync<InvalidHttpRequestException>(() => _risks.DeleteRiskAsync(12))).StatusCode);

        _backend.OnStatus(Method.Delete, Risk, HttpStatusCode.InternalServerError);
        await Assert.ThrowsAsync<RestComunicationException>(() => _risks.DeleteRiskAsync(12));

        _backend.OnTransportFailure(Method.Delete, Risk);
        await Assert.ThrowsAsync<RestComunicationException>(() => _risks.DeleteRiskAsync(12));

        // One request per call, and never the score: a write is not retried, and a risk still there keeps its score.
        Assert.Equal(5, _backend.Requests.Count);
        Assert.False(_backend.Sent(Method.Delete, Score));
    }
}
