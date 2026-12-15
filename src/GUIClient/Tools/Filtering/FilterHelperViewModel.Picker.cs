using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using RxVoid = ReactiveUI.Primitives.RxVoid;
using System.Threading.Tasks;
using ReactiveUI;
using Serilog;

namespace GUIClient.Tools.Filtering;

/// <summary>
/// The add-filter popover (S69 §Design 4): the field list, and a value picker chosen by the field's kind. Counts come
/// from the facets endpoint asynchronously and never block; a failure degrades to no counts, never to an error dialog.
/// </summary>
public sealed partial class FilterHelperViewModel
{
    private int _facetRequest;

    /// <summary>Raised when the popover added a term, so the view can close it.</summary>
    public event EventHandler? TermAdded;

    public IReadOnlyList<FilterFieldOption> FieldOptions { get; }

    public ReactiveCommand<RxVoid, RxVoid> BtAddTermClicked { get; }

    /// <summary>Sets a date preset: the parameter is a number of days back from today (UTC).</summary>
    public ReactiveCommand<string, RxVoid> BtDatePresetClicked { get; }

    private FilterFieldOption? _selectedFieldOption;

    public FilterFieldOption? SelectedFieldOption
    {
        get => _selectedFieldOption;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedFieldOption, value);
            OnFieldSelected(value?.Field);
        }
    }

    private FilterFieldDefinition? _pickerField;

    /// <summary>The field the value picker describes (set through <see cref="SelectedFieldOption"/> or <see cref="OnFieldSelected"/>).</summary>
    private FilterFieldDefinition? SelectedField => _pickerField;

    public bool HasSelectedField => SelectedField is not null;
    public bool IsChoiceField => SelectedField?.Kind == FilterFieldKind.Choice;
    public bool IsNumberField => SelectedField?.Kind == FilterFieldKind.Number;
    public bool IsTextField => SelectedField?.Kind == FilterFieldKind.Text;
    public bool IsDateField => SelectedField?.Kind == FilterFieldKind.Date;

    /// <summary>A choice field whose values are not a closed set (assignee, entity, source): a value can also be typed.</summary>
    public bool AllowsOtherValue => IsChoiceField && SelectedField?.FixedValues is null;

    public ObservableCollection<FilterValueOption> ValueOptions { get; } = [];

    private IReadOnlyList<FilterOperatorOption> _operatorOptions = [];

    public IReadOnlyList<FilterOperatorOption> OperatorOptions
    {
        get => _operatorOptions;
        private set
        {
            this.RaiseAndSetIfChanged(ref _operatorOptions, value);
            this.RaisePropertyChanged(nameof(HasOperatorChoice));
        }
    }

    public bool HasOperatorChoice => OperatorOptions.Count > 1;

    private FilterOperatorOption? _selectedOperator;

    public FilterOperatorOption? SelectedOperator
    {
        get => _selectedOperator;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedOperator, value);
            RefreshCanAdd();
        }
    }

    private decimal? _numberValue;

    /// <summary>The number, in screen units (EPSS in percent).</summary>
    public decimal? NumberValue
    {
        get => _numberValue;
        set
        {
            if (value is { } v && SelectedField is { } field) value = Math.Clamp(v, field.Minimum, field.Maximum);
            this.RaiseAndSetIfChanged(ref _numberValue, value);
            this.RaisePropertyChanged(nameof(SliderValue));
            RefreshCanAdd();
        }
    }

    /// <summary>The slider's side of <see cref="NumberValue"/>, snapped to the field's step.</summary>
    public double SliderValue
    {
        get => (double)(NumberValue ?? NumberMinimum);
        set
        {
            var step = SelectedField?.Step ?? 1m;
            var snapped = Math.Round((decimal)value / step, MidpointRounding.AwayFromZero) * step;
            if (snapped != NumberValue) NumberValue = snapped;
        }
    }

    public double SliderMinimum => (double)NumberMinimum;
    public double SliderMaximum => (double)NumberMaximum;
    public double SliderStep => (double)NumberStep;
    public decimal NumberMinimum => SelectedField?.Minimum ?? 0m;
    public decimal NumberMaximum => SelectedField?.Maximum ?? 100m;
    public decimal NumberStep => SelectedField?.Step ?? 1m;
    public string NumberFormat => SelectedField?.IsInteger == true ? "0" : "0.##";

    private string _textValue = string.Empty;

    public string TextValue
    {
        get => _textValue;
        set
        {
            this.RaiseAndSetIfChanged(ref _textValue, value ?? string.Empty);
            RefreshCanAdd();
        }
    }

    private string _otherValue = string.Empty;

    /// <summary>A typed value for an open choice field — also the way out when counts and values could not be loaded.</summary>
    public string OtherValue
    {
        get => _otherValue;
        set
        {
            this.RaiseAndSetIfChanged(ref _otherValue, value ?? string.Empty);
            RefreshCanAdd();
        }
    }

    private DateTime? _dateValue;

    public DateTime? DateValue
    {
        get => _dateValue;
        set
        {
            this.RaiseAndSetIfChanged(ref _dateValue, value);
            RefreshCanAdd();
        }
    }

    private bool _isLoadingCounts;

    public bool IsLoadingCounts
    {
        get => _isLoadingCounts;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isLoadingCounts, value);
            this.RaisePropertyChanged(nameof(HasNoValues));
        }
    }

    private bool _countsUnavailable;

    /// <summary>The facets call failed: the picker still works, without counts.</summary>
    public bool CountsUnavailable
    {
        get => _countsUnavailable;
        private set
        {
            this.RaiseAndSetIfChanged(ref _countsUnavailable, value);
            this.RaisePropertyChanged(nameof(HasNoValues));
        }
    }

    /// <summary>An open choice field with nothing to tick (no findings, or counts unavailable): type a value instead.</summary>
    public bool HasNoValues => IsChoiceField && ValueOptions.Count == 0 && !IsLoadingCounts;

    private bool _canAddTerm;

    public bool CanAddTerm
    {
        get => _canAddTerm;
        private set => this.RaiseAndSetIfChanged(ref _canAddTerm, value);
    }

    /// <summary>
    /// Prepares the value picker for <paramref name="field"/>, pre-filled from its current chip, and starts loading the
    /// counts. Returns the counts' task so a test can await it; the view does not.
    /// </summary>
    public Task OnFieldSelected(FilterFieldDefinition? field)
    {
        _pickerField = field;
        foreach (var option in ValueOptions) option.PropertyChanged -= OnValueOptionChanged;
        ValueOptions.Clear();
        _textValue = string.Empty;
        _otherValue = string.Empty;
        _numberValue = null;
        _dateValue = null;
        CountsUnavailable = false;
        IsLoadingCounts = false;
        _facetRequest++;

        OperatorOptions = field is null
            ? []
            : field.PickerOperators.Select(op => new FilterOperatorOption(op, Labels.Operator(op, field.Kind))).ToList();

        var current = field is null ? null : _terms.FirstOrDefault(t => !t.IsRaw && t.Field == field.Name);
        SelectedOperator = OperatorOptions.FirstOrDefault(o => o.Operator == current?.Operator) ?? OperatorOptions.FirstOrDefault();

        if (field is not null)
            Prefill(field, current);

        foreach (var name in new[]
                 {
                     nameof(HasSelectedField), nameof(IsChoiceField), nameof(IsNumberField), nameof(IsTextField),
                     nameof(IsDateField), nameof(AllowsOtherValue), nameof(NumberValue), nameof(SliderValue),
                     nameof(NumberMinimum), nameof(NumberMaximum), nameof(NumberStep), nameof(NumberFormat),
                     nameof(SliderMinimum), nameof(SliderMaximum), nameof(SliderStep),
                     nameof(TextValue), nameof(OtherValue), nameof(DateValue), nameof(HasNoValues)
                 })
            this.RaisePropertyChanged(name);

        RefreshCanAdd();
        return field is { Kind: FilterFieldKind.Choice, HasFacet: true } ? LoadCountsAsync(field) : Task.CompletedTask;
    }

    private void Prefill(FilterFieldDefinition field, FilterTerm? current)
    {
        var value = current?.Values.FirstOrDefault();

        switch (field.Kind)
        {
            case FilterFieldKind.Choice:
                var chosen = current?.Values ?? [];
                var values = field.FixedValues is { } fixedValues ? fixedValues.Cast<string?>() : chosen;
                foreach (var v in values) AddOption(field, v, chosen.Contains(v));
                break;
            case FilterFieldKind.Number:
                _numberValue = field.ToDisplay(value);
                break;
            case FilterFieldKind.Text:
                _textValue = value ?? string.Empty;
                break;
            case FilterFieldKind.Date:
                _dateValue = DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var date) ? date : null;
                break;
        }
    }

    private FilterValueOption AddOption(FilterFieldDefinition field, string? value, bool isChecked)
    {
        var option = new FilterValueOption(value, Labels.Value(field.Name, value),
            field.Name == FindingFilterFields.Impact ? value : null) { IsChecked = isChecked };
        option.PropertyChanged += OnValueOptionChanged;
        ValueOptions.Add(option);
        return option;
    }

    private void OnValueOptionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FilterValueOption.IsChecked)) RefreshCanAdd();
    }

    /// <summary>
    /// Counts per value under the current filter minus this field's own terms (the server applies that rule). A stale
    /// answer — the user picked another field meanwhile — is ignored; a failure only marks the counts unavailable.
    /// </summary>
    private async Task LoadCountsAsync(FilterFieldDefinition field)
    {
        var request = _facetRequest;
        IsLoadingCounts = true;

        try
        {
            var facets = await _backend.GetFacetsAsync(HasFilter ? EffectiveFilter : null, [field.Name]);
            if (request != _facetRequest) return;

            var values = facets?.FirstOrDefault(f => string.Equals(f.Field, field.Name, StringComparison.OrdinalIgnoreCase))
                ?.Values ?? [];

            if (field.FixedValues is not null)
            {
                foreach (var option in ValueOptions)
                    option.Count = values.Where(v => string.Equals(v.Value, option.Value, StringComparison.OrdinalIgnoreCase))
                        .Sum(v => v.Count);
            }
            else
            {
                foreach (var value in values)
                {
                    var option = ValueOptions.FirstOrDefault(o => string.Equals(o.Value, value.Value, StringComparison.Ordinal))
                                 ?? AddOption(field, value.Value, false);
                    option.Count = value.Count;
                }
            }
        }
        catch (Exception ex)
        {
            if (request == _facetRequest) CountsUnavailable = true;
            Log.Warning("The counts of {Field} could not be loaded: {Message}", field.Name, ex.Message);
        }
        finally
        {
            if (request == _facetRequest) IsLoadingCounts = false;
            this.RaisePropertyChanged(nameof(HasNoValues));
        }
    }

    /// <summary>The term the picker describes, or null while it describes none.</summary>
    public FilterTerm? PickedTerm()
    {
        if (SelectedField is not { } field) return null;
        var op = SelectedOperator?.Operator ?? field.PickerOperators[0];

        string?[] values = field.Kind switch
        {
            FilterFieldKind.Choice => ValueOptions.Where(o => o.IsChecked).Select(o => o.Value)
                .Concat(OtherValue.Trim() is { Length: > 0 } typed && AllowsOtherValue ? [typed] : [])
                .Distinct()
                .ToArray(),
            FilterFieldKind.Number when NumberValue is { } number => [field.ToWire(number)],
            FilterFieldKind.Text when TextValue.Trim() is { Length: > 0 } text => [text],
            FilterFieldKind.Date when DateValue is { } date =>
                [date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)],
            _ => []
        };

        if (values.Length == 0) return null;

        var normalized = new List<string?>();
        foreach (var value in values)
        {
            if (!field.TryNormalize(value, op, out var canonical)) return null;
            normalized.Add(canonical);
        }

        return FilterTerm.Of(field.Name, op, normalized.ToArray());
    }

    /// <summary>Adds what the picker describes and applies it.</summary>
    public void AddPickedTerm()
    {
        if (PickedTerm() is not { } term) return;

        AddTerm(term);
        TermAdded?.Invoke(this, EventArgs.Empty);
        OnFieldSelected(SelectedField);
    }

    private void ApplyDatePreset(string days)
    {
        if (!int.TryParse(days, NumberStyles.None, CultureInfo.InvariantCulture, out var back)) return;

        SelectedOperator = OperatorOptions.FirstOrDefault(o => o.Operator == FilterOperator.GreaterOrEqual) ?? SelectedOperator;
        DateValue = _utcNow().Date.AddDays(-back);
    }

    private void RefreshCanAdd() => CanAddTerm = PickedTerm() is not null;
}
