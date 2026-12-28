using Model.Plugins;
using ServerServices.Plugins.Approval;
using ServerServices.Plugins.Manifest;

namespace ServerServices.Plugins.Extensions;

/// <summary>An active, switched-on installation and the grants in force on it.</summary>
public sealed record PluginUiInstallation(PluginActiveInstallation Installation,
    IReadOnlyDictionary<string, PluginCapabilityParameters> Grants);

/// <summary>One window as one user may see it: what is left of its components once the grants were applied.</summary>
internal sealed record PluginOfferedWindow(PluginManifestWindow Window, IReadOnlyList<PluginManifestComponent> Components,
    IReadOnlyList<string> LinkHosts, bool ReadsIncidents)
{
    /// <summary>Every filter of the window: their keys are unique, or the window is not offered.</summary>
    public IEnumerable<PluginManifestField> Filters => Components.SelectMany(c => c.Fields);
}

/// <summary>
/// The rule of S79 D4.5: which windows of a plugin a user is offered. The catalogue hides by it and the query endpoint
/// refuses by it, so a window that is not shown cannot be asked either. Pure; proven by <c>PluginUiCatalogProjectionTest</c>
/// and <c>PluginExtensionQueryTest</c>.
/// </summary>
internal static class PluginUiVisibility
{
    /// <param name="holds">Whether the user holds a permission, an administrator holding every one.</param>
    public static IReadOnlyDictionary<string, PluginOfferedWindow> Offered(PluginUiInstallation installed, Func<string, bool> holds)
    {
        var offered = new Dictionary<string, PluginOfferedWindow>(StringComparer.Ordinal);
        if (!installed.Grants.TryGetValue(PluginCapabilityIds.UiWindows, out var windows)) return offered;

        foreach (var window in installed.Installation.Manifest.Windows)
            if (windows.Windows?.Contains(window.Id, StringComparer.Ordinal) == true &&
                Offer(window, installed.Grants, windows.LinkHosts ?? [], holds) is { } offer)
                offered.Add(window.Id, offer);

        // Last, because it needs to know every window that is offered: a row does not open one that is not.
        foreach (var (id, offer) in offered.ToList())
            offered[id] = offer with
            {
                Components = offer.Components
                    .Select(c => c.RowAction is { } action && !offered.ContainsKey(action.Window) ? c with { RowAction = null } : c)
                    .ToList()
            };

        return offered;
    }

    private static PluginOfferedWindow? Offer(PluginManifestWindow window,
        IReadOnlyDictionary<string, PluginCapabilityParameters> grants, IReadOnlyList<string> linkHosts, Func<string, bool> holds)
    {
        var sources = window.Sources.ToDictionary(s => s.Id, s => s.Reads.Select(PluginCapabilityRules.FamilyCapability).ToList(),
            StringComparer.Ordinal);

        var components = window.Components.Where(c =>
            c.Source is null
                ? c.Url is null || linkHosts.Contains(new Uri(c.Url).IdnHost.ToLowerInvariant(), StringComparer.Ordinal)
                : sources[c.Source].All(grants.ContainsKey)).ToList();

        // Nothing left that shows data: what remains would be a frame around the plugin's own words.
        var remaining = components.Where(c => c.Source is not null).SelectMany(c => sources[c.Source!]).ToHashSet(StringComparer.Ordinal);
        if (remaining.Count == 0) return null;

        if (remaining.Select(PluginCapabilityRules.ModulePermission).OfType<string>().Any(permission => !holds(permission))) return null;

        // Two filters under one key would give the plugin one value for two questions.
        var keys = components.SelectMany(c => c.Fields).Select(f => f.Key).ToList();
        if (keys.Distinct(StringComparer.Ordinal).Count() != keys.Count) return null;

        return new PluginOfferedWindow(window, components, linkHosts, remaining.Contains(PluginCapabilityIds.IncidentsRead));
    }
}
