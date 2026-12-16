using System.Collections.Generic;
using System.Linq;
using GUIClient.Tools;
using JetBrains.Annotations;
using Xunit;

namespace GUIClient.Tests.Tools;

[TestSubject(typeof(AssessmentQuestionReorder))]
public class AssessmentQuestionReorderTest
{
    private sealed class Q(string name, int page, int order) : IPlacedQuestion
    {
        public string Name { get; } = name;
        public int Page { get; set; } = page;
        public int Order { get; set; } = order;
    }

    private static List<Q> Sample() =>
        [new("a", 1, 0), new("b", 1, 1), new("c", 1, 2), new("d", 2, 0), new("e", 2, 1)];

    private static string Layout(IEnumerable<Q> qs) =>
        string.Join(" ", qs.OrderBy(q => q.Page).ThenBy(q => q.Order).Select(q => $"{q.Name}{q.Page}.{q.Order}"));

    [Fact]
    public void TestMoveDownSwapsWithTheNextQuestionOfThePage()
    {
        var all = Sample();
        var changed = AssessmentQuestionReorder.Move(all, all[0], +1);
        Assert.Equal("b1.0 a1.1 c1.2 d2.0 e2.1", Layout(all));
        Assert.Equal(["a", "b"], changed.Select(q => q.Name).OrderBy(n => n));
    }

    [Fact]
    public void TestMoveUpSwapsWithThePreviousQuestionOfThePage()
    {
        var all = Sample();
        AssessmentQuestionReorder.Move(all, all[2], -1);
        Assert.Equal("a1.0 c1.1 b1.2 d2.0 e2.1", Layout(all));
    }

    [Fact]
    public void TestMoveDownFromTheLastPlaceCrossesToTheFirstPlaceOfTheNextPage()
    {
        var all = Sample();
        var changed = AssessmentQuestionReorder.Move(all, all[2], +1);
        Assert.Equal("a1.0 b1.1 c2.0 d2.1 e2.2", Layout(all));
        Assert.Equal(3, changed.Count);
    }

    [Fact]
    public void TestMoveUpFromTheFirstPlaceCrossesToTheLastPlaceOfThePreviousPage()
    {
        var all = Sample();
        AssessmentQuestionReorder.Move(all, all[3], -1);
        Assert.Equal("a1.0 b1.1 c1.2 d1.3 e2.0", Layout(all));
    }

    [Fact]
    public void TestMoveStopsAtTheEdgesOfTheWholeList()
    {
        var all = Sample();
        Assert.Empty(AssessmentQuestionReorder.Move(all, all[0], -1));
        Assert.Empty(AssessmentQuestionReorder.Move(all, all[4], +1));
        Assert.Equal("a1.0 b1.1 c1.2 d2.0 e2.1", Layout(all));
    }

    [Fact]
    public void TestMoveRepairsQuestionsThatShareAnOrder()
    {
        var all = new List<Q> { new("a", 1, 0), new("b", 1, 0), new("c", 1, 0) };
        AssessmentQuestionReorder.Move(all, all[2], -1);
        Assert.Equal("a1.0 c1.1 b1.2", Layout(all));
    }

    [Fact]
    public void TestMoveSkipsAnEmptyPageNumber()
    {
        var all = new List<Q> { new("a", 1, 0), new("b", 3, 0) };
        AssessmentQuestionReorder.Move(all, all[1], -1);
        Assert.Equal("a1.0 b1.1", Layout(all));
    }
}
