namespace GUIClient.Tools.Dashboard;

/// <summary>The keys the customise mode answers, free of Avalonia's <c>Key</c>: the view maps its key event onto these.</summary>
public enum DashboardEditKey
{
    Other = 0,
    Left = 1,
    Right = 2,
    Up = 3,
    Down = 4,
    Delete = 5,
    Backspace = 6,
    Z = 7
}

/// <summary>An editor operation on the focused panel.</summary>
public enum DashboardEditCommand
{
    None = 0,
    MoveBefore = 1,
    MoveAfter = 2,
    Larger = 3,
    Smaller = 4,
    Remove = 5,
    Undo = 6
}

/// <summary>
/// The customise mode's keyboard (S61 §6.2, acceptance criterion 12): Alt+←/→ moves, Alt+↑/↓ changes the size, Delete
/// removes (Backspace too, the Mac's delete key) and the platform command key + Z undoes. Anything else is
/// <see cref="DashboardEditCommand.None"/>, so Tab and the arrows keep moving focus.
/// </summary>
public static class DashboardEditKeys
{
    /// <param name="command">Ctrl on Windows and Linux, Cmd on macOS: the view decides which one it passes.</param>
    public static DashboardEditCommand Command(DashboardEditKey key, bool alt, bool command, bool shift = false) =>
        (key, alt, command, shift) switch
        {
            (DashboardEditKey.Left, true, false, false) => DashboardEditCommand.MoveBefore,
            (DashboardEditKey.Right, true, false, false) => DashboardEditCommand.MoveAfter,
            (DashboardEditKey.Up, true, false, false) => DashboardEditCommand.Larger,
            (DashboardEditKey.Down, true, false, false) => DashboardEditCommand.Smaller,
            (DashboardEditKey.Delete or DashboardEditKey.Backspace, false, false, false) => DashboardEditCommand.Remove,
            (DashboardEditKey.Z, false, true, false) => DashboardEditCommand.Undo,
            _ => DashboardEditCommand.None
        };
}
