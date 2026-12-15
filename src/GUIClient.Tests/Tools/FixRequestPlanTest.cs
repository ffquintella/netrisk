using GUIClient.Tools;
using Xunit;

namespace GUIClient.Tests.Tools;

public class FixRequestPlanTest
{
    [Fact]
    public void AutomaticMailsTheTeam()
    {
        var plan = FixRequestPlan.Resolve(false, true, null);
        Assert.True(plan.IsValid);
        Assert.True(plan.SendToTeam);
        Assert.True(plan.SendEmail);
        Assert.Equal(string.Empty, plan.Destination);
    }

    [Fact]
    public void ManualMailsTheDestination()
    {
        var plan = FixRequestPlan.Resolve(false, false, "a@b.com");
        Assert.True(plan.IsValid);
        Assert.False(plan.SendToTeam);
        Assert.True(plan.SendEmail);
        Assert.Equal("a@b.com", plan.Destination);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void ManualWithoutDestinationIsInvalid(string? sendTo) =>
        Assert.False(FixRequestPlan.Resolve(false, false, sendTo).IsValid);

    // Regression: an external request used to fall into the manual branch and be refused for want of a destination,
    // or, once allowed, still mailed the team.
    [Theory]
    [InlineData(true, null)]
    [InlineData(false, null)]
    [InlineData(false, "a@b.com")]
    [InlineData(null, null)]
    public void ExternalRecordsOnlyAndMailsNobody(bool? sendToAll, string? sendTo)
    {
        var plan = FixRequestPlan.Resolve(true, sendToAll, sendTo);
        Assert.True(plan.IsValid);
        Assert.False(plan.SendEmail);
        Assert.False(plan.SendToTeam);
        Assert.Equal(string.Empty, plan.Destination);
    }

    [Theory]
    [InlineData(false, null, true)]
    [InlineData(false, "not an email", true)]
    [InlineData(true, null, false)]
    [InlineData(true, "  ", false)]
    [InlineData(true, "not an email", false)]
    [InlineData(true, "joao.silva@fgv.br", true)]
    public void OnlyManualNeedsAValidDestination(bool manual, string? destination, bool expected) =>
        Assert.Equal(expected, FixRequestPlan.IsDestinationAcceptable(manual, destination));
}
