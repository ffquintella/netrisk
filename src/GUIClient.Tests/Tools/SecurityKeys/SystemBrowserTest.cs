using GUIClient.Tools.SecurityKeys;
using JetBrains.Annotations;
using Xunit;

namespace GUIClient.Tests.Tools.SecurityKeys;

/// <summary>
/// S60 T439 with Track 7 NR-2026-023: a ceremony or ticket URL reaches the browser only through the URL policy, and as
/// one <c>ArgumentList</c> entry — never a concatenated command line.
/// </summary>
[TestSubject(typeof(SystemBrowser))]
public class SystemBrowserTest
{
    private const string Url = "https://api.test/Authentication/key/page#t=abc";

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("file:///etc/passwd")]
    [InlineData("javascript:alert(1)")]
    [InlineData("https://api.test/page -a Calculator")]
    [InlineData("relative/page")]
    public void TestAUrlThePolicyRefusesStartsNothing(string? url)
    {
        Assert.Null(SystemBrowser.BuildStartInfo(url, BrowserPlatform.MacOs));
        Assert.Null(SystemBrowser.BuildStartInfo(url, BrowserPlatform.Linux));
        Assert.Null(SystemBrowser.BuildStartInfo(url, BrowserPlatform.Windows));
    }

    [Theory]
    [InlineData(BrowserPlatform.MacOs, "open")]
    [InlineData(BrowserPlatform.Linux, "xdg-open")]
    public void TestUnixLaunchersGetTheUrlAsOneArgument(BrowserPlatform platform, string launcher)
    {
        var start = SystemBrowser.BuildStartInfo(Url, platform)!;

        Assert.Equal(launcher, start.FileName);
        Assert.False(start.UseShellExecute);
        Assert.Equal([Url], start.ArgumentList);
        Assert.Equal(string.Empty, start.Arguments);
    }

    [Fact]
    public void TestWindowsShellOpensTheVettedUrl()
    {
        var start = SystemBrowser.BuildStartInfo(Url, BrowserPlatform.Windows)!;

        Assert.Equal(Url, start.FileName);
        Assert.True(start.UseShellExecute);
        Assert.Empty(start.ArgumentList);
    }
}
