using System.Globalization;
using Material.Icons;
using Model.Plugins;

namespace GUIClient.Tools.Plugins;

/// <summary>
/// The one table from a plugin's tone or severity to a style class of <c>Styles/WindowStyles.axaml</c> (S79 D4.2, T618). A
/// plugin says "danger", never a colour. <c>PluginToneClassMapTest</c> fails when a class here is not defined there.
/// </summary>
public static class PluginToneClassMap
{
    /// <summary>The class of a <c>MaterialIcon</c>, or null for neutral, which draws no icon.</summary>
    public static string? IconClass(PluginUiTone tone) => tone switch
    {
        PluginUiTone.Info => "info",
        PluginUiTone.Success => "success",
        PluginUiTone.Warning => "warning",
        PluginUiTone.Danger => "danger",
        _ => null
    };

    /// <summary>One shape per tone, so the colour is never the only thing that tells them apart (ui-standard §2.6).</summary>
    public static MaterialIconKind Icon(PluginUiTone tone) => tone switch
    {
        PluginUiTone.Info => MaterialIconKind.Information,
        PluginUiTone.Success => MaterialIconKind.CheckCircle,
        PluginUiTone.Warning => MaterialIconKind.Alert,
        PluginUiTone.Danger => MaterialIconKind.CloseCircle,
        _ => MaterialIconKind.Circle
    };

    /// <summary>The pill of a finding's severity: <c>Border.severity.s0</c> to <c>s4</c>, the ones the host's own lists use.</summary>
    public static string SeverityClass(int severity) =>
        "s" + (severity is >= 0 and <= 4 ? severity : 0).ToString(CultureInfo.InvariantCulture);
}
