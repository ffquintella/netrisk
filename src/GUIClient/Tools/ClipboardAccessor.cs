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
        var clipboard = Current();
        if (clipboard is null) return false;

        await clipboard.SetTextAsync(text);
        return true;
    }

    /// <summary>The clipboard's text, or null when there is none or no window to read it through.</summary>
    public static async Task<string?> GetTextAsync()
    {
        var clipboard = Current();
        return clipboard is null ? null : await clipboard.TryGetTextAsync();
    }

    /// <summary>Empties the clipboard. False when there is no window to reach it through.</summary>
    public static async Task<bool> ClearAsync()
    {
        var clipboard = Current();
        if (clipboard is null) return false;

        await clipboard.ClearAsync();
        return true;
    }

    private static IClipboard? Current()
    {
        var window = Program.ServiceProvider.GetService<IMainWindowProvider>()?.GetActiveWindow();
        return window is null ? null : TopLevel.GetTopLevel(window)?.Clipboard;
    }
}
