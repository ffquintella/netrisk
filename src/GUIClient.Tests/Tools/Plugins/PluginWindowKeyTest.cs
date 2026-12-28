using System.Collections.Generic;
using GUIClient.Tools.Plugins;
using JetBrains.Annotations;
using Model.Plugins;
using Xunit;

namespace GUIClient.Tests.Tools.Plugins;

/// <summary>T617 (S79 D4.3): one live window per plugin and window, although every one is the same host type.</summary>
[TestSubject(typeof(PluginWindowKey))]
public class PluginWindowKeyTest
{
    [Fact]
    public void TheSameWindowOfTheSamePluginIsOneKey()
    {
        var open = new Dictionary<PluginWindowKey, string> { [new PluginWindowKey("example.board", "board")] = "live" };

        Assert.True(open.ContainsKey(new PluginWindowKey("example.board", "board")));
        Assert.Equal("example.board/board", new PluginWindowKey("example.board", "board").ToString());
    }

    [Theory]
    [InlineData("example.other", "board")]
    [InlineData("example.board", "detail")]
    [InlineData("example.board", "Board")]
    public void AnotherPluginOrAnotherWindowIsAnotherKey(string plugin, string window)
    {
        Assert.NotEqual(new PluginWindowKey("example.board", "board"), new PluginWindowKey(plugin, window));
    }

    [Fact]
    public void ADeclaredSizeIsOneOfTheHostsTwo()
    {
        var standard = PluginWindowSizing.For(PluginUiWindowSize.Standard);
        var large = PluginWindowSizing.For(PluginUiWindowSize.Large);

        Assert.Equal((500d, (double?)null), (standard.Width, standard.Height));
        Assert.Equal((1000d, (double?)700d, 800d, 600d), (large.Width, large.Height, large.MinWidth, large.MinHeight));
        Assert.Equal(standard, PluginWindowSizing.For((PluginUiWindowSize)99));
    }
}
