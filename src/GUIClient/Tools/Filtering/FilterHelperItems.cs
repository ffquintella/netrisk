using System;
using System.Globalization;
using RxVoid = ReactiveUI.Primitives.RxVoid;
using Model.Findings;
using ReactiveUI;

namespace GUIClient.Tools.Filtering;

/// <summary>One active filter shown as a removable chip (S69 §Design 3).</summary>
public sealed class FilterChipViewModel
{
    public FilterChipViewModel(FilterTerm term, string label, string? tip, string strRemove, Action<FilterTerm> remove)
    {
        Term = term;
        Label = label;
        Tip = tip;
        StrRemove = strRemove;
        BtRemoveClicked = ReactiveCommand.Create(() => remove(term));
    }

    public FilterTerm Term { get; }

    public string Label { get; }

    /// <summary>Why a raw chip looks different; null for a mapped one.</summary>
    public string? Tip { get; }

    public bool IsRaw => Term.IsRaw && !Term.IsInert;

    public bool IsInert => Term.IsInert;

    public string StrRemove { get; }

    public ReactiveCommand<RxVoid, RxVoid> BtRemoveClicked { get; }
}

/// <summary>A field in the add-filter popover's list.</summary>
public sealed record FilterFieldOption(FilterFieldDefinition Field, string Label);

/// <summary>An operator the value picker offers for the selected field.</summary>
public sealed record FilterOperatorOption(FilterOperator Operator, string Label);

/// <summary>A value in the check list: its wire value, its words, and the count of findings carrying it when known.</summary>
public sealed class FilterValueOption : ReactiveObject
{
    public FilterValueOption(string? value, string label, string? severity = null)
    {
        Value = value;
        Label = label;
        Severity = severity;
    }

    /// <summary>The wire value; null is "none".</summary>
    public string? Value { get; }

    public string Label { get; }

    /// <summary>The severity band (<c>"0"</c>–<c>"4"</c>) for the colour dot; null for other fields.</summary>
    public string? Severity { get; }

    public bool HasSeverity => Severity is not null;

    private bool _isChecked;

    public bool IsChecked
    {
        get => _isChecked;
        set => this.RaiseAndSetIfChanged(ref _isChecked, value);
    }

    private int? _count;

    /// <summary>Findings carrying the value under the current filter minus this field's own terms; null when unknown.</summary>
    public int? Count
    {
        get => _count;
        set
        {
            this.RaiseAndSetIfChanged(ref _count, value);
            this.RaisePropertyChanged(nameof(CountText));
            this.RaisePropertyChanged(nameof(HasCount));
        }
    }

    public bool HasCount => Count is not null;

    public string CountText => Count?.ToString("N0", CultureInfo.CurrentCulture) ?? string.Empty;
}

/// <summary>A quick-filter pill. Active while the filter is exactly what it set.</summary>
public sealed class QuickFilterPill : ReactiveObject
{
    public QuickFilterPill(QuickFilterDefinition definition, string label, string tip, Action<QuickFilterPill> apply)
    {
        Definition = definition;
        Label = label;
        Tip = tip;
        BtApplyClicked = ReactiveCommand.Create(() => apply(this));
    }

    public QuickFilterDefinition Definition { get; }

    public string Label { get; }

    public string Tip { get; }

    private bool _isActive;

    public bool IsActive
    {
        get => _isActive;
        set => this.RaiseAndSetIfChanged(ref _isActive, value);
    }

    public ReactiveCommand<RxVoid, RxVoid> BtApplyClicked { get; }
}

/// <summary>A saved view in the menu (T528): open it; rename or delete it when it is the user's own.</summary>
public sealed class SavedFilterViewItem
{
    public SavedFilterViewItem(FindingFilterViewDto view, string strShared, string strDefault, string strRename,
        string strDelete, Action<SavedFilterViewItem> open, Action<SavedFilterViewItem> rename,
        Action<SavedFilterViewItem> delete)
    {
        View = view;
        StrShared = strShared;
        StrDefault = strDefault;
        StrRename = strRename;
        StrDelete = strDelete;
        BtOpenClicked = ReactiveCommand.Create(() => open(this));
        BtRenameClicked = ReactiveCommand.Create(() => rename(this));
        BtDeleteClicked = ReactiveCommand.Create(() => delete(this));
    }

    public FindingFilterViewDto View { get; }

    public int Id => View.Id;

    public string Name => View.Name;

    public bool IsShared => View.IsShared;

    /// <summary>The caller's default; the API reports it only to the owner.</summary>
    public bool IsDefault => View.IsDefault && View.IsOwner;

    /// <summary>Only the owner edits or deletes a view (S69 §Decisions taken: no administrator exception).</summary>
    public bool IsOwner => View.IsOwner;

    public string StrShared { get; }

    public string StrDefault { get; }

    public string StrRename { get; }

    public string StrDelete { get; }

    public ReactiveCommand<RxVoid, RxVoid> BtOpenClicked { get; }

    public ReactiveCommand<RxVoid, RxVoid> BtRenameClicked { get; }

    public ReactiveCommand<RxVoid, RxVoid> BtDeleteClicked { get; }
}
