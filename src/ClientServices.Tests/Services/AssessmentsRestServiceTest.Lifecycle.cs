using System;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using DAL.Entities;
using Model.Exceptions;
using RestSharp;
using Xunit;

namespace ClientServices.Tests.Services;

/// <summary>
/// M100 (T637–T639): the awaited assessment create and delete and the awaited run delete the agent tools use — each sent
/// once, a refusal raised as what the server said (a 404 as not-found, any other status kept) and a dropped connection a
/// communication failure with no status, which the tools report as unconfirmed rather than as nothing written.
/// </summary>
public partial class AssessmentsRestServiceTest
{
    private const string AssessmentsRoute = "/Assessments";
    private const string AssessmentRoute = "/Assessments/1";
    private const string RunRoute = "/Assessments/1/runs/5";

    // ------------------------------------------------------------------------------------------ create_assessment

    [Fact]
    public async Task TestCreateAssessmentAsyncSendsTheNameAndEntityOnceAndReadsTheStoredAssessment()
    {
        _strictBackend.OnPost(AssessmentsRoute,
            new Assessment { Id = 40, Name = "Supplier review", Created = new DateTime(2026, 12, 22) }, HttpStatusCode.Created);

        var created = await Strict.CreateAssessmentAsync(new Assessment
        {
            Id = 99, Name = "Supplier review", Created = new DateTime(2020, 1, 1), EntityId = 3
        });

        Assert.Equal((40, "Supplier review"), (created.Id, created.Name));
        var request = Assert.Single(_strictBackend.Requests);
        Assert.Equal($"POST {AssessmentsRoute}", request.ToString());
        // The id and the date are the server's: what the caller put there is not sent.
        var sent = JsonSerializer.Deserialize<Assessment>(request.Body, CaseInsensitive)!;
        Assert.Equal((0, "Supplier review", (int?)3, default(DateTime)), (sent.Id, sent.Name, sent.EntityId, sent.Created));
    }

    [Fact]
    public async Task TestCreateAssessmentAsyncRefusesANamelessAssessmentWithoutSendingIt()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Strict.CreateAssessmentAsync(new Assessment { Name = " " }));
        await Assert.ThrowsAsync<ArgumentNullException>(() => Strict.CreateAssessmentAsync(null!));

        Assert.Empty(_strictBackend.Requests);
    }

    [Fact]
    public async Task TestCreateAssessmentAsyncRaisesWhatTheServerSaidAndSendsOnce()
    {
        // The server answers any failed create with a bare 500 (AssessmentsController.CreateAssessment).
        _strictBackend.OnStatus(Method.Post, AssessmentsRoute, HttpStatusCode.InternalServerError);
        var failed = await Assert.ThrowsAsync<RestComunicationException>(() =>
            Strict.CreateAssessmentAsync(new Assessment { Name = "Supplier review" }));
        _strictBackend.OnStatus(Method.Post, AssessmentsRoute, HttpStatusCode.Forbidden);
        var forbidden = await Assert.ThrowsAsync<InvalidHttpRequestException>(() =>
            Strict.CreateAssessmentAsync(new Assessment { Name = "Supplier review" }));
        _strictBackend.OnPost(AssessmentsRoute, new { error = "conflict", message = "refused" }, HttpStatusCode.Conflict);
        var conflict = await Assert.ThrowsAsync<RuleBrokenException>(() =>
            Strict.CreateAssessmentAsync(new Assessment { Name = "Supplier review" }));

        Assert.Equal(HttpStatusCode.InternalServerError, StatusOf(failed));
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Equal(Model.Assessments.AssessmentStructureRules.ConflictRule, conflict.RuleName);
        Assert.Equal(3, _strictBackend.Requests.Count);
    }

    [Fact]
    public async Task TestCreateAssessmentAsyncWithNoAnswerOrNoBodyIsACommunicationFailureWithNoStatus()
    {
        _strictBackend.OnTransportFailure(Method.Post, AssessmentsRoute);
        var dropped = await Assert.ThrowsAsync<RestComunicationException>(() =>
            Strict.CreateAssessmentAsync(new Assessment { Name = "Supplier review" }));
        _strictBackend.OnStatus(Method.Post, AssessmentsRoute, HttpStatusCode.Created);
        await Assert.ThrowsAsync<RestComunicationException>(() =>
            Strict.CreateAssessmentAsync(new Assessment { Name = "Supplier review" }));

        Assert.Null(StatusOf(dropped));
        Assert.Equal(2, _strictBackend.Requests.Count);
    }

    // ------------------------------------------------------------------------------------------ delete_assessment

    [Fact]
    public async Task TestDeleteAssessmentAsyncDeletesTheAssessmentOnceAndCompletesOnTheServersEmptyOk()
    {
        _strictBackend.OnStatus(Method.Delete, AssessmentRoute, HttpStatusCode.OK);

        await Strict.DeleteAssessmentAsync(1);

        Assert.Equal($"DELETE {AssessmentRoute}", Assert.Single(_strictBackend.Requests).ToString());
    }

    [Fact]
    public async Task TestDeleteAssessmentAsyncRaisesWhatTheServerSaidAndSendsOnce()
    {
        _strictBackend.OnStatus(Method.Delete, AssessmentRoute, HttpStatusCode.NotFound);
        await Assert.ThrowsAsync<DataNotFoundException>(() => Strict.DeleteAssessmentAsync(1));
        _strictBackend.OnStatus(Method.Delete, AssessmentRoute, HttpStatusCode.Forbidden);
        var forbidden = await Assert.ThrowsAsync<InvalidHttpRequestException>(() => Strict.DeleteAssessmentAsync(1));
        _strictBackend.OnStatus(Method.Delete, AssessmentRoute, HttpStatusCode.InternalServerError);
        var failed = await Assert.ThrowsAsync<RestComunicationException>(() => Strict.DeleteAssessmentAsync(1));
        _strictBackend.OnTransportFailure(Method.Delete, AssessmentRoute);
        var dropped = await Assert.ThrowsAsync<RestComunicationException>(() => Strict.DeleteAssessmentAsync(1));

        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Equal(HttpStatusCode.InternalServerError, StatusOf(failed));
        Assert.Null(StatusOf(dropped));
        Assert.Equal(4, _strictBackend.Requests.Count);
    }

    // -------------------------------------------------------------------------------------- delete_assessment_run

    [Fact]
    public async Task TestDeleteRunAsyncDeletesTheRunOfTheRouteAssessmentOnce()
    {
        _strictBackend.OnDelete(RunRoute, "\"Deleted ok\"");

        await Strict.DeleteRunAsync(1, 5);

        Assert.Equal($"DELETE {RunRoute}", Assert.Single(_strictBackend.Requests).ToString());
    }

    [Fact]
    public async Task TestDeleteRunAsyncRaisesARunOfAnotherAssessmentAsNotFoundAndKeepsEveryOtherStatus()
    {
        // The server answers a run another assessment holds with a 404 (AssessmentsController.DeleteAssessmentRun, M100).
        _strictBackend.OnDelete(RunRoute, "\"Assessment run not found\"", HttpStatusCode.NotFound);
        await Assert.ThrowsAsync<DataNotFoundException>(() => Strict.DeleteRunAsync(1, 5));
        _strictBackend.OnStatus(Method.Delete, RunRoute, HttpStatusCode.Forbidden);
        var forbidden = await Assert.ThrowsAsync<InvalidHttpRequestException>(() => Strict.DeleteRunAsync(1, 5));
        _strictBackend.OnStatus(Method.Delete, RunRoute, HttpStatusCode.InternalServerError);
        var failed = await Assert.ThrowsAsync<RestComunicationException>(() => Strict.DeleteRunAsync(1, 5));
        _strictBackend.OnTransportFailure(Method.Delete, RunRoute);
        var dropped = await Assert.ThrowsAsync<RestComunicationException>(() => Strict.DeleteRunAsync(1, 5));

        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Equal(HttpStatusCode.InternalServerError, StatusOf(failed));
        Assert.Null(StatusOf(dropped));
        Assert.Equal(4, _strictBackend.Requests.Count);
    }

    /// <summary>The HTTP status a communication failure carries, if any (none: the request may or may not have landed).</summary>
    private static HttpStatusCode? StatusOf(Exception ex)
    {
        for (var current = ex.InnerException; current is not null; current = current.InnerException)
            if (current is HttpRequestException { StatusCode: { } status }) return status;
        return null;
    }
}
