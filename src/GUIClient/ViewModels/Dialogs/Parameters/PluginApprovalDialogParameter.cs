using Model.Plugins;

namespace GUIClient.ViewModels.Dialogs.Parameters;

/// <summary>The pending manifest plugin the approval dialog decides (S79 D2.3, T608).</summary>
public class PluginApprovalDialogParameter : NavigationParameterBase
{
    public PluginApprovalRequestView Request { get; init; } = new();
}

/// <summary>The plugin whose approval history the history dialog lists (S79 D2.11, T608).</summary>
public class PluginHistoryDialogParameter : NavigationParameterBase
{
    public string PluginKey { get; init; } = string.Empty;

    public string PluginName { get; init; } = string.Empty;
}
