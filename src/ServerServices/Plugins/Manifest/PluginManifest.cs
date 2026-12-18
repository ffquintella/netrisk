using Model.Plugins;

namespace ServerServices.Plugins.Manifest;

/// <summary>A plugin-supplied string and its translations, already sanitised and capped (S79 D1.6).</summary>
public sealed record PluginLocalizedText(string Text, IReadOnlyDictionary<string, string> Translations);

/// <summary>One capability a manifest requests (S79 D1.3). <see cref="Parameters"/> is null for an unknown capability.</summary>
public sealed record PluginManifestCapability(
    string Id,
    bool Required,
    bool Known,
    PluginCapabilityParameters? Parameters,
    PluginLocalizedText? Why);

public sealed record PluginManifestNavItem(
    string Id,
    PluginLocalizedText Label,
    string? Icon,
    string Window,
    IReadOnlyList<string> RequiresPermissions);

public sealed record PluginManifestSource(string Id, IReadOnlyList<string> Reads);

public sealed record PluginManifestWindowParameter(string Key, string Type);

public sealed record PluginManifestFieldOption(string Value, PluginLocalizedText Label);

public sealed record PluginManifestField(
    string Key,
    PluginLocalizedText Label,
    string Kind,
    PluginLocalizedText? Help,
    bool Required,
    IReadOnlyList<PluginManifestFieldOption> Options);

public sealed record PluginManifestColumn(string Key, PluginLocalizedText Label, string Format);

public sealed record PluginManifestMetric(string Key, PluginLocalizedText Label, string? Tone);

public sealed record PluginManifestRowAction(string Window, string Parameter);

/// <summary>One component of a host-drawn window: which members are set depends on <see cref="Kind"/> (S79 D4.2).</summary>
public sealed record PluginManifestComponent(
    string Id,
    string Kind,
    PluginLocalizedText? Title,
    string? Source,
    PluginLocalizedText? Text,
    IReadOnlyList<PluginManifestField> Fields,
    IReadOnlyList<PluginManifestColumn> Columns,
    IReadOnlyList<PluginManifestMetric> Metrics,
    PluginManifestRowAction? RowAction,
    string? Chart,
    PluginLocalizedText? Label,
    string? Url);

public sealed record PluginManifestWindow(
    string Id,
    PluginLocalizedText Title,
    string Size,
    string Presentation,
    IReadOnlyList<PluginManifestWindowParameter> Parameters,
    IReadOnlyList<PluginManifestSource> Sources,
    IReadOnlyList<PluginManifestComponent> Components);

/// <summary>A schema 1 manifest, validated, sanitised and with the host caps applied (S79 D1).</summary>
public sealed record PluginManifest(
    int Schema,
    string Id,
    string Name,
    string Version,
    string? Publisher,
    string? MinHostVersion,
    PluginLocalizedText? Description,
    IReadOnlyList<string> Provides,
    IReadOnlyList<PluginManifestCapability> Capabilities,
    IReadOnlyList<PluginManifestNavItem> Navigation,
    IReadOnlyList<PluginManifestWindow> Windows)
{
    public PluginManifestCapability? Capability(string id) =>
        Capabilities.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.Ordinal));
}

public enum PluginManifestStatus
{
    /// <summary>No manifest resource: today's plugin path, unchanged (S79 D2.9).</summary>
    Legacy = 0,
    Valid = 1,
    /// <summary>A manifest that breaks a rule: the package is refused, with the rule in <see cref="PluginManifestReadResult.Error"/>.</summary>
    Refused = 2
}

/// <summary>What reading a plugin assembly's manifest found.</summary>
public sealed record PluginManifestReadResult(
    PluginManifestStatus Status,
    PluginManifest? Manifest,
    string? Error,
    string? ManifestSha256,
    string? ManifestJson,
    IReadOnlyList<string> Warnings)
{
    public static PluginManifestReadResult Legacy() => new(PluginManifestStatus.Legacy, null, null, null, null, []);

    public static PluginManifestReadResult Refused(string error) =>
        new(PluginManifestStatus.Refused, null, error, null, null, []);
}
