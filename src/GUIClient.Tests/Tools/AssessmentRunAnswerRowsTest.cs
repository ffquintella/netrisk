using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using DAL.Entities;
using DAL.Enums;
using GUIClient.Tests.Resources;
using GUIClient.Tools;
using JetBrains.Annotations;
using Model.Assessments;
using Xunit;

namespace GUIClient.Tests.Tools;

/// <summary>
/// The runs list's answers grid read only the legacy <c>assessment_runs_answers</c>, which the run viewer does not write, so a
/// run answered in the viewer showed an empty grid. The mapper lists the viewer's answers of every type, keeps an old
/// run's legacy choices, and never shows the name of an entity outside the reader's scope (S71 D16).
/// </summary>
[TestSubject(typeof(AssessmentRunAnswerRows))]
public class AssessmentRunAnswerRowsTest
{
    private const string Redacted = "Answered with an entity outside your entity scope.";
    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("pt-BR");

    private static AssessmentQuestion Question(int id, AssessmentAnswerType type, int page = 1, int order = 1) => new()
    {
        Id = id, AssessmentId = 1, Question = $"Question {id}", AnswerType = type, PageNumber = page, Order = order
    };

    private static AssessmentAnswer Option(int id, int questionId, string text) =>
        new() { Id = id, AssessmentId = 1, QuestionId = questionId, Answer = text };

    private static AssessmentRunAnswer Draft(int id, int questionId, string? json, int? optionId = null, bool redacted = false,
        string? comment = null) => new()
    {
        Id = id, AssessmentRunId = 9, AssessmentQuestionId = questionId, AnswerContentJson = json, AssessmentAnswerId = optionId,
        EntityRedacted = redacted, Comment = comment
    };

    private static AssessmentAnswerEvidence File(int answerId, int questionId) =>
        new() { Id = answerId * 10 + questionId, QuestionId = questionId, AssessmentRunAnswerId = answerId };

    private static AssessmentRunsAnswer Legacy(int id, AssessmentQuestion question, AssessmentAnswer option) => new()
    {
        Id = id, QuestionId = question.Id, AnswerId = option.Id, RunId = 9, Question = question, Answer = option
    };

    private static IReadOnlyList<AssessmentRunAnswerRow> Build(
        IEnumerable<AssessmentQuestion>? questions, IEnumerable<AssessmentRunAnswer>? drafts = null,
        IEnumerable<AssessmentAnswerEvidence>? evidence = null, IEnumerable<AssessmentRunsAnswer>? legacy = null,
        IEnumerable<AssessmentAnswer>? options = null) =>
        AssessmentRunAnswerRows.Build(questions, options, drafts, evidence, legacy, n => $"{n} arquivo(s)", Redacted, Culture);

    [Fact]
    public void TestARunAnsweredOnlyInTheViewerIsListedNotEmpty()
    {
        var questions = new[] { Question(1, AssessmentAnswerType.Text), Question(2, AssessmentAnswerType.Text) };
        var drafts = new[] { Draft(11, 1, "\"first\""), Draft(12, 2, "\"second\"") };

        var rows = Build(questions, drafts);

        Assert.Equal(["first", "second"], rows.Select(r => r.Answer));
        Assert.All(rows, r => Assert.True(r.FromViewer));
        Assert.Equal([11, 12], rows.Select(r => r.Id));
        Assert.Equal("Question 1", rows[0].Question);
    }

    [Fact]
    public void TestAChoiceShowsTheTextOfTheOptionItNames()
    {
        var question = Question(1, AssessmentAnswerType.MultipleChoice);
        var options = new[] { Option(5, 1, "Yes"), Option(6, 1, "No") };

        // The option was renamed after the answer was stored: the id wins over the stale stored text.
        var rows = Build([question], [Draft(11, 1, "\"Sim\"", optionId: 5)], options: options);

        Assert.Equal("Yes", Assert.Single(rows).Answer);
    }

    [Fact]
    public void TestAChoiceWhoseOptionIsGoneShowsTheStoredText()
    {
        var rows = Build([Question(1, AssessmentAnswerType.Dropdown)], [Draft(11, 1, "\"Maybe\"", optionId: 99)],
            options: [Option(5, 1, "Yes")]);

        Assert.Equal("Maybe", Assert.Single(rows).Answer);
    }

    [Fact]
    public void TestADateAndANumberAreShownInTheReadersCulture()
    {
        var questions = new[] { Question(1, AssessmentAnswerType.Date), Question(2, AssessmentAnswerType.Number) };
        var drafts = new[] { Draft(11, 1, "\"2026-03-07\""), Draft(12, 2, "\"1234.5\"") };

        var rows = Build(questions, drafts);

        Assert.Equal(new DateOnly(2026, 3, 7).ToString("d", Culture), rows[0].Answer);
        Assert.Equal("1234,5", rows[1].Answer);
    }

    [Fact]
    public void TestAFileQuestionShowsHowManyFilesAreAttached()
    {
        var question = Question(1, AssessmentAnswerType.File);

        var rows = Build([question], drafts: [Draft(11, 1, null, comment: "see attached")],
            evidence: [File(11, 1), File(11, 1), File(11, 1)]);

        var row = Assert.Single(rows);
        Assert.Equal("3 arquivo(s)", row.Answer);
        Assert.Equal(11, row.Id);
    }

    [Fact]
    public void TestAFileQuestionWithoutFilesHasNoRow()
    {
        var rows = Build([Question(1, AssessmentAnswerType.File)], drafts: [Draft(11, 1, null, comment: "later")]);

        Assert.Empty(rows);
    }

    [Fact]
    public void TestAnEntityAnswerShowsItsLabel()
    {
        var rows = Build([Question(1, AssessmentAnswerType.Entity)],
            [new AssessmentRunAnswer { Id = 11, AssessmentQuestionId = 1, AnswerContentJson = "\"#42 Payroll\"", EntityId = 42 }]);

        Assert.Equal("#42 Payroll", Assert.Single(rows).Answer);
    }

    [Fact]
    public void TestAnEntityOutsideTheReadersScopeShowsTheRedactionTextAndNeverTheName()
    {
        // A server that withholds the label sends none; a leaky one still sends it. Neither may show a name.
        var rows = Build([Question(1, AssessmentAnswerType.Entity), Question(2, AssessmentAnswerType.Entity)],
            [Draft(11, 1, null, redacted: true), Draft(12, 2, "\"#77 Secret subsidiary\"", redacted: true)]);

        Assert.Equal([Redacted, Redacted], rows.Select(r => r.Answer));
        Assert.DoesNotContain(rows, r => r.Answer.Contains("Secret", StringComparison.Ordinal));
    }

    [Fact]
    public void TestAnEmptyAnswerOrACommentOnlyRowHasNoRow()
    {
        var questions = new[] { Question(1, AssessmentAnswerType.Text), Question(2, AssessmentAnswerType.Text), Question(3, AssessmentAnswerType.Text) };
        var drafts = new[] { Draft(11, 1, "\"\""), Draft(12, 2, null, comment: "only a comment"), Draft(13, 3, "  ") };

        Assert.Empty(Build(questions, drafts));
    }

    [Fact]
    public void TestAnOldRunKeepsItsLegacyChoices()
    {
        var question = Question(1, AssessmentAnswerType.MultipleChoice);
        var option = Option(5, 1, "Yes");

        var rows = Build([question], legacy: [Legacy(31, question, option)]);

        var row = Assert.Single(rows);
        Assert.Equal("Yes", row.Answer);
        Assert.Equal(31, row.Id);
        Assert.False(row.FromViewer);
    }

    [Fact]
    public void TestTheViewersAnswerPrevailsOverTheLegacyOneForTheSameQuestion()
    {
        var first = Question(1, AssessmentAnswerType.MultipleChoice);
        var second = Question(2, AssessmentAnswerType.MultipleChoice, order: 2);
        var yes = Option(5, 1, "Yes");
        var no = Option(6, 1, "No");
        var legacy = new[] { Legacy(31, first, no), Legacy(32, second, Option(7, 2, "Old")) };

        var rows = Build([first, second], [Draft(11, 1, "\"Yes\"", optionId: 5)], legacy: legacy, options: [yes, no]);

        Assert.Equal(["Yes", "Old"], rows.Select(r => r.Answer));
        Assert.Equal([true, false], rows.Select(r => r.FromViewer));
    }

    [Fact]
    public void TestRowsFollowTheQuestionnaireOrderNotTheOrderTheyWereAnswered()
    {
        var questions = new[]
        {
            Question(1, AssessmentAnswerType.Text, page: 2, order: 1),
            Question(2, AssessmentAnswerType.Text, page: 1, order: 2),
            Question(3, AssessmentAnswerType.Text, page: 1, order: 1)
        };
        var drafts = new[] { Draft(11, 1, "\"a\""), Draft(12, 2, "\"b\""), Draft(13, 3, "\"c\"") };

        Assert.Equal([3, 2, 1], Build(questions, drafts).Select(r => r.QuestionId));
    }

    [Fact]
    public void TestALegacyAnswerToAQuestionNoLongerInTheQuestionnaireStillReadsAndSortsLast()
    {
        var kept = Question(1, AssessmentAnswerType.Text);
        var gone = Question(2, AssessmentAnswerType.MultipleChoice, page: 1, order: 0);

        var rows = Build([kept], [Draft(11, 1, "\"a\"")], legacy: [Legacy(31, gone, Option(7, 2, "Old"))]);

        Assert.Equal([1, 2], rows.Select(r => r.QuestionId));
        Assert.Equal("Question 2", rows[1].Question);
    }

    [Fact]
    public void TestNothingReadGivesNoRows()
    {
        Assert.Empty(AssessmentRunAnswerRows.Build(null, null, null, null, null, n => n.ToString(), Redacted, Culture));
    }

    /// <summary>Every key the mapper's callers hand to the localizer exists in every shipped culture.</summary>
    [Theory]
    [InlineData("Localization.resx")]
    [InlineData("Localization.en-US.resx")]
    [InlineData("Localization.pt-BR.resx")]
    public void TestEveryKeyTheGridUsesResolvesIn(string file)
    {
        var declared = XDocument.Load(EntityConfigurationSchema.ResourcePath(file)).Root!
            .Elements("data")
            .Select(d => d.Attribute("name")?.Value)
            .ToHashSet(StringComparer.Ordinal);

        var missing = AssessmentRunAnswerRows.MessageKeys.Where(k => !declared.Contains(k)).ToList();

        Assert.True(missing.Count == 0, $"{file} does not declare: {string.Join(", ", missing)}");
    }

    /// <summary>The grid is bound to the mapper's row (not the legacy entity) and reads the viewer's table.</summary>
    [Fact]
    public void TestTheGridIsBoundToTheViewersRowsAndTheViewModelReadsTheViewersTable()
    {
        var view = Source(Path.Combine("Views", "Assessments", "AssessmentsRunsListView.axaml"));
        var viewModel = Source(Path.Combine("ViewModels", "Assessments", "AssessmentsRunsListViewModel.cs"));

        Assert.DoesNotContain("Question.Question", view);
        Assert.DoesNotContain("Answer.Answer", view);
        Assert.Contains("GetDraftAnswersAsync", viewModel);
        Assert.Contains("AssessmentRunAnswerRows.Build", viewModel);
    }

    private static string Source(string relative)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "GUIClient", relative);
            if (System.IO.File.Exists(candidate)) return System.IO.File.ReadAllText(candidate);
        }

        throw new InvalidOperationException($"Could not find GUIClient/{relative} walking up from {AppContext.BaseDirectory}.");
    }
}
