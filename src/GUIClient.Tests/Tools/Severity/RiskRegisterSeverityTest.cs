using System.Collections.Generic;
using GUIClient.Tools.Severity;
using JetBrains.Annotations;
using Model.Governance;
using Xunit;

namespace GUIClient.Tests.Tools.Severity;

[TestSubject(typeof(RiskRegisterSeverity))]
public class RiskRegisterSeverityTest
{
    private static Dictionary<int, RiskScorePair> Scores() => new()
    {
        [1] = new RiskScorePair { RiskId = 1, Inherent = 9.5f },                 // Very High -> s4
        [2] = new RiskScorePair { RiskId = 2, Inherent = 8f, Residual = 5f },    // the residual (5, Medium) wins over the inherent -> s2
        [3] = new RiskScorePair { RiskId = 3, Inherent = 7.5f },                 // High -> s3
    };

    [Fact]
    public void A_risk_takes_its_severity_from_the_score_lookup()
    {
        var scores = Scores();

        Assert.Equal(4, RiskRegisterSeverity.Of(1, scores));
        Assert.Equal(2, RiskRegisterSeverity.Of(2, scores));
        Assert.Equal(3, RiskRegisterSeverity.Of(3, scores));
    }

    [Fact]
    public void A_risk_with_no_loaded_score_is_none()
    {
        Assert.Equal(0, RiskRegisterSeverity.Of(99, Scores()));
        Assert.Equal(0, RiskRegisterSeverity.Of(1, null));
    }

    [Theory]
    [InlineData(0, 4)]
    [InlineData(2, 3)]
    [InlineData(3, 2)]
    [InlineData(4, 1)]
    public void The_count_keeps_risks_at_or_above_the_level(int minimum, int expected) =>
        Assert.Equal(expected, RiskRegisterSeverity.CountAtLeast(new[] { 1, 2, 3, 99 }, Scores(), minimum));
}
