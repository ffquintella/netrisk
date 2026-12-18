using System;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GUIClient.Controls;
using GUIClient.Tools.Dashboard;
using GUIClient.ViewModels;
using GUIClient.Views.Dashboard;

namespace GUIClient.Views;

public partial class DashboardView : UserControl
{
    private readonly DashboardViewModel? _viewModel;
    private IPointer? _dragPointer;
    private DashboardPanelHost? _dragHost;
    private Control? _dragHandle;

    public DashboardView()
    {
        DataContext = _viewModel = new DashboardViewModel();
        InitializeComponent();

        DetachedFromVisualTree += OnDetachedFromVisualTree;

        // Tunnel: the customise keys reach the mode before a ScrollViewer can take an arrow key for scrolling.
        AddHandler(KeyDownEvent, OnEditKeyDown, RoutingStrategies.Tunnel);
        _viewModel.Customisation.FocusRequested += OnFocusRequested;

        // T456: dragging a panel by its title band. The rules (the mode, the start distance, where a drop lands, the
        // one move it commits) are DashboardPanelDrag's; this only feeds it pointer positions in the grid's coordinates.
        AddHandler(PointerPressedEvent, OnDragPointerPressed, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerMovedEvent, OnDragPointerMoved, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnDragPointerReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        _viewModel.Customisation.Drag.PropertyChanged += OnDragChanged;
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
        if (_viewModel is null) return;
        if (e.Key == Key.Escape && _viewModel.Customisation.Drag.Cancel())
        {
            e.Handled = true; // Escape cancels the drag (T456) and nothing else
            return;
        }

        if (!_viewModel.Customisation.IsEditing) return;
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

    private DashboardGrid? PanelGrid => this.FindControl<ItemsControl>("DashboardPanels")?.ItemsPanelRoot as DashboardGrid;

    /// <summary>A left press on a panel's title band in the mode starts tracking it; anywhere else is not a drag.</summary>
    private void OnDragPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_viewModel is null || !_viewModel.Customisation.IsEditing || _dragPointer is not null) return;
        if (e.Source is not Visual source || PanelGrid is not { } grid) return;
        var host = source.FindAncestorOfType<DashboardPanelHost>(includeSelf: true);
        if (host?.DataContext is not DashboardPanelSlot slot || !host.IsOnDragHandle(source)) return;
        if (!e.GetCurrentPoint(grid).Properties.IsLeftButtonPressed) return;

        var point = e.GetPosition(grid);
        if (!_viewModel.Customisation.Drag.Press(slot.Id, point.X, point.Y)) return;

        _dragPointer = e.Pointer;
        _dragHost = host;
        _dragHandle = host.DragHandle;
        _dragHandle.PointerCaptureLost += OnDragCaptureLost;
        e.Pointer.Capture(_dragHandle);

        // The mark is computed in the grid's coordinates; its layer is moved onto the grid's origin.
        if (this.FindControl<Canvas>("DropMarkLayer") is { } layer && grid.TranslatePoint(default, layer) is { } origin)
            layer.RenderTransform = new TranslateTransform(origin.X, origin.Y);
    }

    private void OnDragPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_viewModel is null || e.Pointer != _dragPointer || PanelGrid is not { } grid) return;
        var drag = _viewModel.Customisation.Drag;
        var point = e.GetPosition(grid);
        drag.Move(grid.CurrentArrangement(), grid.Bounds.Width, grid.Spacing, point.X, point.Y);
        if (drag.IsDragging) e.Handled = true;
    }

    /// <summary>The drop: one editor move to the insertion point under the pointer, or none outside the grid.</summary>
    private void OnDragPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_viewModel is null || e.Pointer != _dragPointer) return;
        var drag = _viewModel.Customisation.Drag;
        if (PanelGrid is not { } grid)
        {
            drag.Cancel();
            return;
        }

        var point = e.GetPosition(grid);
        var wasDragging = drag.IsDragging;
        drag.Release(grid.CurrentArrangement(), grid.Bounds.Width, grid.Spacing, point.X, point.Y);
        if (wasDragging) e.Handled = true;
    }

    /// <summary>Another element took the pointer, or the window lost it: nothing moves.</summary>
    private void OnDragCaptureLost(object? sender, PointerCaptureLostEventArgs e) => _viewModel?.Customisation.Drag.Cancel();

    /// <summary>The drag ended — dropped, cancelled, or the mode ended under it: the panel is undimmed and the pointer freed.</summary>
    private void OnDragChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_viewModel is null) return;
        var drag = _viewModel.Customisation.Drag;
        if (e.PropertyName == nameof(DashboardPanelDrag.IsDragging)) _dragHost?.SetDragSource(drag.IsDragging);
        else if (e.PropertyName == nameof(DashboardPanelDrag.IsPressed) && !drag.IsPressed) StopTrackingDrag();
    }

    private void StopTrackingDrag()
    {
        var pointer = _dragPointer;
        var handle = _dragHandle;
        _dragPointer = null;
        _dragHandle = null;
        _dragHost?.SetDragSource(false);
        _dragHost = null;
        if (handle is null) return;
        handle.PointerCaptureLost -= OnDragCaptureLost;
        if (pointer?.Captured == handle) pointer.Capture(null);
    }

    private void OnDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.Customisation.FocusRequested -= OnFocusRequested;
            _viewModel.Customisation.Drag.Cancel();
            _viewModel.Customisation.Drag.PropertyChanged -= OnDragChanged;
        }

        (DataContext as DashboardViewModel)?.Dispose();
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }
}
