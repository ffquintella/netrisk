using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using GUIClient.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace GUIClient.Tools;

/// <summary>
/// Copies text to the clipboard of the window the user is working in, found the way
/// <see cref="StorageProviderAccessor"/> finds the file picker: a view-model never holds its window.
/// </summary>
public static class ClipboardAccessor
{
    /// <summary>False when there is no active window to own the clipboard.</summary>
    public static async Task<bool> SetTextAsync(string text)
    {
        var window = Program.ServiceProvider.GetService<IMainWindowProvider>()?.GetActiveWindow();
        var clipboard = window is null ? null : TopLevel.GetTopLevel(window)?.Clipboard;

        if (clipboard is null) return false;

        await clipboard.SetTextAsync(text);
        return true;
    }
}
