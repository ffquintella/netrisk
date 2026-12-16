using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using GUIClient.ViewModels;

namespace GUIClient.Views;

public partial class EntitiesView : UserControl
{
    private const double DefaultBottomHeight = 320;
    private const double MinBottomHeight = 80;

    private readonly EntitiesViewModel _viewModel;
    private double _bottomHeight = DefaultBottomHeight;

    public EntitiesView()
    {
        _viewModel = new EntitiesViewModel(this);
        DataContext = _viewModel;

        InitializeComponent();

        // The bottom block shows only when one of its panels does; its height is the user's, kept across
        // collapse/expand, and a collapsed block takes just its header row.
        _viewModel.PropertyChanged += OnViewModelChanged;
        _viewModel.ContinuityPanelViewModel.PropertyChanged += OnViewModelChanged;
        _viewModel.EntityDocumentsPanelViewModel.PropertyChanged += OnViewModelChanged;

        var expander = this.FindControl<Expander>("BottomExpander")!;
        expander.PropertyChanged += (_, e) =>
        {
            if (e.Property == Expander.IsExpandedProperty)
            {
                if (e.NewValue is false)
                    RememberBottomHeight();
                UpdateBottomBlock();
            }
        };
        UpdateBottomBlock();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e) => UpdateBottomBlock();

    private bool HasBottomContent =>
        _viewModel.CanReadTrack9
        || _viewModel.ContinuityPanelViewModel.IsVisible
        || _viewModel.EntityDocumentsPanelViewModel.IsVisible;

    private void RememberBottomHeight()
    {
        var grid = this.FindControl<Grid>("RightGrid")!;
        var height = grid.RowDefinitions[3].ActualHeight;
        if (height >= MinBottomHeight)
            _bottomHeight = height;
    }

    private void UpdateBottomBlock()
    {
        var grid = this.FindControl<Grid>("RightGrid")!;
        var expander = this.FindControl<Expander>("BottomExpander")!;
        var splitter = this.FindControl<GridSplitter>("BottomSplitter")!;
        var row = grid.RowDefinitions[3];

        var visible = HasBottomContent;
        expander.IsVisible = visible;
        splitter.IsVisible = visible && expander.IsExpanded;

        row.MinHeight = visible && expander.IsExpanded ? MinBottomHeight : 0;
        row.Height = visible && expander.IsExpanded
            ? new GridLength(_bottomHeight, GridUnitType.Pixel)
            : GridLength.Auto;
    }
}
