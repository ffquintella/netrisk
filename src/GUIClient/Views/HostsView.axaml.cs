using System;
using System.Reactive.Linq;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GUIClient.Tools.Hosts;
using GUIClient.ViewModels;
using ReactiveUI;
using ReactiveUI.Binding;

namespace GUIClient.Views;

public partial class HostsView : UserControl
{
    public HostsView()
    {
        var viewModel = new HostsViewModel();
        DataContext = viewModel;
        InitializeComponent();
        BindLeftPaneWidth(viewModel);
        BindVulnerabilityDoubleClick(viewModel);

        // Posted, so it runs after the TabControl has finished applying its own initial selection.
        AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(viewModel.OnViewReady);
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }

    /// <summary>
    /// A double-click on a finding's row opens its details (T669). Avalonia has no double-tap command binding, so the
    /// view only finds the row that was hit and hands its item to the view-model's command. A double-click on the
    /// column header (which sorts) or the empty area below the rows hits no <see cref="DataGridRow"/> and opens nothing.
    /// </summary>
    private void BindVulnerabilityDoubleClick(HostsViewModel viewModel)
    {
        var grid = this.FindControl<DataGrid>("HostVulnerabilitiesGrid");
        if (grid == null) return;

        grid.DoubleTapped += (_, e) =>
        {
            var row = (e.Source as Visual)?.FindAncestorOfType<DataGridRow>(includeSelf: true);
            if (row?.DataContext is not HostVulnerabilityRow finding) return;

            ICommand command = viewModel.OpenVulnerabilityDetailsCommand;
            if (command.CanExecute(finding)) command.Execute(finding);
        };
    }

    /// <summary>
    /// Keeps the host list's column and <see cref="HostsViewModel.LeftPaneWidth"/> in step
    /// (S38 §3.1, <c>hostsView.leftPaneWidth</c>).
    ///
    /// This is the one piece of layout that needs code-behind: a <see cref="ColumnDefinition"/> is not
    /// a control and has no DataContext, so its Width cannot carry a binding. The stored width is
    /// pushed into the column, and the column's own Width changes — which is what the splitter
    /// writes, by mouse or by arrow key — are reported back, debounced so a drag is one save rather
    /// than one per pixel.
    /// </summary>
    private void BindLeftPaneWidth(HostsViewModel viewModel)
    {
        var layout = this.FindControl<Grid>("HostsLayout");
        if (layout == null || layout.ColumnDefinitions.Count == 0) return;

        var listColumn = layout.ColumnDefinitions[0];

        viewModel.WhenAnyValue(vm => vm.LeftPaneWidth)
            .Subscribe(width =>
            {
                if (!listColumn.Width.IsAbsolute || Math.Abs(listColumn.Width.Value - width) >= 1)
                    listColumn.Width = new GridLength(width);
            });

        listColumn.GetObservable(ColumnDefinition.WidthProperty)
            .Skip(1)
            .Throttle(TimeSpan.FromMilliseconds(400))
            .Subscribe(width => Dispatcher.UIThread.Post(() =>
            {
                // A star width would be a proportion, not pixels; ActualWidth is what the user sees.
                viewModel.RememberLeftPaneWidth(width.IsAbsolute ? width.Value : listColumn.ActualWidth);
            }));
    }
}
