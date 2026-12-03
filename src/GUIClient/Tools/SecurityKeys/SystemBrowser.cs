using System;
using System.Diagnostics;

namespace GUIClient.Tools.SecurityKeys;

public enum BrowserPlatform
{
    Windows,
    MacOs,
    Linux
}

/// <summary>
/// Opens a ceremony or ticket URL in the user's browser (S60, Track 7 NR-2026-023): the URL must pass
/// <see cref="global::Tools.Security.ExternalUrlPolicy"/>, and it is handed over as one <c>ArgumentList</c> entry, never
/// concatenated into a command line. The URL is never logged: a ticket URL is a bearer credential while it lives.
/// </summary>
public static class SystemBrowser
{
    public static BrowserPlatform Current =>
        OperatingSystem.IsWindows() ? BrowserPlatform.Windows
        : OperatingSystem.IsMacOS() ? BrowserPlatform.MacOs
        : BrowserPlatform.Linux;

    /// <summary>The process to start for <paramref name="url"/>, or null when the policy refuses it.</summary>
    public static ProcessStartInfo? BuildStartInfo(string? url, BrowserPlatform platform)
    {
        if (!global::Tools.Security.ExternalUrlPolicy.TryParseOpenable(url, out _)) return null;

        // Windows: shell-execute is what reaches the default browser, and is safe for a vetted http(s) URL.
        if (platform == BrowserPlatform.Windows) return new ProcessStartInfo(url!) { UseShellExecute = true };

        var startInfo = new ProcessStartInfo(platform == BrowserPlatform.MacOs ? "open" : "xdg-open")
        {
            UseShellExecute = false
        };
        startInfo.ArgumentList.Add(url!);
        return startInfo;
    }

    /// <summary>Opens <paramref name="url"/>; false when the policy refuses it or nothing could be started.</summary>
    public static bool TryOpen(string? url)
    {
        var startInfo = BuildStartInfo(url, Current);
        if (startInfo == null) return false;

        try
        {
            using var process = Process.Start(startInfo);
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }
}
