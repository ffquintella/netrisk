using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GUIClient.Tools.Entities;

/// <summary>
/// What the Entities screen remembers per user across reloads and restarts (S64 §1): ids, definition keys and
/// flags only. The free-text name filter is deliberately absent: it is typed text and may be a person's name.
/// </summary>
public sealed class EntityTreeViewState
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;
    public int? SelectedEntityId { get; set; }
    public HashSet<int> ExpandedEntityIds { get; set; } = new();
    public List<string> TypeFilter { get; set; } = new();
    public bool ShowInactive { get; set; } = true;
    public EntityTreeSortMode SortMode { get; set; } = EntityTreeSortMode.TypeThenName;
    public bool IsFilterVisible { get; set; }

    public EntityTreeViewState Copy() => new()
    {
        Version = Version,
        SelectedEntityId = SelectedEntityId,
        ExpandedEntityIds = new HashSet<int>(ExpandedEntityIds),
        TypeFilter = new List<string>(TypeFilter),
        ShowInactive = ShowInactive,
        SortMode = SortMode,
        IsFilterVisible = IsFilterVisible
    };

    /// <summary>
    /// Drops what no longer exists (S64 §1): an entity id the user cannot read now, a type the server no longer
    /// defines. Returns whether anything was dropped.
    /// </summary>
    public bool PruneTo(IEnumerable<int> entityIds, IEnumerable<string> definedTypes)
    {
        var ids = entityIds as IReadOnlySet<int> ?? entityIds.ToHashSet();
        var types = definedTypes.ToHashSet(StringComparer.Ordinal);
        var changed = false;

        if (SelectedEntityId is { } selected && !ids.Contains(selected))
        {
            SelectedEntityId = null;
            changed = true;
        }

        changed |= ExpandedEntityIds.RemoveWhere(id => !ids.Contains(id)) > 0;
        changed |= TypeFilter.RemoveAll(type => !types.Contains(type)) > 0;
        return changed;
    }

    /// <summary>What a file written by hand or by another build may hold, made usable: nulls emptied, duplicates and
    /// unknown sort modes dropped.</summary>
    internal EntityTreeViewState Sanitized()
    {
        ExpandedEntityIds ??= new HashSet<int>();
        TypeFilter = (TypeFilter ?? new List<string>())
            .Where(t => !string.IsNullOrWhiteSpace(t)).Distinct(StringComparer.Ordinal).ToList();
        if (!Enum.IsDefined(SortMode)) SortMode = EntityTreeSortMode.TypeThenName;
        Version = CurrentVersion;
        return this;
    }
}

/// <summary>
/// Reads and writes <see cref="EntityTreeViewState"/> as JSON (S64 §1). A missing, unreadable, oversized or
/// malformed file is reported to <c>debugLog</c> and answered with the defaults; a write goes to a temporary file
/// moved over the old one, so a crash mid-write leaves the previous state.
/// </summary>
public sealed class EntityTreeStateStore
{
    /// <summary>A real state file is a few kilobytes; anything past this is not one and is not read.</summary>
    public const long MaxFileBytes = 256 * 1024;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly Action<string, Exception?> _debugLog;

    public EntityTreeStateStore(string filePath, Action<string, Exception?>? debugLog = null)
    {
        FilePath = filePath;
        _debugLog = debugLog ?? ((_, _) => { });
    }

    public string FilePath { get; }

    /// <summary><c>&lt;LocalApplicationData&gt;/NRGUIClient/state/entities-tree-&lt;userId&gt;.json</c>, the root the
    /// client's logs use (<c>LoggingBootstrapper</c>).</summary>
    public static string DefaultPath(int userId, string? appDataRoot = null) =>
        Path.Combine(
            appDataRoot ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NRGUIClient"),
            "state", $"entities-tree-{userId}.json");

    public EntityTreeViewState Load()
    {
        try
        {
            var file = new FileInfo(FilePath);
            if (!file.Exists)
            {
                _debugLog("No saved entities screen state; starting from the defaults", null);
                return new EntityTreeViewState();
            }

            if (file.Length > MaxFileBytes)
            {
                _debugLog($"The saved entities screen state is {file.Length} bytes, over the limit; ignored", null);
                return new EntityTreeViewState();
            }

            var state = JsonSerializer.Deserialize<EntityTreeViewState>(File.ReadAllText(FilePath), Options);
            return state?.Sanitized() ?? new EntityTreeViewState();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                       or NotSupportedException or ArgumentException)
        {
            _debugLog("The saved entities screen state could not be read; ignored", ex);
            return new EntityTreeViewState();
        }
    }

    public bool Save(EntityTreeViewState state)
    {
        var temporary = FilePath + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(temporary, JsonSerializer.Serialize(state, Options));
            File.Move(temporary, FilePath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _debugLog("The entities screen state could not be saved", ex);
            return false;
        }
    }
}
