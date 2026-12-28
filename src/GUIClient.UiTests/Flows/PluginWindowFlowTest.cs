using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.VisualTree;
using ClientServices.Interfaces;
using GUIClient.Navigation;
using GUIClient.Tools;
using GUIClient.Tools.Plugins;
using GUIClient.UiTests.Infrastructure;
using GUIClient.Views;
using GUIClient.Views.Plugins;
using Material.Icons;
using Material.Icons.Avalonia;
using Microsoft.Extensions.DependencyInjection;
using Model.Authentication;
using Model.Plugins;
using NSubstitute;
using Xunit;

namespace GUIClient.UiTests.Flows;

/// <summary>T617, T618 (S79 D4): the navigation bar's plugin section and the host-drawn plugin window.</summary>
public class PluginWindowFlowTest
{
    private const string Plugin = "example.board";

    private static PluginUiWindowView Board(string id = "board", params PluginUiComponentView[] components) => new()
    {
        PluginKey = Plugin, PluginName = "ExampleBoardPlugin", WindowId = id, Title = "Quadro de exemplo",
        Size = PluginUiWindowSize.Large, Components = components.ToList()
    };

    private static PluginUiComponentView Table => new()
    {
        Id = "hosts", Kind = PluginUiComponentKind.Table, SourceId = "top",
        Columns =
        [
            new PluginUiColumnView { Key = "host", Label = "Host", Format = PluginUiFormat.Text },
            new PluginUiColumnView { Key = "worst", Label = "Pior", Format = PluginUiFormat.Severity }
        ]
    };

    private static void Offer(int items, params PluginUiWindowView[] windows) =>
        UiServices.Current.Double<IPluginsService>().GetUiCatalogAsync().Returns(new PluginUiCatalogView
        {
            Items = Enumerable.Range(1, items).Select(i => new PluginUiNavItemView
            {
                PluginKey = Plugin, PluginName = "ExampleBoardPlugin", ItemId = $"i{i}", Label = $"Item {i}", Icon = "Radar",
                WindowId = "board"
            }).ToList(),
            Windows = windows.ToList()
        });

    private static void Answer(PluginQueryResultView result) =>
        UiServices.Current.Double<IPluginsService>().QueryPluginAsync(Plugin, Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<PluginQueryInput>(), Arg.Any<CancellationToken>()).Returns(new PluginQueryResponse { Result = result });

    private static async Task<(NavigationBar Bar, Window Owner)> SignInAsync()
    {
        var services = UiServices.Current;
        var auth = services.Double<IAuthenticationService>();
        auth.IsAuthenticated.Returns(true);
        auth.AuthenticatedUserInfo.Returns(new AuthenticatedUserInfo { UserName = "usuario", UserPermissions = [] });
        var bar = new NavigationBar();
        var owner = UiHost.Host(bar, 1280, 60);
        services.Double<IMainWindowProvider>().GetMainWindow().Returns(owner);
        services.Double<IMainWindowProvider>().GetActiveWindow().Returns(owner);

        auth.AuthenticationSucceeded += Raise.Event();
        await UiHost.WaitUntilAsync(() => bar.FindControl<Border>("PluginSeparator")!.IsVisible, "the plugin section to appear");
        return (bar, owner);
    }

    private static List<Button> PluginButtons(NavigationBar bar) =>
        bar.FindControl<ItemsControl>("PluginItems")!.GetVisualDescendants().OfType<Button>().ToList();

    [UiFact]
    public async Task ClickingAPluginItemTwiceOpensOneWindow()
    {
        Offer(1, Board("board", Table));
        Answer(new PluginQueryResultView
        {
            Rows =
            [
                new PluginRowView
                {
                    Values =
                    {
                        ["host"] = new PluginValueView { Text = "app.example.com" }, ["worst"] = new PluginValueView { Severity = 4 }
                    }
                }
            ]
        });
        var (bar, owner) = await SignInAsync();
        var button = Assert.Single(PluginButtons(bar));

        UiInput.Click(button);
        await UiHost.WaitUntilAsync(() => owner.OwnedWindows.Count == 1, "the plugin window to open");
        UiInput.Click(button);
        UiHost.Settle(owner);

        var window = Assert.IsType<PluginWindow>(Assert.Single(owner.OwnedWindows));
        await UiHost.WaitUntilAsync(() => window.GetVisualDescendants().OfType<DataGridRow>().Count() == 1, "the table to fill");
        var texts = window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("app.example.com", texts);
        Assert.Contains("Plugin: ExampleBoardPlugin", texts);
        Assert.Contains(window.GetVisualDescendants().OfType<Border>(), b => b.Classes.Contains("s4"));

        window.Close();
        UiHost.AssertClean();
    }

    [UiFact]
    public async Task SevenPluginItemsBecomeOneMenu()
    {
        Offer(7, Board());

        var (bar, _) = await SignInAsync();

        Assert.False(bar.FindControl<ItemsControl>("PluginItems")!.IsVisible);
        var menu = bar.FindControl<Button>("BtnPlugins")!;
        Assert.True(menu.IsEffectivelyVisible);
        Assert.Equal(MaterialIconKind.Puzzle, menu.GetVisualDescendants().OfType<MaterialIcon>().Single().Kind);
        UiHost.AssertClean();
    }

    [UiFact]
    public async Task EveryComponentKindDraws()
    {
        Offer(1, Board("board",
            new PluginUiComponentView { Id = "t", Kind = PluginUiComponentKind.Text, Title = "Sobre", Text = "Texto do plugin" },
            new PluginUiComponentView
            {
                Id = "f", Kind = PluginUiComponentKind.Filters,
                Fields =
                [
                    new PluginUiFieldView { Key = "since", Label = "Desde", Kind = PluginUiFilterKind.Date },
                    new PluginUiFieldView { Key = "min", Label = "Mínimo", Kind = PluginUiFilterKind.Number }
                ]
            },
            new PluginUiComponentView { Id = "m", Kind = PluginUiComponentKind.Metrics, SourceId = "all" },
            new PluginUiComponentView { Id = "d", Kind = PluginUiComponentKind.Detail, SourceId = "all" },
            new PluginUiComponentView { Id = "c", Kind = PluginUiComponentKind.Chart, SourceId = "all", Chart = PluginUiChartKind.Bar },
            new PluginUiComponentView { Id = "p", Kind = PluginUiComponentKind.Chart, SourceId = "all", Chart = PluginUiChartKind.Pie }));
        Answer(new PluginQueryResultView
        {
            Metrics = [new PluginMetricView { Label = "Hosts", Value = 12, Tone = PluginUiTone.Info }],
            Row = [new PluginDetailFieldView { Label = "Nome", Format = PluginUiFormat.Text, Value = new PluginValueView { Text = "app.example.com" } }],
            Series = [new PluginSeriesView { Name = "Total", Points = [new PluginPointView { Label = "jan", Value = 3 }] }]
        });
        var (bar, owner) = await SignInAsync();

        UiInput.Click(Assert.Single(PluginButtons(bar)));
        await UiHost.WaitUntilAsync(() => owner.OwnedWindows.Count == 1, "the plugin window to open");
        var window = owner.OwnedWindows[0];
        await UiHost.WaitUntilAsync(() => window.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "12"), "the tile to fill");

        var texts = window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("Texto do plugin", texts);
        Assert.Contains("app.example.com", texts);
        Assert.Contains(window.GetVisualDescendants().OfType<CalendarDatePicker>(), p => p.IsEffectivelyVisible);
        Assert.Equal(2, window.GetVisualDescendants().OfType<TabItem>().Count());

        window.Close();
        UiHost.AssertClean();
    }

    [UiFact]
    public void AWindowThatIsNotOfferedDoesNotOpen()
    {
        var owner = UiHost.Host(new TextBlock());
        UiServices.Current.Double<IMainWindowProvider>().GetMainWindow().Returns(owner);

        UiServices.Current.GetRequiredService<INavigationService>().ShowPluginWindow(new PluginWindowKey(Plugin, "gone"), null);
        UiHost.Settle(owner);

        Assert.Empty(owner.OwnedWindows);
        UiHost.AssertClean();
    }
}
