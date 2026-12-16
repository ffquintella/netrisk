using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using DAL.Enums;
using GUIClient.Tests.Resources;
using GUIClient.Tools;
using JetBrains.Annotations;
using Model.Assessments;
using Xunit;

namespace GUIClient.Tests.Tools;

/// <summary>
/// M85 (T536, T537, S71): the builder's type picker and the run viewer's typed answers — what a control's value is
/// stored as whatever the screen's culture, when a question counts as answered, and the entity filter form.
/// </summary>
[TestSubject(typeof(AssessmentAnswerTypeChoices))]
public class AssessmentAnswerTypeChoicesTest
{
    [Fact]
    public void TestThePickerOffersEveryTypeOnceWithMultipleChoiceFirst()
    {
        var offered = AssessmentAnswerTypeChoices.Types.Select(t => t.Type).ToList();

        Assert.Equal(AssessmentAnswerType.MultipleChoice, offered[0]);
        Assert.Equal(Enum.GetValues<AssessmentAnswerType>().OrderBy(t => t), offered.OrderBy(t => t));
        Assert.Equal(offered.Count, AssessmentAnswerTypeChoices.Types.Select(t => t.LabelKey).Distinct().Count());
    }

    [Theory]
    [InlineData(AssessmentAnswerType.MultipleChoice, "Yes", 0, true)]
    [InlineData(AssessmentAnswerType.Text, "   ", 0, false)]
    [InlineData(AssessmentAnswerType.Date, "2026-12-16", 0, true)]
    [InlineData(AssessmentAnswerType.Entity, null, 0, false)]
    [InlineData(AssessmentAnswerType.File, null, 1, true)]
    [InlineData(AssessmentAnswerType.File, "stray", 0, false)]
    public void TestAQuestionIsAnsweredByItsValueOrForAFileByItsFiles(AssessmentAnswerType type, string? value, int files,
        bool expected)
    {
        Assert.Equal(expected, AssessmentAnswerTypeChoices.IsAnswered(type, value, files));
    }

    /// <summary>The pt-BR screen types "1,5"; the box hands over 1.5 and it is stored with a dot.</summary>
    [Fact]
    public void TestANumberIsStoredCultureFreeAndRoundedToTheStoredScale()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("pt-BR");
            Assert.Equal("\"1.5\"", AssessmentAnswerTypeChoices.NumberContent(1.5m));
            Assert.Equal("\"0.123457\"", AssessmentAnswerTypeChoices.NumberContent(0.1234567m));
            Assert.Equal("\"\"", AssessmentAnswerTypeChoices.NumberContent(null));
            Assert.Equal(1.5m, AssessmentAnswerTypeChoices.NumberOf("1.5"));
            Assert.Null(AssessmentAnswerTypeChoices.NumberOf("1,5"));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    /// <summary>The picked calendar day is stored as it is, never moved by a UTC conversion.</summary>
    [Fact]
    public void TestADateIsStoredAsTheCalendarDayPicked()
    {
        var lateEveningInBrasilia = new DateTimeOffset(2026, 12, 16, 23, 30, 0, TimeSpan.FromHours(-3));

        Assert.Equal("\"2026-12-16\"", AssessmentAnswerTypeChoices.DateContent(lateEveningInBrasilia));
        Assert.Equal("\"\"", AssessmentAnswerTypeChoices.DateContent(null));
        Assert.Equal(new DateTime(2026, 12, 16), AssessmentAnswerTypeChoices.DateOf("2026-12-16")!.Value.Date);
        Assert.Null(AssessmentAnswerTypeChoices.DateOf("16/12/2026"));
    }

    [Fact]
    public void TestTheRangeHintNamesTheBoundsTheQuestionHas()
    {
        var pt = new CultureInfo("pt-BR");

        Assert.Equal("NumberRangeMSG|0|10,5", Unpack(AssessmentAnswerTypeChoices.RangeHint(0m, 10.5m, pt)));
        Assert.Equal("NumberMinMSG|1", Unpack(AssessmentAnswerTypeChoices.RangeHint(1m, null, pt)));
        Assert.Equal("NumberMaxMSG|9", Unpack(AssessmentAnswerTypeChoices.RangeHint(null, 9m, pt)));
        Assert.Null(AssessmentAnswerTypeChoices.RangeHint(null, null, pt));
    }

    private static string Unpack((string Key, string[] Args)? hint) =>
        string.Join("|", new[] { hint!.Value.Key }.Concat(hint.Value.Args));

    [Fact]
    public void TestTheFilterFormBuildsTheStoredFilterAndReadsItBack()
    {
        var json = AssessmentAnswerTypeChoices.EntityFilterJson(12, true, " application, server ,", "status==active", out var error);

        Assert.Null(error);
        Assert.Equal("{\"rootEntityId\":12,\"includeRoot\":true,\"types\":[\"application\",\"server\"],\"filter\":\"status==active\"}", json);
        var fields = AssessmentAnswerTypeChoices.EntityFilterFields(json);
        Assert.Equal(12, fields.RootEntityId);
        Assert.True(fields.IncludeRoot);
        Assert.Equal("application, server", fields.TypesText);
        Assert.Equal("status==active", fields.FilterText);
    }

    [Fact]
    public void TestAnEmptyFilterFormIsNoFilterAndAnOversizedOneIsRefused()
    {
        Assert.Null(AssessmentAnswerTypeChoices.EntityFilterJson(null, true, "", " ", out var none));
        Assert.Null(none);

        Assert.Null(AssessmentAnswerTypeChoices.EntityFilterJson(null, false, null,
            new string('x', AssessmentEntityFilter.MaxFilterLength + 1), out var tooLong));
        Assert.NotNull(tooLong);
    }

    /// <summary>Every key the builder and viewer compute exists in every shipped culture.</summary>
    [Theory]
    [InlineData("Localization.resx")]
    [InlineData("Localization.en-US.resx")]
    [InlineData("Localization.pt-BR.resx")]
    public void TestEveryComputedKeyResolvesIn(string file)
    {
        var declared = XDocument.Load(EntityConfigurationSchema.ResourcePath(file)).Root!
            .Elements("data")
            .Select(d => d.Attribute("name")?.Value)
            .ToHashSet(StringComparer.Ordinal);

        var missing = AssessmentAnswerTypeChoices.MessageKeys.Where(k => !declared.Contains(k)).ToList();

        Assert.True(missing.Count == 0, $"{file} does not declare: {string.Join(", ", missing)}");
    }

    // --- the views' contract --------------------------------------------------------------------------------------------

    private static string Source(string relative)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "GUIClient", relative);
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
        }

        throw new InvalidOperationException($"Could not find GUIClient/{relative} walking up from {AppContext.BaseDirectory}.");
    }

    /// <summary>The viewer renders one control per type, each shown only for its type.</summary>
    [Theory]
    [InlineData("IsMultipleChoice")]
    [InlineData("IsDropdown")]
    [InlineData("IsText")]
    [InlineData("IsDate")]
    [InlineData("IsNumber")]
    [InlineData("IsEntity")]
    [InlineData("IsFile")]
    public void TestTheRunViewerShowsAControlForEachType(string flag)
    {
        Assert.Contains($"IsVisible=\"{{Binding {flag}}}\"", Source("Views/Assessments/AssessmentRunViewer.axaml"));
    }

    /// <summary>The builder offers the options editor for choices only, and the type's own settings.</summary>
    [Theory]
    [InlineData("ShowsOptions")]
    [InlineData("IsNumber")]
    [InlineData("IsEntity")]
    public void TestTheBuilderShowsEachTypesSettingsOnlyForIt(string flag)
    {
        Assert.Contains($"IsVisible=\"{{Binding {flag}}}\"", Source("Views/Assessments/AssessmentBuilderView.axaml"));
    }
}
