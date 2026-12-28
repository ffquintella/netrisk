using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using GUIClient.Tools.Plugins;
using JetBrains.Annotations;
using Material.Icons;
using Model.Plugins;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Tools.Plugins;

/// <summary>T617 (S79 D4.3): the navigation bar's plugin section.</summary>
[TestSubject(typeof(PluginNavItemsBuilder))]
public class PluginNavItemsBuilderTest
{
    private static PluginUiCatalogView Catalog(params (string Plugin, string Item, string Icon)[] items) => new()
    {
        Items = items.Select(i => new PluginUiNavItemView
        {
            PluginKey = i.Plugin, PluginName = i.Plugin + " name", ItemId = i.Item, Label = i.Item + " label", Icon = i.Icon,
            WindowId = i.Item
        }).ToList(),
        Windows = items.Select(i => new PluginUiWindowView { PluginKey = i.Plugin, WindowId = i.Item }).ToList()
    };

    private static IReadOnlyList<PluginNavItemViewModel> Build(PluginUiCatalogView catalog) =>
        PluginNavItemsBuilder.Build(catalog, "{0} — plugin {1}", _ => Substitute.For<ICommand>());

    [Fact]
    public void TheItemsKeepTheServersOrder()
    {
        var items = Build(Catalog(("example.b", "z", "Radar"), ("example.b", "a", "Radar"), ("example.a", "m", "Radar")));

        Assert.Equal(["example.b/z", "example.b/a", "example.a/m"], items.Select(i => i.Window.ToString()));
    }

    /// <summary>The tooltip is the host's sentence and names the plugin, so an item cannot pass for a NetRisk module.</summary>
    [Fact]
    public void TheTooltipNamesThePlugin()
    {
        var item = Assert.Single(Build(Catalog(("example.board", "board", "Radar"))));

        Assert.Equal("board label", item.Label);
        Assert.Equal("board label — plugin example.board name", item.Tooltip);
        Assert.Equal(MaterialIconKind.Radar, item.Icon);
    }

    /// <summary>A label that looks like a format string is text: it is an argument of the host's format, never the format.</summary>
    [Fact]
    public void ALabelIsNeverReadAsAFormat()
    {
        var catalog = Catalog(("example.board", "board", "Radar"));
        catalog.Items[0].Label = "{0} {5} 100%";

        Assert.Equal("{0} {5} 100% — plugin example.board name", Assert.Single(Build(catalog)).Tooltip);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(6, false)]
    [InlineData(7, true)]
    public void MoreThanSixItemsBecomeOneMenu(int count, bool menu)
    {
        var items = Build(Catalog(Enumerable.Range(1, count).Select(i => ($"example.p{i}", "board", "Radar")).ToArray()));

        Assert.Equal(count, items.Count);
        Assert.Equal(menu, PluginNavItemsBuilder.Overflows(items));
    }

    [Theory]
    [InlineData("Home")] // a host module's own icon
    [InlineData("NoSuchIcon")]
    [InlineData("radar")]
    [InlineData("12")] // an enumeration would parse the number
    [InlineData("")]
    [InlineData(null)]
    public void AnIconOutsideTheAllowlistIsThePuzzle(string? icon)
    {
        Assert.Equal(MaterialIconKind.Puzzle, PluginNavItemsBuilder.IconOf(icon));
    }

    [Fact]
    public void AnItemWhoseWindowIsNotOfferedIsNotShown()
    {
        var catalog = Catalog(("example.board", "board", "Radar"), ("example.board", "gone", "Radar"));
        catalog.Windows.RemoveAll(w => w.WindowId == "gone");

        Assert.Equal("board", Assert.Single(Build(catalog)).Window.WindowId);
    }

    [Fact]
    public void AnItemOpensItsOwnWindow()
    {
        var asked = new List<PluginWindowKey>();

        PluginNavItemsBuilder.Build(Catalog(("example.board", "board", "Radar")), "{0} {1}", key =>
        {
            asked.Add(key);
            return Substitute.For<ICommand>();
        });

        Assert.Equal([new PluginWindowKey("example.board", "board")], asked);
    }
}
