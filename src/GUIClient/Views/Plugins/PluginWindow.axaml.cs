using System;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using GUIClient.ViewModels.Plugins;
using Serilog;

namespace GUIClient.Views.Plugins;

/// <summary>
/// The one window every plugin window is drawn in (S79 D4, T618). The code-behind applies the declared size, which decides
/// which row takes the free height, and starts and ends the view-model with the window.
/// </summary>
public partial class PluginWindow : AuxiliaryWindowBase
{
    private const int HeadRow = 2, PaneRow = 3;

    public PluginWindow()
    {
        AvaloniaXamlLoader.Load(this);
        PersistGeometry = false; // stored by window type, which every plugin window shares
        DataContextChanged += (_, _) => ApplySize();
        Opened += OnOpened;
        Closed += (_, _) => (DataContext as IDisposable)?.Dispose();
        this.FindControl<Button>("BtnClose")!.Click += (_, _) => Close();
    }

    private void ApplySize()
    {
        if (DataContext is not PluginWindowViewModel window) return;

        var sizing = window.Sizing;
        MinWidth = sizing.MinWidth;
        MinHeight = sizing.MinHeight;
        Width = sizing.Width;
        if (sizing.Height is { } height) Height = height;
        else SizeToContent = SizeToContent.Height;

        var body = this.FindControl<Grid>("Body")!;
        body.RowDefinitions[HeadRow].Height = window.HasPanes ? GridLength.Auto : GridLength.Star;
        body.RowDefinitions[PaneRow].Height = window.HasPanes ? GridLength.Star : GridLength.Auto;
        if (window.HasPanes || sizing.Height is null) this.FindControl<ScrollViewer>("Head")!.MaxHeight = sizing.HeadMaxHeight;
    }

    private async void OnOpened(object? sender, EventArgs e)
    {
        try
        {
            if (DataContext is PluginWindowViewModel window) await window.State.OpenAsync();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "A plugin window could not load");
        }
    }
}
