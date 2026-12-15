using System.Linq;
using Gridify;
using ServerServices.Filtering;
using Xunit;

namespace ServerServices.Tests.Filtering;

/// <summary>
/// The translator that keeps users' saved Sieve filters working after the move to Gridify.
/// Assertions come in pairs: the produced string, and proof that Gridify parses it and selects
/// the rows the Sieve expression meant.
/// </summary>
public class SieveSyntaxTranslatorTest
{
    private sealed class Row
    {
        public int Id { get; init; }
        public string Title { get; init; } = "";
        public int Status { get; init; }
        public string HostName { get; init; } = "";
    }

    private static readonly Row[] Rows =
    [
        new() { Id = 1, Title = "alpha",     Status = 36, HostName = "srv-a" },
        new() { Id = 2, Title = "beta",      Status = 10, HostName = "srv-b" },
        new() { Id = 3, Title = "gamma",     Status = 99, HostName = "web-c" },
        new() { Id = 4, Title = "a,b|c (x)", Status = 99, HostName = "odd-d" },
    ];

    /// <summary>Localized names, exactly as the request-scoped mapper builds them.</summary>
    private static IGridifyMapper<Row> Mapper() => new GridifyMapper<Row>()
        .AddMap("título", r => r.Title)
        .AddMap("id", r => r.Id)
        .AddMap("estado", r => r.Status)
        .AddMap("nome", r => r.HostName);

    private static int[] Apply(string? sieveFilter) =>
        Rows.AsQueryable()
            .ApplyFiltering(SieveSyntaxTranslator.TranslateFilter(sieveFilter), Mapper())
            .Select(r => r.Id)
            .OrderBy(id => id)
            .ToArray();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Blank_filter_becomes_null(string? input) =>
        Assert.Null(SieveSyntaxTranslator.TranslateFilter(input));

    [Fact]
    public void Equals_loses_the_second_sign()
    {
        Assert.Equal("id=2", SieveSyntaxTranslator.TranslateFilter("id==2"));
        Assert.Equal([2], Apply("id==2"));
    }

    [Fact]
    public void Contains_becomes_a_star()
    {
        Assert.Equal("nome=*srv", SieveSyntaxTranslator.TranslateFilter("nome@=srv"));
        Assert.Equal([1, 2], Apply("nome@=srv"));
    }

    /// <summary>
    /// The idiom the REST client hard-codes: `id==1|2|3` means "any of". Gridify has no value
    /// list, so it expands — and must be parenthesised, or a sibling AND binds to the last term.
    /// </summary>
    [Fact]
    public void Value_list_expands_to_a_parenthesised_or()
    {
        Assert.Equal("(id=1|id=2|id=3)", SieveSyntaxTranslator.TranslateFilter("id==1|2|3"));
        Assert.Equal([1, 2, 3], Apply("id==1|2|3"));
    }

    [Fact]
    public void Value_list_stays_atomic_against_a_sibling_and()
    {
        // Without the parentheses this would read as (estado=36) OR (estado=99 AND nome=*srv),
        // which silently returns row 1 only.
        Assert.Equal([1], Apply("estado==36|99,nome@=srv"));
    }

    [Fact]
    public void Multiple_filters_stay_comma_separated()
    {
        Assert.Equal("estado=99,nome=*web", SieveSyntaxTranslator.TranslateFilter("estado==99,nome@=web"));
        Assert.Equal([3], Apply("estado==99,nome@=web"));
    }

    [Theory]
    [InlineData("id!=2", "id!=2")]
    [InlineData("estado>50", "estado>50")]
    [InlineData("estado<50", "estado<50")]
    [InlineData("estado>=99", "estado>=99")]
    [InlineData("estado<=10", "estado<=10")]
    [InlineData("título_=al", "título^al")]
    [InlineData("título!@=al", "título!*al")]
    public void Comparison_operators_map_across(string sieve, string expected) =>
        Assert.Equal(expected, SieveSyntaxTranslator.TranslateFilter(sieve));

    [Theory]
    [InlineData("título@=*ALP", "título=*ALP/i")]
    [InlineData("título==*ALPHA", "título=ALPHA/i")]
    [InlineData("título_=*AL", "título^AL/i")]
    public void Case_insensitive_operators_gain_the_suffix(string sieve, string expected) =>
        Assert.Equal(expected, SieveSyntaxTranslator.TranslateFilter(sieve));

    [Fact]
    public void Case_insensitive_contains_actually_matches()
    {
        Assert.Equal([1], Apply("título@=*ALP"));
    }

    /// <summary>
    /// A value carrying Gridify's own syntax characters must survive as data. Sieve escapes them
    /// with a backslash; the translator unescapes and re-escapes for the new parser.
    /// </summary>
    [Fact]
    public void Reserved_characters_in_a_value_are_re_escaped()
    {
        Assert.Equal([4], Apply(@"título==a\,b\|c (x)"));
    }

    [Fact]
    public void Sort_translates_the_descending_marker()
    {
        Assert.Equal("estado desc", SieveSyntaxTranslator.TranslateSort("-estado"));
        Assert.Equal("título", SieveSyntaxTranslator.TranslateSort("título"));
        Assert.Equal("estado desc,título", SieveSyntaxTranslator.TranslateSort("-estado,título"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void Blank_sort_becomes_null(string? input) =>
        Assert.Null(SieveSyntaxTranslator.TranslateSort(input));

    [Fact]
    public void Translated_sort_orders_the_rows()
    {
        var ordered = Rows.AsQueryable()
            .ApplyOrdering(SieveSyntaxTranslator.TranslateSort("-estado")!, Mapper())
            .Select(r => r.Status)
            .ToArray();

        Assert.Equal([99, 99, 36, 10], ordered);
    }

    /// <summary>
    /// An unmapped name must still be rejected after translation — the whitelist is the reason
    /// the mapper exists, and a translation layer must not become a way around it.
    /// </summary>
    [Fact]
    public void Unmapped_property_is_still_rejected()
    {
        Assert.ThrowsAny<System.Exception>(() => Apply("password==x"));
    }

    /// <summary>
    /// M81 (S69) regression: the clause is split at the operator that comes <em>first</em> in it, not the first one in
    /// the operator list. Before the fix <c>título==a_=b</c> was cut at <c>_=</c> (listed before <c>==</c>), so the name
    /// became <c>título==a</c> and the filter helper's value "a_=b" was refused as an unknown field (409).
    /// </summary>
    [Theory]
    [InlineData("título==a_=b", "título=a_=b")]
    [InlineData("título==a@=b", "título=a@=b")]
    [InlineData("título@=*x==y", "título=*x==y/i")]
    [InlineData("nome==srv>=1", "nome=srv>=1")]
    public void A_value_holding_operator_text_is_split_at_the_first_operator(string sieve, string expected) =>
        Assert.Equal(expected, SieveSyntaxTranslator.TranslateFilter(sieve));

    [Fact]
    public void A_value_holding_operator_text_still_matches_as_data()
    {
        var rows = new[] { new Row { Id = 9, Title = "a_=b" } }.AsQueryable();

        var matched = rows.ApplyFiltering(SieveSyntaxTranslator.TranslateFilter("título==a_=b"), Mapper())
            .Select(r => r.Id).ToArray();

        Assert.Equal([9], matched);
    }

    /// <summary>
    /// M81 (S69) regression: Sieve's OR over several names, <c>(a|b)@=*x</c> — what the findings search box sends for
    /// "title, CVE or host contains x". Before the fix the parenthesised list went through as one escaped Gridify name,
    /// which no mapper knows, so the whole list was answered with 409.
    /// </summary>
    [Fact]
    public void A_parenthesised_name_list_is_an_or_over_the_names()
    {
        Assert.Equal("(título=*web/i|nome=*web/i)", SieveSyntaxTranslator.TranslateFilter("(título|nome)@=*web"));
        Assert.Equal([3], Apply("(título|nome)@=*WEB"));
        Assert.Equal([1], Apply("(título|nome)@=*ALPHA"));
    }

    [Fact]
    public void A_name_list_with_several_values_is_every_name_against_every_value()
    {
        Assert.Equal("(título=alpha|título=beta|nome=alpha|nome=beta)",
            SieveSyntaxTranslator.TranslateFilter("(título|nome)==alpha|beta"));
        Assert.Equal([1, 2], Apply("(título|nome)==alpha|beta"));
    }

    [Fact]
    public void A_name_list_stays_atomic_beside_another_clause()
    {
        // srv-a and srv-b match the OR; only srv-b has status 10, so the AND binds against the whole list.
        Assert.Equal([2], Apply("(título|nome)@=*srv,estado==10"));
    }

    /// <summary>An unmapped name inside the list is still refused: the list is not a way around the whitelist.</summary>
    [Fact]
    public void A_name_list_with_an_unmapped_name_is_still_rejected()
    {
        Assert.ThrowsAny<System.Exception>(() => Apply("(título|password)@=*x"));
    }

    // --- M81 review fixes ------------------------------------------------------------------------------------------

    /// <summary>
    /// A negated value list means "none of": <c>estado!=36|99</c> keeps only the row whose status is neither. Before the
    /// fix the negations were ORed, <c>(estado!=36|estado!=99)</c>, which every row satisfies — the filter helper's
    /// "Severity is not Critical, High" chip returned the unfiltered list.
    /// </summary>
    [Fact]
    public void A_negated_value_list_excludes_every_value()
    {
        Assert.Equal("(estado!=36,estado!=99)", SieveSyntaxTranslator.TranslateFilter("estado!=36|99"));
        Assert.Equal([2], Apply("estado!=36|99"));
        Assert.Equal([3, 4], Apply("título!=alpha|beta"));
        Assert.Equal([3, 4], Apply("título!=*ALPHA|BETA"));
    }

    /// <summary>Every negated operator, and a negated name list: neither name contains the text.</summary>
    [Theory]
    [InlineData("título!@=ph|mm", new[] { 2, 4 })]
    [InlineData("título!_=al|be", new[] { 3, 4 })]
    [InlineData("título!_=*AL|BE", new[] { 3, 4 })]
    [InlineData("(título|nome)!@=*srv", new[] { 3, 4 })]
    [InlineData("(título|nome)!@=*srv|web", new[] { 4 })]
    public void Every_negated_form_is_none_of(string sieve, int[] expected) =>
        Assert.Equal(expected, Apply(sieve));

    private static string Values(int count) => string.Join("|", Enumerable.Range(0, count));

    /// <summary>
    /// The clause the review crafted: a name list repeated hundreds of times times a long value list, under 4,000
    /// characters. Before the fix it expanded to every name against every value (here 300 × 500 = 150,000 conditions),
    /// and a chain of about a thousand already overflows the stack while EF Core hashes the query — the process dies.
    /// It is refused, before a single condition is built, with Gridify's 400 exception.
    /// </summary>
    [Fact]
    public void A_clause_expanding_beyond_the_cap_is_refused()
    {
        var names = "(" + string.Join("|", Enumerable.Repeat("título", 300)) + ")";
        var crafted = names + "==" + Values(500);
        Assert.True(crafted.Length < 4000, $"the crafted clause is {crafted.Length} characters");

        Assert.Throws<GridifyQueryException>(() => SieveSyntaxTranslator.TranslateFilter(crafted));
        // A value list alone, the pre-M81 form, is bounded the same way.
        Assert.Throws<GridifyQueryException>(() => SieveSyntaxTranslator.TranslateFilter("id==" + Values(800)));
    }

    /// <summary>The cap is on the whole filter: many small clauses cannot add up to the chain one large clause may not be.</summary>
    [Fact]
    public void The_cap_counts_every_clause_of_the_filter()
    {
        var clauses = (int count) => string.Join(",", Enumerable.Range(0, count).Select(i => $"id!={i}"));

        Assert.NotNull(SieveSyntaxTranslator.TranslateFilter(clauses(SieveSyntaxTranslator.MaxConditions)));
        Assert.Throws<GridifyQueryException>(() =>
            SieveSyntaxTranslator.TranslateFilter(clauses(SieveSyntaxTranslator.MaxConditions + 1)));
        Assert.Throws<GridifyQueryException>(() =>
            SieveSyntaxTranslator.TranslateFilter("(título|nome)==" + Values(50) + ",id==1"));
    }

    /// <summary>
    /// A hundred values still fit — the findings screen names every host of its 100-row page by id — and repeated
    /// names and values are dropped before counting, so they cost nothing.
    /// </summary>
    [Fact]
    public void Repeats_are_dropped_and_a_full_page_of_ids_fits()
    {
        Assert.Equal([1, 2, 3, 4], Apply("id==" + string.Join("|", Enumerable.Range(1, 100))));
        Assert.Equal("título=alpha", SieveSyntaxTranslator.TranslateFilter("(título|TÍTULO|título)==alpha|alpha"));
        Assert.NotNull(SieveSyntaxTranslator.TranslateFilter(
            "(" + string.Join("|", Enumerable.Repeat("título", 300)) + ")==" + string.Join("|", Enumerable.Repeat("x", 300))));
    }

    /// <summary>
    /// Gridify 2.20 reads <c>\</c> as its escape and <c>/i</c> — anywhere in a value — as the case-insensitivity marker
    /// (observed: <c>title=a\b</c> matches "ab", <c>title=abc/i</c> matches "ABC", <c>title=x/iy</c> is a parse error).
    /// Before the fix neither was escaped, so these values matched the wrong rows or were refused.
    /// </summary>
    [Theory]
    [InlineData(@"título==foo\\", @"título=foo\\", 9)]
    [InlineData(@"título==C:\\Windows", @"título=C:\\Windows", 14)]
    [InlineData("título==abc/i", @"título=abc\/i", 10)]
    [InlineData("título==x/iy", @"título=x\/iy", 13)]
    [InlineData("título==*ABC/i", @"título=ABC\/i/i", 10)]
    [InlineData("título==*ABC/I", "título=ABC/I/i", 10)]
    public void A_backslash_and_a_literal_slash_i_are_escaped_for_gridify(string sieve, string gridify, int expected)
    {
        var rows = new[]
        {
            new Row { Id = 9, Title = @"foo\" },
            new Row { Id = 10, Title = "abc/i" },
            new Row { Id = 11, Title = "ABC" },
            new Row { Id = 12, Title = "abc" },
            new Row { Id = 13, Title = "x/iy" },
            new Row { Id = 14, Title = @"C:\Windows" },
        }.AsQueryable();

        Assert.Equal(gridify, SieveSyntaxTranslator.TranslateFilter(sieve));
        Assert.Equal([expected], rows.ApplyFiltering(SieveSyntaxTranslator.TranslateFilter(sieve), Mapper())
            .Select(r => r.Id).ToArray());
    }

    /// <summary>The clause a stored filter must not carry: one the translator drops for having no Sieve operator.</summary>
    [Theory]
    [InlineData("title=foo", "title=foo")]
    [InlineData("impact==4, lifecycle=Active ", "lifecycle=Active")]
    [InlineData("(impact=4|impact=3)", "(impact=4|impact=3)")]
    [InlineData("impact==4,,lifecycle==Active", null)]
    [InlineData(@"title==a\,b=c", null)]
    [InlineData(null, null)]
    public void The_first_clause_without_an_operator_is_found(string? filter, string? expected) =>
        Assert.Equal(expected, SieveSyntaxTranslator.FirstClauseWithoutOperator(filter));
}
