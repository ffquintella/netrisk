namespace GUIClient.Tools.Plugins;

/// <summary>
/// Which plugin window (S79 D4.3, T617). Every plugin window is the one host type <c>PluginWindow</c>, so a window is told
/// apart by its plugin and its id, never by its type. Compared exactly: neither the server nor a manifest folds case.
/// </summary>
public readonly record struct PluginWindowKey(string PluginKey, string WindowId)
{
    /// <summary><c>{pluginKey}/{windowId}</c>. Neither part may hold a slash (the manifest reader refuses it), so no two keys read alike.</summary>
    public override string ToString() => $"{PluginKey}/{WindowId}";
}
