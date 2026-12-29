using GUIClient.Tools.Severity;
using JetBrains.Annotations;
using Model.Governance;
using Xunit;

namespace GUIClient.Tests.Tools.Severity;

[TestSubject(typeof(SeverityScale))]
public class SeverityScaleTest
{
    /// <summary>The pills pair c5 with s4, so Critical is one colour in both scales.</summary>
    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 1)]
    [InlineData(3, 2)]
    [InlineData(4, 3)]
    [InlineData(5, 4)]
    public void A_criticality_maps_to_the_severity_one_step_below(int criticality, int severity) =>
        Assert.Equal(severity, SeverityScale.FromCriticality(criticality));

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-3)]
    public void An_unset_criticality_is_none(int? criticality) =>
        Assert.Equal(0, SeverityScale.FromCriticality(criticality));

    [Fact]
    public void A_criticality_above_the_scale_is_clamped_to_critical() =>
        Assert.Equal(4, SeverityScale.FromCriticality(9));

    [Theory]
    [InlineData(-1, "s0")]
    [InlineData(0, "s0")]
    [InlineData(3, "s3")]
    [InlineData(4, "s4")]
    [InlineData(7, "s4")]
    public void The_severity_class_stays_inside_the_scale(int severity, string expected) =>
        Assert.Equal(expected, SeverityScale.SeverityClass(severity));

    [Theory]
    [InlineData(null, "unset")]
    [InlineData(0, "unset")]
    [InlineData(1, "c1")]
    [InlineData(5, "c5")]
    [InlineData(8, "c5")]
    public void The_criticality_class_is_unset_when_there_is_no_value(int? criticality, string expected) =>
        Assert.Equal(expected, SeverityScale.CriticalityClass(criticality));

    /// <summary>Bounds are inclusive: 4.0 opens Medium, 7.0 opens High, 9.0 opens Very High.</summary>
    [Theory]
    [InlineData(0.0, 1)]
    [InlineData(3.9, 1)]
    [InlineData(4.0, 2)]
    [InlineData(6.9, 2)]
    [InlineData(7.0, 3)]
    [InlineData(8.9, 3)]
    [InlineData(9.0, 4)]
    [InlineData(10.0, 4)]
    public void A_register_score_lands_in_the_band_the_methodology_approves(double score, int severity) =>
        Assert.Equal(severity, SeverityScale.FromRiskScore(score));

    [Theory]
    [InlineData(null)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    public void A_missing_or_unclassifiable_score_is_none(double? score) =>
        Assert.Equal(0, SeverityScale.FromRiskScore(score));

    [Fact]
    public void A_risk_is_judged_on_its_residual_score_when_it_has_one() =>
        Assert.Equal(2, SeverityScale.FromRiskScorePair(new RiskScorePair { RiskId = 1, Inherent = 9.5f, Residual = 5f }));

    [Fact]
    public void A_risk_without_a_residual_is_judged_on_its_inherent_score() =>
        Assert.Equal(4, SeverityScale.FromRiskScorePair(new RiskScorePair { RiskId = 1, Inherent = 9.5f }));

    [Fact]
    public void A_risk_with_no_scoring_is_none() => Assert.Equal(0, SeverityScale.FromRiskScorePair(null));
}

public class IncidentSeverityTest
{
    [Theory]
    [InlineData(null, 0)]
    [InlineData(1, 1)]
    [InlineData(3, 3)]
    [InlineData(4, 4)]
    [InlineData(9, 4)]
    public void AnIncidentSeverityIsAlreadyOnTheScaleAndUnassessedIsNone(int? stored, int expected) =>
        Assert.Equal(expected, GUIClient.Tools.Severity.SeverityScale.FromIncidentSeverity(stored));
}

public class FindingSeverityTest
{
    [Theory]
    [InlineData("0", 0)]
    [InlineData("3", 3)]
    [InlineData("4", 4)]
    [InlineData("9", 4)]
    [InlineData("-1", 0)]
    [InlineData("High", 0)]
    [InlineData(null, 0)]
    [InlineData("", 0)]
    public void ADigitStringIsReadAndAnythingElseIsNone(string? stored, int expected) =>
        Assert.Equal(expected, GUIClient.Tools.Severity.SeverityScale.FromFindingSeverity(stored));

    [Theory]
    [InlineData(0, null)]
    [InlineData(1, "impact==4|3|2|1")]
    [InlineData(3, "impact==4|3")]
    [InlineData(4, "impact==4")]
    public void TheEqualsTermListsEverySeverityFromTheMinimum(int minimum, string? expected) =>
        Assert.Equal(expected, new GUIClient.Tools.Severity.SeverityFilterState { Minimum = minimum }.ToSieveEqualsTerm("impact"));

    [Theory]
    [InlineData(0, null)]
    [InlineData(2, "criticality==5|4|3")]
    [InlineData(3, "criticality==5|4")]
    [InlineData(4, "criticality==5")]
    public void CriticalityTermMapsSeverityToTheFiveStepScale(int minimum, string? expected)
    {
        Assert.Equal(expected, new GUIClient.Tools.Severity.SeverityFilterState { Minimum = minimum }.ToSieveCriticalityTerm("criticality"));
    }

    [Fact]
    public void CombineCriticalityJoinsWithAndAndLeavesAnOffFilterAlone()
    {
        var on = new GUIClient.Tools.Severity.SeverityFilterState { Minimum = 3 };
        Assert.Equal("name@=x,criticality==5|4", on.CombineCriticality("name@=x", "criticality"));
        Assert.Equal("criticality==5|4", on.CombineCriticality("", "criticality"));
        Assert.Equal("name@=x", new GUIClient.Tools.Severity.SeverityFilterState().CombineCriticality("name@=x", "criticality"));
    }

    [Fact]
    public void CombineEqualsJoinsWithAndAndLeavesAnOffFilterAlone()
    {
        var on = new GUIClient.Tools.Severity.SeverityFilterState { Minimum = 3 };
        Assert.Equal("host==5,impact==4|3", on.CombineEquals("host==5", "impact"));
        Assert.Equal("impact==4|3", on.CombineEquals("", "impact"));
        Assert.Equal("host==5", new GUIClient.Tools.Severity.SeverityFilterState().CombineEquals("host==5", "impact"));
    }
}
