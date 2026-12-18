using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace GUIClient.Models.Dashboard;

/// <summary>
/// One entry of a main-dashboard layout (S61 §7.2): an instance of a catalogue type, its size and its settings. The type
/// stays text, so an entry a newer client saved with a type this version does not know survives every edit and save
/// (§6.6). Immutable, with value equality (settings compare by content), so a session can tell whether anything changed.
/// </summary>
public sealed record DashboardPanel
{
    private static readonly ImmutableSortedDictionary<string, string> NoSettings =
        ImmutableSortedDictionary.Create<string, string>(StringComparer.Ordinal);

    private readonly ImmutableSortedDictionary<string, string> _settings = NoSettings;
    private readonly string _id = "";
    private readonly string _type = "";

    public DashboardPanel(string id, string type, int colSpan, int rowSpan,
        IEnumerable<KeyValuePair<string, string>>? settings = null)
    {
        Id = id;
        Type = type;
        ColSpan = colSpan;
        RowSpan = rowSpan;
        _settings = Freeze(settings);
    }

    public DashboardPanel(string id, string type, DashboardPanelSize size,
        IEnumerable<KeyValuePair<string, string>>? settings = null)
        : this(id, type, size.ColSpan, size.RowSpan, settings)
    {
    }

    /// <summary>Unique within its layout; <c>^[a-z0-9]{1,16}$</c> (§7.3).</summary>
    public string Id
    {
        get => _id;
        init => _id = value ?? throw new ArgumentNullException(nameof(Id));
    }

    /// <summary>The catalogue key (<c>icr.headline</c>, …), or a key this version does not know.</summary>
    public string Type
    {
        get => _type;
        init => _type = value ?? throw new ArgumentNullException(nameof(Type));
    }

    public int ColSpan { get; init; }

    public int RowSpan { get; init; }

    public DashboardPanelSize Size => new(ColSpan, RowSpan);

    /// <summary>A small <c>string → string</c> dictionary of keys the type knows (§6.4), ordered by key. Null keys and values are dropped.</summary>
    public IReadOnlyDictionary<string, string> Settings
    {
        get => _settings;
        init => _settings = Freeze(value);
    }

    /// <summary>The stored value of a setting, or null when the entry does not carry it.</summary>
    public string? Setting(string key) => _settings.TryGetValue(key, out var value) ? value : null;

    /// <summary>A copy with the setting set, or removed when <paramref name="value"/> is null.</summary>
    public DashboardPanel WithSetting(string key, string? value) =>
        value is null
            ? this with { Settings = _settings.Remove(key) }
            : this with { Settings = _settings.SetItem(key, value) };

    public DashboardPanel WithSize(DashboardPanelSize size) => this with { ColSpan = size.ColSpan, RowSpan = size.RowSpan };

    public bool Equals(DashboardPanel? other) =>
        other is not null &&
        string.Equals(Id, other.Id, StringComparison.Ordinal) &&
        string.Equals(Type, other.Type, StringComparison.Ordinal) &&
        ColSpan == other.ColSpan &&
        RowSpan == other.RowSpan &&
        _settings.Count == other._settings.Count &&
        _settings.All(kv => other._settings.TryGetValue(kv.Key, out var v) && string.Equals(v, kv.Value, StringComparison.Ordinal));

    public override int GetHashCode() => HashCode.Combine(Id, Type, ColSpan, RowSpan, _settings.Count);

    private static ImmutableSortedDictionary<string, string> Freeze(IEnumerable<KeyValuePair<string, string>>? settings)
    {
        if (settings is null) return NoSettings;
        if (settings is ImmutableSortedDictionary<string, string> frozen && ReferenceEquals(frozen.KeyComparer, StringComparer.Ordinal))
            return frozen;

        var builder = NoSettings.ToBuilder();
        foreach (var (key, value) in settings)
            if (key is not null && value is not null)
                builder[key] = value;
        return builder.ToImmutable();
    }
}

/// <summary>
/// A main-dashboard layout (S61 §7.2): an ordered list of panels, the order being the display order. No coordinates:
/// <c>Tools/Dashboard/DashboardFlowLayout</c> computes where each panel sits for a width. Immutable, value equality.
/// </summary>
public sealed record DashboardLayout
{
    /// <summary>The only layout format this version reads and writes (<c>schema</c> = 1, §7.3).</summary>
    public const int CurrentSchema = 1;

    private readonly IReadOnlyList<DashboardPanel> _panels = ImmutableArray<DashboardPanel>.Empty;

    public DashboardLayout(IEnumerable<DashboardPanel> panels, int schema = CurrentSchema)
    {
        Panels = panels.ToList();
        Schema = schema;
    }

    /// <summary>A layout with no panels: the dashboard then shows the welcome text and [Customise] (§6.5).</summary>
    public static DashboardLayout Empty { get; } = new([]);

    public int Schema { get; init; }

    public IReadOnlyList<DashboardPanel> Panels
    {
        get => _panels;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            var array = value.ToImmutableArray();
            if (array.Any(p => p is null))
                throw new ArgumentException("A layout cannot hold a null panel.", nameof(Panels));
            _panels = array;
        }
    }

    public int Count => _panels.Count;

    /// <summary>The position of the panel with <paramref name="panelId"/>, or -1.</summary>
    public int IndexOf(string? panelId)
    {
        if (panelId is null) return -1;
        for (var i = 0; i < _panels.Count; i++)
            if (string.Equals(_panels[i].Id, panelId, StringComparison.Ordinal))
                return i;
        return -1;
    }

    public DashboardPanel? Find(string? panelId)
    {
        var index = IndexOf(panelId);
        return index < 0 ? null : _panels[index];
    }

    /// <summary>How many entries have the type <paramref name="type"/>.</summary>
    public int CountOf(string type) => _panels.Count(p => string.Equals(p.Type, type, StringComparison.Ordinal));

    public bool Equals(DashboardLayout? other) =>
        other is not null && Schema == other.Schema && _panels.SequenceEqual(other._panels);

    public override int GetHashCode() => HashCode.Combine(Schema, _panels.Count);
}
