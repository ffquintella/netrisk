using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using GUIClient.Tools.Filtering;
using JetBrains.Annotations;
using Xunit;

namespace GUIClient.Tests.Tools.Filtering;

/// <summary>
/// M81, T525 (S69): the filter helper's serializer. The list endpoint reads Sieve only — a Gridify-looking clause is
/// dropped by the server and the list comes back unfiltered — so every term is written as Sieve, read back as the same
/// term, and anything the parser cannot map is kept verbatim as a raw term, never dropped.
/// </summary>
[TestSubject(typeof(SieveFilterSyntax))]
public class SieveFilterSyntaxTest
{
    private static readonly FilterFieldCatalog Catalog = FindingFilterFields.Catalog;

    /// <summary>A valid value of each field, for each kind.</summary>
    private static string Sample(FilterFieldDefinition field) => field switch
    {
        { FixedValues: { } values } => values[0],
        { IdValues: true } => "12",
        { Kind: FilterFieldKind.Number, IsInteger: true } => "3",
        { Kind: FilterFieldKind.Number, DisplayScale: 100m } => "0.25",
        { Kind: FilterFieldKind.Number } => "7.5",
        { Kind: FilterFieldKind.Date } => "2026-12-08",
        _ => "web, db|01\\x"
    };

    public static IEnumerable<object[]> EveryFieldAndOperator() =>
        Catalog.All.SelectMany(f => f.Operators.Select(op => new object[] { f.Name, op }));

    [Theory]
    [MemberData(nameof(EveryFieldAndOperator))]
    public void TestEveryFieldAndOperatorRoundTrips(string fieldName, FilterOperator op)
    {
        var field = Catalog.Find(fieldName)!;
        var term = FilterTerm.Of(field.Name, op, Sample(field));

        var text = SieveFilterSyntax.ToSieve([term]);
        var parsed = SieveFilterSyntax.Parse(text, Catalog);

        Assert.True(parsed.IsFullyStructured, $"{text} did not parse back as a chip");
        Assert.Equal(term, Assert.Single(parsed.Terms));
        Assert.Equal(text, SieveFilterSyntax.ToSieve(parsed.Terms));
    }

    [Fact]
    public void TestSeveralTermsAreAndedWithCommasAndValuesOredWithBars()
    {
        IReadOnlyList<FilterTerm> terms =
        [
            FilterTerm.Of(FindingFilterFields.Impact, FilterOperator.Equals, "4", "3"),
            FilterTerm.Of(FindingFilterFields.Lifecycle, FilterOperator.Equals, "Active"),
            FilterTerm.Of(FindingFilterFields.Epss, FilterOperator.GreaterOrEqual, "0.5")
        ];

        var text = SieveFilterSyntax.ToSieve(terms);

        Assert.Equal("impact==4|3,lifecycle==Active,epss>=0.5", text);
        Assert.Equal(terms, SieveFilterSyntax.Parse(text, Catalog).Terms);
    }

    /// <summary>
    /// M81 review: a negated term with several values is written as one Sieve clause, <c>field!=a|b</c> — the server reads
    /// it as "none of a, b" — and parses back as the same single term, for every negated operator a field takes.
    /// </summary>
    [Theory]
    [InlineData(FindingFilterFields.Impact, FilterOperator.NotEquals, "4", "3", "impact!=4|3")]
    [InlineData(FindingFilterFields.Lifecycle, FilterOperator.NotEquals, "Active", "Verified", "lifecycle!=Active|Verified")]
    [InlineData(FindingFilterFields.Assignee, FilterOperator.NotEquals, "Ana", null, "assignee!=Ana|null")]
    [InlineData(FindingFilterFields.Title, FilterOperator.NotContainsIgnoreCase, "a,b", "c", @"title!@=*a\,b|c")]
    [InlineData(FindingFilterFields.Hostname, FilterOperator.NotStartsWith, "web", "db", "hostname!_=web|db")]
    public void TestANegatedTermOfSeveralValuesRoundTripsAsOneClause(string field, FilterOperator op, string first,
        string? second, string expected)
    {
        var term = FilterTerm.Of(field, op, first, second);

        var text = SieveFilterSyntax.ToSieve([term]);
        var parsed = SieveFilterSyntax.Parse(text, Catalog);

        Assert.Equal(expected, text);
        Assert.Equal(term, Assert.Single(parsed.Terms));
    }

    /// <summary>The characters the server splits on are escaped, and a value starting like an operator stays a value.</summary>
    [Theory]
    [InlineData("a,b", @"title==a\,b")]
    [InlineData("a|b", @"title==a\|b")]
    [InlineData(@"a\b", @"title==a\\b")]
    [InlineData("*x", @"title==\*x")]
    [InlineData("=x", @"title==\=x")]
    [InlineData("a_=b", "title==a_=b")]
    public void TestValuesAreEscapedAndReadBack(string value, string expected)
    {
        var term = FilterTerm.Of(FindingFilterFields.Title, FilterOperator.Equals, value);

        Assert.Equal(expected, SieveFilterSyntax.ToSieve([term]));
        Assert.Equal(term, Assert.Single(SieveFilterSyntax.Parse(expected, Catalog).Terms));
    }

    /// <summary>The clause is split at its first operator, as the server's translator does since M81.</summary>
    [Fact]
    public void TestAValueHoldingOperatorTextIsSplitAtTheFirstOperator()
    {
        var term = Assert.Single(SieveFilterSyntax.Parse("title==a_=b", Catalog).Terms);

        Assert.Equal(FilterOperator.Equals, term.Operator);
        Assert.Equal(["a_=b"], term.Values);
    }

    [Fact]
    public void TestNullIsSievesNoneKeyword()
    {
        var term = FilterTerm.Of(FindingFilterFields.Analyst, FilterOperator.Equals, (string?)null);

        Assert.Equal("analyst==null", SieveFilterSyntax.ToSieve([term]));
        Assert.Equal(term, Assert.Single(SieveFilterSyntax.Parse("analyst==null", Catalog).Terms));
    }

    /// <summary>Field names compare as the server's mapper compares them; the lifecycle is canonicalized to its member name.</summary>
    [Fact]
    public void TestFieldNamesAndLifecycleNamesAreCanonicalized()
    {
        var parsed = SieveFilterSyntax.Parse("IMPACT==4,Lifecycle==riskaccepted,score>=7", Catalog);

        Assert.True(parsed.IsFullyStructured);
        Assert.Equal("impact==4,lifecycle==RiskAccepted,Score>=7", SieveFilterSyntax.ToSieve(parsed.Terms));
    }

    /// <summary>Unmapped terms are kept verbatim as raw chips and still sent (T525: never dropped).</summary>
    [Theory]
    [InlineData("status==1")]                  // the legacy status column: query mode only (S69)
    [InlineData("nome@=web")]                  // a localized name: works on the server, unknown here
    [InlineData("impact==Critical")]           // severity is stored as the band's number, never its name
    [InlineData("lifecycle==Open")]            // not a FindingStatus member
    [InlineData("epss>=half")]                 // not a number
    [InlineData("impact@=4")]                  // an operator a choice field does not take
    [InlineData("first_detection>=12/08/2026")] // a culture's date, not yyyy-MM-dd
    [InlineData("lifecycle==null")]            // the server refuses null for the lifecycle
    public void TestAnUnmappedTermIsKeptRawAndStillSent(string clause)
    {
        var parsed = SieveFilterSyntax.Parse("impact==4," + clause, Catalog);

        Assert.False(parsed.IsFullyStructured);
        Assert.Equal(2, parsed.Terms.Count);
        var raw = parsed.Terms[1];
        Assert.True(raw.IsRaw);
        Assert.False(raw.IsInert);
        Assert.Equal("impact==4," + clause, SieveFilterSyntax.ToSieve(parsed.Terms));
    }

    /// <summary>A clause with no Sieve operator would be dropped by the server: it is kept, never sent.</summary>
    [Theory]
    [InlineData("lifecycle=Active")]
    [InlineData("(impact=4|impact=3)")]
    [InlineData("just words")]
    public void TestAClauseWithoutASieveOperatorIsInert(string clause)
    {
        var parsed = SieveFilterSyntax.Parse("impact==4," + clause, Catalog);

        Assert.True(parsed.HasInert);
        Assert.True(parsed.Terms.Last().IsInert);
        Assert.Equal("impact==4", SieveFilterSyntax.ToSieve(parsed.Terms));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" , ,")]
    public void TestABlankFilterIsNoTerm(string? text) =>
        Assert.Empty(SieveFilterSyntax.Parse(text, Catalog).Terms);

    /// <summary>The search box's clause is an OR over three names, a known pseudo-field.</summary>
    [Fact]
    public void TestTheSearchClauseIsAKnownTerm()
    {
        var term = Assert.Single(SieveFilterSyntax.Parse("(title|cve|hostname)@=*log4j", Catalog).Terms);

        Assert.Equal(FindingFilterFields.Search, term.Field);
        Assert.Equal(FilterOperator.ContainsIgnoreCase, term.Operator);
        Assert.Equal(["log4j"], term.Values);
    }

    /// <summary>EPSS: percent on screen, a 0–1 fraction on the wire, written with a dot in every culture.</summary>
    [Theory]
    [InlineData(50, "0.5")]
    [InlineData(12.5, "0.125")]
    [InlineData(100, "1")]
    [InlineData(0, "0")]
    public void TestEpssPercentIsAFractionOnTheWire(double percent, string wire)
    {
        var epss = Catalog.Find(FindingFilterFields.Epss)!;
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("pt-BR");
            Assert.Equal(wire, epss.ToWire((decimal)percent));
            Assert.Equal((decimal)percent, epss.ToDisplay(wire));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    /// <summary>A view saved under pt-BR is the same text under en-US: nothing on the wire depends on the culture.</summary>
    [Fact]
    public void TestTheWireTextDoesNotDependOnTheCulture()
    {
        string Write()
        {
            var score = Catalog.Find(FindingFilterFields.Score)!;
            return SieveFilterSyntax.ToSieve([
                FilterTerm.Of(FindingFilterFields.Score, FilterOperator.GreaterOrEqual, score.ToWire(7.5m)),
                FilterTerm.Of(FindingFilterFields.Lifecycle, FilterOperator.Equals, "Verified"),
                FindingQuickFilters.NewInSevenDaysTerms(FilterHelperFixture.Now)[0]
            ]);
        }

        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("pt-BR");
            var portuguese = Write();
            CultureInfo.CurrentCulture = new CultureInfo("en-US");

            Assert.Equal(portuguese, Write());
            Assert.Equal("Score>=7.5,lifecycle==Verified,first_detection>=2026-12-08", portuguese);
            Assert.True(SieveFilterSyntax.Parse(portuguese, Catalog).IsFullyStructured);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData("title==x", 5, FilterOperator.Equals)]
    [InlineData("title==*x", 5, FilterOperator.EqualsIgnoreCase)]
    [InlineData("title!@=*x", 5, FilterOperator.NotContainsIgnoreCase)]
    [InlineData("Score>=7", 5, FilterOperator.GreaterOrEqual)]
    [InlineData("Score>7", 5, FilterOperator.GreaterThan)]
    [InlineData("title@=a==b", 5, FilterOperator.Contains)]
    public void TestTheOperatorIsTheFirstOneInTheClauseAndTheLongestThere(string clause, int index, FilterOperator op)
    {
        var found = SieveOperators.Find(clause);

        Assert.NotNull(found);
        Assert.Equal(index, found.Value.Index);
        Assert.Equal(op, found.Value.Operator);
    }

    [Fact]
    public void TestAClauseStartingWithAnOperatorHasNoName() =>
        Assert.Null(SieveOperators.Find("==x"));
}
