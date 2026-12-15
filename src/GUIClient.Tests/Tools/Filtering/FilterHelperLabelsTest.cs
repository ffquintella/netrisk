using System.Globalization;
using System.Linq;
using GUIClient.Tools.Filtering;
using JetBrains.Annotations;
using Xunit;

namespace GUIClient.Tests.Tools.Filtering;

/// <summary>
/// M81 (S69): what the helper shows. Words are localized, wire names and values never are; every field the catalogue
/// knows has a label that resolves in the neutral resource (a missing one would render as its key).
/// </summary>
[TestSubject(typeof(FilterHelperLabels))]
public class FilterHelperLabelsTest
{
    private static readonly FilterHelperLabels Labels = new(new ResxLocalizer(), FindingFilterFields.Catalog);

    [Fact]
    public void TestEveryCatalogueFieldHasAResolvedLabel()
    {
        foreach (var field in FindingFilterFields.Catalog.All)
        {
            var label = Labels.Field(field.Name);
            Assert.False(string.IsNullOrWhiteSpace(label), field.Name);
            Assert.DoesNotContain("FilterHelper", label);
        }
    }

    [Fact]
    public void TestEveryOperatorOfEveryFieldHasWords()
    {
        foreach (var field in FindingFilterFields.Catalog.All)
        foreach (var op in field.Operators)
            Assert.DoesNotContain("FilterHelper", Labels.Operator(op, field.Kind));
    }

    [Fact]
    public void TestEverySeverityAndLifecycleValueHasWords()
    {
        Assert.All(FindingFilterFields.SeverityValues, v => Assert.DoesNotContain("FilterHelper", Labels.Severity(v)));
        Assert.All(FindingFilterFields.LifecycleValues, v => Assert.DoesNotContain("FilterHelper", Labels.Lifecycle(v)));
        Assert.Equal("Critical", Labels.Severity("4"));
        Assert.Equal("False positive", Labels.Lifecycle("FalsePositive"));
    }

    [Fact]
    public void TestAChipReadsAsFieldOperatorValues()
    {
        Assert.Equal("Severity is Critical, High",
            Labels.Chip(FilterTerm.Of(FindingFilterFields.Impact, FilterOperator.Equals, "4", "3")));
        Assert.Equal("Assignee id is none",
            Labels.Chip(FilterTerm.Of(FindingFilterFields.Analyst, FilterOperator.Equals, (string?)null)));
        Assert.Equal("First detection on or after 2026-12-08",
            Labels.Chip(FilterTerm.Of(FindingFilterFields.FirstDetection, FilterOperator.GreaterOrEqual, "2026-12-08")));
        Assert.Equal("status==1", Labels.Chip(FilterTerm.Raw("status==1", isSieve: true)));
    }

    /// <summary>EPSS reads as a percentage in the user's culture; the term behind it keeps its invariant fraction.</summary>
    [Fact]
    public void TestEpssReadsAsAPercentageInTheUsersCulture()
    {
        var term = FilterTerm.Of(FindingFilterFields.Epss, FilterOperator.GreaterOrEqual, "0.125");
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("pt-BR");
            Assert.Equal("EPSS ≥ 12,5%", Labels.Chip(term));
            Assert.Equal("epss>=0.125", SieveFilterSyntax.ToSieve([term]));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void TestEveryOfferedFieldIsAPickerOperatorOfItsOwn() =>
        Assert.All(FindingFilterFields.Catalog.Offered,
            f => Assert.True(f.PickerOperators.All(f.Operators.Contains), f.Name));
}
