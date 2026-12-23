using System;
using Avalonia.Markup.Xaml;
using GUIClient.ViewModels;

namespace GUIClient.Views;

/// <summary>
/// Explains why the server does not answer and lets the connection be corrected (T700). It starts checking as it opens.
/// Whoever opens it hands it its view-model.
/// </summary>
public partial class ConnectionDiagnosticsWindow : AuxiliaryWindowBase
{
    private ConnectionDiagnosticsViewModel? _viewModel;

    public ConnectionDiagnosticsWindow()
    {
        AvaloniaXamlLoader.Load(this);
    }

    /// <summary>The user chose to go on to the main window. False for every other way of closing.</summary>
    public bool ContinueRequested { get; private set; }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_viewModel != null) _viewModel.Completed -= OnCompleted;
        _viewModel = DataContext as ConnectionDiagnosticsViewModel;
        if (_viewModel != null) _viewModel.Completed += OnCompleted;
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _ = _viewModel?.StartAsync();
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _viewModel?.Dispose();
    }

    private void OnCompleted(object? sender, bool openMainWindow)
    {
        ContinueRequested = openMainWindow;
        Close();
    }
}
