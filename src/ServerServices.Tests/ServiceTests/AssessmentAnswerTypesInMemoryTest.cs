using System;
using System.Linq;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.EntityFrameworkCore;
using Model.Assessments;
using Model.DTO;
using Model.Exceptions;
using ServerServices.Interfaces;
using ServerServices.Services;
using Xunit;

namespace ServerServices.Tests.ServiceTests;

/// <summary>
/// M85 (T533, T534, S71): each answer type stores its value in canonical form and refuses a value of another kind, the
/// type's settings are checked on save, only choices score, and a question saved before the types existed behaves as
/// it always did. Against the in-memory database with the real scope filters.
/// </summary>
[TestSubject(typeof(AssessmentsService))]
public class AssessmentAnswerTypesInMemoryTest : InMemoryServiceTestBase
{
    private const int AssessmentId = 1, EntityId = 1, Analyst = 2, RunId = 10;
    private const int QChoice = 101, QDropdown = 102, QText = 103, QDate = 104, QNumber = 105, QFile = 106,
        QFreeNumber = 107, QFormerChoice = 108;

    private static readonly DateTime Created = new(2026, 3, 1, 9, 0, 0, DateTimeKind.Utc);

    private readonly IAssessmentsService _svc;

    public AssessmentAnswerTypesInMemoryTest()
    {
        _svc = GetService<IAssessmentsService>();
        Seed(ctx =>
        {
            ctx.Assessments.Add(new Assessment { Id = AssessmentId, Name = "ISO", Created = Created, EntityId = EntityId });
            ctx.Entities.Add(new Entity
            {
                Id = EntityId, DefinitionName = "organization", DefinitionVersion = "1", Status = "active", Created = Created,
                Updated = Created
            });
            ctx.Users.Add(new User { Value = Analyst, Name = "U", Type = "local", Enabled = true, Email = "u@x.io", Password = [1] });

            ctx.AssessmentQuestions.Add(Question(QChoice, AssessmentAnswerType.MultipleChoice));
            ctx.AssessmentQuestions.Add(Question(QDropdown, AssessmentAnswerType.Dropdown));
            ctx.AssessmentQuestions.Add(Question(QText, AssessmentAnswerType.Text));
            ctx.AssessmentQuestions.Add(Question(QDate, AssessmentAnswerType.Date));
            ctx.AssessmentQuestions.Add(Question(QNumber, AssessmentAnswerType.Number, min: 0m, max: 100m));
            ctx.AssessmentQuestions.Add(Question(QFile, AssessmentAnswerType.File));
            ctx.AssessmentQuestions.Add(Question(QFreeNumber, AssessmentAnswerType.Number));
            // Was a choice, now free text; its options are still there.
            ctx.AssessmentQuestions.Add(Question(QFormerChoice, AssessmentAnswerType.Text));

            ctx.AssessmentAnswers.Add(Option(1, QChoice, "Yes", 0));
            ctx.AssessmentAnswers.Add(Option(2, QChoice, "No", 10));
            ctx.AssessmentAnswers.Add(Option(3, QDropdown, "Low", 2));
            ctx.AssessmentAnswers.Add(Option(4, QDropdown, "High", 8));
            ctx.AssessmentAnswers.Add(Option(5, QFormerChoice, "Bad", 10));
            ctx.AssessmentAnswers.Add(Option(6, QFormerChoice, "Good", 0));

            ctx.AssessmentRuns.Add(new AssessmentRun
            {
                Id = RunId, AssessmentId = AssessmentId, EntityId = EntityId, AnalystId = Analyst, RunDate = Created,
                Status = (int)AssessmentStatus.Open
            });
        });
    }

    private static AssessmentQuestion Question(int id, AssessmentAnswerType type, string? condition = null,
        decimal? min = null, decimal? max = null) => new()
    {
        Id = id, AssessmentId = AssessmentId, Question = $"Q{id}", Order = id, PageNumber = 1, ConditionJson = condition,
        AnswerType = type, MinValue = min, MaxValue = max
    };

    private static AssessmentAnswer Option(int id, int question, string text, float score) => new()
    {
        Id = id, AssessmentId = AssessmentId, QuestionId = question, Answer = text, RiskScore = score, RiskSubject = [], Order = id
    };

    private AssessmentRunAnswer? StoredAnswer(int question)
    {
        using var db = OpenContext();
        return db.AssessmentRunAnswers.AsNoTracking()
            .SingleOrDefault(a => a.AssessmentRunId == RunId && a.AssessmentQuestionId == question);
    }

    private AssessmentQuestion StoredQuestion(int id)
    {
        using var db = OpenContext();
        return db.AssessmentQuestions.AsNoTracking().Single(q => q.Id == id);
    }

    private static string Json(string value) => System.Text.Json.JsonSerializer.Serialize(value);

    // --- free text ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestATextAnswerIsStoredTrimmedAndLinksNoOption()
    {
        await _svc.SaveDraftAnswerAsync(RunId, QText, Json("  The badge log is reviewed weekly.  "));

        var stored = StoredAnswer(QText)!;
        Assert.Equal(Json("The badge log is reviewed weekly."), stored.AnswerContentJson);
        Assert.Null(stored.AssessmentAnswerId);
        Assert.Null(stored.EntityId);
    }

    [Fact]
    public async Task TestATextAnswerOfTheMaximumLengthIsAcceptedAndOneLongerIsRefused()
    {
        await _svc.SaveDraftAnswerAsync(RunId, QText, Json(new string('a', AssessmentAnswerValue.MaxTextLength)));
        Assert.NotNull(StoredAnswer(QText));

        var ex = await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _svc.SaveDraftAnswerAsync(RunId, QText, Json(new string('a', AssessmentAnswerValue.MaxTextLength + 1))));
        Assert.Equal("answerContentJson", ex.ParameterName);
        Assert.Equal(Json(new string('a', AssessmentAnswerValue.MaxTextLength)), StoredAnswer(QText)!.AnswerContentJson);
    }

    [Theory]
    [InlineData(QText)]
    [InlineData(QDate)]
    [InlineData(QNumber)]
    [InlineData(QFile)]
    public async Task TestAnOptionIsRefusedForAQuestionWithoutOptions(int question)
    {
        var ex = await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _svc.SaveDraftAnswerAsync(RunId, question, Json(""), assessmentAnswerId: 1));

        Assert.Equal("assessmentAnswerId", ex.ParameterName);
        Assert.Null(StoredAnswer(question));
    }

    [Theory]
    [InlineData(QChoice)]
    [InlineData(QText)]
    [InlineData(QNumber)]
    public async Task TestAnEntityIsRefusedForAQuestionThatIsNotAnEntityQuestion(int question)
    {
        var ex = await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _svc.SaveDraftAnswerAsync(RunId, question, Json(""), entityId: EntityId));

        Assert.Equal("entityId", ex.ParameterName);
        Assert.Null(StoredAnswer(question));
    }

    // --- date ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestADateIsStoredAsAnIsoCalendarDate()
    {
        await _svc.SaveDraftAnswerAsync(RunId, QDate, Json(" 2026-12-16 "));

        Assert.Equal(Json("2026-12-16"), StoredAnswer(QDate)!.AnswerContentJson);
    }

    [Theory]
    [InlineData("16/12/2026")]
    [InlineData("2026-02-30")]
    [InlineData("2026-12-16T10:00:00Z")]
    [InlineData("tomorrow")]
    public async Task TestAnythingButAnIsoCalendarDateIsRefused(string value)
    {
        var ex = await Assert.ThrowsAsync<InvalidParameterException>(() => _svc.SaveDraftAnswerAsync(RunId, QDate, Json(value)));

        Assert.Equal("answerContentJson", ex.ParameterName);
        Assert.Null(StoredAnswer(QDate));
    }

    // --- number -------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("\"12.5\"", "12.5")]
    [InlineData("12.50", "12.5")]
    [InlineData("\" 100 \"", "100")]
    [InlineData("\"0\"", "0")]
    [InlineData("\"0.000001\"", "0.000001")]
    public async Task TestANumberIsStoredInItsInvariantCanonicalForm(string content, string expected)
    {
        await _svc.SaveDraftAnswerAsync(RunId, QNumber, content);

        Assert.Equal(Json(expected), StoredAnswer(QNumber)!.AnswerContentJson);
    }

    /// <summary>A comma separator (the pt-BR screen's), non-finite values, exponents and too many decimals are not numbers.</summary>
    [Theory]
    [InlineData("1,5")]
    [InlineData("1.000,5")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    [InlineData("1e3")]
    [InlineData("0.0000001")]
    [InlineData("12abc")]
    public async Task TestAValueThatIsNotAnInvariantDecimalIsRefused(string value)
    {
        var ex = await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _svc.SaveDraftAnswerAsync(RunId, QFreeNumber, Json(value)));

        Assert.Equal("answerContentJson", ex.ParameterName);
        Assert.Null(StoredAnswer(QFreeNumber));
    }

    [Theory]
    [InlineData("-0.5")]
    [InlineData("100.000001")]
    [InlineData("150")]
    public async Task TestANumberOutsideTheQuestionsRangeIsRefused(string value)
    {
        await Assert.ThrowsAsync<InvalidParameterException>(() => _svc.SaveDraftAnswerAsync(RunId, QNumber, Json(value)));

        Assert.Null(StoredAnswer(QNumber));
    }

    [Fact]
    public async Task TestAnUnboundedNumberTakesUpToTheColumnsMagnitudeAndNoMore()
    {
        await _svc.SaveDraftAnswerAsync(RunId, QFreeNumber, Json("-999999999999.999999"));
        Assert.Equal(Json("-999999999999.999999"), StoredAnswer(QFreeNumber)!.AnswerContentJson);

        await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _svc.SaveDraftAnswerAsync(RunId, QFreeNumber, Json("1000000000000")));
    }

    // --- file ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestAFileQuestionTakesNoValueThroughTheDraftEndpoint()
    {
        var ex = await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _svc.SaveDraftAnswerAsync(RunId, QFile, Json("report.pdf")));
        Assert.Equal("answerContentJson", ex.ParameterName);

        await _svc.SaveDraftAnswerAsync(RunId, QFile, Json(""));
        Assert.Equal(Json(""), StoredAnswer(QFile)!.AnswerContentJson);
    }

    // --- clearing -----------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(QText, "\"x\"")]
    [InlineData(QDate, "\"2026-01-01\"")]
    [InlineData(QNumber, "\"5\"")]
    public async Task TestAnEmptyValueClearsATypedAnswer(int question, string value)
    {
        await _svc.SaveDraftAnswerAsync(RunId, question, value);
        await _svc.SaveDraftAnswerAsync(RunId, question, Json(""));

        Assert.Equal(Json(""), StoredAnswer(question)!.AnswerContentJson);
    }

    // --- a submitted run is read-only (S71 D17) -------------------------------------------------------------------------

    private const int SubmittedRunId = 11;

    private void SeedSubmittedRun() => Seed(ctx => ctx.AssessmentRuns.Add(new AssessmentRun
    {
        Id = SubmittedRunId, AssessmentId = AssessmentId, EntityId = EntityId, AnalystId = Analyst, RunDate = Created,
        Status = (int)AssessmentStatus.Submitted
    }));

    /// <summary>Regression (S71 D17): a draft used to be written to a submitted run; only the viewer stopped it.</summary>
    [Fact]
    public async Task TestADraftOnASubmittedRunIsRefused()
    {
        SeedSubmittedRun();

        var ex = await Assert.ThrowsAsync<RuleBrokenException>(() =>
            _svc.SaveDraftAnswerAsync(SubmittedRunId, QChoice, "\"No\"", assessmentAnswerId: 2));

        Assert.Equal(AssessmentRunEvidenceService.RunSubmittedRule, ex.RuleName);
        using var db = OpenContext();
        Assert.False(db.AssessmentRunAnswers.Any(a => a.AssessmentRunId == SubmittedRunId));
    }

    /// <summary>The legacy answers route follows the same rule; an open run still takes both.</summary>
    [Fact]
    public void TestALegacyAnswerOnASubmittedRunIsRefused()
    {
        SeedSubmittedRun();

        var ex = Assert.Throws<RuleBrokenException>(() =>
            _svc.CreateRunAnswer(new AssessmentRunsAnswer { RunId = SubmittedRunId, QuestionId = QChoice, AnswerId = 2 }));
        Assert.Equal(AssessmentRunEvidenceService.RunSubmittedRule, ex.RuleName);

        Assert.True(_svc.CreateRunAnswer(new AssessmentRunsAnswer { RunId = RunId, QuestionId = QChoice, AnswerId = 2 }).Id > 0);
    }

    /// <summary>Regression (S71 D17): the legacy delete routes used to clear a submitted run's answers.</summary>
    [Fact]
    public void TestALegacyAnswerDeleteOnASubmittedRunIsRefused()
    {
        SeedSubmittedRun();
        Seed(ctx => ctx.AssessmentRunsAnswers.Add(new AssessmentRunsAnswer { Id = 80, RunId = SubmittedRunId, QuestionId = QChoice, AnswerId = 2 }));

        Assert.Equal(AssessmentRunEvidenceService.RunSubmittedRule,
            Assert.Throws<RuleBrokenException>(() => _svc.DeleteRunAnswer(AssessmentId, SubmittedRunId, 80)).RuleName);
        Assert.Equal(AssessmentRunEvidenceService.RunSubmittedRule,
            Assert.Throws<RuleBrokenException>(() => _svc.DeleteAllRunAnswer(AssessmentId, SubmittedRunId)).RuleName);

        using var db = OpenContext();
        Assert.True(db.AssessmentRunsAnswers.Any(a => a.Id == 80));
    }

    [Fact]
    public void TestALegacyAnswerDeleteOnAnOpenRunStillWorks()
    {
        Seed(ctx =>
        {
            ctx.AssessmentRunsAnswers.Add(new AssessmentRunsAnswer { Id = 81, RunId = RunId, QuestionId = QChoice, AnswerId = 2 });
            ctx.AssessmentRunsAnswers.Add(new AssessmentRunsAnswer { Id = 82, RunId = RunId, QuestionId = QDropdown, AnswerId = 4 });
        });

        _svc.DeleteRunAnswer(AssessmentId, RunId, 81);
        using (var db = OpenContext()) Assert.Equal(new[] { 82 }, db.AssessmentRunsAnswers.Select(a => a.Id).ToArray());

        _svc.DeleteAllRunAnswer(AssessmentId, RunId);
        using (var db = OpenContext()) Assert.Empty(db.AssessmentRunsAnswers);
    }

    [Fact]
    public async Task TestADraftOnAnOpenRunIsStillSaved()
    {
        SeedSubmittedRun();

        await _svc.SaveDraftAnswerAsync(RunId, QChoice, "\"No\"", assessmentAnswerId: 2);

        Assert.Equal(2, StoredAnswer(QChoice)!.AssessmentAnswerId);
    }

    // --- backward compatibility ---------------------------------------------------------------------------------------

    /// <summary>A question saved before the types existed is multiple choice and keeps linking by option id or unique text.</summary>
    [Fact]
    public async Task TestAQuestionWithoutATypeIsMultipleChoiceAndStillLinksItsOption()
    {
        var created = _svc.SaveQuestion(new AssessmentQuestion { AssessmentId = AssessmentId, Question = "Legacy", PageNumber = 1 })!;
        Assert.Equal(AssessmentAnswerType.MultipleChoice, StoredQuestion(created.Id).AnswerType);

        await _svc.SaveDraftAnswerAsync(RunId, QChoice, "\"no\"");
        Assert.Equal(2, StoredAnswer(QChoice)!.AssessmentAnswerId);
        Assert.Equal("\"no\"", StoredAnswer(QChoice)!.AnswerContentJson);

        await _svc.SaveDraftAnswerAsync(RunId, QDropdown, "\"High\"", assessmentAnswerId: 4);
        Assert.Equal(4, StoredAnswer(QDropdown)!.AssessmentAnswerId);
    }

    [Fact]
    public async Task TestADropdownRefusesAnotherQuestionsOptionAsMultipleChoiceDoes()
    {
        var ex = await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _svc.SaveDraftAnswerAsync(RunId, QDropdown, "\"Yes\"", assessmentAnswerId: 1));

        Assert.Equal("assessmentAnswerId", ex.ParameterName);
    }

    // --- scoring ------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Only choices score (S71 D5): "No" is 10 of 10, and neither the text, the number nor the option link left on a
    /// question that became free text adds to the maximum — counted, "Good" (0 of 10) would halve the score.
    /// </summary>
    [Fact]
    public async Task TestOnlyChoiceQuestionsCountTowardsTheScore()
    {
        await _svc.SaveDraftAnswerAsync(RunId, QChoice, "\"No\"", assessmentAnswerId: 2);
        await _svc.SaveDraftAnswerAsync(RunId, QText, Json("free text"));
        await _svc.SaveDraftAnswerAsync(RunId, QNumber, Json("50"));
        Seed(ctx => ctx.AssessmentRunAnswers.Add(new AssessmentRunAnswer
        {
            AssessmentRunId = RunId, AssessmentQuestionId = QFormerChoice, AnswerContentJson = "\"Good\"",
            AssessmentAnswerId = 6, LastUpdatedAt = Created
        }));

        _svc.UpdateRun(new AssessmentRunDto
        {
            Id = RunId, AssessmentId = AssessmentId, EntityId = EntityId, AnalystId = Analyst,
            Status = (int)AssessmentStatus.Submitted
        });

        using var db = OpenContext();
        Assert.Equal(1.0, db.AssessmentRuns.AsNoTracking().Single(r => r.Id == RunId).Score);
    }

    [Fact]
    public async Task TestATypedAnswerIsNotReportedAsAnAnswerMissingItsOption()
    {
        await _svc.SaveDraftAnswerAsync(RunId, QText, Json("Something"));
        await _svc.SaveDraftAnswerAsync(RunId, QDate, Json("2026-01-01"));
        await _svc.SaveDraftAnswerAsync(RunId, QChoice, "\"Maybe\"");

        var gaps = await _svc.GetUnlinkedAnswersAsync();

        Assert.Equal(QChoice, Assert.Single(gaps).QuestionId);
    }

    // --- question settings --------------------------------------------------------------------------------------------

    /// <summary>
    /// Regression (S71 D15): an update used to keep only the text, so the page, order, explanation and rule the builder
    /// sent were dropped; the type would have been dropped the same way.
    /// </summary>
    [Fact]
    public void TestAnUpdateWritesEveryAuthoredField()
    {
        var condition = "{\"QuestionId\":101,\"Operator\":\"equals\",\"Value\":\"No\"}";
        _svc.SaveQuestion(new AssessmentQuestion
        {
            Id = QFreeNumber, AssessmentId = AssessmentId, Question = "How many servers?", PageNumber = 3, Order = 7,
            ExplanationMarkdown = "Count *production* only.", ConditionJson = condition,
            AnswerType = AssessmentAnswerType.Number, MinValue = 1m, MaxValue = 500m
        });

        var stored = StoredQuestion(QFreeNumber);
        Assert.Equal("How many servers?", stored.Question);
        Assert.Equal(3, stored.PageNumber);
        Assert.Equal(7, stored.Order);
        Assert.Equal("Count *production* only.", stored.ExplanationMarkdown);
        Assert.Equal(condition, stored.ConditionJson);
        Assert.Equal(AssessmentAnswerType.Number, stored.AnswerType);
        Assert.Equal(1m, stored.MinValue);
        Assert.Equal(500m, stored.MaxValue);
    }

    [Fact]
    public void TestANumberRangeWhoseMinimumExceedsItsMaximumIsRefused()
    {
        var ex = Assert.Throws<InvalidParameterException>(() => _svc.SaveQuestion(new AssessmentQuestion
        {
            AssessmentId = AssessmentId, Question = "Range", AnswerType = AssessmentAnswerType.Number, MinValue = 10m, MaxValue = 1m
        }));

        Assert.Equal("minValue", ex.ParameterName);
    }

    [Fact]
    public void TestSettingsAnotherTypeDoesNotReadAreCleared()
    {
        var saved = _svc.SaveQuestion(new AssessmentQuestion
        {
            AssessmentId = AssessmentId, Question = "Text with stray settings", AnswerType = AssessmentAnswerType.Text,
            MinValue = 1m, MaxValue = 2m, EntityFilterJson = "{\"types\":[\"application\"]}"
        })!;

        var stored = StoredQuestion(saved.Id);
        Assert.Null(stored.MinValue);
        Assert.Null(stored.MaxValue);
        Assert.Null(stored.EntityFilterJson);
    }

    [Fact]
    public void TestAnUnknownAnswerTypeIsRefused()
    {
        var ex = Assert.Throws<InvalidParameterException>(() => _svc.SaveQuestion(new AssessmentQuestion
        {
            AssessmentId = AssessmentId, Question = "Future", AnswerType = (AssessmentAnswerType)99
        }));

        Assert.Equal("answerType", ex.ParameterName);
    }

    // --- show/hide rules (S71 D6) ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData(QText)]
    [InlineData(QDate)]
    [InlineData(QNumber)]
    [InlineData(QFile)]
    public void TestARuleCanOnlyNameAChoiceQuestion(int source)
    {
        var ex = Assert.Throws<InvalidParameterException>(() => _svc.SaveQuestion(new AssessmentQuestion
        {
            AssessmentId = AssessmentId, Question = "Dependent",
            ConditionJson = $"{{\"QuestionId\":{source},\"Operator\":\"notempty\"}}"
        }));
        Assert.Equal("conditionJson", ex.ParameterName);

        Assert.NotNull(_svc.SaveQuestion(new AssessmentQuestion
        {
            AssessmentId = AssessmentId, Question = "Dependent on a drop-down",
            ConditionJson = $"{{\"QuestionId\":{QDropdown},\"Operator\":\"equals\",\"Value\":\"High\"}}"
        }));
    }

    [Fact]
    public void TestAQuestionThatControlsARuleCannotBecomeANonChoice()
    {
        Seed(ctx => ctx.AssessmentQuestions.Add(Question(200, AssessmentAnswerType.Text,
            $"{{\"QuestionId\":{QChoice},\"Operator\":\"equals\",\"Value\":\"No\"}}")));

        var ex = Assert.Throws<InvalidParameterException>(() => _svc.SaveQuestion(new AssessmentQuestion
        {
            Id = QChoice, AssessmentId = AssessmentId, Question = $"Q{QChoice}", AnswerType = AssessmentAnswerType.Text
        }));
        Assert.Equal("answerType", ex.ParameterName);
        Assert.Equal(AssessmentAnswerType.MultipleChoice, StoredQuestion(QChoice).AnswerType);

        // Another choice can still control it.
        _svc.SaveQuestion(new AssessmentQuestion
        {
            Id = QChoice, AssessmentId = AssessmentId, Question = $"Q{QChoice}", AnswerType = AssessmentAnswerType.Dropdown
        });
        Assert.Equal(AssessmentAnswerType.Dropdown, StoredQuestion(QChoice).AnswerType);
    }
}
