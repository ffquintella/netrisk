using JetBrains.Annotations;
using ServerServices.Filtering;
using Xunit;

namespace ServerServices.Tests.Filtering;

/// <summary>
/// The facet rule's string half (S69, T524): <see cref="SieveSyntaxTranslator.WithoutFields"/> drops every clause naming
/// one of the fields — case-insensitively, as the mapper names them — and keeps the rest verbatim, escapes included.
/// </summary>
[TestSubject(typeof(SieveSyntaxTranslator))]
public class SieveSyntaxTranslatorWithoutFieldsTest
{
    [Theory]
    [InlineData("impact==High|Critical,lifecycle==Active", new[] { "impact" }, "lifecycle==Active")]
    [InlineData("Impact==High,impact!=Low,epss>=0.5", new[] { "impact" }, "epss>=0.5")]
    [InlineData("analyst==3,assignee==Ana,title@=x", new[] { "analyst", "assignee" }, "title@=x")]
    [InlineData("title@=a\\,b,impact==High", new[] { "impact" }, "title@=a\\,b")]
    [InlineData("impacto==Alto,lifecycle==Active", new[] { "impact", "impacto" }, "lifecycle==Active")]
    public void TestTheFieldsClausesAreDroppedAndTheRestKept(string filter, string[] fields, string expected) =>
        Assert.Equal(expected, SieveSyntaxTranslator.WithoutFields(filter, fields));

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    [InlineData("impact==High")]
    [InlineData("impact==High,IMPACT==Low")]
    public void TestNothingLeftIsNull(string? filter) =>
        Assert.Null(SieveSyntaxTranslator.WithoutFields(filter, ["impact"]));

    [Fact]
    public void TestAFieldWhoseNameOnlyStartsLikeTheFacetIsKept() =>
        Assert.Equal("impactScore>=3", SieveSyntaxTranslator.WithoutFields("impactScore>=3,impact==High", ["impact"]));
}
