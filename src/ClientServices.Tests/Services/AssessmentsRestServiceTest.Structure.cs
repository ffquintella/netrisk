using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using ClientServices.Tests.Mock;
using DAL.Entities;
using DAL.Enums;
using Model.Assessments;
using Model.Exceptions;
using RestSharp;
using Xunit;

namespace ClientServices.Tests.Services;

/// <summary>
/// M87 (T549, T550, S73): the awaited structure calls over the production-shaped client (<c>ThrowsOnErrorResponses</c>) —
/// each refusal raised as what the server said, a 200 "Error" body a failure, every write sent once — and the builder's
/// legacy deletes still reporting a failure under the status T550 answers a failed delete with.
/// </summary>
public partial class AssessmentsRestServiceTest
{
    private const string UsageRoute = "/Assessments/1/structure/usage";
    private const string QuestionsRoute = "/Assessments/1/questions";
    private const string QuestionRoute = "/Assessments/1/questions/4";
    private const string OptionsRoute = "/Assessments/1/questions/4/answers";
    private const string OptionRoute = "/Assessments/1/questions/4/answers/7";

    private static readonly JsonSerializerOptions CaseInsensitive = new() { PropertyNameCaseInsensitive = true };

    private readonly StubRestBackend _strictBackend = new() { ThrowsOnErrorResponses = true };
    private IAssessmentsService? _strictService;

    /// <summary>The service over the production-shaped backend.</summary>
    private IAssessmentsService Strict => _strictService ??= ResolveWith<IAssessmentsService>(_strictBackend);

    private static object Refusal(string error, string? parameterName, string message) =>
        new { error, parameterName, message };

    private static AssessmentAnswer StoredOption(int id, string text) => new()
    {
        Id = id, AssessmentId = 1, QuestionId = 4, Answer = text, Order = 3, SubmitRisk = true, AssessmentScoringId = 5,
        RiskOwner = 9, RiskScore = 7, RiskSubject = [1, 2]
    };

    // ------------------------------------------------------------------------------------------------ the usage read

    [Fact]
    public async Task TestGetStructureUsageAsyncReadsTheCounts()
    {
        _strictBackend.OnGet(UsageRoute, new AssessmentStructureUsage
        {
            AssessmentId = 1,
            Runs = new AssessmentRunTotals { Total = 4, Open = 1, Submitted = 2, Cancelled = 1 },
            Questions =
            [
                new AssessmentQuestionUsage
                {
                    QuestionId = 4, Answers = 9, Runs = 9, SubmittedRuns = 6, EvidenceFiles = 4, RiskLinks = 2,
                    Options = [new AssessmentOptionUsage { OptionId = 7, Chosen = 5, Runs = 5, SubmittedRuns = 3, PendingRisks = 1 }]
                }
            ]
        });

        var usage = await Strict.GetStructureUsageAsync(1);

        Assert.Equal((4, 1, 2, 1), (usage.Runs.Total, usage.Runs.Open, usage.Runs.Submitted, usage.Runs.Cancelled));
        var question = Assert.Single(usage.Questions);
        Assert.Equal((4, 9, 6, 4, 2), (question.QuestionId, question.Answers, question.SubmittedRuns, question.EvidenceFiles,
            question.RiskLinks));
        var option = Assert.Single(question.Options);
        Assert.Equal((7, 5, 3, 1), (option.OptionId, option.Chosen, option.SubmittedRuns, option.PendingRisks));
        Assert.Equal($"GET {UsageRoute}", _strictBackend.LastRequest.ToString());
    }

    [Fact]
    public async Task TestGetStructureUsageAsyncRaisesNotFoundForAnAssessmentOutsideTheScope()
    {
        _strictBackend.OnStatus(Method.Get, UsageRoute, HttpStatusCode.NotFound);

        await Assert.ThrowsAsync<DataNotFoundException>(() => Strict.GetStructureUsageAsync(1));
    }

    [Fact]
    public async Task TestGetStructureUsageAsyncRaisesAnOutageAsACommunicationFailure()
    {
        _strictBackend.OnStatus(Method.Get, UsageRoute, HttpStatusCode.InternalServerError);
        await Assert.ThrowsAsync<RestComunicationException>(() => Strict.GetStructureUsageAsync(1));

        _strictBackend.OnTransportFailure(Method.Get, UsageRoute);
        await Assert.ThrowsAsync<RestComunicationException>(() => Strict.GetStructureUsageAsync(1));
    }

    [Fact]
    public async Task TestGetStructureQuestionsAsyncReadsTheQuestionsWithTheirOptions()
    {
        _strictBackend.OnGet(QuestionsRoute, new List<AssessmentQuestion>
        {
            new()
            {
                Id = 4, AssessmentId = 1, Question = "Is MFA enforced?", PageNumber = 2,
                AssessmentAnswers = [new AssessmentAnswer { Id = 7, AssessmentId = 1, QuestionId = 4, Answer = "Sim", RiskSubject = [] }]
            }
        });

        var questions = await Strict.GetStructureQuestionsAsync(1);

        var question = Assert.Single(questions);
        Assert.Equal((4, 2), (question.Id, question.PageNumber));
        Assert.Equal("Sim", Assert.Single(question.AssessmentAnswers).Answer);
    }

    // ------------------------------------------------------------------------------------------------------- writes

    [Fact]
    public async Task TestSaveAssessmentAsyncPutsTheAssessmentOnce()
    {
        _strictBackend.OnPut("/Assessments/1", "\"Assessment Updated\"");

        await Strict.SaveAssessmentAsync(new Assessment { Id = 1, Name = "Renamed", Created = new DateTime(2026, 1, 1), EntityId = 3 });

        var sent = JsonSerializer.Deserialize<Assessment>(_strictBackend.LastRequest.Body, CaseInsensitive)!;
        Assert.Equal((1, "Renamed", 3), (sent.Id, sent.Name, sent.EntityId));
        Assert.Single(_strictBackend.Requests);
    }

    [Fact]
    public async Task TestAddQuestionAsyncSendsTheAuthoredFieldsAndNeverTheOptions()
    {
        _strictBackend.OnPost(QuestionsRoute,
            new AssessmentQuestion { Id = 4, AssessmentId = 1, Question = "How many?", AnswerType = AssessmentAnswerType.Number },
            HttpStatusCode.Created);

        var created = await Strict.AddQuestionAsync(1, new AssessmentQuestion
        {
            Id = 99, AssessmentId = 5, Question = "How many?", PageNumber = 3, AnswerType = AssessmentAnswerType.Number,
            MinValue = 0, MaxValue = 100,
            AssessmentAnswers = [new AssessmentAnswer { Answer = "OPTION-MARKER", RiskSubject = [] }]
        });

        Assert.Equal(4, created.Id);
        var body = _strictBackend.LastRequest.Body;
        Assert.DoesNotContain("OPTION-MARKER", body);
        var sent = JsonSerializer.Deserialize<AssessmentQuestion>(body, CaseInsensitive)!;
        // A new question has no id, and belongs to the route's assessment whatever the caller's copy said.
        Assert.Equal((0, 1, 3, 0m, 100m), (sent.Id, sent.AssessmentId, sent.PageNumber, sent.MinValue, sent.MaxValue));
    }

    [Fact]
    public async Task TestAddQuestionAsyncRaisesTheServersParameter()
    {
        _strictBackend.OnPost(QuestionsRoute, Refusal("invalid_parameter", "entityFilterJson", "The entity filter is not valid."),
            HttpStatusCode.BadRequest);

        var error = await Assert.ThrowsAsync<InvalidParameterException>(() =>
            Strict.AddQuestionAsync(1, new AssessmentQuestion { Question = "Which system?" }));

        Assert.Equal("entityFilterJson", error.ParameterName);
    }

    [Fact]
    public async Task TestAddQuestionAsyncRaisesAConflictAsARule()
    {
        _strictBackend.OnPost(QuestionsRoute, "\"Question already exists\"", HttpStatusCode.Conflict);

        var error = await Assert.ThrowsAsync<RuleBrokenException>(() =>
            Strict.AddQuestionAsync(1, new AssessmentQuestion { Question = "Duplicate" }));

        Assert.Equal(AssessmentStructureRules.ConflictRule, error.RuleName);
        Assert.Equal("Question already exists", error.Message);
    }

    [Fact]
    public async Task TestSaveQuestionAsyncRaisesNotFoundForAQuestionNotInTheAssessment()
    {
        _strictBackend.OnPut(QuestionsRoute, "\"Question not found\"", HttpStatusCode.NotFound);

        await Assert.ThrowsAsync<DataNotFoundException>(() =>
            Strict.SaveQuestionAsync(1, new AssessmentQuestion { Id = 4, Question = "Q" }));
    }

    [Fact]
    public async Task TestSaveQuestionAsyncRefusesAQuestionThatWasNeverStored()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Strict.SaveQuestionAsync(1, new AssessmentQuestion { Question = "Q" }));

        Assert.Empty(_strictBackend.Requests);
    }

    [Fact]
    public async Task TestSaveQuestionAsyncReturnsTheStoredQuestion()
    {
        _strictBackend.OnPut(QuestionsRoute, new AssessmentQuestion { Id = 4, AssessmentId = 1, Question = "Reworded", Order = 2 });

        var saved = await Strict.SaveQuestionAsync(1, new AssessmentQuestion { Id = 4, AssessmentId = 1, Question = "Reworded", Order = 2 });

        Assert.Equal(("Reworded", 2), (saved.Question, saved.Order));
        Assert.Equal($"PUT {QuestionsRoute}", _strictBackend.LastRequest.ToString());
    }

    [Fact]
    public async Task TestAddOptionsAsyncRaisesQuestionHasNoOptionsAsARule()
    {
        _strictBackend.OnPost(OptionsRoute,
            new { error = AssessmentStructureRules.QuestionHasNoOptionsRule, message = "Question 4 is not a multiple-choice or drop-down question." },
            HttpStatusCode.BadRequest);

        var error = await Assert.ThrowsAsync<RuleBrokenException>(() =>
            Strict.AddOptionsAsync(1, 4, [new AssessmentAnswer { Answer = "Sim", RiskSubject = [] }]));

        Assert.Equal(AssessmentStructureRules.QuestionHasNoOptionsRule, error.RuleName);
    }

    [Fact]
    public async Task TestAddOptionsAsyncBindsEveryOptionToTheRoute()
    {
        _strictBackend.OnPost(OptionsRoute, new List<AssessmentAnswer> { StoredOption(7, "Sim") }, HttpStatusCode.Created);

        var created = await Strict.AddOptionsAsync(1, 4, [new AssessmentAnswer { Answer = "Sim", RiskScore = 7, RiskSubject = [] }]);

        Assert.Equal(7, Assert.Single(created).Id);
        var sent = Assert.Single(JsonSerializer.Deserialize<List<AssessmentAnswer>>(_strictBackend.LastRequest.Body, CaseInsensitive)!);
        Assert.Equal((0, 1, 4, "Sim"), (sent.Id, sent.AssessmentId, sent.QuestionId, sent.Answer));
    }

    [Fact]
    public async Task TestAddOptionsAsyncRefusesAnOptionWithAnIdAndSendsNothingForNone()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Strict.AddOptionsAsync(1, 4, [StoredOption(7, "Sim")]));
        Assert.Empty(await Strict.AddOptionsAsync(1, 4, []));

        Assert.Empty(_strictBackend.Requests);
    }

    /// <summary>S73 D12: the PUT writes the whole row, so every column the caller read goes back as read.</summary>
    [Fact]
    public async Task TestSaveOptionsAsyncSendsTheWholeRow()
    {
        _strictBackend.OnPut(OptionsRoute, new List<AssessmentAnswer> { StoredOption(7, "Sim, sempre") });

        await Strict.SaveOptionsAsync(1, 4, [StoredOption(7, "Sim, sempre")]);

        var sent = Assert.Single(JsonSerializer.Deserialize<List<AssessmentAnswer>>(_strictBackend.LastRequest.Body, CaseInsensitive)!);
        Assert.Equal((7, "Sim, sempre", 3, true, 5, 9, 7f), (sent.Id, sent.Answer, sent.Order, sent.SubmitRisk,
            sent.AssessmentScoringId, sent.RiskOwner, sent.RiskScore));
        Assert.Equal(new byte[] { 1, 2 }, sent.RiskSubject);
    }

    [Fact]
    public async Task TestSaveOptionsAsyncRaisesNotFoundForAnOptionOfAnotherQuestion()
    {
        _strictBackend.OnPut(OptionsRoute, "\"Answer not found\"", HttpStatusCode.NotFound);

        await Assert.ThrowsAsync<DataNotFoundException>(() => Strict.SaveOptionsAsync(1, 4, [StoredOption(7, "Sim")]));
    }

    [Fact]
    public async Task TestAForbiddenStructureWriteKeepsItsStatus()
    {
        _strictBackend.OnStatus(Method.Put, QuestionsRoute, HttpStatusCode.Forbidden);

        var error = await Assert.ThrowsAsync<InvalidHttpRequestException>(() =>
            Strict.SaveQuestionAsync(1, new AssessmentQuestion { Id = 4, Question = "Q" }));

        Assert.Equal(HttpStatusCode.Forbidden, error.StatusCode);
    }

    [Fact]
    public async Task TestAStructureWriteThatFailsIsSentOnce()
    {
        _strictBackend.OnStatus(Method.Post, QuestionsRoute, HttpStatusCode.ServiceUnavailable);

        await Assert.ThrowsAsync<RestComunicationException>(() =>
            Strict.AddQuestionAsync(1, new AssessmentQuestion { Question = "Q" }));

        Assert.Single(_strictBackend.Requests);
    }

    // ------------------------------------------------------------------------------------------------------ deletes

    [Fact]
    public async Task TestDeleteQuestionAsyncTreatsAnErrorBodyAsAFailure()
    {
        // What the server answered a failed delete with before T550.
        _strictBackend.OnDelete(QuestionRoute, "\"Error\"");

        await Assert.ThrowsAsync<RestComunicationException>(() => Strict.DeleteQuestionAsync(1, 4));
    }

    [Fact]
    public async Task TestDeleteQuestionAsyncRaisesTheServerErrorAFailedDeleteNowAnswers()
    {
        _strictBackend.OnStatus(Method.Delete, QuestionRoute, HttpStatusCode.InternalServerError);

        await Assert.ThrowsAsync<RestComunicationException>(() => Strict.DeleteQuestionAsync(1, 4));
        Assert.Single(_strictBackend.Requests);
    }

    [Fact]
    public async Task TestDeleteQuestionAsyncCompletesOnOk()
    {
        _strictBackend.OnDelete(QuestionRoute, "\"Ok\"");

        await Strict.DeleteQuestionAsync(1, 4);

        Assert.Equal($"DELETE {QuestionRoute}", _strictBackend.LastRequest.ToString());
    }

    [Fact]
    public async Task TestDeleteOptionAsyncTreatsAnErrorBodyAsAFailureAndRaisesNotFound()
    {
        _strictBackend.OnDelete(OptionRoute, "\"Error\"");
        await Assert.ThrowsAsync<RestComunicationException>(() => Strict.DeleteOptionAsync(1, 4, 7));

        _strictBackend.OnDelete(OptionRoute, "\"Answer not found\"", HttpStatusCode.NotFound);
        await Assert.ThrowsAsync<DataNotFoundException>(() => Strict.DeleteOptionAsync(1, 4, 7));

        _strictBackend.OnDelete(OptionRoute, "\"Ok\"");
        await Strict.DeleteOptionAsync(1, 4, 7);
    }

    // ------------------------------------------------------------------------------- the builder's legacy deletes

    [Fact]
    public void TestDeleteQuestionTreatsAnErrorBodyAsAFailure()
    {
        _backend.OnDelete("/Assessments/1/Questions/4", "\"Error\"");

        Assert.Equal(-1, _service.DeleteQuestion(1, 4));
    }

    /// <summary>T550: the 500 a failed delete now answers still reads as a failure on the production client.</summary>
    [Fact]
    public void TestDeleteQuestionReportsTheServerErrorAFailedDeleteNowAnswers()
    {
        _strictBackend.OnStatus(Method.Delete, "/Assessments/1/Questions/4", HttpStatusCode.InternalServerError);

        Assert.Equal(-1, Strict.DeleteQuestion(1, 4));
    }

    /// <summary>
    /// T550: under the production client the 500 raises out of <c>DeleteAnswers</c>, which the builder's
    /// <c>SaveCardAsync</c> catches and reports; no later option is deleted.
    /// </summary>
    [Fact]
    public void TestDeleteAnswersReportsTheServerErrorAFailedDeleteNowAnswers()
    {
        _strictBackend.OnStatus(Method.Delete, "/Assessments/1/Questions/2/Answers/5", HttpStatusCode.InternalServerError);

        Assert.Throws<HttpRequestException>(() =>
            Strict.DeleteAnswers(1, 2, [Answer(5, "Yes"), Answer(6, "No")]));

        Assert.Single(_strictBackend.Requests);
    }
}
