using System.Linq;
using GUIClient.Tools.Filtering;
using JetBrains.Annotations;
using Xunit;

namespace GUIClient.Tests.Tools.Filtering;

/// <summary>
/// M81, T529 (S69): the filter text stored under <c>vulnerabilityFilter</c> before the helper opens as chips when it can,
/// and nothing of it is lost when it cannot. The old box sent its text as-is, and the server dropped every Gridify-looking
/// clause without a word — so those are converted to the Sieve they meant, and what has no equivalent becomes one inert
/// raw chip that is kept (and stored) but never sent.
/// </summary>
[TestSubject(typeof(LegacyFilterMigration))]
public class LegacyFilterMigrationTest
{
    private static readonly FilterFieldCatalog Catalog = FindingFilterFields.Catalog;

    private static string Sieve(string? stored) =>
        SieveFilterSyntax.ToSieve(LegacyFilterMigration.Read(stored, Catalog));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void TestNothingStoredIsNoFilter(string? stored) =>
        Assert.Empty(LegacyFilterMigration.Read(stored, Catalog));

    /// <summary>Sieve throughout — what the old EPSS box and the old Sieve users wrote — opens exactly as the server read it.</summary>
    [Theory]
    [InlineData("epss>=0.5")]
    [InlineData("impact==4|3,lifecycle==Active")]
    [InlineData("status==1,title@=*ssl")]
    public void TestASieveTextOpensAsTheServerReadIt(string stored)
    {
        var terms = LegacyFilterMigration.Read(stored, Catalog);

        Assert.DoesNotContain(terms, t => t.IsInert);
        Assert.Equal(SieveFilterSyntax.Parse(stored, Catalog).Terms, terms);
    }

    /// <summary>A Gridify clause with a plain Sieve equivalent is converted to it, and opens as a chip.</summary>
    [Theory]
    [InlineData("host=12", "host==12")] // what the navigation from a host wrote before M81
    [InlineData("application=30", "application==30")]
    [InlineData("lifecycle=Active", "lifecycle==Active")]
    [InlineData("(impact=4|impact=3)", "impact==4|3")]
    [InlineData("title=*openssl/i", "title@=*openssl")]
    [InlineData("title=*OpenSSL", "title@=OpenSSL")]
    [InlineData("hostname^web/i", "hostname_=*web")]
    [InlineData("title!*test", "title!@=test")]
    [InlineData("analyst=null", "analyst==null")]
    [InlineData(@"title=a\,b", @"title==a\,b")]
    public void TestAGridifyClauseIsConvertedToItsSieveForm(string stored, string expected)
    {
        var terms = LegacyFilterMigration.Read(stored, Catalog);

        Assert.Equal(expected, SieveFilterSyntax.ToSieve(terms));
        Assert.All(terms, t => Assert.False(t.IsRaw, $"{stored} should open as a chip"));
    }

    [Fact]
    public void TestAMixedTextKeepsItsSieveAndConvertsTheRest()
    {
        var terms = LegacyFilterMigration.Read("epss>=0.5,(impact=4|impact=3),host=12", Catalog);

        Assert.Equal("epss>=0.5,impact==4|3,host==12", SieveFilterSyntax.ToSieve(terms));
        Assert.Equal(3, terms.Count);
    }

    /// <summary>What has no equivalent (ends-with, mixed names) becomes one inert raw chip; the rest still applies.</summary>
    [Fact]
    public void TestWhatCannotBeConvertedIsOneInertRawChipKeptVerbatim()
    {
        var terms = LegacyFilterMigration.Read("title$ssl,lifecycle=Active,(impact=4|title=x)", Catalog);

        Assert.Equal("lifecycle==Active", SieveFilterSyntax.ToSieve(terms));
        var raw = terms.Last();
        Assert.True(raw.IsInert);
        Assert.Equal("title$ssl,(impact=4|title=x)", raw.RawText);
    }

    /// <summary>
    /// M81 review: Gridify's OR of negations, <c>(impact!=4|impact!=3)</c>, holds for every row, while the Sieve value list
    /// it used to be converted to, <c>impact!=4|3</c>, now means "none of" on the server. Not the same filter, so it is
    /// kept as written, a raw chip; a single negation still converts. (<c>!=</c> is also Sieve, so that text already
    /// opens raw without being converted; <c>!*</c> and <c>!^</c> are Gridify only and were converted before the fix.)
    /// </summary>
    [Theory]
    [InlineData("(impact!=4|impact!=3)")]
    [InlineData("(title!*ssl|title!*tls)")]
    [InlineData("(hostname!^web/i|hostname!^db/i)")]
    public void TestAnOrOfNegationsIsNotConvertedToANegatedValueList(string stored)
    {
        Assert.Null(LegacyFilterMigration.ConvertGridify(stored));

        var raw = Assert.Single(LegacyFilterMigration.Read(stored, Catalog));
        Assert.True(raw.IsRaw);
        Assert.Equal(stored, raw.RawText);
        Assert.Equal("impact!=4", LegacyFilterMigration.ConvertGridify("(impact!=4)"));
        Assert.Equal("title!@=ssl", LegacyFilterMigration.ConvertGridify("title!*ssl"));
    }

    /// <summary>Unbalanced parentheses: the whole text is kept as one inert chip, not guessed at.</summary>
    [Fact]
    public void TestAnUnbalancedTextIsKeptWhole()
    {
        var terms = LegacyFilterMigration.Read("(impact=4|impact=3", Catalog);

        var raw = Assert.Single(terms);
        Assert.True(raw.IsInert);
        Assert.Equal("(impact=4|impact=3", raw.RawText);
        Assert.Equal(string.Empty, Sieve("(impact=4|impact=3"));
    }

    /// <summary>Re-reading what was migrated (as the helper stores it, inert clauses included) gives the same terms.</summary>
    [Fact]
    public void TestAMigratedFilterIsStableWhenStoredAndReadAgain()
    {
        var first = LegacyFilterMigration.Read("title$ssl,lifecycle=Active", Catalog);
        var stored = string.Join(",", first.Select(SieveFilterSyntax.Clause));

        Assert.Equal(first, LegacyFilterMigration.Read(stored, Catalog));
    }
}
