using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using GUIClient.Tools.Filtering;
using JetBrains.Annotations;
using Model.Exceptions;
using Model.Findings;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;
using static GUIClient.Tests.Tools.Filtering.FilterHelperFixture;

namespace GUIClient.Tests.Tools.Filtering;

/// <summary>
/// M81, T526–T529 (S69): the filter helper's state — chips, quick filters, query mode, the restore when the screen opens,
/// the facet counts and their failure, and the persistence of the last filter.
/// </summary>
[TestSubject(typeof(FilterHelperViewModel))]
public class FilterHelperViewModelTest
{
    private readonly InMemoryConfiguration _configuration = new();
    private readonly IFilterHelperBackend _backend = EmptyBackend();
    private readonly List<string> _applied = [];

    private FilterHelperViewModel Helper()
    {
        var helper = Create(_backend, _configuration);
        helper.FilterApplied += (_, filter) => _applied.Add(filter);
        return helper;
    }

    private static FilterTerm Term(string field, FilterOperator op, params string?[] values) =>
        FilterTerm.Of(field, op, values);

    #region Chips

    [Fact]
    public void TestAddingATermShowsAChipAppliesAndKeepsTheFilter()
    {
        var helper = Helper();

        helper.AddTerm(Term(FindingFilterFields.Impact, FilterOperator.Equals, "4", "3"));

        var chip = Assert.Single(helper.Chips);
        Assert.Equal("Severity is Critical, High", chip.Label);
        Assert.Equal(["impact==4|3"], _applied);
        Assert.Equal("impact==4|3", _configuration.Values[StateKey]);
    }

    [Fact]
    public void TestAChoiceFieldHoldsOneChipAndANumberFieldOnePerOperator()
    {
        var helper = Helper();

        helper.AddTerm(Term(FindingFilterFields.Impact, FilterOperator.Equals, "4"));
        helper.AddTerm(Term(FindingFilterFields.Impact, FilterOperator.NotEquals, "0"));
        helper.AddTerm(Term(FindingFilterFields.Score, FilterOperator.GreaterOrEqual, "7"));
        helper.AddTerm(Term(FindingFilterFields.Score, FilterOperator.LessOrEqual, "9"));
        helper.AddTerm(Term(FindingFilterFields.Score, FilterOperator.GreaterOrEqual, "8"));

        Assert.Equal("impact!=0,Score>=8,Score<=9", helper.Filter);
    }

    [Fact]
    public void TestRemovingAChipAppliesTheRest()
    {
        var helper = Helper();
        helper.Load("impact==4,lifecycle==Active");

        helper.Chips[0].BtRemoveClicked.Execute().Subscribe();

        Assert.Equal("lifecycle==Active", helper.Filter);
        Assert.Equal(["lifecycle==Active"], _applied);
    }

    [Fact]
    public void TestClearAllRemovesChipsAndSearch()
    {
        var helper = Helper();
        helper.Load("impact==4");
        helper.SearchText = "ssl";
        helper.ApplySearch();

        helper.ClearAll();

        Assert.Empty(helper.Chips);
        Assert.Equal(string.Empty, helper.SearchText);
        Assert.Equal(string.Empty, helper.EffectiveFilter);
        Assert.False(helper.CanClearAll);
        Assert.Equal(string.Empty, _configuration.Values[StateKey]);
    }

    /// <summary>The search is the OR over title, CVE and host; it travels in the stored text and comes back to the box.</summary>
    [Fact]
    public void TestTheSearchIsSentStoredAndRestoredToTheBox()
    {
        var helper = Helper();
        helper.AddTerm(Term(FindingFilterFields.Impact, FilterOperator.Equals, "4"));
        helper.SearchText = " log4j ";

        helper.ApplySearch();

        Assert.Equal("impact==4,(title|cve|hostname)@=*log4j", helper.EffectiveFilter);
        Assert.Equal("impact==4", helper.Filter);

        var reopened = Helper();
        reopened.Load(_configuration.Values[StateKey]);
        Assert.Equal("log4j", reopened.SearchText);
        Assert.Single(reopened.Chips);
    }

    #endregion

    #region Quick filters

    [Fact]
    public void TestAPillReplacesTheWholeFilterAndLightsUp()
    {
        var helper = Helper();
        helper.Load("Score>=9,hostname@=*web");
        helper.SearchText = "openssl";
        helper.ApplySearch();

        var pill = helper.QuickFilters.Single(p => p.Definition.Key == FindingQuickFilters.CriticalAndOpen);
        pill.BtApplyClicked.Execute().Subscribe();

        Assert.Equal("impact==4,lifecycle==Active|Verified", helper.EffectiveFilter);
        Assert.Equal(string.Empty, helper.SearchText);
        Assert.True(pill.IsActive);
        Assert.All(helper.QuickFilters.Where(p => p != pill), p => Assert.False(p.IsActive));
        Assert.Equal("impact==4,lifecycle==Active|Verified", _applied.Last());
    }

    [Fact]
    public void TestAPillGoesOutWhenTheFilterNoLongerMatchesIt()
    {
        var helper = Helper();
        var pill = helper.QuickFilters.Single(p => p.Definition.Key == FindingQuickFilters.Unassigned);
        helper.ApplyQuickFilter(pill);

        helper.AddTerm(Term(FindingFilterFields.Impact, FilterOperator.Equals, "4"));

        Assert.False(pill.IsActive);
    }

    #endregion

    #region Query mode (T527)

    [Fact]
    public void TestQueryModeShowsTheChipsAsText()
    {
        var helper = Helper();
        helper.Load("impact==4|3,epss>=0.5");

        helper.ToggleQueryMode();

        Assert.True(helper.IsQueryMode);
        Assert.Equal("impact==4|3,epss>=0.5", helper.QueryText);
    }

    [Fact]
    public void TestAParseableTextBecomesChipsWhenLeavingQueryMode()
    {
        var helper = Helper();
        helper.ToggleQueryMode();
        helper.QueryText = "lifecycle==Verified,Score>=7";

        helper.ToggleQueryMode();

        Assert.False(helper.IsQueryMode);
        Assert.Equal(2, helper.Chips.Count);
        Assert.Equal(["lifecycle==Verified,Score>=7"], _applied);
    }

    [Fact]
    public void TestATextThatIsNotFullyChipsStaysTextWithTheReason()
    {
        var helper = Helper();
        helper.ToggleQueryMode();
        helper.QueryText = "impact==4,status==1";

        helper.ApplyQueryText();
        helper.ToggleQueryMode();

        Assert.True(helper.IsQueryMode);
        Assert.True(helper.HasQueryMessage);
        Assert.Contains("status==1", helper.QueryMessage);
        // Applied as typed: the unmapped term is sent, never dropped.
        Assert.Equal(["impact==4,status==1"], _applied);
        Assert.True(helper.Chips[1].IsRaw);
    }

    [Fact]
    public void TestATextTheServerWouldIgnoreIsRefusedNotSent()
    {
        var helper = Helper();
        helper.Load("impact==4");
        helper.ToggleQueryMode();
        helper.QueryText = "impact==4,lifecycle=Active";

        helper.ApplyQueryText();

        Assert.Empty(_applied);
        Assert.Contains("lifecycle=Active", helper.QueryMessage);
        Assert.Equal("impact==4", helper.Filter);
    }

    [Fact]
    public void TestAPillInQueryModeUpdatesTheText()
    {
        var helper = Helper();
        helper.ToggleQueryMode();

        helper.ApplyQuickFilter(helper.QuickFilters.Single(p => p.Definition.Key == FindingQuickFilters.LikelyExploited));

        Assert.Equal("epss>=0.5,lifecycle==Active", helper.QueryText);
    }

    #endregion

    #region Restore when the screen opens (T528, T529)

    [Fact]
    public async Task TestTheDefaultViewIsAppliedWhenTheScreenOpens()
    {
        _configuration.Values[StateKey] = "impact==0";
        _backend.GetViewsAsync().Returns(Task.FromResult<List<FindingFilterViewDto>?>(
        [
            new() { Id = 1, Name = "Mine", Filter = "lifecycle==Active", IsOwner = true },
            new() { Id = 2, Name = "Critical", Filter = "impact==4", SearchText = "ssl", IsOwner = true, IsDefault = true },
            new() { Id = 3, Name = "Team", Filter = "Score>=9", IsShared = true, IsOwner = false }
        ]));
        var helper = Helper();

        await helper.InitializeAsync(Analyst());

        Assert.Equal("impact==4,(title|cve|hostname)@=*ssl", helper.EffectiveFilter);
        Assert.Equal("ssl", helper.SearchText);
        Assert.Equal(3, helper.SavedViews.Count);
        Assert.Equal("Critical", helper.SavedViews[0].Name);
        Assert.True(helper.IsVisible);
        Assert.Empty(_applied);
    }

    /// <summary>A shared view of someone else is never the reader's default (the API reports isDefault to the owner only).</summary>
    [Fact]
    public async Task TestAnotherUsersViewIsNeverTheDefault()
    {
        _backend.GetViewsAsync().Returns(Task.FromResult<List<FindingFilterViewDto>?>(
            [new() { Id = 3, Name = "Team", Filter = "Score>=9", IsShared = true, IsOwner = false, IsDefault = true }]));
        var helper = Helper();

        await helper.InitializeAsync(Analyst());

        Assert.Equal(string.Empty, helper.EffectiveFilter);
    }

    [Fact]
    public async Task TestTheLegacyStoredFilterOpensAsChips()
    {
        _configuration.Values[StateKey] = "(impact=4|impact=3),lifecycle=Active,epss>=0.5";
        var helper = Helper();

        await helper.InitializeAsync(Analyst());

        Assert.Equal("impact==4|3,lifecycle==Active,epss>=0.5", helper.EffectiveFilter);
        Assert.Equal(3, helper.Chips.Count);
        Assert.All(helper.Chips, c => Assert.False(c.IsRaw || c.IsInert));
        Assert.True(helper.IsVisible);
    }

    /// <summary>Nobody loses their last filter: what cannot be converted is shown, kept in storage, and not sent.</summary>
    [Fact]
    public async Task TestAnUnconvertibleLegacyFilterIsKeptAsOneInertChip()
    {
        _configuration.Values[StateKey] = "title$ssl";
        var helper = Helper();

        await helper.InitializeAsync(Analyst());

        var chip = Assert.Single(helper.Chips);
        Assert.True(chip.IsInert);
        Assert.Equal("title$ssl", chip.Label);
        Assert.Equal(string.Empty, helper.EffectiveFilter);

        helper.AddTerm(Term(FindingFilterFields.Impact, FilterOperator.Equals, "4"));
        Assert.Equal("title$ssl,impact==4", _configuration.Values[StateKey]);
        Assert.Equal("impact==4", _applied.Last());
    }

    [Fact]
    public async Task TestViewsThatCannotBeListedLeaveTheStoredFilterInForce()
    {
        _configuration.Values[StateKey] = "impact==4";
        _backend.GetViewsAsync().ThrowsAsync(new RestComunicationException("down", new Exception("down")));
        var helper = Helper();

        await helper.InitializeAsync(Analyst());

        Assert.Equal("impact==4", helper.EffectiveFilter);
        Assert.Empty(helper.SavedViews);
        Assert.True(helper.HasViewsMessage);
    }

    [Fact]
    public async Task TestVisibilityIsKeptAndRestored()
    {
        var helper = Helper();
        await helper.InitializeAsync(Analyst());
        Assert.False(helper.IsVisible);

        helper.ToggleVisibility();

        Assert.Equal("true", _configuration.Values[StateKey + "Visible"]);
        var reopened = Helper();
        await reopened.InitializeAsync(Analyst());
        Assert.True(reopened.IsVisible);
    }

    [Fact]
    public void TestARejectedFilterIsClearedOnScreenButNotInStorage()
    {
        _configuration.Values[StateKey] = "impact==4";
        var helper = Helper();
        helper.Load("impact==4");

        helper.ResetAfterRejectedFilter();

        Assert.Empty(helper.Chips);
        Assert.Equal("impact==4", _configuration.Values[StateKey]);
    }

    [Fact]
    public void TestTheMatchCountIsTheListsTotal()
    {
        var helper = Helper();
        Assert.False(helper.HasMatchCount);

        helper.ReportMatchCount(1);
        Assert.Equal("1 finding matches", helper.StrMatchCount);

        helper.ReportMatchCount(42);
        Assert.Equal("42 findings match", helper.StrMatchCount);
    }

    #endregion

    #region Add-filter popover and counts (T526)

    [Fact]
    public async Task TestTheSeverityPickerShowsCountsUnderTheCurrentFilter()
    {
        _backend.GetFacetsAsync(Arg.Any<string?>(), Arg.Any<IReadOnlyList<string>>())
            .Returns(Task.FromResult<List<FindingFacet>?>(
                [new() { Field = "impact", Values = [new() { Value = "4", Count = 12 }, new() { Value = "3", Count = 5 }] }]));
        var helper = Helper();
        helper.Load("lifecycle==Active");

        await helper.OnFieldSelected(FindingFilterFields.Catalog.Find(FindingFilterFields.Impact));

        Assert.Equal(5, helper.ValueOptions.Count);
        Assert.Equal(12, helper.ValueOptions.Single(o => o.Value == "4").Count);
        Assert.Equal(0, helper.ValueOptions.Single(o => o.Value == "0").Count);
        Assert.Equal("4", helper.ValueOptions[0].Severity);
        Assert.False(helper.CountsUnavailable);
        await _backend.Received(1).GetFacetsAsync("lifecycle==Active",
            Arg.Is<IReadOnlyList<string>>(f => f.SequenceEqual(new[] { "impact" })));
    }

    /// <summary>Counts load asynchronously; a failure is a hint in the picker, never an exception or a dialog.</summary>
    [Fact]
    public async Task TestAFacetFailureDegradesToNoCounts()
    {
        _backend.GetFacetsAsync(Arg.Any<string?>(), Arg.Any<IReadOnlyList<string>>())
            .ThrowsAsync(new BadFilterException("x", "bad"));
        var helper = Helper();

        await helper.OnFieldSelected(FindingFilterFields.Catalog.Find(FindingFilterFields.Lifecycle));

        Assert.True(helper.CountsUnavailable);
        Assert.False(helper.IsLoadingCounts);
        Assert.Equal(7, helper.ValueOptions.Count);
        Assert.All(helper.ValueOptions, o => Assert.Null(o.Count));

        helper.ValueOptions[0].IsChecked = true;
        Assert.True(helper.CanAddTerm);
    }

    [Fact]
    public async Task TestAnOpenFieldListsTheFacetValuesAndStillTakesATypedOne()
    {
        _backend.GetFacetsAsync(Arg.Any<string?>(), Arg.Any<IReadOnlyList<string>>())
            .Returns(Task.FromResult<List<FindingFacet>?>(
                [new() { Field = "assignee", Values = [new() { Value = "Ana", Count = 3 }, new() { Value = null, Count = 9 }] }]));
        var helper = Helper();

        await helper.OnFieldSelected(FindingFilterFields.Catalog.Find(FindingFilterFields.Assignee));
        helper.ValueOptions.Single(o => o.Value is null).IsChecked = true;
        helper.OtherValue = "Bruno";
        helper.AddPickedTerm();

        Assert.Equal("assignee==null|Bruno", helper.Filter);
        Assert.Equal("Assignee is none, Bruno", helper.Chips.Single().Label);
    }

    /// <summary>
    /// M81 review: "is not" with several values is one chip and one Sieve term, <c>impact!=4|3</c>, which the server reads
    /// as none of them (<c>ServerServices.Tests/Filtering/FilterHelperQueriesEndToEndTest</c>). Reading the text back gives
    /// the same chip, so query mode and saved views keep it.
    /// </summary>
    [Fact]
    public async Task TestANegatedChoiceOfSeveralValuesIsOneChipThatRoundTrips()
    {
        var helper = Helper();

        await helper.OnFieldSelected(FindingFilterFields.Catalog.Find(FindingFilterFields.Impact));
        helper.SelectedOperator = helper.OperatorOptions.Single(o => o.Operator == FilterOperator.NotEquals);
        helper.ValueOptions.Single(o => o.Value == "4").IsChecked = true;
        helper.ValueOptions.Single(o => o.Value == "3").IsChecked = true;
        helper.AddPickedTerm();

        Assert.Equal("impact!=4|3", helper.Filter);
        Assert.Equal("Severity is not Critical, High", Assert.Single(helper.Chips).Label);

        var reopened = Helper();
        reopened.Load(helper.Filter);
        Assert.Equal(helper.Filter, reopened.Filter);
        Assert.Equal("Severity is not Critical, High", Assert.Single(reopened.Chips).Label);
    }

    /// <summary>A stale answer — the user picked another field meanwhile — does not land on the new field.</summary>
    [Fact]
    public async Task TestAStaleFacetAnswerIsIgnored()
    {
        var slow = new TaskCompletionSource<List<FindingFacet>?>();
        _backend.GetFacetsAsync(Arg.Any<string?>(), Arg.Is<IReadOnlyList<string>>(f => f[0] == "source")).Returns(slow.Task);
        var helper = Helper();

        var first = helper.OnFieldSelected(FindingFilterFields.Catalog.Find(FindingFilterFields.Source));
        await helper.OnFieldSelected(FindingFilterFields.Catalog.Find(FindingFilterFields.Lifecycle));
        slow.SetResult([new() { Field = "source", Values = [new() { Value = "nessus", Count = 1 }] }]);
        await first;

        Assert.DoesNotContain(helper.ValueOptions, o => o.Value == "nessus");
        Assert.Equal(7, helper.ValueOptions.Count);
    }

    [Fact]
    public async Task TestTheEpssPickerTakesAPercentAndSendsAFraction()
    {
        var helper = Helper();
        await helper.OnFieldSelected(FindingFilterFields.Catalog.Find(FindingFilterFields.Epss));

        helper.SliderValue = 49.6;
        Assert.Equal(50m, helper.NumberValue);
        helper.AddPickedTerm();

        Assert.Equal("epss>=0.5", helper.Filter);
        Assert.Equal("EPSS ≥ 50%", helper.Chips.Single().Label);
    }

    [Fact]
    public async Task TestADatePresetWritesTheDayInvariantly()
    {
        var helper = Helper();
        await helper.OnFieldSelected(FindingFilterFields.Catalog.Find(FindingFilterFields.LastDetection));

        helper.BtDatePresetClicked.Execute("30").Subscribe();
        helper.AddPickedTerm();

        Assert.Equal("last_detection>=2026-11-15", helper.Filter);
    }

    [Fact]
    public async Task TestThePickerIsPrefilledFromTheFieldsChip()
    {
        var helper = Helper();
        helper.Load("impact==4|3,hostname==db01");

        await helper.OnFieldSelected(FindingFilterFields.Catalog.Find(FindingFilterFields.Impact));
        Assert.Equal(["4", "3"], helper.ValueOptions.Where(o => o.IsChecked).Select(o => o.Value));

        await helper.OnFieldSelected(FindingFilterFields.Catalog.Find(FindingFilterFields.Hostname));
        Assert.Equal("db01", helper.TextValue);
        Assert.Equal(FilterOperator.Equals, helper.SelectedOperator!.Operator);
    }

    [Fact]
    public async Task TestNothingPickedCannotBeAdded()
    {
        var helper = Helper();
        await helper.OnFieldSelected(FindingFilterFields.Catalog.Find(FindingFilterFields.Cve));

        Assert.False(helper.CanAddTerm);
        helper.TextValue = "   ";
        Assert.False(helper.CanAddTerm);
        helper.TextValue = "CVE-2021-44228";
        Assert.True(helper.CanAddTerm);
    }

    [Fact]
    public void TestThePopoverOffersOnlyTheOfferedFields()
    {
        var helper = Helper();

        Assert.DoesNotContain(helper.FieldOptions, f => f.Field.Name is FindingFilterFields.Analyst
            or FindingFilterFields.Host or FindingFilterFields.Search);
        Assert.Contains(helper.FieldOptions, f => f.Field.Name == FindingFilterFields.Assignee);
    }

    #endregion
}
