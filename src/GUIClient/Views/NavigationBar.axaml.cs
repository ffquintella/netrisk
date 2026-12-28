using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.VisualTree;
using GUIClient.ViewModels;
using Model.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace GUIClient.Views;

public partial class NavigationBar : UserControl
{
    
    public static readonly StyledProperty<Window> ParentWindowProperty =
        AvaloniaProperty.Register<NavigationBar, Window>(nameof(MainWindow));

    public Window ParentWindow
    {
        get { return GetValue(ParentWindowProperty); }
        set { SetValue(ParentWindowProperty, value); }
    }
    public NavigationBar()
    {
        DataContext = new NavigationBarViewModel(GetService<ServerConfiguration>());
        
        InitializeComponent();
        CloseThePluginMenuOnClick();
        
        DetachedFromVisualTree += OnDetachedFromVisualTree;
    }

    /// <summary>A flyout of buttons does not close itself: choosing a plugin window closes the menu (S79 D4.3).</summary>
    private void CloseThePluginMenuOnClick()
    {
        if (this.FindControl<Button>("BtnPlugins") is { Flyout: Flyout { Content: Control menu } flyout })
            menu.AddHandler(Button.ClickEvent, (_, _) => flyout.Hide(), RoutingStrategies.Bubble);
    }

    private void OnDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        (DataContext as NavigationBarViewModel)?.Dispose();
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }
    private static T GetService<T>()
    {
        var result = Program.ServiceProvider.GetService<T>();
        if (result == null) throw new Exception("Could not find service of class: " + typeof(T).Name);
        return result;
    } 
}