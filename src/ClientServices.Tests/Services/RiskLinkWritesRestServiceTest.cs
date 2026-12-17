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
/// M89 (T576, T578, S76 D2, D4): the client calls the agent's risk-link tools add — a finding's link to one risk, made or
/// removed over <c>/Vulnerabilities/{id}/Risks/{riskId}</c>, and a risk's entity association removed over
/// <c>DELETE /Risks/{id}/Entity</c> — over the production-shaped client (<c>ThrowsOnErrorResponses</c>): each write is
/// sent exactly once, and a refusal arrives as the exception the agent tool maps by type, never as a success.
/// </summary>
[TestSubject(typeof(VulnerabilitiesRestService))]
public class RiskLinkWritesRestServiceTest : BaseServiceTest
{
    private const string FindingRisk = "/Vulnerabilities/7/Risks/12";
    private const string RiskEntity = "/Risks/12/Entity";

    private readonly StubRestBackend _backend = new() { ThrowsOnErrorResponses = true };
    private readonly IVulnerabilitiesService _findings;
    private readonly IRisksService _risks;

    public RiskLinkWritesRestServiceTest()
    {
        _findings = ResolveWith<IVulnerabilitiesService>(_backend);
        _risks = ResolveWith<IRisksService>(_backend);
    }

    [Fact]
    public async Task TestLinkingARiskToAFindingPostsThePairOnceAndTellsANewLinkFromAnExistingOne()
    {
        _backend.OnStatus(Method.Post, FindingRisk, HttpStatusCode.Created);
        Assert.True(await _findings.LinkRiskAsync(7, 12));
        Assert.True(_backend.Sent(Method.Post, FindingRisk));
        Assert.Single(_backend.Requests);

        _backend.OnStatus(Method.Post, FindingRisk, HttpStatusCode.OK); // already linked: nothing written
        Assert.False(await _findings.LinkRiskAsync(7, 12));
    }

    [Fact]
    public async Task TestUnlinkingARiskFromAFindingDeletesThePair()
    {
        _backend.OnStatus(Method.Delete, FindingRisk, HttpStatusCode.OK);

        await _findings.UnlinkRiskAsync(7, 12);

        Assert.True(_backend.Sent(Method.Delete, FindingRisk));
        Assert.Single(_backend.Requests);
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("DELETE")]
    public async Task TestAFindingLinkRefusalIsTheExceptionOfItsStatus(string verb)
    {
        var method = verb == "POST" ? Method.Post : Method.Delete;
        Task Call() => verb == "POST" ? _findings.LinkRiskAsync(7, 12) : _findings.UnlinkRiskAsync(7, 12);

        // 400: a risk the caller cannot see, missing or outside the scope (one answer, S76 D7).
        _backend.On(method, FindingRisk, new { error = "invalid_parameter", parameterName = "riskId", message = "server text" },
            HttpStatusCode.BadRequest);
        Assert.Equal("riskId", (await Assert.ThrowsAsync<InvalidParameterException>(Call)).ParameterName);

        _backend.OnStatus(method, FindingRisk, HttpStatusCode.NotFound);
        await Assert.ThrowsAsync<DataNotFoundException>(Call);

        _backend.OnStatus(method, FindingRisk, HttpStatusCode.Forbidden);
        Assert.Equal(HttpStatusCode.Forbidden, (await Assert.ThrowsAsync<InvalidHttpRequestException>(Call)).StatusCode);

        _backend.OnStatus(method, FindingRisk, HttpStatusCode.InternalServerError);
        await Assert.ThrowsAsync<RestComunicationException>(Call);

        _backend.OnTransportFailure(method, FindingRisk);
        await Assert.ThrowsAsync<RestComunicationException>(Call);
        Assert.Equal(5, _backend.Requests.Count); // one request per call: a write is never retried
    }

    [Fact]
    public async Task TestRemovingARisksEntitySendsTheEntityInTheBodyOfTheDelete()
    {
        _backend.OnStatus(Method.Delete, RiskEntity, HttpStatusCode.OK);

        await _risks.RemoveEntityFromRiskAsync(12, 4);

        Assert.True(_backend.Sent(Method.Delete, RiskEntity));
        Assert.Equal("4", _backend.LastRequest.Body.Trim()); // RisksController.DeleteRiskEntity reads [FromBody] int
        Assert.Single(_backend.Requests);
    }

    [Fact]
    public async Task TestARefusedEntityRemovalIsTheExceptionOfItsStatus()
    {
        _backend.OnStatus(Method.Delete, RiskEntity, HttpStatusCode.NotFound);
        await Assert.ThrowsAsync<DataNotFoundException>(() => _risks.RemoveEntityFromRiskAsync(12, 4));

        _backend.OnStatus(Method.Delete, RiskEntity, HttpStatusCode.Forbidden);
        var forbidden = await Assert.ThrowsAsync<InvalidHttpRequestException>(() => _risks.RemoveEntityFromRiskAsync(12, 4));
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        _backend.OnStatus(Method.Delete, RiskEntity, HttpStatusCode.InternalServerError);
        await Assert.ThrowsAsync<RestComunicationException>(() => _risks.RemoveEntityFromRiskAsync(12, 4));

        _backend.OnTransportFailure(Method.Delete, RiskEntity);
        await Assert.ThrowsAsync<RestComunicationException>(() => _risks.RemoveEntityFromRiskAsync(12, 4));
        Assert.Equal(4, _backend.Requests.Count);
    }
}
