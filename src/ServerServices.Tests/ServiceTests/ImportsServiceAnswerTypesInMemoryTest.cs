using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ClosedXML.Excel;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using ServerServices.Interfaces;
using ServerServices.Services;
using Xunit;

namespace ServerServices.Tests.ServiceTests;

/// <summary>
/// M85 (T538, S71 D13): a template names each question's answer type, a number range and an entity filter; a template
/// without them imports as before, every question multiple choice.
/// </summary>
[TestSubject(typeof(ImportsService))]
public class ImportsServiceAnswerTypesInMemoryTest : InMemoryServiceTestBase
{
    private readonly IImportsService _svc;

    public ImportsServiceAnswerTypesInMemoryTest()
    {
        _svc = GetService<IImportsService>();
        Seed(ctx => ctx.Entities.Add(new Entity
        {
            Id = 7, DefinitionName = "unit", DefinitionVersion = "1", Status = "active", Created = DateTime.UtcNow,
            Updated = DateTime.UtcNow
        }));
    }

    private const string Typed = @"{
        ""Name"": ""Inventory"",
        ""Questions"": [
            { ""QuestionText"": ""Choose"", ""Order"": 1, ""Answers"": [ { ""Answer"": ""Yes"" }, { ""Answer"": ""No"" } ] },
            { ""QuestionText"": ""Pick"", ""Order"": 2, ""AnswerType"": ""dropdown"", ""Answers"": [ { ""Answer"": ""A"" } ] },
            { ""QuestionText"": ""Describe"", ""Order"": 3, ""AnswerType"": ""Text"", ""Answers"": [ { ""Answer"": ""ignored"" } ] },
            { ""QuestionText"": ""When"", ""Order"": 4, ""AnswerType"": ""date"" },
            { ""QuestionText"": ""How many"", ""Order"": 5, ""AnswerType"": ""number"", ""MinValue"": 0, ""MaxValue"": 10.5 },
            { ""QuestionText"": ""Attach"", ""Order"": 6, ""AnswerType"": ""file"" },
            { ""QuestionText"": ""Which unit"", ""Order"": 7, ""AnswerType"": ""entity"",
              ""EntityFilter"": { ""rootEntityId"": 7, ""includeRoot"": true, ""types"": [""unit""] } }
        ]
    }";

    [Fact]
    public async Task TestATemplateCarriesEachQuestionsTypeAndSettings()
    {
        var assessment = await _svc.ImportAssessmentFromJsonAsync(Typed);

        using var db = OpenContext();
        var questions = db.AssessmentQuestions.Where(q => q.AssessmentId == assessment.Id).OrderBy(q => q.Order).ToList();
        Assert.Equal(new[]
        {
            AssessmentAnswerType.MultipleChoice, AssessmentAnswerType.Dropdown, AssessmentAnswerType.Text,
            AssessmentAnswerType.Date, AssessmentAnswerType.Number, AssessmentAnswerType.File, AssessmentAnswerType.Entity
        }, questions.Select(q => q.AnswerType).ToArray());

        Assert.Equal(0m, questions[4].MinValue);
        Assert.Equal(10.5m, questions[4].MaxValue);
        Assert.Equal("{\"rootEntityId\":7,\"includeRoot\":true,\"types\":[\"unit\"]}", questions[6].EntityFilterJson);

        // The free-text question's stray option is not imported; the choices keep theirs.
        Assert.Empty(db.AssessmentAnswers.Where(a => a.QuestionId == questions[2].Id));
        Assert.Equal(2, db.AssessmentAnswers.Count(a => a.QuestionId == questions[0].Id));
    }

    [Fact]
    public async Task TestThePreviewCountsOnlyTheOptionsOfChoiceQuestionsAndWarnsAboutTheRest()
    {
        var preview = await _svc.PreviewAssessmentFromJsonAsync(Typed);

        Assert.True(preview.Valid);
        Assert.Equal(3, preview.AnswerCount);
        Assert.Contains(preview.Warnings, w => w.Contains("text question has no options"));
    }

    [Theory]
    [InlineData(@"""AnswerType"": ""slider""")]
    [InlineData(@"""AnswerType"": ""number"", ""MinValue"": 5, ""MaxValue"": 1")]
    [InlineData(@"""AnswerType"": ""entity"", ""EntityFilter"": { ""owner"": ""me"" }")]
    [InlineData(@"""AnswerType"": ""entity"", ""EntityFilter"": { ""filter"": ""name=App"" }")]
    public async Task TestAnUnknownTypeOrABadSettingIsARowError(string settings)
    {
        var json = $@"{{ ""Name"": ""Bad"", ""Questions"": [ {{ ""QuestionText"": ""Q"", {settings} }} ] }}";

        var preview = await _svc.PreviewAssessmentFromJsonAsync(json);

        Assert.False(preview.Valid);
        Assert.Contains(preview.Errors, e => e.Row == 1);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _svc.ImportAssessmentFromJsonAsync(json));
    }

    [Fact]
    public async Task TestAnEntityFilterRootedOutsideTheImportersScopeFailsTheImportWhole()
    {
        var json = @"{ ""Name"": ""Rooted"", ""Questions"": [
            { ""QuestionText"": ""Q"", ""AnswerType"": ""entity"", ""EntityFilter"": { ""rootEntityId"": 999 } } ] }";

        await Assert.ThrowsAsync<InvalidOperationException>(() => _svc.ImportAssessmentFromJsonAsync(json));

        using var db = OpenContext();
        Assert.Empty(db.Assessments.Where(a => a.Name == "Rooted"));
    }

    [Fact]
    public async Task TestTheExcelTypeColumnIsOptional()
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Template");
        string[] header = ["Page", "Question", "Order", "Condition", "Explanation", "Answers", "Type"];
        for (var i = 0; i < header.Length; i++) sheet.Cell(1, i + 1).Value = header[i];
        sheet.Cell(2, 2).Value = "Firewalls?";
        sheet.Cell(2, 6).Value = "Yes | No";
        sheet.Cell(3, 2).Value = "Since when?";
        sheet.Cell(3, 7).Value = "date";

        using var ms = new MemoryStream();
        workbook.SaveAs(ms);
        ms.Position = 0;

        var assessment = await _svc.ImportAssessmentFromExcelAsync(ms, "Typed sheet");

        using var db = OpenContext();
        var types = db.AssessmentQuestions.Where(q => q.AssessmentId == assessment.Id).OrderBy(q => q.Id)
            .Select(q => q.AnswerType).ToArray();
        Assert.Equal(new[] { AssessmentAnswerType.MultipleChoice, AssessmentAnswerType.Date }, types);
    }
}
