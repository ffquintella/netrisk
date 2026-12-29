using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using GUIClient.Controls;
using GUIClient.Tools.Topology;
using GUIClient.ViewModels.Dialogs;
using GUIClient.ViewModels.Dialogs.Results;

namespace GUIClient.Views.Dialogs;

/// <summary>
/// The network topology map and its definitions (M112, S83). The view only does what needs Avalonia: wiring the canvas to the
/// view-model and writing the three exports to a file the user picks. What is exported is built by the view-model and
/// <see cref="TopologyExport"/>; the colours of the SVG are read from the same theme brushes the canvas draws with.
/// </summary>
public partial class TopologyMapDialog : DialogWindowBase<TopologyMapDialogResult>
{
    public TopologyMapDialog()
    {
        InitializeComponent();

        Opened += (_, _) =>
        {
            if (DataContext is not TopologyMapDialogViewModel vm) return;
            var canvas = this.FindControl<TopologyCanvas>("Canvas");
            if (canvas is null) return;
            canvas.BoxClicked += (_, key) => vm.ToggleBox(key);
            vm.ResetRequested += (_, _) => canvas.ResetView();
        };

        this.FindControl<Button>("BtExportCsv")!.Click += async (_, _) => await SaveTextAsync("csv", "text/csv", vm => vm.BuildCsv());
        this.FindControl<Button>("BtExportSvg")!.Click += async (_, _) => await SaveTextAsync("svg", "image/svg+xml", vm => vm.BuildSvg(ColourOf));
        this.FindControl<Button>("BtExportPng")!.Click += async (_, _) => await SavePngAsync();
    }

    private TopologyMapDialogViewModel? Model => DataContext as TopologyMapDialogViewModel;

    /// <summary>The theme colour a style class draws with, as <c>#rrggbb</c>; the SVG has no theme of its own.</summary>
    private string ColourOf(string styleClass)
    {
        var key = styleClass switch
        {
            "surface" => "NrSurfacePanel1",
            "text" => "NrTextPrimary",
            _ => TopologyAppearance.BrushKey(styleClass)
        };

        return this.TryFindResource(key, ActualThemeVariant, out var found) && found is ISolidColorBrush b
            ? $"#{b.Color.R:x2}{b.Color.G:x2}{b.Color.B:x2}"
            : "#808080";
    }

    private async Task SaveTextAsync(string extension, string mime, Func<TopologyMapDialogViewModel, string> build)
    {
        if (Model is not { } vm) return;
        await using var stream = await PickAsync(extension, mime);
        if (stream is null) return;
        await stream.WriteAsync(new UTF8Encoding(false).GetBytes(build(vm)));
    }

    private async Task SavePngAsync()
    {
        var canvas = this.FindControl<TopologyCanvas>("Canvas");
        if (canvas?.Layout is not { } layout) return;

        var size = new PixelSize(Math.Max(1, (int)Math.Ceiling(layout.Width)), Math.Max(1, (int)Math.Ceiling(layout.Height)));
        using var bitmap = new RenderTargetBitmap(size);
        using (var context = bitmap.CreateDrawingContext())
            canvas.RenderUntransformed(context);

        await using var stream = await PickAsync("png", "image/png");
        if (stream is null) return;
        bitmap.Save(stream);
    }

    private async Task<Stream?> PickAsync(string extension, string mime)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = $"topology.{extension}",
            DefaultExtension = extension,
            FileTypeChoices = [new FilePickerFileType(extension.ToUpperInvariant()) { Patterns = [$"*.{extension}"], MimeTypes = [mime] }]
        });
        return file is null ? null : await file.OpenWriteAsync();
    }
}
