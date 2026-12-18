using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GUIClient.Tools.Dashboard;
using GUIClient.ViewModels;
using GUIClient.Views.Dashboard;

namespace GUIClient.Views;

public partial class DashboardView : UserControl
{
    private readonly DashboardViewModel? _viewModel;

    public DashboardView()
    {
        DataContext = _viewModel = new DashboardViewModel();
        InitializeComponent();

        DetachedFromVisualTree += OnDetachedFromVisualTree;

        // Tunnel: the customise keys reach the mode before a ScrollViewer can take an arrow key for scrolling.
        AddHandler(KeyDownEvent, OnEditKeyDown, RoutingStrategies.Tunnel);
        _viewModel.Customisation.FocusRequested += OnFocusRequested;
    }

    /// <summary>The shell swaps modules by <c>IsVisible</c> (ui-standard §8): hidden pauses the panels' cadence (S61 §6.7).</summary>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty)
            (DataContext as DashboardViewModel)?.SetVisible(change.GetNewValue<bool>());
    }

    /// <summary>
    /// The customise mode's keys (S61 §6.2, criterion 12), mapped onto <see cref="DashboardEditKey"/>: the rules live in
    /// <see cref="DashboardCustomisation.HandleKey"/>. A key typed into a list or a text box stays with that control.
    /// </summary>
    private void OnEditKeyDown(object? sender, KeyEventArgs e)
    {
        if (_viewModel is null || !_viewModel.Customisation.IsEditing) return;
        if (e.Source is Visual source && (source is TextBox || source.FindAncestorOfType<ComboBox>(includeSelf: true) is not null))
            return;

        var key = e.Key switch
        {
            Key.Left => DashboardEditKey.Left,
            Key.Right => DashboardEditKey.Right,
            Key.Up => DashboardEditKey.Up,
            Key.Down => DashboardEditKey.Down,
            Key.Delete => DashboardEditKey.Delete,
            Key.Back => DashboardEditKey.Backspace,
            Key.Z => DashboardEditKey.Z,
            _ => DashboardEditKey.Other
        };
        if (key == DashboardEditKey.Other) return;

        var commandModifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        var panelId = ((e.Source as Visual)?.FindAncestorOfType<DashboardPanelHost>(includeSelf: true)?.DataContext as DashboardPanelSlot)?.Id;
        e.Handled = _viewModel.Customisation.HandleKey(key,
            e.KeyModifiers.HasFlag(KeyModifiers.Alt),
            e.KeyModifiers.HasFlag(commandModifier),
            e.KeyModifiers.HasFlag(KeyModifiers.Shift),
            panelId);
    }

    /// <summary>§9.2: after a move, a resize, a removal or the end of the mode, focus follows — once the panels are laid out.</summary>
    private void OnFocusRequested(object? sender, DashboardFocusRequest request) =>
        Dispatcher.UIThread.Post(() => MoveFocus(request), DispatcherPriority.Background);

    private void MoveFocus(DashboardFocusRequest request)
    {
        if (!IsEffectivelyVisible) return;
        switch (request.Target)
        {
            case DashboardFocusTarget.Panel:
                var host = this.GetVisualDescendants().OfType<DashboardPanelHost>()
                    .FirstOrDefault(h => (h.DataContext as DashboardPanelSlot)?.Id == request.PanelId);
                if (host is not null) host.FocusFrame();
                else this.FindControl<Button>("BtAddPanel")?.Focus(NavigationMethod.Tab);
                break;
            case DashboardFocusTarget.Toolbar:
                this.FindControl<Button>("BtAddPanel")?.Focus(NavigationMethod.Tab);
                break;
            case DashboardFocusTarget.Customise:
                this.FindControl<Button>("BtCustomise")?.Focus(NavigationMethod.Tab);
                break;
        }
    }

    private void OnDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (_viewModel is not null) _viewModel.Customisation.FocusRequested -= OnFocusRequested;
        (DataContext as DashboardViewModel)?.Dispose();
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }
}
