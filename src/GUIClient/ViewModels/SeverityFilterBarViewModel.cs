using System.Collections.Generic;
using System.Linq;
using GUIClient.Tools.Severity;
using ReactiveUI;

namespace GUIClient.ViewModels;

/// <summary>One choice of the shell's severity filter: a label and the lowest severity it lets through.</summary>
public sealed record SeveritySegment(string Label, int Minimum);

/// <summary>
/// The shell's segmented severity control (S83). It is the only writer of <see cref="SeverityFilterState"/>; the
/// four segments are the ones a reader scans by: every severity, Medium and above, High and above, Critical.
/// </summary>
public class SeverityFilterBarViewModel : ViewModelBase
{
    private readonly SeverityFilterState _state;
    private SeveritySegment? _selected;

    public SeverityFilterBarViewModel() : this(GetService<SeverityFilterState>()) { }

    public SeverityFilterBarViewModel(SeverityFilterState state)
    {
        _state = state;
        Segments =
        [
            new SeveritySegment(Localizer["SeverityFilterAll"], 0),
            new SeveritySegment(Localizer["SeverityFilterMedium"], 2),
            new SeveritySegment(Localizer["SeverityFilterHigh"], 3),
            new SeveritySegment(Localizer["SeverityFilterCritical"], 4),
        ];
        StrTooltip = Localizer["SeverityFilterTooltip"];
        _selected = SegmentFor(_state.Minimum);
        _state.Changed += (_, minimum) =>
        {
            // Another writer (a screen's reset) moved it; follow without writing back.
            _selected = SegmentFor(minimum);
            this.RaisePropertyChanged(nameof(Selected));
        };
    }

    public IReadOnlyList<SeveritySegment> Segments { get; }

    public string StrTooltip { get; }

    public SeveritySegment? Selected
    {
        get => _selected;
        set
        {
            // The list clears its selection while the items are rebuilt; a null is not a choice.
            if (value is null) return;
            this.RaiseAndSetIfChanged(ref _selected, value);
            _state.Minimum = value.Minimum;
        }
    }

    /// <summary>The segment that holds <paramref name="minimum"/>: the highest one that does not exceed it.</summary>
    private SeveritySegment SegmentFor(int minimum) =>
        Segments.LastOrDefault(s => s.Minimum <= minimum) ?? Segments[0];
}
