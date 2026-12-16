using System.Collections.Generic;
using System.Linq;
using DAL.Enums;
using Model.Assessments;
using Xunit;

namespace ServerServices.Tests.ServiceTests;

/// <summary>
/// M87 (T551, S73): the show/hide rules of an assessment as a graph — one definition for the agent read tool's
/// <c>condition_problem</c> and the write tools' refusals. Each problem is a state in which a question can never be shown
/// (<see cref="AssessmentQuestionVisibility"/> answers false for an unanswered or unmatchable source).
/// </summary>
public class AssessmentConditionGraphTest
{
    private static string Rule(int source, string op, string? value = null) => new AssessmentCondition(source, op, value).ToJson();

    /// <summary>1 (a choice: Sim, Não) shows 2 (a choice: A, B) when Sim; 2 shows 3 (text) when A; 4 is a number; 5 a dropdown.</summary>
    private static List<AssessmentConditionNode> Questions() => new()
    {
        new(1, AssessmentAnswerType.MultipleChoice, null, new[] { "Sim", "Não" }),
        new(2, AssessmentAnswerType.MultipleChoice, Rule(1, "equals", "Sim"), new[] { "A", "B" }),
        new(3, AssessmentAnswerType.Text, Rule(2, "equals", "A"), new string[0]),
        new(4, AssessmentAnswerType.Number, null, new string[0]),
        new(5, AssessmentAnswerType.Dropdown, null, new[] { "1", "2", "10" })
    };

    private static AssessmentConditionGraph Graph(params (int Id, string? Json)[] overrides)
    {
        var nodes = Questions();
        foreach (var (id, json) in overrides)
        {
            var at = nodes.FindIndex(n => n.Id == id);
            nodes[at] = nodes[at] with { ConditionJson = json };
        }
        return new AssessmentConditionGraph(nodes);
    }

    [Fact]
    public void TestASoundGraphHasNoProblem()
    {
        var graph = Graph();

        Assert.All(graph.QuestionIds, id => Assert.Null(graph.ProblemOf(id)));
        Assert.Equal(new[] { 2 }, graph.DependentsOf(1));
        Assert.Equal(new[] { 3 }, graph.DependentsOf(2));
        Assert.Empty(graph.DependentsOf(3));
    }

    [Theory]
    [InlineData("{broken", AssessmentConditionProblems.Unreadable)]
    [InlineData("{\"QuestionId\":1,\"Operator\":\"between\",\"Value\":\"Sim\"}", AssessmentConditionProblems.Unreadable)]
    [InlineData("{\"QuestionId\":99,\"Operator\":\"equals\",\"Value\":\"Sim\"}", AssessmentConditionProblems.MissingSource)]
    [InlineData("{\"QuestionId\":4,\"Operator\":\"gt\",\"Value\":\"3\"}", AssessmentConditionProblems.SourceNotChoice)]
    [InlineData("{\"QuestionId\":3,\"Operator\":\"notempty\"}", AssessmentConditionProblems.SourceNotChoice)]
    [InlineData("{\"QuestionId\":2,\"Operator\":\"equals\",\"Value\":\"A\"}", AssessmentConditionProblems.Cycle)]
    [InlineData("{\"QuestionId\":1,\"Operator\":\"notempty\"}", AssessmentConditionProblems.Cycle)]
    [InlineData("{\"QuestionId\":5,\"Operator\":\"equals\",\"Value\":\"3\"}", AssessmentConditionProblems.ValueMatchesNoOption)]
    [InlineData("{\"QuestionId\":5,\"Operator\":\"equals\"}", AssessmentConditionProblems.ValueMatchesNoOption)]
    [InlineData("{\"QuestionId\":5,\"Operator\":\"in\",\"Value\":\"1, 3\"}", AssessmentConditionProblems.ValueMatchesNoOption)]
    [InlineData("{\"QuestionId\":5,\"Operator\":\"in\",\"Value\":\" , \"}", AssessmentConditionProblems.ValueMatchesNoOption)]
    [InlineData("{\"QuestionId\":5,\"Operator\":\"gt\",\"Value\":\"two\"}", AssessmentConditionProblems.ValueNotANumber)]
    [InlineData("{\"QuestionId\":5,\"Operator\":\"lt\"}", AssessmentConditionProblems.ValueNotANumber)]
    public void TestEveryProblemOfAStoredRuleIsReported(string rule, string problem)
    {
        // Question 1's rule is the one under test; 1 shows 2, which shows 3.
        Assert.Equal(problem, Graph((1, rule)).ProblemOf(1));
    }

    [Theory]
    [InlineData("{\"QuestionId\":5,\"Operator\":\"equals\",\"Value\":\"10\"}")]
    [InlineData("{\"QuestionId\":5,\"Operator\":\"EQUALS\",\"Value\":\"10\"}")]     // read as the visibility rule reads it
    [InlineData("{\"QuestionId\":5,\"Operator\":\"in\",\"Value\":\"1, 10\"}")]
    [InlineData("{\"QuestionId\":5,\"Operator\":\"gt\",\"Value\":\"1,5\"}")]      // a lone comma is the decimal mark there too
    [InlineData("{\"QuestionId\":5,\"Operator\":\"notempty\",\"Value\":null}")]
    [InlineData("{\"QuestionId\":5,\"Value\":\"2\"}")]                              // no operator reads as equals
    [InlineData("{\"questionId\":5,\"operator\":\"equals\",\"value\":\"2\"}")]
    public void TestASoundRuleInAnyFormTheVisibilityRuleReadsHasNoProblem(string rule)
    {
        Assert.Null(Graph((1, rule)).ProblemOf(1));
    }

    [Fact]
    public void TestAValueIsMatchedCaseAsideAsTheVisibilityRuleMatchesIt()
    {
        var graph = Graph();

        Assert.Null(graph.Check(4, new AssessmentCondition(1, "equals", "sim")));
        Assert.Null(graph.Check(4, new AssessmentCondition(1, "in", "SIM, não")));
        Assert.Equal(AssessmentConditionProblems.ValueMatchesNoOption, graph.Check(4, new AssessmentCondition(1, "equals", " Sim")));
        // The rule would show the question exactly when the graph says it can: a matching answer shows it.
        Assert.True(AssessmentQuestionVisibility.IsVisible(new AssessmentCondition(1, "equals", "sim").ToJson(),
            id => id == 1 ? "\"Sim\"" : null));
    }

    [Theory]
    [InlineData(1, 3)] // 1 shown by 3, which is shown by 2, which is shown by 1
    [InlineData(1, 2)]
    [InlineData(2, 3)]
    [InlineData(2, 2)] // its own question
    public void TestAProposedRuleThatClosesACycleIsRefused(int question, int source)
    {
        // Question 3 made a choice so that only the cycle refuses.
        var nodes = Questions();
        nodes[2] = nodes[2] with { AnswerType = AssessmentAnswerType.MultipleChoice, OptionTexts = new[] { "X" } };
        var graph = new AssessmentConditionGraph(nodes);
        var value = nodes.Single(n => n.Id == source).OptionTexts.First();

        Assert.Equal(AssessmentConditionProblems.Cycle, graph.Check(question, new AssessmentCondition(source, "equals", value)));
    }

    [Fact]
    public void TestACycleElsewhereInTheStoredRulesEndsTheWalk()
    {
        // 4 and 5 already show each other (as numbers can't be sources, 4 is made a choice): checking 1 terminates.
        var nodes = Questions();
        nodes[3] = new AssessmentConditionNode(4, AssessmentAnswerType.MultipleChoice, Rule(5, "notempty"), new[] { "Y" });
        nodes[4] = nodes[4] with { ConditionJson = Rule(4, "notempty") };
        var graph = new AssessmentConditionGraph(nodes);

        Assert.Null(graph.Check(1, new AssessmentCondition(5, "equals", "1")));
        Assert.Equal(AssessmentConditionProblems.Cycle, graph.ProblemOf(4));
        Assert.Equal(AssessmentConditionProblems.Cycle, graph.ProblemOf(5));
    }

    [Fact]
    public void TestClearingARuleIsAlwaysSoundAndANewQuestionMayUseAStandInId()
    {
        var nodes = Questions();
        nodes.Add(new AssessmentConditionNode(-1, AssessmentAnswerType.Date, null, new string[0]));
        var graph = new AssessmentConditionGraph(nodes);

        Assert.Null(graph.Check(3, null));
        Assert.Null(graph.Check(-1, new AssessmentCondition(2, "in", "A,B")));
        Assert.Equal(AssessmentConditionProblems.SourceNotChoice, graph.Check(4, new AssessmentCondition(-1, "notempty", null)));
    }

    [Fact]
    public void TestTheRulesNamingAnOptionAreFoundByEqualsAndInButNotByNumbers()
    {
        var graph = Graph((4, null), (3, Rule(2, "in", "B, a")));
        var nodes = Questions();
        nodes.Add(new AssessmentConditionNode(6, AssessmentAnswerType.Text, Rule(5, "gt", "1"), new string[0]));
        nodes.Add(new AssessmentConditionNode(7, AssessmentAnswerType.Text, Rule(5, "equals", "1"), new string[0]));
        var numbers = new AssessmentConditionGraph(nodes);

        Assert.Equal(new[] { 3 }, graph.RulesNamingOption(2, "A"));
        Assert.Equal(new[] { 3 }, graph.RulesNamingOption(2, "b"));
        Assert.Empty(graph.RulesNamingOption(2, "C"));
        Assert.Equal(new[] { 2 }, graph.RulesNamingOption(1, "SIM"));
        Assert.Equal(new[] { 7 }, numbers.RulesNamingOption(5, "1"));
    }

    [Fact]
    public void TestARuleIsWrittenInTheShapeTheBuilderWritesAndReadsBack()
    {
        Assert.Equal("{\"QuestionId\":5,\"Operator\":\"equals\",\"Value\":\"2\"}", new AssessmentCondition(5, "equals", "2").ToJson());
        Assert.Equal("{\"QuestionId\":5,\"Operator\":\"notempty\",\"Value\":null}", new AssessmentCondition(5, "notempty", "x").ToJson());
        Assert.True(AssessmentCondition.TryParse(null, out var none) && none is null);
        Assert.False(AssessmentCondition.TryParse("[1,2]", out _));
        Assert.True(AssessmentCondition.TryParse("{\"QuestionId\":5,\"Operator\":\"IN\",\"Value\":\"1\"}", out var parsed));
        Assert.Equal(new AssessmentCondition(5, "in", "1"), parsed);
    }
}
