using System;
using API.Controllers;
using DAL.Entities;
using DAL.EntitiesDto;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using ServerServices.Interfaces;
using Xunit;

namespace API.Tests.APITests;

/// <summary>
/// M87 (T550, S73): every assessment structure write is bound to its route — a question of another assessment is not
/// updated through <c>PUT /Assessments/{id}/questions</c>, an option of another question is neither updated nor deleted
/// through <c>…/questions/{qid}/answers</c> — and a failed question or option delete is a 500, never 200 "Error".
/// The refusal and failed-delete tests fail on the code before T550; the others pin what still succeeds.
/// </summary>
[TestSubject(typeof(AssessmentsController))]
public class AssessmentsControllerStructureBindingTest : BaseControllerTest
{
    private const int AssessmentId = 1, OtherAssessmentId = 2;
    private const int Question = 10, SiblingQuestion = 11, OtherAssessmentQuestion = 20;
    private const int Option = 100, SiblingOption = 110;

    private readonly IAssessmentsService _service = Substitute.For<IAssessmentsService>();
    private readonly AssessmentsController _controller;

    public AssessmentsControllerStructureBindingTest()
    {
        var created = new DateTime(2026, 1, 1);
        _service.Get(AssessmentId).Returns(new Assessment { Id = AssessmentId, Name = "Mine", Created = created });
        _service.Get(OtherAssessmentId).Returns(new Assessment { Id = OtherAssessmentId, Name = "Other", Created = created });

        var question = new AssessmentQuestion { Id = Question, AssessmentId = AssessmentId, Question = "Q10" };
        var sibling = new AssessmentQuestion { Id = SiblingQuestion, AssessmentId = AssessmentId, Question = "Q11" };
        var foreign = new AssessmentQuestion { Id = OtherAssessmentQuestion, AssessmentId = OtherAssessmentId, Question = "Q20" };

        _service.GetQuestionById(Question).Returns(question);
        _service.GetQuestionById(SiblingQuestion).Returns(sibling);
        _service.GetQuestionById(OtherAssessmentQuestion).Returns(foreign);
        _service.GetQuestionById(AssessmentId, Question).Returns(question);
        _service.GetQuestionById(AssessmentId, SiblingQuestion).Returns(sibling);

        _service.GetAnswerById(Option).Returns(new AssessmentAnswer
            { Id = Option, AssessmentId = AssessmentId, QuestionId = Question, Answer = "Yes", RiskSubject = [] });
        _service.GetAnswerById(SiblingOption).Returns(new AssessmentAnswer
            { Id = SiblingOption, AssessmentId = AssessmentId, QuestionId = SiblingQuestion, Answer = "No", RiskSubject = [] });

        _service.SaveQuestion(Arg.Any<AssessmentQuestion>()).Returns(ci => ci.Arg<AssessmentQuestion>());
        _service.SaveAnswer(Arg.Any<AssessmentAnswer>()).Returns(ci => ci.Arg<AssessmentAnswer>());
        _service.DeleteAnswer(Arg.Any<AssessmentAnswer>()).Returns(0);
        _service.DeleteQuestion(Arg.Any<AssessmentQuestion>()).Returns(0);

        _controller = ResolveController<AssessmentsController>(s => s.AddSingleton(_service));
    }

    private static AssessmentAnswerDto[] OptionBody(int optionId) =>
        [new AssessmentAnswerDto { Id = optionId, AssessmentId = AssessmentId, QuestionId = Question, Answer = "Moved", RiskSubject = [] }];

    private static void AssertServerError(IActionResult? result)
    {
        var objectResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status500InternalServerError, objectResult.StatusCode);
    }

    [Fact]
    public void TestAQuestionOfAnotherAssessmentIsNotUpdatedThroughThisRoute()
    {
        // The body claims the route's assessment; the stored question belongs to another one.
        var result = _controller.UpdateAssessmentQuestion(AssessmentId, new AssessmentQuestionDto
        {
            Id = OtherAssessmentQuestion, AssessmentId = AssessmentId, Question = "Rewritten"
        });

        Assert.IsType<NotFoundObjectResult>(result.Result);
        _service.DidNotReceive().SaveQuestion(Arg.Any<AssessmentQuestion>());
    }

    [Fact]
    public void TestAQuestionOfTheRoutesAssessmentIsStillUpdated()
    {
        var result = _controller.UpdateAssessmentQuestion(AssessmentId, new AssessmentQuestionDto
        {
            Id = Question, AssessmentId = AssessmentId, Question = "Reworded"
        });

        Assert.IsType<OkObjectResult>(result.Result);
        _service.Received(1).SaveQuestion(Arg.Is<AssessmentQuestion>(q => q.Id == Question && q.Question == "Reworded"));
    }

    [Fact]
    public void TestAnOptionOfAnotherQuestionIsNotUpdatedThroughThisRoute()
    {
        // Saving the body's QuestionId over the sibling's option would have moved it to this question.
        var result = _controller.UpdateAssessmentAnswers(AssessmentId, Question, OptionBody(SiblingOption));

        Assert.IsType<NotFoundObjectResult>(result.Result);
        _service.DidNotReceive().SaveAnswer(Arg.Any<AssessmentAnswer>());
    }

    [Fact]
    public void TestAnOptionOfTheRoutesQuestionIsStillUpdated()
    {
        var result = _controller.UpdateAssessmentAnswers(AssessmentId, Question, OptionBody(Option));

        Assert.IsType<OkObjectResult>(result.Result);
        _service.Received(1).SaveAnswer(Arg.Is<AssessmentAnswer>(a => a.Id == Option && a.QuestionId == Question));
    }

    [Fact]
    public void TestAnOptionOfAnotherQuestionIsNotDeletedThroughThisRoute()
    {
        var result = _controller.DeleteAssessmentAnswer(AssessmentId, Question, SiblingOption);

        Assert.IsType<NotFoundObjectResult>(result.Result);
        _service.DidNotReceive().DeleteAnswer(Arg.Any<AssessmentAnswer>());
    }

    [Fact]
    public void TestAnOptionOfTheRoutesQuestionIsStillDeleted()
    {
        var result = _controller.DeleteAssessmentAnswer(AssessmentId, Question, Option);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        Assert.Equal("Ok", ok.Value);
        _service.Received(1).DeleteAnswer(Arg.Is<AssessmentAnswer>(a => a.Id == Option));
    }

    [Fact]
    public void TestAFailedOptionDeleteIsNotOk()
    {
        _service.DeleteAnswer(Arg.Any<AssessmentAnswer>()).Returns(-1);

        AssertServerError(_controller.DeleteAssessmentAnswer(AssessmentId, Question, Option).Result);
    }

    /// <summary>-1: the delete failed; 1: one of the question's options would not go first (S73, Defects).</summary>
    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public void TestAFailedQuestionDeleteIsNotOk(int serviceResult)
    {
        _service.DeleteQuestion(Arg.Any<AssessmentQuestion>()).Returns(serviceResult);

        AssertServerError(_controller.DeleteAssessmentQuestion(AssessmentId, Question).Result);
    }

    [Fact]
    public void TestASuccessfulQuestionDeleteStillAnswersOk()
    {
        var result = _controller.DeleteAssessmentQuestion(AssessmentId, Question);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        Assert.Equal("Ok", ok.Value);
    }

    /// <summary>Already bound before T550 (the delete looks the question up within the assessment); pinned so it stays so.</summary>
    [Fact]
    public void TestAQuestionOfAnotherAssessmentIsNotDeletedThroughThisRoute()
    {
        var result = _controller.DeleteAssessmentQuestion(AssessmentId, OtherAssessmentQuestion);

        Assert.IsType<NotFoundObjectResult>(result.Result);
        _service.DidNotReceive().DeleteQuestion(Arg.Any<AssessmentQuestion>());
    }
}
