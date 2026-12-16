using System;
using System.Globalization;
using System.Linq;
using GUIClient.Tools.AssessmentRiskLinks;
using JetBrains.Annotations;
using Model.Assessments;
using Xunit;

namespace GUIClient.Tests.Tools.AssessmentRiskLinks;

/// <summary>
/// M86 (T547, S72 D7): the risk screen's "Assessments citing this risk" rows — assessment, run date, entity, status and
/// how the run cites the risk, in the server's order — and the runs the reader may not see as a count (D6).
/// </summary>
[TestSubject(typeof(AssessmentRunCitationRows))]
public class AssessmentRunCitationRowsTest
{
    private static readonly AssessmentRunCitationStrings Strings = new()
    {
        StatusOpen = "Open", StatusSubmitted = "Submitted", StatusCancelled = "Cancelled",
        CitedByRun = "Run", CitedByOneAnswer = "1 answer", CitedByAnswersFormat = "{0} answers",
        HiddenOne = "1 more run you cannot see.", HiddenManyFormat = "{0} more runs you cannot see.",
        EntityOutsideScope = "An entity outside your scope"
    };

    /// <summary>
    /// Security (S72 D14): a run whose entity the server withheld reads as "an entity outside your scope" — not as "#",
    /// not as a guessed id — and the row still shows the rest of the run.
    /// </summary>
    [Fact]
    public void TestARedactedEntityReadsAsOutsideYourScope()
    {
        var citation = Citation(10, true);
        citation.EntityId = null;
        citation.EntityName = null;
        citation.EntityRedacted = true;

        var row = Assert.Single(AssessmentRunCitationRows.Build(new AssessmentRunCitationList { Runs = [citation] }, Strings,
            CultureInfo.InvariantCulture));

        Assert.Equal("An entity outside your scope", row.EntityText);
        Assert.Equal("PENTEST - EXECUÇÃO EXTERNA", row.AssessmentText);
        Assert.Equal("Submitted", row.StatusText);
    }

    private static AssessmentRunCitation Citation(int runId, bool byRun, params int[] questions) => new()
    {
        RunId = runId, AssessmentId = 2, AssessmentName = "PENTEST - EXECUÇÃO EXTERNA",
        RunDate = new DateTime(2026, 12, 14), EntityId = 7, EntityName = "Portal",
        Status = (int)AssessmentStatus.Submitted, CitedByRun = byRun, CitingQuestionIds = [.. questions]
    };

    [Fact]
    public void TestARowShowsTheAssessmentDateEntityStatusAndHowItCites()
    {
        var rows = AssessmentRunCitationRows.Build(new AssessmentRunCitationList { Runs = [Citation(10, true, 301, 302)] },
            Strings, CultureInfo.InvariantCulture);

        var row = Assert.Single(rows);
        Assert.Equal((10, 2), (row.RunId, row.AssessmentId));
        Assert.Equal("PENTEST - EXECUÇÃO EXTERNA", row.AssessmentText);
        Assert.Equal("12/14/2026", row.RunDateText);
        Assert.Equal("Portal", row.EntityText);
        Assert.Equal("Submitted", row.StatusText);
        Assert.Equal("Run · 2 answers", row.CitedByText);
    }

    [Fact]
    public void TestTheRowsKeepTheServersNewestFirstOrder()
    {
        var rows = AssessmentRunCitationRows.Build(new AssessmentRunCitationList
        {
            Runs = [Citation(12, true), Citation(11, false, 301), Citation(10, true)]
        }, Strings, CultureInfo.InvariantCulture);

        Assert.Equal([12, 11, 10], rows.Select(r => r.RunId));
    }

    [Theory]
    [InlineData(true, new int[0], "Run")]
    [InlineData(false, new[] { 301 }, "1 answer")]
    [InlineData(false, new[] { 301, 302, 302 }, "2 answers")]
    [InlineData(true, new[] { 301 }, "Run · 1 answer")]
    public void TestHowARunCitesTheRisk(bool byRun, int[] questions, string expected)
    {
        Assert.Equal(expected, AssessmentRunCitationRows.CitedByText(Citation(10, byRun, questions), Strings,
            CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData(0, "Open")]
    [InlineData(1, "Submitted")]
    [InlineData(2, "Cancelled")]
    [InlineData(9, "9")]
    public void TestTheStatusReadsAsItsName(int status, string expected)
    {
        Assert.Equal(expected, AssessmentRunCitationRows.StatusText(status, Strings));
    }

    [Fact]
    public void TestAMissingNameOrDateFallsBackWithoutInventingOne()
    {
        var citation = Citation(10, true);
        citation.AssessmentName = null;
        citation.EntityName = " ";
        citation.RunDate = null;

        var row = Assert.Single(AssessmentRunCitationRows.Build(new AssessmentRunCitationList { Runs = [citation] }, Strings,
            CultureInfo.InvariantCulture));

        Assert.Equal(("#2", "#7", ""), (row.AssessmentText, row.EntityText, row.RunDateText));
    }

    [Theory]
    [InlineData(0, "")]
    [InlineData(1, "1 more run you cannot see.")]
    [InlineData(4, "4 more runs you cannot see.")]
    public void TestTheHiddenRunsAreACount(int hidden, string expected)
    {
        Assert.Equal(expected, Strings.Hidden(hidden));
    }

    [Fact]
    public void TestAFailedReadHasNoRows()
    {
        Assert.Empty(AssessmentRunCitationRows.Build(null, Strings, CultureInfo.InvariantCulture));
    }
}
