using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using GUIClient.ViewModels;

namespace GUIClient.Views;

public partial class DashboardView : UserControl
{
    public DashboardView()
    {
        DataContext = new DashboardViewModel();
        InitializeComponent();

        DetachedFromVisualTree += OnDetachedFromVisualTree;
    }

    /// <summary>The shell swaps modules by <c>IsVisible</c> (ui-standard §8): hidden pauses the panels' cadence (S61 §6.7).</summary>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty)
            (DataContext as DashboardViewModel)?.SetVisible(change.GetNewValue<bool>());
    }

    private void OnDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        (DataContext as DashboardViewModel)?.Dispose();
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }
}
