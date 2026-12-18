using System;
using System.Collections.Generic;
using System.Linq;
using GUIClient.Tools.Plugins;
using ReactiveUI;

namespace GUIClient.ViewModels.Dialogs;

/// <summary>
/// One requested capability in the approval dialog (S79 D2.3, T608): the host's title and explanation, the narrowing
/// controls and the publisher's own text. Every change goes through <see cref="PluginApprovalDraft.Item"/>, which only
/// narrows; the row just mirrors it.
/// </summary>
public sealed class PluginCapabilityRowViewModel : ReactiveObject
{
    private readonly PluginApprovalDraft.Item _item;
    private readonly Action _changed;
    private PluginFieldSetOption? _fieldSet;

    public PluginCapabilityRowViewModel(PluginApprovalDraft.Item item, Func<string, string> localize, bool isUpgrade, Action changed)
    {
        _item = item;
        _changed = changed;
        Title = localize(PluginApprovalText.CapabilityTitleKey(item.Capability));
        Explanation = localize(PluginApprovalText.CapabilityExplanationKey(item.Capability));
        Delta = localize(PluginApprovalText.DeltaKey(item.Delta));
        ShowDelta = isUpgrade;
        Status = !item.Known ? localize("PluginApprovalNotSupported")
            : !item.CanBeDecided ? localize("PluginApprovalCarriedOver") : string.Empty;
        Lists = Enum.GetValues<PluginApprovalDraft.ListKind>()
            .Where(kind => item.Choices(kind).Count > 0)
            .Select(kind => new PluginChoiceListViewModel(localize(PluginApprovalText.ListKey(kind)),
                item.Choices(kind).Select(value => new PluginChoiceViewModel(value, item.Selected(kind).Contains(value),
                    selected => { item.SetSelected(kind, value, selected); changed(); })).ToList()))
            .ToList();
        FieldSetOptions = item.FieldSetChoices.Select(value => new PluginFieldSetOption(value, localize(
            value == PluginApprovalDraft.Detail ? "PluginApprovalFieldSetDetail" : "PluginApprovalFieldSetSummary"))).ToList();
        _fieldSet = FieldSetOptions.FirstOrDefault(o => o.Value == item.FieldSet);
        MaxRowsHint = item.MaxRowsLimit is { } limit
            ? string.Format(System.Globalization.CultureInfo.CurrentCulture, localize("PluginApprovalMaxRowsHintFMT"), limit)
            : string.Empty;
    }

    public string CapabilityId => _item.Capability;
    public string Title { get; }
    public string Explanation { get; }
    public string Delta { get; }
    public bool ShowDelta { get; }
    public bool Required => _item.Required;

    /// <summary>Why the row has no grant switch: not supported here, or carried over from the approved version.</summary>
    public string Status { get; }
    public bool HasStatus => Status.Length > 0;
    public bool CanBeDecided => _item.CanBeDecided;

    public string PublisherWhy => _item.PublisherWhy ?? string.Empty;
    public bool HasPublisherWhy => !string.IsNullOrWhiteSpace(_item.PublisherWhy);

    public bool Granted
    {
        get => _item.Granted;
        set
        {
            if (_item.Granted == value) return;
            _item.Granted = value;
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(ShowNarrowing));
            _changed();
        }
    }

    /// <summary>The narrowing controls matter only for a capability being granted here.</summary>
    public bool ShowNarrowing => CanBeDecided && Granted;

    public IReadOnlyList<PluginChoiceListViewModel> Lists { get; }

    public IReadOnlyList<PluginFieldSetOption> FieldSetOptions { get; }
    public bool HasFieldSet => FieldSetOptions.Count > 0;

    public PluginFieldSetOption? FieldSet
    {
        get => _fieldSet;
        set
        {
            if (value is null) return;
            _item.FieldSet = value.Value;
            this.RaiseAndSetIfChanged(ref _fieldSet, FieldSetOptions.FirstOrDefault(o => o.Value == _item.FieldSet));
            _changed();
        }
    }

    public bool HasMaxRows => _item.HasMaxRows;
    public decimal MaxRowsLimit => _item.MaxRowsLimit ?? 1;
    public string MaxRowsHint { get; }

    public decimal? MaxRows
    {
        get => _item.MaxRows;
        set
        {
            if (value is null) return;
            _item.MaxRows = (int)Math.Round(value.Value);
            this.RaisePropertyChanged();
            _changed();
        }
    }
}

/// <summary>One list a grant narrows (navigation items, windows, host names), with a check box per requested value.</summary>
public sealed class PluginChoiceListViewModel(string caption, IReadOnlyList<PluginChoiceViewModel> choices)
{
    public string Caption { get; } = caption;
    public IReadOnlyList<PluginChoiceViewModel> Choices { get; } = choices;
}

/// <summary>One requested value of a list; unticking it narrows the grant.</summary>
public sealed class PluginChoiceViewModel(string value, bool selected, Action<bool> changed) : ReactiveObject
{
    private bool _isSelected = selected;

    public string Value { get; } = value;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            this.RaiseAndSetIfChanged(ref _isSelected, value);
            changed(value);
        }
    }
}

/// <summary>A field set the administrator may grant, labelled in the host's words.</summary>
public sealed record PluginFieldSetOption(string Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>One declared window and the data families it reads.</summary>
public sealed record PluginWindowReadsRow(string Title, string Reads);
