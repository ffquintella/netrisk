namespace Model.Plugins;

public class PluginInfo
{
    public string Name { get; set; } = String.Empty;
    public string Description { get; set; } = String.Empty;
    public string Version { get; set; } = String.Empty;
    
    public bool IsEnabled { get; set; } = false;

    /// <summary>
    /// The directory under the host's <c>Plugins/</c> that this plugin was loaded from.
    ///
    /// Carried to the client because it is the only thing that distinguishes two installations of
    /// the same plugin, and because removing one is removing a directory rather than a name.
    /// </summary>
    public string PackageName { get; set; } = String.Empty;

    /// <summary>
    /// Why this plugin cannot run on this host, or null when nothing prevents it. Set for a
    /// connector plugin built for a contract version the host refuses.
    /// </summary>
    public string? IncompatibilityReason { get; set; }

    /// <summary>
    /// The manifest <c>id</c> of a manifest plugin (S79), the key its approvals and history are stored under; null for a
    /// legacy plugin, which has none.
    /// </summary>
    public string? PluginKey { get; set; }

}