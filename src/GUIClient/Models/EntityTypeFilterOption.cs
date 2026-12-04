using System;
using GUIClient.Tools.Entities;
using Material.Icons;
using ReactiveUI;

namespace GUIClient.Models;

/// <summary>One entity type in the Entities screen's type filter (S64 §4): the definition key and its localized name.</summary>
public class EntityTypeFilterOption : ReactiveObject
{
    private readonly Action _changed;

    public EntityTypeFilterOption(string key, string label, MaterialIconKind icon, bool isSelected, Action changed)
    {
        Key = key;
        Label = label;
        Icon = icon;
        ColorKey = EntityTypeColors.ColorKeyOf(key);
        _isSelected = isSelected;
        _changed = changed;
    }

    public string Key { get; }
    public string Label { get; }
    public MaterialIconKind Icon { get; }

    /// <summary>The style class of the type's colour family, as the tree draws it (S64 §6).</summary>
    public string ColorKey { get; }

    private bool _isSelected;
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            this.RaiseAndSetIfChanged(ref _isSelected, value);
            _changed();
        }
    }

    /// <summary>Sets the box from the saved state without reporting it as the user's change.</summary>
    public void Sync(bool isSelected)
    {
        if (_isSelected == isSelected) return;
        _isSelected = isSelected;
        this.RaisePropertyChanged(nameof(IsSelected));
    }
}
