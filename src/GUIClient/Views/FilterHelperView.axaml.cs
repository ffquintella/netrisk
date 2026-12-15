using System;
using Avalonia.Controls;
using GUIClient.Tools.Filtering;

namespace GUIClient.Views;

/// <summary>
/// The filter helper (M81, S69). The only code-behind closes a popover once it did its job — a term added, a view
/// opened: a <c>Flyout</c> does not close on a click inside it, and the view model has no business reaching for a popup.
/// </summary>
public partial class FilterHelperView : UserControl
{
    private FilterHelperViewModel? _viewModel;

    public FilterHelperView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.TermAdded -= OnTermAdded;
            _viewModel.ViewOpened -= OnViewOpened;
        }

        _viewModel = DataContext as FilterHelperViewModel;
        if (_viewModel is null) return;

        _viewModel.TermAdded += OnTermAdded;
        _viewModel.ViewOpened += OnViewOpened;
    }

    private void OnTermAdded(object? sender, EventArgs e) => AddFilterButton.Flyout?.Hide();

    private void OnViewOpened(object? sender, EventArgs e) => ViewsButton.Flyout?.Hide();
}
