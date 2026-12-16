using System.Collections.Generic;
using Model.Assessments;
using Xunit;

namespace ServerServices.Tests.ServiceTests;

/// <summary>
/// The "show only if" rule shared by the server and the desktop preview. Regression: the preview ignored the rule, so a
/// question gated by "&gt; 1" was shown when the answer was 1.
/// </summary>
public class AssessmentQuestionVisibilityTest
{
    private static string Rule(string op, string? value = null) =>
        $"{{\"QuestionId\":5,\"Operator\":\"{op}\",\"Value\":{(value is null ? "null" : $"\"{value}\"")}}}";

    private static bool Visible(string? rule, string? answer) =>
        AssessmentQuestionVisibility.IsVisible(rule, id => id == 5 ? answer : null);

    [Fact]
    public void NoRule_IsAlwaysVisible() => Assert.True(Visible(null, null));

    [Theory]
    [InlineData("1", false)]
    [InlineData("\"1\"", false)]
    [InlineData("2", true)]
    [InlineData("1,5", true)]
    [InlineData(null, false)]
    [InlineData("abc", false)]
    public void GreaterThan_ShowsOnlyAboveTheValue(string? answer, bool expected) =>
        Assert.Equal(expected, Visible(Rule("gt", "1"), answer));

    [Theory]
    [InlineData("1", false)]
    [InlineData("0", true)]
    [InlineData(null, false)]
    public void LessThan_ShowsOnlyBelowTheValue(string? answer, bool expected) =>
        Assert.Equal(expected, Visible(Rule("lt", "1"), answer));

    [Fact]
    public void Equals_And_NotEmpty_And_In()
    {
        Assert.True(Visible(Rule("equals", "Sim"), "sim"));
        Assert.False(Visible(Rule("equals", "Sim"), null));
        Assert.True(Visible(Rule("notempty"), "x"));
        Assert.False(Visible(Rule("notempty"), ""));
        Assert.True(Visible(Rule("in", "a, b"), "B"));
        Assert.False(Visible(Rule("in", "a, b"), "c"));
    }

    [Fact]
    public void UnreadableRule_ShowsTheQuestion() => Assert.True(Visible("{not json", "1"));

    [Fact]
    public void UnknownOperator_HidesTheQuestion() => Assert.False(Visible(Rule("zzz", "1"), "1"));
}
