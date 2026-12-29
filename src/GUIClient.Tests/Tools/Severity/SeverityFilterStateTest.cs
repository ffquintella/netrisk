using System;
using System.Collections.Generic;
using GUIClient.Tools.Severity;
using JetBrains.Annotations;
using Xunit;

namespace GUIClient.Tests.Tools.Severity;

[TestSubject(typeof(SeverityFilterState))]
public class SeverityFilterStateTest
{
    private sealed class MemoryStore : ISeverityFilterStore
    {
        public string? Value { get; set; }
        public int Writes { get; private set; }
        public string? Read() => Value;
        public void Write(string value) { Value = value; Writes++; }
    }

    [Fact]
    public void It_defaults_to_every_severity()
    {
        var state = new SeverityFilterState(new MemoryStore());

        Assert.Equal(0, state.Minimum);
        Assert.False(state.IsActive);
        Assert.Null(state.ToSieveTerm("impact"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("high")]
    [InlineData("-2")]
    [InlineData("3.5")]
    public void An_unreadable_stored_value_means_every_severity(string? stored)
    {
        var state = new SeverityFilterState(new MemoryStore { Value = stored });

        Assert.Equal(0, state.Minimum);
    }

    [Fact]
    public void A_stored_value_above_the_scale_is_clamped()
    {
        Assert.Equal(4, new SeverityFilterState(new MemoryStore { Value = "99" }).Minimum);
    }

    [Fact]
    public void A_choice_is_stored_and_read_back_by_the_next_session()
    {
        var store = new MemoryStore();

        new SeverityFilterState(store).Minimum = 3;

        Assert.Equal(3, new SeverityFilterState(store).Minimum);
    }

    [Fact]
    public void Setting_the_same_value_neither_writes_nor_raises()
    {
        var store = new MemoryStore();
        var state = new SeverityFilterState(store);
        var raised = 0;
        state.Changed += (_, _) => raised++;

        state.Minimum = 0;

        Assert.Equal(0, store.Writes);
        Assert.Equal(0, raised);
    }

    [Fact]
    public void A_change_raises_once_with_the_new_value()
    {
        var state = new SeverityFilterState();
        var seen = new List<int>();
        state.Changed += (_, v) => seen.Add(v);

        state.Minimum = 2;

        Assert.Equal(new[] { 2 }, seen);
    }

    [Fact]
    public void It_works_without_a_store() => Assert.Equal(4, new SeverityFilterState { Minimum = 4 }.Minimum);

    [Theory]
    [InlineData(2, 1, false)]
    [InlineData(2, 2, true)]
    [InlineData(2, 4, true)]
    [InlineData(0, 0, true)]
    [InlineData(4, 3, false)]
    public void Matches_keeps_severities_at_or_above_the_minimum(int minimum, int severity, bool expected) =>
        Assert.Equal(expected, new SeverityFilterState { Minimum = minimum }.Matches(severity));

    /// <summary>"High and above" means the same thing on a screen of findings and on a screen of hosts.</summary>
    [Theory]
    [InlineData(3, 3, false)]
    [InlineData(3, 4, true)]
    [InlineData(3, 5, true)]
    [InlineData(3, null, false)]
    public void A_host_criticality_is_judged_on_the_same_scale(int minimum, int? criticality, bool expected) =>
        Assert.Equal(expected, new SeverityFilterState { Minimum = minimum }.MatchesCriticality(criticality));

    [Fact]
    public void The_sieve_term_names_the_field_and_the_minimum() =>
        Assert.Equal("impact>=3", new SeverityFilterState { Minimum = 3 }.ToSieveTerm("impact"));

    [Fact]
    public void The_sieve_term_needs_a_field()
    {
        Assert.Throws<ArgumentException>(() => new SeverityFilterState { Minimum = 3 }.ToSieveTerm(" "));
    }

    [Theory]
    [InlineData(null, "impact>=2")]
    [InlineData("", "impact>=2")]
    [InlineData("status==open", "status==open,impact>=2")]
    public void Combine_adds_the_term_to_the_screens_own_filter(string? existing, string expected) =>
        Assert.Equal(expected, new SeverityFilterState { Minimum = 2 }.Combine(existing, "impact"));

    [Fact]
    public void Combine_leaves_the_screens_filter_alone_when_the_filter_is_off() =>
        Assert.Equal("status==open", new SeverityFilterState().Combine("status==open", "impact"));
}
