using System;
using System.Globalization;
using System.Linq;
using GUIClient.Tools.Filtering;
using JetBrains.Annotations;
using Xunit;

namespace GUIClient.Tests.Tools.Filtering;

/// <summary>
/// M81, T526 (S69 §Design 2): the four quick filters, as the exact Sieve the server receives.
/// <c>ServerServices.Tests/Filtering/FilterHelperQueriesEndToEndTest</c> runs these same strings through the list's real
/// path, so a change here that the server would read differently fails there.
/// </summary>
[TestSubject(typeof(FindingQuickFilters))]
public class FindingQuickFiltersTest
{
    [Theory]
    [InlineData(FindingQuickFilters.CriticalAndOpen, "impact==4,lifecycle==Active|Verified")]
    [InlineData(FindingQuickFilters.LikelyExploited, "epss>=0.5,lifecycle==Active")]
    [InlineData(FindingQuickFilters.Unassigned, "analyst==null")]
    [InlineData(FindingQuickFilters.NewInSevenDays, "first_detection>=2026-12-08")]
    public void TestEachQuickFilterIsTheSieveTheServerIsTestedWith(string key, string expected)
    {
        var pill = FindingQuickFilters.All.Single(q => q.Key == key);

        Assert.Equal(expected, SieveFilterSyntax.ToSieve(pill.Terms(FilterHelperFixture.Now)));
    }

    /// <summary>Every quick filter is made of chips, so applying one shows chips the user can remove one by one.</summary>
    [Fact]
    public void TestEveryQuickFilterIsMadeOfChips()
    {
        foreach (var pill in FindingQuickFilters.All)
        {
            var text = SieveFilterSyntax.ToSieve(pill.Terms(FilterHelperFixture.Now));
            Assert.True(SieveFilterSyntax.Parse(text, FindingFilterFields.Catalog).IsFullyStructured, pill.Key);
        }
    }

    /// <summary>"New in 7 days" counts UTC days back from now and writes the date invariantly, whatever the culture.</summary>
    [Fact]
    public void TestNewInSevenDaysIsRelativeToNowAndCultureFree()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("pt-BR");
            var term = FindingQuickFilters.NewInSevenDaysTerms(new DateTime(2027, 1, 3, 23, 59, 0, DateTimeKind.Utc))[0];

            Assert.Equal(["2026-12-27"], term.Values);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }
}
