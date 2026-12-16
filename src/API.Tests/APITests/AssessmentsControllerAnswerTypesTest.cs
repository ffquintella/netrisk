using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using API.Controllers;
using DAL.Entities;
using DAL.EntitiesDto;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Model.Assessments;
using Model.Exceptions;
using NSubstitute;
using ServerServices.Interfaces;
using Xunit;

namespace API.Tests.APITests;

/// <summary>
/// M85 (T533–T535, S71): the answer-type surface of <see cref="AssessmentsController"/> — a refused setting or value is a
/// 400 naming the parameter, options are refused for a question that has none, the entity a client names reaches the
/// service, and the entity options and filter preview endpoints map the service's outcomes.
/// </summary>
[TestSubject(typeof(AssessmentsController))]
public class AssessmentsControllerAnswerTypesTest : BaseControllerTest
{
    private const int AssessmentId = 1, RunId = 10, ChoiceQuestion = 1, TextQuestion = 2, MissingRun = 999;

    private readonly IAssessmentsService _service = Substitute.For<IAssessmentsService>();
    private readonly AssessmentsController _controller;

    public AssessmentsControllerAnswerTypesTest()
    {
        _service.Get(AssessmentId).Returns(new Assessment { Id = AssessmentId, Name = "A", Created = new DateTime(2026, 1, 1) });
        _service.GetQuestionById(AssessmentId, ChoiceQuestion).Returns(new AssessmentQuestion
        {
            Id = ChoiceQuestion, AssessmentId = AssessmentId, Question = "Choice", AnswerType = AssessmentAnswerType.MultipleChoice
        });
        _service.GetQuestionById(AssessmentId, TextQuestion).Returns(new AssessmentQuestion
        {
            Id = TextQuestion, AssessmentId = AssessmentId, Question = "Text", AnswerType = AssessmentAnswerType.Text
        });
        _service.GetQuestionById(TextQuestion).Returns(new AssessmentQuestion
        {
            Id = TextQuestion, AssessmentId = AssessmentId, Question = "Text", AnswerType = AssessmentAnswerType.Text
        });
        _service.SaveAnswer(Arg.Any<AssessmentAnswer>()).Returns(ci => ci.Arg<AssessmentAnswer>());

        _controller = ResolveController<AssessmentsController>(s => s.AddSingleton(_service));
    }

    private static AssessmentAnswerDto[] OneOption(int questionId) =>
        [new AssessmentAnswerDto { AssessmentId = AssessmentId, QuestionId = questionId, Answer = "Yes", RiskSubject = [] }];

    [Fact]
    public void TestOptionsAreRefusedForAQuestionWithoutOptions()
    {
        var created = _controller.CreateAssessmentAnswers(AssessmentId, TextQuestion, OneOption(TextQuestion));
        var updated = _controller.UpdateAssessmentAnswers(AssessmentId, TextQuestion, OneOption(TextQuestion));

        Assert.IsType<BadRequestObjectResult>(created.Result);
        Assert.IsType<BadRequestObjectResult>(updated.Result);
        _service.DidNotReceive().SaveAnswer(Arg.Any<AssessmentAnswer>());
    }

    [Fact]
    public void TestOptionsAreStillAcceptedForAChoiceQuestion()
    {
        var created = _controller.CreateAssessmentAnswers(AssessmentId, ChoiceQuestion, OneOption(ChoiceQuestion));

        Assert.IsType<CreatedResult>(created.Result);
    }

    [Fact]
    public void TestARefusedQuestionSettingIsABadRequestNamingTheParameter()
    {
        _service.SaveQuestion(Arg.Any<AssessmentQuestion>())
            .Returns(_ => throw new InvalidParameterException("entityFilterJson", "The entity filter is not valid."));

        var created = _controller.CreateAssessmentQuestion(AssessmentId, new AssessmentQuestionDto
        {
            AssessmentId = AssessmentId, Question = "Which system?", AnswerType = AssessmentAnswerType.Entity,
            EntityFilterJson = "not json"
        });
        var updated = _controller.UpdateAssessmentQuestion(AssessmentId, new AssessmentQuestionDto
        {
            Id = TextQuestion, AssessmentId = AssessmentId, Question = "Text", AnswerType = AssessmentAnswerType.Number,
            MinValue = 5, MaxValue = 1
        });

        var bad = Assert.IsType<BadRequestObjectResult>(created.Result);
        Assert.Contains("entityFilterJson", System.Text.Json.JsonSerializer.Serialize(bad.Value));
        Assert.IsType<BadRequestObjectResult>(updated.Result);
    }

    /// <summary>S71 D15: an update hands the service every authored field, the answer type's settings included.</summary>
    [Fact]
    public void TestAnUpdateHandsTheServiceTheTypeAndItsSettings()
    {
        _service.SaveQuestion(Arg.Any<AssessmentQuestion>()).Returns(ci => ci.Arg<AssessmentQuestion>());

        var result = _controller.UpdateAssessmentQuestion(AssessmentId, new AssessmentQuestionDto
        {
            Id = TextQuestion, AssessmentId = AssessmentId, Question = "How many?", PageNumber = 2, Order = 4,
            AnswerType = AssessmentAnswerType.Number, MinValue = 1.5m, MaxValue = 9m, EntityFilterJson = null
        });

        Assert.IsType<OkObjectResult>(result.Result);
        _service.Received(1).SaveQuestion(Arg.Is<AssessmentQuestion>(q =>
            q.AnswerType == AssessmentAnswerType.Number && q.MinValue == 1.5m && q.MaxValue == 9m &&
            q.PageNumber == 2 && q.Order == 4 && q.Question == "How many?"));
    }

    [Fact]
    public async Task TestTheEntityTheClientNamesReachesTheService()
    {
        _service.SaveDraftAnswerAsync(RunId, 5, Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<int?>())
            .Returns(new AssessmentRunAnswer { Id = 1, AssessmentRunId = RunId, AssessmentQuestionId = 5, EntityId = 42 });

        var result = await _controller.SaveDraftAnswer(RunId, new SaveDraftAnswerRequest
        {
            QuestionId = 5, AnswerContentJson = "\"\"", EntityId = 42
        });

        Assert.IsType<OkObjectResult>(result.Result);
        await _service.Received(1).SaveDraftAnswerAsync(RunId, 5, "\"\"", null, 42);
    }

    [Fact]
    public async Task TestAValueOfTheWrongKindIsABadRequest()
    {
        _service.SaveDraftAnswerAsync(RunId, Arg.Any<int>(), Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<int?>())
            .Returns<Task<AssessmentRunAnswer>>(_ => throw new InvalidParameterException("answerContentJson", "Not a date."));

        var result = await _controller.SaveDraftAnswer(RunId, new SaveDraftAnswerRequest
        {
            QuestionId = 4, AnswerContentJson = "\"16/12/2026\""
        });

        Assert.IsType<BadRequestObjectResult>(result.Result);
    }

    /// <summary>Regression (S71 D17): a draft on a submitted run is a 409 naming the rule, as the S44 routes answer.</summary>
    [Fact]
    public async Task TestADraftOnASubmittedRunIsAConflict()
    {
        _service.SaveDraftAnswerAsync(RunId, Arg.Any<int>(), Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<int?>())
            .Returns<Task<AssessmentRunAnswer>>(_ => throw new RuleBrokenException("read-only", "run_submitted"));

        var result = await _controller.SaveDraftAnswer(RunId, new SaveDraftAnswerRequest { QuestionId = 1, AnswerContentJson = "\"Yes\"" });

        var conflict = Assert.IsType<ConflictObjectResult>(result.Result);
        Assert.Contains("run_submitted", System.Text.Json.JsonSerializer.Serialize(conflict.Value));
    }

    [Fact]
    public void TestALegacyAnswerOnASubmittedRunIsAConflict()
    {
        _service.CreateRunAnswer(Arg.Any<AssessmentRunsAnswer>())
            .Returns(_ => throw new RuleBrokenException("read-only", "run_submitted"));

        var result = _controller.CreateAssessmentRunsQuestion(AssessmentId, RunId,
            new Model.DTO.AssessmentRunsAnswerDto { RunId = RunId, QuestionId = 1, AnswerId = 1 });

        Assert.IsType<ConflictObjectResult>(result.Result);
    }

    /// <summary>Regression (S71 D17): the legacy deletes on a submitted run answered 500; they are a 409 naming the rule.</summary>
    [Fact]
    public void TestALegacyAnswerDeleteOnASubmittedRunIsAConflict()
    {
        _service.GetRun(RunId).Returns(new AssessmentRun { Id = RunId, AssessmentId = AssessmentId });
        _service.When(x => x.DeleteRunAnswer(AssessmentId, RunId, Arg.Any<int>()))
            .Do(_ => throw new RuleBrokenException("read-only", "run_submitted"));
        _service.When(x => x.DeleteAllRunAnswer(AssessmentId, RunId))
            .Do(_ => throw new RuleBrokenException("read-only", "run_submitted"));

        var one = Assert.IsType<ConflictObjectResult>(_controller.CreateAssessmentRunsQuestion(AssessmentId, RunId, 3).Result);
        var all = Assert.IsType<ConflictObjectResult>(_controller.DeleteAllRunAnswers(AssessmentId, RunId).Result);

        Assert.Contains("run_submitted", System.Text.Json.JsonSerializer.Serialize(one.Value));
        Assert.Contains("run_submitted", System.Text.Json.JsonSerializer.Serialize(all.Value));
    }

    /// <summary>Security (S71 D18): writing over an answer whose entity the caller may not see is a 409 naming the rule.</summary>
    [Fact]
    public async Task TestWritingOverAnEntityAnswerOutsideTheCallersScopeIsAConflict()
    {
        _service.SaveDraftAnswerAsync(RunId, Arg.Any<int>(), Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<int?>())
            .Returns<Task<AssessmentRunAnswer>>(_ => throw new RuleBrokenException("hidden", "entity_outside_scope"));
        _service.CreateRunAnswer(Arg.Any<AssessmentRunsAnswer>())
            .Returns(_ => throw new RuleBrokenException("hidden", "entity_outside_scope"));

        var draft = Assert.IsType<ConflictObjectResult>((await _controller.SaveDraftAnswer(RunId,
            new SaveDraftAnswerRequest { QuestionId = 5, AnswerContentJson = "\"\"" })).Result);
        var legacy = Assert.IsType<ConflictObjectResult>(_controller.CreateAssessmentRunsQuestion(AssessmentId, RunId,
            new Model.DTO.AssessmentRunsAnswerDto { RunId = RunId, QuestionId = 5, AnswerId = 1 }).Result);

        Assert.Contains("entity_outside_scope", System.Text.Json.JsonSerializer.Serialize(draft.Value));
        Assert.Contains("entity_outside_scope", System.Text.Json.JsonSerializer.Serialize(legacy.Value));
    }

    [Fact]
    public async Task TestEntityOptionsMapTheServiceOutcomes()
    {
        _service.GetEntityOptionsAsync(RunId, 5, "app", null)
            .Returns(new List<AssessmentEntityOption> { new() { Id = 4, Name = "App", Type = "application" } });
        _service.GetEntityOptionsAsync(RunId, TextQuestion, Arg.Any<string?>(), Arg.Any<int?>())
            .Returns<Task<List<AssessmentEntityOption>>>(_ => throw new InvalidParameterException("questionId", "Not an entity question."));
        _service.GetEntityOptionsAsync(MissingRun, Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<int?>())
            .Returns<Task<List<AssessmentEntityOption>>>(_ => throw new DataNotFoundException("AssessmentRuns", "999"));
        _service.GetEntityOptionsAsync(RunId, 500, Arg.Any<string?>(), Arg.Any<int?>())
            .Returns<Task<List<AssessmentEntityOption>>>(_ => throw new Exception("boom"));

        var ok = Assert.IsType<OkObjectResult>((await _controller.GetEntityOptions(RunId, 5, "app")).Result);
        Assert.Equal(4, Assert.Single(Assert.IsType<List<AssessmentEntityOption>>(ok.Value)).Id);
        Assert.IsType<BadRequestObjectResult>((await _controller.GetEntityOptions(RunId, TextQuestion)).Result);
        Assert.IsType<NotFoundResult>((await _controller.GetEntityOptions(MissingRun, 5)).Result);
        Assert.Equal(500, Assert.IsType<ObjectResult>((await _controller.GetEntityOptions(RunId, 500)).Result).StatusCode);
    }

    [Fact]
    public async Task TestTheFilterPreviewMapsTheServiceOutcomes()
    {
        _service.PreviewEntityFilterAsync("{\"types\":[\"application\"]}").Returns(new AssessmentEntityFilterPreview { Count = 3 });
        _service.PreviewEntityFilterAsync("bad")
            .Returns<Task<AssessmentEntityFilterPreview>>(_ => throw new InvalidParameterException("entityFilterJson", "Not valid."));
        _service.PreviewEntityFilterAsync("boom")
            .Returns<Task<AssessmentEntityFilterPreview>>(_ => throw new Exception("boom"));

        var ok = Assert.IsType<OkObjectResult>((await _controller.PreviewEntityFilter(new EntityFilterPreviewRequest
        {
            EntityFilterJson = "{\"types\":[\"application\"]}"
        })).Result);
        Assert.Equal(3, Assert.IsType<AssessmentEntityFilterPreview>(ok.Value).Count);
        Assert.IsType<BadRequestObjectResult>((await _controller.PreviewEntityFilter(new EntityFilterPreviewRequest
        {
            EntityFilterJson = "bad"
        })).Result);
        Assert.Equal(500, Assert.IsType<ObjectResult>((await _controller.PreviewEntityFilter(new EntityFilterPreviewRequest
        {
            EntityFilterJson = "boom"
        })).Result).StatusCode);
    }
}
