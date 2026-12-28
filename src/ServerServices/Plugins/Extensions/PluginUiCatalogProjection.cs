using System.Globalization;
using Model.Plugins;
using ServerServices.Plugins.Manifest;

namespace ServerServices.Plugins.Extensions;

/// <summary>What the catalogue needs to know about the user: what they hold, and which permission keys exist at all.</summary>
internal sealed record PluginUiAccess(Func<string, bool> Holds, IReadOnlySet<string> KnownPermissions);

/// <summary>
/// Turns the installed manifests into the navigation items and windows one user sees in one culture (S79 D4.4, T615). The
/// texts were cleaned and cut when the manifest was read; here the culture is chosen, the icon is checked and what the user
/// is not offered is left out. Pure; proven by <c>PluginUiCatalogProjectionTest</c>.
/// </summary>
internal static class PluginUiCatalogProjection
{
    public static PluginUiCatalogView Project(IEnumerable<PluginUiInstallation> installed, PluginUiAccess access, CultureInfo culture)
    {
        var catalog = new PluginUiCatalogView();

        foreach (var plugin in installed)
        {
            var offered = PluginUiVisibility.Offered(plugin, access.Holds);
            catalog.Windows.AddRange(offered.Values.Select(o => Window(plugin, o, culture)));

            if (!plugin.Grants.TryGetValue(PluginCapabilityIds.UiNavigation, out var navigation)) continue;
            catalog.Items.AddRange(plugin.Installation.Manifest.Navigation
                .Where(i => navigation.Items?.Contains(i.Id, StringComparer.Ordinal) == true && offered.ContainsKey(i.Window) &&
                            i.RequiresPermissions.All(p => access.KnownPermissions.Contains(p) && access.Holds(p)))
                .Take(PluginManifestReader.MaxNavItems)
                .Select(i => new PluginUiNavItemView
                {
                    PluginKey = plugin.Installation.PluginKey, PluginName = NameOf(plugin), ItemId = i.Id,
                    Label = Text(i.Label, culture), Icon = PluginUiIcons.Resolve(i.Icon), WindowId = i.Window
                }));
        }

        return catalog;
    }

    private static PluginUiWindowView Window(PluginUiInstallation plugin, PluginOfferedWindow offered, CultureInfo culture) => new()
    {
        PluginKey = plugin.Installation.PluginKey, PluginName = NameOf(plugin), WindowId = offered.Window.Id,
        Title = Text(offered.Window.Title, culture), Size = Word<PluginUiWindowSize>(offered.Window.Size),
        Presentation = Word<PluginUiPresentation>(offered.Window.Presentation), ReadsIncidents = offered.ReadsIncidents,
        LinkHosts = offered.LinkHosts.ToList(),
        Components = offered.Components.Select(c => new PluginUiComponentView
        {
            Id = c.Id, Kind = Word<PluginUiComponentKind>(c.Kind), Title = c.Title is null ? null : Text(c.Title, culture),
            SourceId = c.Source, Text = c.Text is null ? null : Text(c.Text, culture),
            Chart = c.Chart is null ? null : Word<PluginUiChartKind>(c.Chart),
            Label = c.Label is null ? null : Text(c.Label, culture), Url = c.Url,
            RowAction = c.RowAction is null
                ? null
                : new PluginUiRowActionView { WindowId = c.RowAction.Window, Parameter = c.RowAction.Parameter },
            Columns = c.Columns.Select(column => new PluginUiColumnView
            {
                Key = column.Key, Label = Text(column.Label, culture), Format = Word<PluginUiFormat>(column.Format)
            }).ToList(),
            Fields = c.Fields.Select(field => new PluginUiFieldView
            {
                Key = field.Key, Label = Text(field.Label, culture), Help = field.Help is null ? null : Text(field.Help, culture),
                Kind = Word<PluginUiFilterKind>(field.Kind), Required = field.Required,
                Options = field.Options.Select(option => new PluginUiFieldOptionView
                {
                    Value = option.Value, Label = Text(option.Label, culture)
                }).ToList()
            }).ToList()
        }).ToList()
    };

    private static string NameOf(PluginUiInstallation plugin) =>
        PluginText.Sanitize(plugin.Installation.PluginName, PluginManifestReader.LabelCap) ?? plugin.Installation.PluginKey;

    /// <summary>The exact culture, then its language, then the plugin's own text (ADR 0001's rule).</summary>
    internal static string Text(PluginLocalizedText text, CultureInfo culture) =>
        text.Translations.TryGetValue(culture.Name, out var exact) ? exact
        : text.Translations.TryGetValue(culture.TwoLetterISOLanguageName, out var language) ? language
        : text.Text;

    /// <summary>A manifest word as its enumeration. The manifest reader refuses any other word, so this never guesses.</summary>
    internal static T Word<T>(string word) where T : struct, Enum => Enum.Parse<T>(word, ignoreCase: true);
}
