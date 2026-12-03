using System.Linq;
using JetBrains.Annotations;
using ServerServices.Integrations.Connectors;
using Xunit;

namespace ServerServices.Tests.Track4.Connectors;

/// <summary>
/// T28 gap: the probe's messages follow the request's <c>Accept-Language</c>. Only an <c>xx</c> or <c>xx-YY</c> tag the
/// runtime predefines is taken, by weight then order, an unknown region falling back to its language; every malformed,
/// hostile or oversized value is ignored (null: the caller keeps its culture), never an error.
/// </summary>
[TestSubject(typeof(ConnectorStrings))]
public class ConnectorRequestCultureTest
{
    [Theory]
    [InlineData("pt-BR", "pt-BR")]
    [InlineData("pt-br", "pt-BR")]
    [InlineData("PT", "pt")]
    [InlineData("de-AT, de;q=0.9, en;q=0.8", "de-AT")]
    [InlineData("en;q=0.4, pt-BR;q=0.9", "pt-BR")]
    [InlineData("en;q=0.5, fr;q=0.5", "en")]
    [InlineData("pt-XX", "pt")]
    [InlineData("*;q=1, fr-CH;q=0.8", "fr-CH")]
    [InlineData("zz-ZZ, pt-BR;q=0.1", "pt-BR")]
    [InlineData("en-US;q=0, pt-BR;q=0.2", "pt-BR")]
    [InlineData("en-US;q=abc, pt", "pt")]
    [InlineData("zh-Hant-TW, de", "de")]
    public void TestTheHighestWeightedKnownTagIsTaken(string header, string expected) =>
        Assert.Equal(expected, ConnectorStrings.RequestCulture(header)?.Name);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(",,;;")]
    [InlineData("*")]
    [InlineData("pt_BR")]
    [InlineData("pt-BRA")]
    [InlineData("por")]
    [InlineData("p")]
    [InlineData("zh-Hant-TW")]
    [InlineData("en-US-x-private")]
    [InlineData("zz")]
    [InlineData("zz-ZZ")]
    [InlineData("pt-BR;q=abc")]
    [InlineData("pt-BR;q=1.5")]
    [InlineData("pt-BR;q=-1")]
    [InlineData("pt-BR;q = 0.5")]
    [InlineData("pt-BR;q=0")]
    [InlineData("pt-BR;level=1")]
    [InlineData("pt-BR;q=0.5;q=0.9")]
    [InlineData("pt-BR\r\nX-Injected: 1")]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("../../etc/passwd")]
    [InlineData("'; DROP TABLE users; --")]
    [InlineData("p\u0000t-BR")]
    public void TestAMalformedOrHostileValueIsIgnored(string? header) =>
        Assert.Null(ConnectorStrings.RequestCulture(header));

    [Fact]
    public void TestAHeaderOverTheLengthBoundIsIgnoredWhole()
    {
        var atBound = "pt-BR".PadRight(ConnectorStrings.MaxAcceptLanguageLength);

        Assert.Equal("pt-BR", ConnectorStrings.RequestCulture(atBound)?.Name);
        Assert.Null(ConnectorStrings.RequestCulture(atBound + " "));
    }

    [Fact]
    public void TestOnlyTheFirstEntriesAreRead()
    {
        var junk = string.Join(", ", Enumerable.Repeat("x-junk", ConnectorStrings.MaxAcceptLanguageEntries - 1));

        Assert.Equal("pt-BR", ConnectorStrings.RequestCulture(junk + ", pt-BR")?.Name);
        Assert.Null(ConnectorStrings.RequestCulture(junk + ", x-junk, pt-BR"));
    }
}
