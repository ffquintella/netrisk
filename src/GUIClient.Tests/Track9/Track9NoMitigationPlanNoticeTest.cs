using GUIClient.Tools.Track9;
using Xunit;
namespace GUIClient.Tests.Track9;
public class Track9NoMitigationPlanNoticeTest
{
    [Fact]
    public void ShownWhenUserCanPlanAndRiskHasNoMitigation() =>
        Assert.True(Track9RiskPresentation.ShowNoMitigationPlanNotice(true, 0));

    [Fact]
    public void HiddenWhenRiskHasAMitigation() =>
        Assert.False(Track9RiskPresentation.ShowNoMitigationPlanNotice(true, 1));

    [Fact]
    public void HiddenWhenUserCannotPlanBecauseTheMissingPlanIsNotTheReason() =>
        Assert.False(Track9RiskPresentation.ShowNoMitigationPlanNotice(false, 0));
}
