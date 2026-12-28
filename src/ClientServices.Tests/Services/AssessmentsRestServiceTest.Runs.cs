using System;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using DAL.Entities;
using Model.Assessments;
using Model.DTO;
using Model.Exceptions;
using RestSharp;
using Xunit;

namespace ClientServices.Tests.Services;

/// <summary>
/// M88 (T561, S74): the awaited run writes over the production-shaped client — the run creation and the draft save raise
/// what the server said (the parameter, <c>run_submitted</c>, <c>entity_outside_scope</c>, 404) where the viewer's calls
/// answer null, and each is sent once.
/// </summary>
public partial class AssessmentsRestServiceTest
{
    private const string RunsRoute = "/Assessments/1/runs";
    private const string RunAnswersRoute = "/Assessments/runs/5/answers";

    private static AssessmentRunDto NewRun() => new() { AssessmentId = 1, EntityId = 7, HostId = 3, Comments = "From the report", AnalystId = 99 };

    [Fact]
    public async Task TestCreateAssessmentRunAsyncSendsTheTargetAndNoAnalystAndReadsTheRun()
    {
        _strictBackend.OnPost(RunsRoute, new AssessmentRun { Id = 40, AssessmentId = 1, EntityId = 7, HostId = 3, AnalystId = 2 },
            HttpStatusCode.Created);

        var created = await Strict.CreateAssessmentRunAsync(NewRun());

        Assert.Equal((40, 2), (created.Id, created.AnalystId));
        var request = Assert.Single(_strictBackend.Requests);
        Assert.Equal($"POST {RunsRoute}", request.ToString());
        Assert.Contains("\"entityId\":7", request.Body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"hostId\":3", request.Body, StringComparison.OrdinalIgnoreCase);
        // The analyst is the session's (T561): whatever the caller put in the DTO is not sent.
        Assert.DoesNotContain("\"analystId\":99", request.Body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TestSaveRunAnswerAsyncPatchesTheAnswerAndReadsTheRow()
    {
        _strictBackend.On(Method.Patch, RunAnswersRoute,
            new AssessmentRunAnswer { Id = 9, AssessmentRunId = 5, AssessmentQuestionId = 4, AssessmentAnswerId = 2 });

        var saved = await Strict.SaveRunAnswerAsync(5, 4, "\"Sim\"", 2);

        Assert.Equal((9, 2), (saved.Id, saved.AssessmentAnswerId));
        var request = Assert.Single(_strictBackend.Requests);
        Assert.Equal($"PATCH {RunAnswersRoute}", request.ToString());
        Assert.Contains("\"assessmentAnswerId\":2", request.Body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TestCreateAssessmentRunAsyncAndTheDraftSaveSurfaceTypedRefusals()
    {
        // The run creation: an unknown entity, a host outside the scope (400, T561), an assessment outside the scope (404).
        _strictBackend.OnPost(RunsRoute, Refusal("invalid_parameter", "hostId", "The host does not exist."), HttpStatusCode.BadRequest);
        var host = await Assert.ThrowsAsync<InvalidParameterException>(() => Strict.CreateAssessmentRunAsync(NewRun()));
        Assert.Equal("hostId", host.ParameterName);
        _strictBackend.OnStatus(Method.Post, RunsRoute, HttpStatusCode.NotFound);
        await Assert.ThrowsAsync<DataNotFoundException>(() => Strict.CreateAssessmentRunAsync(NewRun()));

        // The draft save: the value refused, the run submitted, an answer naming an entity outside the scope, no run.
        _strictBackend.On(Method.Patch, RunAnswersRoute, Refusal("invalid_parameter", "answerContentJson", "Not a number."),
            HttpStatusCode.BadRequest);
        var value = await Assert.ThrowsAsync<InvalidParameterException>(() => Strict.SaveRunAnswerAsync(5, 4, "\"x\""));
        Assert.Equal("answerContentJson", value.ParameterName);
        foreach (var rule in new[] { "run_submitted", "entity_outside_scope" })
        {
            _strictBackend.On(Method.Patch, RunAnswersRoute, new { error = rule, message = "refused" }, HttpStatusCode.Conflict);
            var refused = await Assert.ThrowsAsync<RuleBrokenException>(() => Strict.SaveRunAnswerAsync(5, 4, "\"Sim\"", 2));
            Assert.Equal(rule, refused.RuleName);
        }
        _strictBackend.OnStatus(Method.Patch, RunAnswersRoute, HttpStatusCode.NotFound);
        await Assert.ThrowsAsync<DataNotFoundException>(() => Strict.SaveRunAnswerAsync(5, 4, "\"Sim\""));

        // Each write was sent once: the client never retries a refused write.
        Assert.Equal(2, _strictBackend.Requests.Count(r => r.ToString() == $"POST {RunsRoute}"));
        Assert.Equal(4, _strictBackend.Requests.Count(r => r.ToString() == $"PATCH {RunAnswersRoute}"));
    }

    [Fact]
    public async Task TestTheViewersDraftSaveStillAnswersNullOnARefusal()
    {
        // The run viewer's own call keeps its contract (T566 changes the viewer, not this wave).
        _strictBackend.On(Method.Patch, RunAnswersRoute, new { error = "run_submitted", message = "refused" }, HttpStatusCode.Conflict);

        Assert.Null(await Strict.SaveDraftAnswerAsync(5, 4, "\"Sim\""));
    }

    [Fact]
    public async Task TestAServerFailureOrNoAnswerIsACommunicationFailureNotARefusal()
    {
        _strictBackend.OnStatus(Method.Post, RunsRoute, HttpStatusCode.InternalServerError);
        await Assert.ThrowsAsync<RestComunicationException>(() => Strict.CreateAssessmentRunAsync(NewRun()));

        _strictBackend.OnTransportFailure(Method.Patch, RunAnswersRoute);
        await Assert.ThrowsAsync<RestComunicationException>(() => Strict.SaveRunAnswerAsync(5, 4, "\"Sim\""));
    }

    [Fact]
    public async Task TestARunWithoutAnAssessmentOrAnEntityIsNeverSent()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Strict.CreateAssessmentRunAsync(new AssessmentRunDto { EntityId = 7 }));
        await Assert.ThrowsAsync<ArgumentException>(() => Strict.CreateAssessmentRunAsync(new AssessmentRunDto { AssessmentId = 1 }));

        Assert.Empty(_strictBackend.Requests);
    }

    // --- T567: the submission ---------------------------------------------------------------------------------------

    private const string SubmitRoute = "/Assessments/runs/5/submit";

    [Fact]
    public async Task TestSubmitRunAsyncNamesTheFindingsShownAndReadsWhatWasCreated()
    {
        _strictBackend.OnPost(SubmitRoute, new AssessmentRunSubmission { RunId = 5, Score = 0.25, FindingIds = [71, 72], ExistingFindings = 1 });

        var done = await Strict.SubmitRunAsync(5, new[] { 21, 33 });

        Assert.Equal((5, 0.25, 1), (done.RunId, done.Score, done.ExistingFindings));
        Assert.Equal(new[] { 71, 72 }, done.FindingIds);
        var request = Assert.Single(_strictBackend.Requests);
        Assert.Equal($"POST {SubmitRoute}", request.ToString());
        Assert.Contains("\"expectedOptionIds\":[21,33]", request.Body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TestSubmitRunAsyncWithoutExpectationsSendsNone()
    {
        _strictBackend.OnPost(SubmitRoute, new AssessmentRunSubmission { RunId = 5 });

        await Strict.SubmitRunAsync(5);

        Assert.DoesNotContain("[", Assert.Single(_strictBackend.Requests).Body);
    }

    [Fact]
    public async Task TestSubmitRunAsyncSurfacesTypedRefusalsAndSendsEachOnce()
    {
        var rules = new[]
        {
            AssessmentRunSubmissionRules.RunSubmitted, AssessmentRunSubmissionRules.RunCancelled,
            AssessmentRunSubmissionRules.FindingsChanged, AssessmentRunSubmissionRules.EntityOutsideScope
        };
        foreach (var rule in rules)
        {
            _strictBackend.OnPost(SubmitRoute, new { error = rule, message = "refused" }, HttpStatusCode.Conflict);
            Assert.Equal(rule, (await Assert.ThrowsAsync<RuleBrokenException>(() => Strict.SubmitRunAsync(5))).RuleName);
        }

        _strictBackend.OnStatus(Method.Post, SubmitRoute, HttpStatusCode.NotFound);
        await Assert.ThrowsAsync<DataNotFoundException>(() => Strict.SubmitRunAsync(5));
        _strictBackend.OnPost(SubmitRoute, new { error = "permission_required" }, HttpStatusCode.Forbidden);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await Assert.ThrowsAsync<InvalidHttpRequestException>(() => Strict.SubmitRunAsync(5))).StatusCode);
        _strictBackend.OnTransportFailure(Method.Post, SubmitRoute);
        await Assert.ThrowsAsync<RestComunicationException>(() => Strict.SubmitRunAsync(5));

        Assert.Equal(rules.Length + 3, _strictBackend.Requests.Count(r => r.ToString() == $"POST {SubmitRoute}"));
    }
}
