namespace GUIClient.Tools.Window;

/// <summary>
/// Which dimensions of a dialog the IX-1 size contract pins to the size measured when it opens.
/// </summary>
public static class DialogSizeContract
{
    /// <summary>
    /// A fixed dialog is pinned to its opening height only when the height is not content-driven.
    /// For <c>SizeToContent</c> with Height the first measure is not the content's size (the entity dialog read 941 px
    /// for 285 px of fields and stayed that tall), so the height is left to the content.
    /// </summary>
    public static bool PinsHeight(bool canResize, bool sizesToContentHeight) => !canResize && !sizesToContentHeight;
}
