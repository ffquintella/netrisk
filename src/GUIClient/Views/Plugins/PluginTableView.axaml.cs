using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using GUIClient.Tools.Plugins;
using GUIClient.ViewModels.Plugins;
using Model.Plugins;

namespace GUIClient.Views.Plugins;

/// <summary>A plugin's table (S79 D4.2, T618). Only what XAML cannot say is here: the columns the manifest declares.</summary>
public partial class PluginTableView : UserControl
{
    private readonly DataGrid _table;

    public PluginTableView()
    {
        AvaloniaXamlLoader.Load(this);
        _table = this.FindControl<DataGrid>("Table")!;
        _table.DoubleTapped += OnRowDoubleTapped;
        DataContextChanged += (_, _) => BuildColumns();
    }

    private void BuildColumns()
    {
        _table.Columns.Clear();
        if (DataContext is not PluginTableState table) return;

        for (var i = 0; i < table.Columns.Count; i++)
        {
            var column = i;
            _table.Columns.Add(new DataGridTemplateColumn
            {
                Header = new TextBlock { Text = table.Columns[i].Label }, // a control, so no header template reads the text
                CellTemplate = new FuncDataTemplate<PluginTableRow>((row, _) =>
                    row is null ? null : new PluginCellView { DataContext = row.Cells[column] }),
                CustomSortComparer = table.Comparers[i],
                SortMemberPath = nameof(PluginTableRow.Cells), // sortable at all; the comparer above decides the order
                MinWidth = 80,
                Width = table.Columns[i].Format is PluginUiFormat.Text
                    ? new DataGridLength(2, DataGridLengthUnitType.Star)
                    : new DataGridLength(1, DataGridLengthUnitType.Star)
            });
        }
    }

    private void OnRowDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is PluginTableState table && (e.Source as Control)?.DataContext is PluginTableRow or PluginCell &&
            TopLevel.GetTopLevel(this)?.DataContext is PluginWindowViewModel window)
            window.OpenRow(table, table.Selected);
    }
}
