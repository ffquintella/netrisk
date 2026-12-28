using GUIClient.Tools.Plugins;
using JetBrains.Annotations;
using Xunit;

namespace GUIClient.Tests.Tools.Plugins;

/// <summary>T618 (S79 D4.2): the desktop's own check of a plugin's link, whatever the server let through.</summary>
[TestSubject(typeof(PluginLinkPolicy))]
public class PluginLinkPolicyTest
{
    private static readonly string[] Granted = ["docs.example.com"];

    [Theory]
    [InlineData("https://docs.example.com/guide?id=7")]
    [InlineData("https://DOCS.example.com/guide?id=7")]
    [InlineData("https://docs.example.com:443/guide?id=7")]
    public void AnHttpsLinkToAGrantedHostIsAdmitted(string url) =>
        Assert.Equal("https://docs.example.com/guide?id=7", PluginLinkPolicy.Admit(url, Granted));

    [Theory]
    [InlineData("http://docs.example.com/")]
    [InlineData("https://other.example.com/")]
    [InlineData("https://docs.example.com.evil.example/")]
    [InlineData("https://sub.docs.example.com/")]
    [InlineData("https://docs.example.com@evil.example/")]
    [InlineData("https://user:secret@docs.example.com/")]
    [InlineData("https://docs.example.com:8443/")]
    [InlineData("file:///etc/hosts")]
    [InlineData("javascript:alert(1)")]
    [InlineData("https://docs.example.com/ -a Calculator")]
    [InlineData("//docs.example.com/")]
    [InlineData("docs.example.com")]
    [InlineData("")]
    [InlineData(null)]
    public void ANonHttpsOrUngrantedHostLinkIsDropped(string? url) => Assert.Null(PluginLinkPolicy.Admit(url, Granted));

    [Fact]
    public void WithNoGrantedHostNoLinkIsAdmitted() => Assert.Null(PluginLinkPolicy.Admit("https://docs.example.com/", []));
}
