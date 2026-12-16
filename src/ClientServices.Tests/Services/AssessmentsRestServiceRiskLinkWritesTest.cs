using System.Net;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using ClientServices.Services;
using ClientServices.Tests.Mock;
using JetBrains.Annotations;
using Model.Assessments;
using Model.Exceptions;
using RestSharp;
using Xunit;

namespace ClientServices.Tests.Services;

/// <summary>
/// M86 (T546, S72 D2, D6, D10, D11): the run viewer's risk-link calls — the two list reads, link and unlink on the run
/// and on an answer, and create-from-answer — over the production-shaped client (<c>ThrowsOnErrorResponses</c>), so a
/// refusal reaches the screen as the exception its message is chosen by and a write is sent exactly once.
/// </summary>
[TestSubject(typeof(AssessmentsRestService))]
public class AssessmentsRestServiceRiskLinkWritesTest : BaseServiceTest
{
    private const string RunRisks = "/Assessments/runs/10/risks";
    private const string RunRisk = "/Assessments/runs/10/risks/500";
    private const string AnswerRisks = "/Assessments/runs/10/answers/100/risks";
    private const string AnswerRisk = "/Assessments/runs/10/answers/100/risks/500";
    private const string CreateRoute = "/Assessments/runs/10/answers/100/risks/create";

    private readonly StubRestBackend _backend = new() { ThrowsOnErrorResponses = true };
    private readonly IAssessmentsService _service;

    public AssessmentsRestServiceRiskLinkWritesTest()
    {
        _service = ResolveWith<IAssessmentsService>(_backend);
    }

    private static object Refusal(string error, string? parameterName, string message) =>
        new { error, parameterName, message };

    private static AssessmentLinkedRisk Linked(int id, string subject) =>
        new() { RiskId = id, Subject = subject, Status = "New" };

    [Fact]
    public async Task TestTheRunsOwnLinksAreReadWithTheHiddenCount()
    {
        _backend.OnGet(RunRisks, new AssessmentRiskLinkList { Risks = [Linked(500, "VPN")], HiddenCount = 2 });

        var list = await _service.GetRunRisksAsync(10);

        Assert.NotNull(list);
        Assert.Equal(500, Assert.Single(list.Risks).RiskId);
        Assert.Equal(2, list.HiddenCount);
    }

    [Fact]
    public async Task TestTheRunsOwnLinksAreNullWhenRefusedOrUnreachable()
    {
        _backend.OnStatus(Method.Get, RunRisks, HttpStatusCode.NotFound);
        Assert.Null(await _service.GetRunRisksAsync(10));

        _backend.OnTransportFailure(Method.Get, RunRisks);
        Assert.Null(await _service.GetRunRisksAsync(10));
    }

    [Fact]
    public async Task TestAnAnswersLinksAreReadFromItsRoute()
    {
        _backend.OnGet(AnswerRisks, new AssessmentRiskLinkList { Risks = [Linked(501, "Exposed RDP")], HiddenCount = 1 });

        var list = await _service.GetAnswerRisksAsync(10, 100);

        Assert.NotNull(list);
        Assert.Equal((501, 1), (Assert.Single(list.Risks).RiskId, list.HiddenCount));

        _backend.OnStatus(Method.Get, AnswerRisks, HttpStatusCode.Forbidden);
        Assert.Null(await _service.GetAnswerRisksAsync(10, 100));
    }

    [Fact]
    public async Task TestLinkingARiskToTheRunPostsTheRouteAndReturnsTheLink()
    {
        _backend.OnPost(RunRisk, Linked(500, "VPN"));

        var linked = await _service.LinkRunRiskAsync(10, 500);

        Assert.Equal((500, "VPN"), (linked.RiskId, linked.Subject));
        Assert.True(_backend.Sent(Method.Post, RunRisk));
        Assert.Single(_backend.Requests);
    }

    [Fact]
    public async Task TestARefusedRiskIsAnInvalidParameterNamingRiskId()
    {
        _backend.OnPost(RunRisk, Refusal("invalid_parameter", "riskId", AssessmentRiskLinkRules.RiskNotLinkableMessage),
            HttpStatusCode.BadRequest);

        var error = await Assert.ThrowsAsync<InvalidParameterException>(() => _service.LinkRunRiskAsync(10, 500));

        Assert.Equal("riskId", error.ParameterName);
    }

    [Fact]
    public async Task TestARiskOutsideTheScopeIsARuleBrokenCarryingTheRule()
    {
        _backend.OnPost(AnswerRisk, Refusal(AssessmentRiskLinkRules.RiskOutsideScopeRule, null,
            AssessmentRiskLinkRules.RiskOutsideScopeMessage), HttpStatusCode.Conflict);

        var error = await Assert.ThrowsAsync<RuleBrokenException>(() => _service.LinkAnswerRiskAsync(10, 100, 500));

        Assert.Equal(AssessmentRiskLinkRules.RiskOutsideScopeRule, error.RuleName);
    }

    [Fact]
    public async Task TestAForbiddenWriteKeepsItsStatus()
    {
        _backend.OnStatus(Method.Post, RunRisk, HttpStatusCode.Forbidden);

        var error = await Assert.ThrowsAsync<InvalidHttpRequestException>(() => _service.LinkRunRiskAsync(10, 500));

        Assert.Equal(HttpStatusCode.Forbidden, error.StatusCode);
    }

    [Fact]
    public async Task TestAFailedWriteIsACommunicationErrorAndIsNotRetried()
    {
        _backend.OnStatus(Method.Post, RunRisk, HttpStatusCode.InternalServerError);
        await Assert.ThrowsAsync<RestComunicationException>(() => _service.LinkRunRiskAsync(10, 500));
        Assert.Single(_backend.Requests);

        _backend.OnTransportFailure(Method.Post, RunRisk);
        await Assert.ThrowsAsync<RestComunicationException>(() => _service.LinkRunRiskAsync(10, 500));
    }

    [Fact]
    public async Task TestUnlinkingFromTheRunDeletesTheRouteAndSurfacesNotFound()
    {
        _backend.OnStatus(Method.Delete, RunRisk, HttpStatusCode.OK);
        await _service.UnlinkRunRiskAsync(10, 500);
        Assert.True(_backend.Sent(Method.Delete, RunRisk));

        _backend.OnStatus(Method.Delete, RunRisk, HttpStatusCode.NotFound);
        await Assert.ThrowsAsync<DataNotFoundException>(() => _service.UnlinkRunRiskAsync(10, 500));
    }

    [Fact]
    public async Task TestUnlinkingFromAnAnswerDeletesItsRouteAndSurfacesTheScopeRefusal()
    {
        _backend.OnStatus(Method.Delete, AnswerRisk, HttpStatusCode.OK);
        await _service.UnlinkAnswerRiskAsync(10, 100, 500);
        Assert.True(_backend.Sent(Method.Delete, AnswerRisk));

        _backend.OnDelete(AnswerRisk, Refusal(AssessmentRiskLinkRules.RiskOutsideScopeRule, null,
            AssessmentRiskLinkRules.RiskOutsideScopeMessage), HttpStatusCode.Conflict);
        var error = await Assert.ThrowsAsync<RuleBrokenException>(() => _service.UnlinkAnswerRiskAsync(10, 100, 500));
        Assert.Equal(AssessmentRiskLinkRules.RiskOutsideScopeRule, error.RuleName);
    }

    [Fact]
    public async Task TestLinkingToAnAnswerPostsItsRoute()
    {
        _backend.OnPost(AnswerRisk, Linked(500, "VPN"));

        var linked = await _service.LinkAnswerRiskAsync(10, 100, 500);

        Assert.Equal(500, linked.RiskId);
        Assert.True(_backend.Sent(Method.Post, AnswerRisk));
    }

    [Fact]
    public async Task TestCreatingARiskFromAnAnswerSendsTheRequestAndReturnsTheNewLink()
    {
        _backend.OnPost(CreateRoute, Linked(777, "Houveram achados críticos?"), HttpStatusCode.Created);

        var linked = await _service.CreateRiskFromAnswerAsync(10, 100,
            new AssessmentRiskFromAnswerRequest { Subject = "Houveram achados críticos?", CategoryId = 3, SourceId = 4 });

        Assert.Equal(777, linked.RiskId);
        var body = _backend.LastRequest.Body;
        Assert.Contains("\"categoryId\":3", body);
        Assert.Contains("\"sourceId\":4", body);
        Assert.Contains("\"subject\":", body);
    }

    [Fact]
    public async Task TestARefusedCategoryIsAnInvalidParameterNamingIt()
    {
        _backend.OnPost(CreateRoute, Refusal("invalid_parameter", "categoryId", "No such category."), HttpStatusCode.BadRequest);

        var error = await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _service.CreateRiskFromAnswerAsync(10, 100, new AssessmentRiskFromAnswerRequest { CategoryId = 99, SourceId = 4 }));

        Assert.Equal("categoryId", error.ParameterName);
    }

    /// <summary>
    /// S72 D11: the risk was created and not linked — a 409 <c>risk_created_not_linked</c> with the new risk's id — reaches
    /// the run viewer as its own typed refusal carrying that id, sent once, so the screen can say so instead of inviting a
    /// second create.
    /// </summary>
    [Fact]
    public async Task TestACreatedRiskThatCouldNotBeLinkedIsATypedRefusalCarryingItsId()
    {
        _backend.OnPost(CreateRoute, new
        {
            error = AssessmentRiskLinkRules.RiskCreatedNotLinkedRule, message = AssessmentRiskLinkRules.RiskCreatedNotLinkedMessage,
            riskId = 701
        }, HttpStatusCode.Conflict);

        var error = await Assert.ThrowsAsync<AssessmentRiskCreatedNotLinkedException>(() =>
            _service.CreateRiskFromAnswerAsync(10, 100, new AssessmentRiskFromAnswerRequest { CategoryId = 3, SourceId = 4 }));

        Assert.Equal(701, error.RiskId);
        Assert.Equal(AssessmentRiskLinkRules.RiskCreatedNotLinkedRule, error.RuleName);
        Assert.Single(_backend.Requests);
    }

    /// <summary>A 409 naming the rule without a usable id is still a refusal, not a fabricated risk id.</summary>
    [Fact]
    public async Task TestACreatedNotLinkedRefusalWithoutAnIdStaysARuleBroken()
    {
        _backend.OnPost(CreateRoute, Refusal(AssessmentRiskLinkRules.RiskCreatedNotLinkedRule, null, "x"),
            HttpStatusCode.Conflict);

        var error = await Assert.ThrowsAsync<RuleBrokenException>(() =>
            _service.CreateRiskFromAnswerAsync(10, 100, new AssessmentRiskFromAnswerRequest { CategoryId = 3, SourceId = 4 }));

        Assert.Equal(AssessmentRiskLinkRules.RiskCreatedNotLinkedRule, error.RuleName);
    }
}
