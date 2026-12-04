using GUIClient.Tools.Window;
using Xunit;

namespace GUIClient.Tests.Tools.Window;

public class DialogSizeContractTest
{
    [Fact]
    public void AFixedDialogWhoseHeightFollowsItsContentIsNotPinnedToTheOpeningHeight() =>
        Assert.False(DialogSizeContract.PinsHeight(canResize: false, sizesToContentHeight: true));

    [Fact]
    public void AFixedDialogWithADeclaredHeightIsPinnedToIt() =>
        Assert.True(DialogSizeContract.PinsHeight(canResize: false, sizesToContentHeight: false));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AResizableDialogIsNeverPinned(bool sizesToContentHeight) =>
        Assert.False(DialogSizeContract.PinsHeight(canResize: true, sizesToContentHeight));
}
