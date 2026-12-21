using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Model.Layouts;

/// <summary>
/// M71, T452 (S61 §7.3) — the limits a stored dashboard layout must keep, shared by the server, which enforces them, and
/// the client, whose panel catalogue (T453) must only use keys they admit. The server checks shape and size, never
/// meaning: it does not know the catalogue.
/// </summary>
public static partial class DashboardLayoutRules
{
    /// <summary>The only dashboard key in this release; any other is a 404 (S61 §7.3).</summary>
    public const string MainKey = "main";

    /// <summary>The layout format version (S61 §7.2).</summary>
    public const int SchemaVersion = 1;

    /// <summary>The largest request body a save accepts, in bytes: 32 KiB.</summary>
    public const int MaxBodyBytes = 32 * 1024;

    public const int MaxPanels = 24;

    public const int MaxPanelIdLength = 16;

    public const int MaxPanelTypeLength = 64;

    public const int MaxSettings = 8;

    public const int MaxSettingKeyLength = 32;

    public const int MaxSettingValueLength = 128;

    /// <summary>The widths a panel may take on the 12-column grid (S61 §6.1).</summary>
    public static readonly IReadOnlyList<int> ColSpans = [3, 4, 6, 8, 12];

    /// <summary>The heights a panel may take, in row units (S61 §6.1).</summary>
    public static readonly IReadOnlyList<int> RowSpans = [1, 2, 3];

    // The refusal codes (S61 §7.3, §8.1), sent as the `error` of the response body.
    public const string LayoutInvalid = "layout_invalid";
    public const string LayoutTooLarge = "layout_too_large";
    public const string LayoutSchemaUnsupported = "layout_schema_unsupported";
    public const string LayoutTooManyPanels = "layout_too_many_panels";
    public const string LayoutStale = "layout_stale";

    /// <summary>
    /// T460 (S61 §6.5, §8.1): the organisation default names a unit — a <c>node</c> setting other than
    /// <see cref="OrganisationNode"/>. Refused so the default never tells users of one unit that another exists.
    /// </summary>
    public const string DefaultLayoutNodeNotAllowed = "default_layout_node_not_allowed";

    /// <summary>The setting that holds a panel's risk-index node (S61 §6.4).</summary>
    public const string NodeSettingKey = "node";

    /// <summary>
    /// The only node an organisation default may hold (S61 §6.5): the organisation, which each client replaces by the
    /// user's own default node. The same text as <c>Model.RiskIndex.RiskIndexNodeKey.Organization</c>.
    /// </summary>
    public const string OrganisationNode = Model.RiskIndex.RiskIndexNodeKey.Organization;

    /// <summary>
    /// Whether <paramref name="settings"/> name a unit, which an organisation default must not (S61 §6.5): a node setting
    /// — its key compared without case, so <c>Node</c> cannot slip past — whose value is anything but
    /// <see cref="OrganisationNode"/>. No node at all names nothing. <c>scope</c> and filter-only keys name no unit either,
    /// but the spec admits only <c>org</c>, and the client replaces the node per user anyway.
    /// </summary>
    public static bool NamesAUnit(IReadOnlyDictionary<string, string>? settings) =>
        settings is not null && settings.Any(s =>
            string.Equals(s.Key, NodeSettingKey, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(s.Value, OrganisationNode, StringComparison.Ordinal));

    /// <summary>Every dashboard key the server stores a layout for.</summary>
    public static readonly IReadOnlySet<string> Keys = new HashSet<string>(StringComparer.Ordinal) { MainKey };

    /// <summary>Whether <paramref name="key"/> names a dashboard; compared ordinally, so <c>Main</c> is not one.</summary>
    public static bool IsKnownKey(string? key) => key is not null && Keys.Contains(key);

    public static bool IsValidPanelId(string? id) => id is { Length: > 0 and <= MaxPanelIdLength } && PanelId().IsMatch(id);

    /// <summary><c>^[a-z0-9]+(\.[a-z0-9_]+){1,3}$</c>, at most 64 characters: <c>icr.headline</c>, <c>vendor.v1cri</c>.</summary>
    public static bool IsValidPanelType(string? type) =>
        type is { Length: > 0 and <= MaxPanelTypeLength } && PanelType().IsMatch(type);

    /// <summary><c>^[a-zA-Z][a-zA-Z0-9]{0,31}$</c>: <c>node</c>, <c>windowDays</c>.</summary>
    public static bool IsValidSettingKey(string? key) =>
        key is { Length: > 0 and <= MaxSettingKeyLength } && SettingKey().IsMatch(key);

    /// <summary>At most 128 characters and no control character: a setting is a value from a closed list or an id.</summary>
    public static bool IsValidSettingValue(string? value) =>
        value is { Length: <= MaxSettingValueLength } && !value.Any(char.IsControl);

    public static bool IsValidColSpan(int span) => ColSpans.Contains(span);

    public static bool IsValidRowSpan(int span) => RowSpans.Contains(span);

    // \A and \z rather than ^ and $: `$` also matches before a final newline, so "p1\n" would pass as an id.
    [GeneratedRegex(@"\A[a-z0-9]{1,16}\z", RegexOptions.CultureInvariant)]
    private static partial Regex PanelId();

    [GeneratedRegex(@"\A[a-z0-9]+(\.[a-z0-9_]+){1,3}\z", RegexOptions.CultureInvariant)]
    private static partial Regex PanelType();

    [GeneratedRegex(@"\A[a-zA-Z][a-zA-Z0-9]{0,31}\z", RegexOptions.CultureInvariant)]
    private static partial Regex SettingKey();
}
